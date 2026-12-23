using System.Globalization;
using System.Text.Json;
using JET.Application;
using JET.Domain;
using JET.Tests.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// filter.preview 與 filter.commit 的黑箱測試。
/// preview 的計數多半和另外寫的 SQL 重算結果比對。prescreen 條件的計數與
/// prescreen.run 相同，證明兩者確實共用同一套述詞。
/// </summary>
public sealed class FilterHandlersTests(DemoProjectFixture fixture) : IClassFixture<DemoProjectFixture>
{
    private static string PreviewPayload(object scenario) =>
        JsonSerializer.Serialize(new
        {
            populationScope = GlPopulationScopeValues.AuditPeriod,
            scenario
        });

    private static string PreviewPayloadWithOmittedScope(object scenario) =>
        JsonSerializer.Serialize(new { scenario });

    private static string PreviewPayload(string populationScope, object scenario) =>
        JsonSerializer.Serialize(new { populationScope, scenario });

    private static object ValidScenario(params object[] rules) => new
    {
        name = "測試情境",
        rationale = "測試動機",
        groups = new object[] { new { join = "AND", conditions = rules } }
    };

    /* ---- 驗證與安全 ------------------------------------------------------ */

    // 情境名稱留白也能儲存，系統會依條件補上名稱。這裡斷言存下的是自動名稱，填寫的動機也照樣保留。
    // 用獨立案件，存檔不影響共用案件的其他測試。
    [Fact]
    public async Task FilterPreview_MissingName_PreviewsAndSavesGeneratedName()
    {
        var payload = PreviewPayload(new
        {
            name = "",
            rationale = "動機",
            groups = new object[]
            {
                new { join = "AND", conditions = new object[] { new { join = "AND", type = "drCrOnly", drCr = "debit" } } }
            }
        });

        var preview = await fixture.Host.DispatchAsync("filter.preview", payload);
        Assert.True(preview.GetProperty("scenario").GetProperty("count").GetInt64() > 0);
        var saved = await CommitAloneAsync(payload);
        Assert.Equal("僅借方", saved.GetProperty("name").GetString());
        Assert.Equal("動機", saved.GetProperty("rationale").GetString());
    }

    // 在獨立案件存下單一情境，回傳讀回的情境。
    private static async Task<JsonElement> CommitAloneAsync(string previewPayload)
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);
        using var definition = JsonDocument.Parse(previewPayload);
        await host.DispatchAsync("filter.commit",
            JsonSerializer.Serialize(new { scenarios = new[] { definition.RootElement.GetProperty("scenario") } }));
        var loaded = await host.DispatchAsync(
            "project.load", JsonSerializer.Serialize(new { projectId = context.ProjectId }));
        var scenarios = loaded.GetProperty("filterScenarios");
        Assert.Equal(1, scenarios.GetArrayLength());
        return scenarios[0].Clone();
    }

    [Fact]
    public async Task FilterPreview_UnknownField_ThrowsInvalidScenario()
    {
        // 看起來像 SQL 注入的欄位字串必須被白名單擋下。
        var payload = PreviewPayload(ValidScenario(
            new { join = "AND", type = "fieldValue", field = "voucher_number; DROP TABLE gl", @operator = "contains", values = new[] { "x" } }));

        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => fixture.Host.DispatchAsync("filter.preview", payload));

        Assert.Equal("invalid_scenario", ex.Code);
    }

    [Fact]
    public async Task FilterPreview_InvalidRule_ReportsGroupAndRulePosition()
    {
        // 第二組第一條沒填分類，錯誤細節要指到那一條（從 1 起算），前端才能把該列標紅。
        var payload = PreviewPayload(new
        {
            name = "測試情境",
            rationale = "動機",
            groups = new object[]
            {
                new { join = "AND", conditions = new object[] { new { join = "AND", type = "drCrOnly", drCr = "debit" } } },
                // 這條不帶借貸方向（帶了會當成無法讀取，同一條多出一句），只留沒填分類這一個錯誤。
                new { join = "AND", conditions = new object[] { new { join = "AND", type = "accountSide", categoryMode = "is", categoryIds = Array.Empty<string>() } } }
            }
        });

        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => fixture.Host.DispatchAsync("filter.preview", payload));

        Assert.Equal("invalid_scenario", ex.Code);
        Assert.NotNull(ex.Details);
        var positioned = Assert.Single(ex.Details!, detail => detail.Group == 2 && detail.Rule == 1);
        Assert.False(string.IsNullOrWhiteSpace(positioned.Message));
        Assert.DoesNotContain("條件群組", positioned.Message, StringComparison.Ordinal);
        Assert.Contains(positioned.Message, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FilterPreview_CategoryIdArrays_TakePrecedenceOverLegacyScalars()
    {
        // 同時帶陣列與 scalar 時，一律以陣列為準。
        var idsOnly = await fixture.Host.DispatchAsync("filter.preview", PreviewPayload(ValidScenario(new
        {
            join = "AND",
            type = "accountPair",
            pairMode = "exact",
            debitCategoryIds = new[] { AccountCategoryBuiltIns.ReceivablesId },
            creditCategoryIds = new[] { AccountCategoryBuiltIns.RevenueId }
        })));
        var mixed = await fixture.Host.DispatchAsync("filter.preview", PreviewPayload(ValidScenario(new
        {
            join = "AND",
            type = "accountPair",
            pairMode = "exact",
            debitCategory = "Cash",
            creditCategory = "Others",
            debitCategoryIds = new[] { AccountCategoryBuiltIns.ReceivablesId },
            creditCategoryIds = new[] { AccountCategoryBuiltIns.RevenueId }
        })));

        Assert.Equal(
            idsOnly.GetProperty("scenario").GetProperty("count").GetInt64(),
            mixed.GetProperty("scenario").GetProperty("count").GetInt64());
    }

    [Fact]
    public async Task FilterPreview_MultiSelectCategoryIds_CoverTheUnionWithoutDuplicatingRows()
    {
        long CountOf(JsonElement response) =>
            response.GetProperty("scenario").GetProperty("count").GetInt64();

        var receivables = await fixture.Host.DispatchAsync("filter.preview", PreviewPayload(ValidScenario(new
        {
            join = "AND",
            type = "accountPair",
            pairMode = "exact",
            debitCategoryIds = new[] { AccountCategoryBuiltIns.ReceivablesId },
            creditCategoryIds = new[] { AccountCategoryBuiltIns.RevenueId }
        })));
        var others = await fixture.Host.DispatchAsync("filter.preview", PreviewPayload(ValidScenario(new
        {
            join = "AND",
            type = "accountPair",
            pairMode = "exact",
            debitCategoryIds = new[] { AccountCategoryBuiltIns.OthersId },
            creditCategoryIds = new[] { AccountCategoryBuiltIns.RevenueId }
        })));
        var both = await fixture.Host.DispatchAsync("filter.preview", PreviewPayload(ValidScenario(new
        {
            join = "AND",
            type = "accountPair",
            pairMode = "exact",
            debitCategoryIds = new[]
            {
                AccountCategoryBuiltIns.OthersId,
                AccountCategoryBuiltIns.ReceivablesId,
                AccountCategoryBuiltIns.OthersId
            },
            creditCategoryIds = new[] { AccountCategoryBuiltIns.RevenueId, AccountCategoryBuiltIns.RevenueId }
        })));

        Assert.True(CountOf(receivables) > 0 && CountOf(others) > 0, "demo 資料應同時含賒銷與費用類對收入的傳票");
        // 借方兩類的傳票互斥，所以多選的命中正好是兩個單選的聯集，重複身分也不會放大命中列。
        Assert.Equal(CountOf(receivables) + CountOf(others), CountOf(both));
    }

    [Fact]
    public async Task FilterPreview_EmptyCategoryIdArray_ThrowsInvalidScenarioWithoutMutation()
    {
        var before = await LoadFilterStateAsync();
        var payload = PreviewPayload(ValidScenario(new
        {
            join = "AND",
            type = "accountPair",
            pairMode = "exact",
            debitCategoryIds = Array.Empty<string>(),
            creditCategoryIds = new[] { AccountCategoryBuiltIns.RevenueId }
        }));

        var exception = await Assert.ThrowsAsync<JetActionException>(
            () => fixture.Host.DispatchAsync("filter.preview", payload));

        Assert.Equal(JetErrorCodes.InvalidScenario, exception.Code);
        Assert.Equal(before, await LoadFilterStateAsync());
    }

    [Fact]
    public async Task FilterPreview_UnknownCategoryId_ThrowsInvalidScenario()
    {
        var payload = PreviewPayload(ValidScenario(new
        {
            join = "AND",
            type = "accountPair",
            pairMode = "exact",
            debitCategoryIds = new[] { "custom.0123456789abcdef0123456789abcdef" },
            creditCategoryIds = new[] { AccountCategoryBuiltIns.RevenueId }
        }));

        var exception = await Assert.ThrowsAsync<JetActionException>(
            () => fixture.Host.DispatchAsync("filter.preview", payload));

        Assert.Equal(JetErrorCodes.InvalidScenario, exception.Code);
    }

    [Fact]
    public async Task FilterCommit_CategoryIdArrays_ArePersistedVerbatim()
    {
        var scenario = ValidScenario(new
        {
            join = "AND",
            type = "specialAccountCategoryPair",
            pairMode = "drAndCr",
            debitCategoryIds = new[] { AccountCategoryBuiltIns.ReceivablesId },
            creditCategoryIds = new[] { AccountCategoryBuiltIns.RevenueId }
        });

        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);
        await host.DispatchAsync(
            "filter.commit",
            JsonSerializer.Serialize(new { scenarios = new[] { scenario } }));
        var loaded = await host.DispatchAsync(
            "project.load", JsonSerializer.Serialize(new { projectId = context.ProjectId }));
        var scenarios = loaded.GetProperty("filterScenarios").GetRawText();

        Assert.Contains($"\"debitCategoryIds\":[\"{AccountCategoryBuiltIns.ReceivablesId}\"]", scenarios, StringComparison.Ordinal);
        Assert.Contains($"\"creditCategoryIds\":[\"{AccountCategoryBuiltIns.RevenueId}\"]", scenarios, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FilterPreview_AccountPairWithoutAccountMapping_ThrowsInvalidScenario()
    {
        // 前置檢查：科目配對未匯入時，accountPair 述詞必須被擋下並回報 invalid_scenario。
        // 自建 host 並關閉科目配對匯入，以製造前置條件不足的情形（共用 fixture 預設已匯入）。
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host, importAccountMapping: false);

        var payload = PreviewPayload(ValidScenario(
            // 條件只認分類身分陣列，用陣列帶分類，才能讓「科目配對未匯入」成為唯一的失敗原因。
            new { join = "AND", type = "accountPair", debitCategoryIds = new[] { AccountCategoryBuiltIns.CashId }, creditCategoryIds = new[] { AccountCategoryBuiltIns.RevenueId } }));

        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync("filter.preview", payload));

        Assert.Equal("invalid_scenario", ex.Code);
    }

    [Fact]
    public async Task FilterPreview_NonAuthorizedPreparerWithoutAuthorizedList_ThrowsInvalidScenario()
    {
        // 非授權編製人員的前置檢查（比照 unexpectedAccountPair）：授權編製人員清單未匯入時，
        // 空名單會讓 NOT IN 述詞反轉成全命中，驗證器必須先擋下並回報 invalid_scenario。
        // 自建 host 並關閉授權編製人員清單匯入，以製造清單未匯入的情形（共用 fixture 預設已匯入）。
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host, importAuthorizedPreparer: false);

        var payload = PreviewPayload(ValidScenario(
            new { join = "AND", type = "prescreen", prescreenKey = "nonAuthorizedPreparer" }));

        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync("filter.preview", payload));

        Assert.Equal("invalid_scenario", ex.Code);
    }

    [Fact]
    public async Task FilterCommit_NonAuthorizedPreparerWithoutAuthorizedList_ThrowsInvalidScenario()
    {
        // commit 端套用相同的前置檢查（和 preview 一樣由 FilterScenarioValidator.Validate 擋下）。
        // 自建 host 並關閉授權編製人員清單匯入，以製造清單未匯入的情形（共用 fixture 預設已匯入）。
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host, importAuthorizedPreparer: false);

        var scenarios = new[]
        {
            ValidScenario(new { join = "AND", type = "prescreen", prescreenKey = "nonAuthorizedPreparer" })
        };

        var ex = await Assert.ThrowsAsync<JetActionException>(() => host.DispatchAsync(
            "filter.commit", JsonSerializer.Serialize(new { scenarios })));

        Assert.Equal("invalid_scenario", ex.Code);
    }

    [Fact]
    public async Task FilterPreview_NonAuthorizedPreparerWithAuthorizedList_MatchesRecount()
    {
        // 匯入授權編製人員清單後允許執行，filter 的命中數要等於同一述詞的獨立重算，確認正常情形的結果也正確。
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);

        // 示範資料的編製者不只三人，這裡只授權其中三人，其餘的編製者就成為非授權命中。
        var listPath = TestWorkbookBuilder.WriteWorkbook(ws =>
        {
            ws.Cell(1, 1).Value = "AUTHORIZED_PREPARER";
            ws.Cell(2, 1).Value = "王小明";
            ws.Cell(3, 1).Value = "李美麗";
            ws.Cell(4, 1).Value = "陳大文";
        });

        try
        {
            // 匯入人員清單必須指定 sourceColumn。
            await host.DispatchAsync("import.authorizedPreparer.fromFile",
                JsonSerializer.Serialize(new { filePath = listPath, fileName = "ap.xlsx", sourceColumn = "AUTHORIZED_PREPARER" }));

            var preview = await host.DispatchAsync("filter.preview", PreviewPayload(ValidScenario(
                new { join = "AND", type = "prescreen", prescreenKey = "nonAuthorizedPreparer" })));

            // EXISTS 保護前綴在名單非空時不會改變命中集合，結果應等於原始 NOT IN 的獨立重算。
            var recount = await DemoProjectPipeline.QueryScalarAsync(host, context.ProjectId,
                "SELECT COUNT(*) FROM gl g WHERE g.gl_date BETWEEN '2025-01-01' AND '2025-12-31' "
                + "AND g.created_by IS NOT NULL "
                + "AND TRIM(g.created_by) <> '' "
                + "AND TRIM(g.created_by) NOT IN (SELECT name FROM authorized_preparer);");

            Assert.True(recount > 0, "只授權部分編製者 → 應有非授權命中");
            Assert.Equal(recount, preview.GetProperty("scenario").GetProperty("count").GetInt64());
        }
        finally
        {
            TestWorkbookBuilder.Delete(listPath);
        }
    }

    [Fact]
    public async Task FilterPreview_SummaryPrescreenKey_ThrowsInvalidScenario()
    {
        var payload = PreviewPayload(ValidScenario(
            new { join = "AND", type = "prescreen", prescreenKey = "preparerSummary" }));

        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => fixture.Host.DispatchAsync("filter.preview", payload));

        Assert.Equal("invalid_scenario", ex.Code);
    }

    /* ---- 條件型別的語意：命中數等於獨立重算 ---------------------------------- */

    [Fact]
    public async Task FilterPreview_OmittedScope_DefaultsToAuditPeriodAndMatchesPrescreenPopulation()
    {
        var prescreen = await fixture.Host.DispatchAsync("prescreen.run");
        var preview = await fixture.Host.DispatchAsync("filter.preview", PreviewPayloadWithOmittedScope(ValidScenario(
            new { join = "AND", type = "prescreen", prescreenKey = "suspiciousKeywords" })));

        var prescreenCount = prescreen.GetProperty("suspiciousKeywords").GetProperty("count").GetInt64();
        var previewCount = preview.GetProperty("scenario").GetProperty("count").GetInt64();

        Assert.Equal("auditPeriod", preview.GetProperty("scenario").GetProperty("populationScope").GetString());
        Assert.Equal(prescreenCount, previewCount);
    }

    [Fact]
    public async Task FilterPreview_ExplicitAllProjected_ThrowsInvalidPayload()
    {
        var exception = await Assert.ThrowsAsync<JetActionException>(() => fixture.Host.DispatchAsync(
            "filter.preview",
            PreviewPayload(
                "allProjected",
                ValidScenario(new { join = "AND", type = "prescreen", prescreenKey = "suspiciousKeywords" }))));

        Assert.Equal(JetErrorCodes.InvalidPayload, exception.Code);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("AuditPeriod")]
    [InlineData(" auditPeriod ")]
    public async Task FilterPreview_UnknownPopulationScope_ThrowsInvalidPayload(string populationScope)
    {
        var exception = await Assert.ThrowsAsync<JetActionException>(() => fixture.Host.DispatchAsync(
            "filter.preview",
            PreviewPayload(populationScope, ValidScenario(
                new { join = "AND", type = "drCrOnly", drCr = "debit" }))));

        Assert.Equal(JetErrorCodes.InvalidPayload, exception.Code);
    }

    [Fact]
    public async Task FilterPreview_NonStringPopulationScope_ThrowsInvalidPayload()
    {
        var exception = await Assert.ThrowsAsync<JetActionException>(() => fixture.Host.DispatchAsync(
            "filter.preview",
            JsonSerializer.Serialize(new
            {
                populationScope = 1,
                scenario = ValidScenario(new { join = "AND", type = "drCrOnly", drCr = "debit" })
            })));

        Assert.Equal(JetErrorCodes.InvalidPayload, exception.Code);
    }

    [Fact]
    public async Task FilterCommit_UnknownPopulationScope_ThrowsInvalidPayloadWithoutReplacingRevision()
    {
        var before = await fixture.Host.DispatchAsync("project.load", JsonSerializer.Serialize(new
        {
            projectId = fixture.ProjectId
        }));
        var previousRef = before.GetProperty("filterResultRef").ValueKind == JsonValueKind.Null
            ? null
            : before.GetProperty("filterResultRef").GetRawText();

        var exception = await Assert.ThrowsAsync<JetActionException>(() => fixture.Host.DispatchAsync(
            "filter.commit",
            JsonSerializer.Serialize(new
            {
                populationScope = "unknown",
                scenarios = new[]
                {
                    ValidScenario(new { join = "AND", type = "drCrOnly", drCr = "debit" })
                }
            })));

        Assert.Equal(JetErrorCodes.InvalidPayload, exception.Code);
        var after = await fixture.Host.DispatchAsync("project.load", JsonSerializer.Serialize(new
        {
            projectId = fixture.ProjectId
        }));
        var currentRef = after.GetProperty("filterResultRef").ValueKind == JsonValueKind.Null
            ? null
            : after.GetProperty("filterResultRef").GetRawText();
        Assert.Equal(previousRef, currentRef);
    }

    [Fact]
    public async Task FilterCommit_ExplicitAllProjected_ThrowsInvalidPayloadWithoutReplacingRevision()
    {
        var before = await fixture.Host.DispatchAsync("project.load", JsonSerializer.Serialize(new
        {
            projectId = fixture.ProjectId
        }));
        var previousScenarios = before.GetProperty("filterScenarios").GetRawText();
        var previousRef = before.GetProperty("filterResultRef").GetRawText();

        var exception = await Assert.ThrowsAsync<JetActionException>(() => fixture.Host.DispatchAsync(
            "filter.commit",
            JsonSerializer.Serialize(new
            {
                populationScope = "allProjected",
                scenarios = new[]
                {
                    ValidScenario(new { join = "AND", type = "drCrOnly", drCr = "debit" })
                }
            })));

        Assert.Equal(JetErrorCodes.InvalidPayload, exception.Code);
        var after = await fixture.Host.DispatchAsync("project.load", JsonSerializer.Serialize(new
        {
            projectId = fixture.ProjectId
        }));
        Assert.Equal(previousScenarios, after.GetProperty("filterScenarios").GetRawText());
        Assert.Equal(previousRef, after.GetProperty("filterResultRef").GetRawText());
    }

    [Fact]
    public async Task FilterPreview_TextContains_MatchesRecount()
    {
        var preview = await fixture.Host.DispatchAsync("filter.preview", PreviewPayload(ValidScenario(
            new { join = "AND", type = "fieldValue", field = "description", @operator = "contains", values = new[] { "調整" } })));

        var recount = await DemoProjectPipeline.QueryScalarAsync(
            fixture.Host, fixture.ProjectId,
            "SELECT COUNT(*) FROM gl WHERE gl_date BETWEEN '2025-01-01' AND '2025-12-31' "
            + "AND description LIKE '%調整%';");

        Assert.True(recount > 0);
        Assert.Equal(recount, preview.GetProperty("scenario").GetProperty("count").GetInt64());
    }

    [Fact]
    public async Task FilterPreview_NumRangeFiltersOnAbsoluteScaledAmount()
    {
        var preview = await fixture.Host.DispatchAsync("filter.preview", PreviewPayload(ValidScenario(
            new { join = "AND", type = "fieldValue", field = "amount", @operator = "greaterThanOrEqual", value = "500000", amountBasis = "absolute" })));

        // 比較的是絕對值，所以貸方（負值）的列也納入。500000 × 10000 = 5e9。
        var recount = await DemoProjectPipeline.QueryScalarAsync(
            fixture.Host, fixture.ProjectId,
            "SELECT COUNT(*) FROM gl WHERE gl_date BETWEEN '2025-01-01' AND '2025-12-31' "
            + "AND ABS(amount_scaled) >= 5000000000;");

        Assert.True(recount > 0);
        Assert.Equal(recount, preview.GetProperty("scenario").GetProperty("count").GetInt64());
    }

    [Fact]
    public async Task FilterPreview_DateRangeBoundsGlDate()
    {
        var preview = await fixture.Host.DispatchAsync("filter.preview", PreviewPayload(ValidScenario(
            new { join = "AND", type = "fieldValue", field = "glDate", @operator = "between", from = "2025-01-01", to = "2025-01-31" })));

        var recount = await DemoProjectPipeline.QueryScalarAsync(
            fixture.Host, fixture.ProjectId,
            "SELECT COUNT(*) FROM gl WHERE gl_date >= '2025-01-01' AND gl_date <= '2025-01-31';");

        Assert.True(recount > 0);
        Assert.Equal(recount, preview.GetProperty("scenario").GetProperty("count").GetInt64());
    }

    [Fact]
    public async Task FilterPreview_DrCrOnlyDebit_MatchesRecount()
    {
        var preview = await fixture.Host.DispatchAsync("filter.preview", PreviewPayload(ValidScenario(
            new { join = "AND", type = "drCrOnly", drCr = "debit" })));

        var recount = await DemoProjectPipeline.QueryScalarAsync(
            fixture.Host, fixture.ProjectId,
            "SELECT COUNT(*) FROM gl WHERE gl_date BETWEEN '2025-01-01' AND '2025-12-31' "
            + "AND dr_cr = 'DEBIT';");

        Assert.Equal(recount, preview.GetProperty("scenario").GetProperty("count").GetInt64());
    }

    [Fact]
    public async Task FilterPreview_ManualOnly_MatchesRecount()
    {
        var preview = await fixture.Host.DispatchAsync("filter.preview", PreviewPayload(ValidScenario(
            new { join = "AND", type = "manualAuto", isManual = "true" })));

        var recount = await DemoProjectPipeline.QueryScalarAsync(
            fixture.Host, fixture.ProjectId,
            "SELECT COUNT(*) FROM gl WHERE gl_date BETWEEN '2025-01-01' AND '2025-12-31' "
            + "AND is_manual = 1;");

        Assert.True(recount > 0);
        Assert.Equal(recount, preview.GetProperty("scenario").GetProperty("count").GetInt64());
    }

    [Fact]
    public async Task FilterPreview_OrJoinFoldsLeftToRight()
    {
        var preview = await fixture.Host.DispatchAsync("filter.preview", PreviewPayload(ValidScenario(
            new { join = "AND", type = "prescreen", prescreenKey = "suspiciousKeywords" },
            new { join = "OR", type = "prescreen", prescreenKey = "holidayPosting" })));

        // 獨立重算：在示範資料裡，摘要關鍵字命中的列，就是摘要屬於 5 個關鍵字種子之一的列。
        var recount = await DemoProjectPipeline.QueryScalarAsync(
            fixture.Host, fixture.ProjectId,
            """
            SELECT COUNT(*) FROM gl g
            WHERE g.gl_date BETWEEN '2025-01-01' AND '2025-12-31'
              AND (g.description IN ('調整分錄','沖銷暫付款','迴轉前期應計','重分類科目','錯誤更正調整')
               OR EXISTS (
                   SELECT 1 FROM calendar_day d
                   WHERE d.day_type = 'holiday' AND d.date = g.gl_date));
            """);

        Assert.Equal(recount, preview.GetProperty("scenario").GetProperty("count").GetInt64());
    }

    /* ---- join 結合方式：大小寫正規化，以及無效的值直接回報錯誤 ---- */

    private const string SuspiciousOrHolidayRecountSql =
        """
        SELECT COUNT(*) FROM gl g
        WHERE g.gl_date BETWEEN '2025-01-01' AND '2025-12-31'
          AND (g.description IN ('調整分錄','沖銷暫付款','迴轉前期應計','重分類科目','錯誤更正調整')
           OR EXISTS (
               SELECT 1 FROM calendar_day d
               WHERE d.day_type = 'holiday' AND d.date = g.gl_date));
        """;

    private const string SuspiciousAndHolidayRecountSql =
        """
        SELECT COUNT(*) FROM gl g
        WHERE g.gl_date BETWEEN '2025-01-01' AND '2025-12-31'
          AND g.description IN ('調整分錄','沖銷暫付款','迴轉前期應計','重分類科目','錯誤更正調整')
          AND EXISTS (
              SELECT 1 FROM calendar_day d
              WHERE d.day_type = 'holiday' AND d.date = g.gl_date);
        """;

    // 等價分割：join 的合法值不分大小寫（"or"、"Or"、"oR" 都屬於 OR）。
    // 預期結果以另外寫的 SQL 重算（OR 語意）核對，確認正規化後的語意正確，而不只是沒有發生錯誤。
    [Theory]
    [InlineData("or")]
    [InlineData("Or")]
    [InlineData("oR")]
    public async Task FilterPreview_LowercaseOrJoinVariants_NormalizeToOrSemantics(string joinVariant)
    {
        var preview = await fixture.Host.DispatchAsync("filter.preview", PreviewPayload(ValidScenario(
            new { join = "AND", type = "prescreen", prescreenKey = "suspiciousKeywords" },
            new { join = joinVariant, type = "prescreen", prescreenKey = "holidayPosting" })));

        var recount = await DemoProjectPipeline.QueryScalarAsync(
            fixture.Host, fixture.ProjectId, SuspiciousOrHolidayRecountSql);

        Assert.Equal(recount, preview.GetProperty("scenario").GetProperty("count").GetInt64());
    }

    // 等價分割：AND 這一類的大小寫變體，預期值用 AND 語意的獨立重算。
    // 先確認這個 fixture 用 AND 與用 OR 結合的命中數不同，否則這個測試和
    // OR 變體的測試都分辨不出差別，等於什麼都沒驗。
    [Theory]
    [InlineData("and")]
    [InlineData("And")]
    public async Task FilterPreview_LowercaseAndJoinVariants_NormalizeToAndSemantics(string joinVariant)
    {
        var preview = await fixture.Host.DispatchAsync("filter.preview", PreviewPayload(ValidScenario(
            new { join = "AND", type = "prescreen", prescreenKey = "suspiciousKeywords" },
            new { join = joinVariant, type = "prescreen", prescreenKey = "holidayPosting" })));

        var andRecount = await DemoProjectPipeline.QueryScalarAsync(
            fixture.Host, fixture.ProjectId, SuspiciousAndHolidayRecountSql);
        var orRecount = await DemoProjectPipeline.QueryScalarAsync(
            fixture.Host, fixture.ProjectId, SuspiciousOrHolidayRecountSql);

        Assert.NotEqual(orRecount, andRecount);
        Assert.Equal(andRecount, preview.GetProperty("scenario").GetProperty("count").GetInt64());
    }

    // 條件層級的檢查：join 有值但不是 AND 或 OR 時，直接回報 invalid_scenario。
    // 這裡刻意放在第一條規則，也就是左折疊時會被忽略的位置，因為契約規定這個位置同樣要檢查。
    [Theory]
    [InlineData("XOR")]
    [InlineData("ANDD")]
    [InlineData("聯集")]
    public async Task FilterPreview_UnknownRuleJoin_ThrowsInvalidScenario(string badJoin)
    {
        var payload = PreviewPayload(ValidScenario(
            new { join = badJoin, type = "drCrOnly", drCr = "debit" }));

        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => fixture.Host.DispatchAsync("filter.preview", payload));

        Assert.Equal("invalid_scenario", ex.Code);
        // 損毀的情境在畫面上只顯示通用句。這類錯誤只會來自程式送錯資料或存檔損毀，使用者無法在畫面上修正，
        // 所以是哪一種損毀，改用英文原因代號記在支援日誌。這裡檢查通用句與程式寫死的原因代號，各項錯誤仍然分得出來。
        Assert.Equal("第 1 組第 1 條：此條件內容有誤，請刪除後重新設定", ex.Message);
        Assert.Contains(new FilterScenarioCorruptReason(1, 1, "condition_join_invalid"), FilterScenarioCorruption.ReasonsOf(ex));
        Assert.DoesNotContain(badJoin, ex.Message, StringComparison.Ordinal);
    }

    // 條件組層級的檢查：第一個條件組的 join 在左折疊時會被忽略，但未知的值仍要擋下。
    [Theory]
    [InlineData("XOR")]
    [InlineData("聯集")]
    public async Task FilterPreview_UnknownGroupJoin_ThrowsInvalidScenario(string badJoin)
    {
        var payload = PreviewPayload(new
        {
            name = "測試情境",
            rationale = "測試動機",
            groups = new object[]
            {
                new { join = badJoin, conditions = new object[] { new { join = "AND", type = "drCrOnly", drCr = "debit" } } }
            }
        });

        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => fixture.Host.DispatchAsync("filter.preview", payload));

        Assert.Equal("invalid_scenario", ex.Code);
        // 損毀的情境在畫面上只顯示通用句。這類錯誤只會來自程式送錯資料或存檔損毀，使用者無法在畫面上修正，
        // 所以是哪一種損毀，改用英文原因代號記在支援日誌。這裡檢查通用句與程式寫死的原因代號，各項錯誤仍然分得出來。
        Assert.Equal("第 1 組：此條件內容有誤，請刪除後重新設定", ex.Message);
        Assert.Contains(new FilterScenarioCorruptReason(1, null, "group_join_invalid"), FilterScenarioCorruption.ReasonsOf(ex));
        Assert.DoesNotContain(badJoin, ex.Message, StringComparison.Ordinal);
    }

    // 向後相容：join 缺欄、為 null 或空白時，維持預設 AND 且不回報錯誤。
    // 語意驗證：第二條規則的 join 屬於上面這三種情形時，命中數應等於 AND 語意的獨立重算結果。
    [Theory]
    [InlineData("")]
    [InlineData("\"join\": null, ")]
    [InlineData("\"join\": \"  \", ")]
    public async Task FilterPreview_AbsentJoin_DefaultsToAnd(string joinFragment)
    {
        var payload = """
            {"scenario":{"name":"測試情境","rationale":"測試動機","groups":[{"join":"AND","conditions":[
              {"join":"AND","type":"prescreen","prescreenKey":"suspiciousKeywords"},
              {JOIN_FRAGMENT"type":"prescreen","prescreenKey":"holidayPosting"}]}]}}
            """.Replace("JOIN_FRAGMENT", joinFragment);

        var preview = await fixture.Host.DispatchAsync("filter.preview", payload);

        var recount = await DemoProjectPipeline.QueryScalarAsync(
            fixture.Host, fixture.ProjectId, SuspiciousAndHolidayRecountSql);

        Assert.Equal(recount, preview.GetProperty("scenario").GetProperty("count").GetInt64());
    }

    /* ---- 示範情境與預覽上限 ---------------------------------------------- */

    [Fact]
    public async Task FilterPreview_DemoScenario_CountsMatchSetBasedRecount()
    {
        var demo = await DemoProjectPipeline.DispatchDemoFixtureAsync("project.loadDemo");
        var scenarioJson = demo.GetProperty("demoScenario").GetRawText();

        var preview = await fixture.Host.DispatchAsync(
            "filter.preview", $"{{\"populationScope\":\"auditPeriod\",\"scenario\":{scenarioJson}}}");

        const string demoWhere =
            """
            (g.description IN ('調整分錄','沖銷暫付款','迴轉前期應計','重分類科目','錯誤更正調整')
             OR EXISTS (
                 SELECT 1 FROM calendar_day d
                 WHERE d.day_type = 'holiday' AND d.date = g.gl_date))
            AND ABS(g.amount_scaled) >= 100000000
            """;

        var rowRecount = await DemoProjectPipeline.QueryScalarAsync(
            fixture.Host, fixture.ProjectId,
            $"SELECT COUNT(*) FROM gl g WHERE g.gl_date BETWEEN '2025-01-01' AND '2025-12-31' AND {demoWhere};");
        var voucherRecount = await DemoProjectPipeline.QueryScalarAsync(
            fixture.Host, fixture.ProjectId,
            $"SELECT COUNT(DISTINCT g.voucher_number) FROM gl g WHERE g.gl_date BETWEEN '2025-01-01' AND '2025-12-31' AND {demoWhere};");

        var scenario = preview.GetProperty("scenario");
        Assert.True(rowRecount > 0);
        Assert.Equal(rowRecount, scenario.GetProperty("count").GetInt64());
        Assert.Equal(voucherRecount, scenario.GetProperty("voucherCount").GetInt64());
    }

    [Fact]
    public async Task FilterPreview_PreviewRowsCappedAtFifty()
    {
        var preview = await fixture.Host.DispatchAsync("filter.preview", PreviewPayload(ValidScenario(
            new { join = "AND", type = "drCrOnly", drCr = "debit" })));

        var scenario = preview.GetProperty("scenario");
        Assert.True(scenario.GetProperty("count").GetInt64() > 50);
        Assert.Equal(50, scenario.GetProperty("previewRows").GetArrayLength());
    }

    /* ---- filter.commit ---------------------------------------------------- */

    [Fact]
    public async Task FilterCommit_WithoutValidation_ThrowsCompletenessPrerequisiteFailed()
    {
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host, runValidation: false);

        var exception = await Assert.ThrowsAsync<JetActionException>(() => host.DispatchAsync(
            "filter.commit",
            JsonSerializer.Serialize(new
            {
                scenarios = new object[]
                {
                    ValidScenario(new { join = "AND", type = "drCrOnly", drCr = "debit" })
                }
            })));

        Assert.Equal(JetErrorCodes.CompletenessPrerequisiteFailed, exception.Code);
    }

    [Fact]
    public async Task FilterCommit_SavesScenariosForResume()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);

        await host.DispatchAsync("filter.commit", JsonSerializer.Serialize(new
        {
            scenarios = new object[] { ValidScenario(new { join = "AND", type = "drCrOnly", drCr = "debit" }) }
        }));

        var loaded = await host.DispatchAsync(
            "project.load", JsonSerializer.Serialize(new { projectId = context.ProjectId }));

        var scenarios = loaded.GetProperty("filterScenarios");
        Assert.Equal(1, scenarios.GetArrayLength());
        Assert.Equal("測試情境", scenarios[0].GetProperty("name").GetString());
        Assert.Equal("auditPeriod", scenarios[0].GetProperty("populationScope").GetString());
        Assert.Equal(
            RuleLogicVersions.Filter,
            loaded.GetProperty("filterResultRef").GetProperty("logicVersion").GetString());
        Assert.Equal(
            "auditPeriod",
            loaded.GetProperty("filterResultRef").GetProperty("populationScope").GetString());
    }

    // 後端儲存時只保留這個條件類型用得到的欄位，所以條件層的未知屬性 unknownRule 不會存下。
    // 情境層與條件組層的未知屬性和數字原文則照樣保留。
    [Fact]
    public async Task FilterCommit_KeepsScenarioAndGroupPropertiesAndNumberLexemes_AndRulesKeepOnlyUsedFields()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);

        await host.DispatchAsync(
            "filter.commit",
            """
            {
              "scenarios": [
                {
                  "name": "測試情境",
                  "rationale": "測試動機",
                  "unknownTop": 1e2,
                  "groups": [
                    {
                      "join": "AND",
                      "unknownGroup": 1.2300,
                      "conditions": [
                        {
                          "join": "AND",
                          "type": "drCrOnly",
                          "drCr": "debit",
                          "unknownRule": 1E+02
                        }
                      ]
                    }
                  ]
                }
              ]
            }
            """);

        var definitions = await DemoProjectPipeline.QueryStringListAsync(
            host,
            context.ProjectId,
            "SELECT definition_json FROM filter_scenario WHERE position = 1;");
        using var stored = JsonDocument.Parse(Assert.Single(definitions)!);
        var storedScenario = stored.RootElement;
        var storedGroup = storedScenario.GetProperty("groups")[0];
        var storedRule = storedGroup.GetProperty("conditions")[0];
        Assert.Equal("1e2", storedScenario.GetProperty("unknownTop").GetRawText());
        Assert.Equal("1.2300", storedGroup.GetProperty("unknownGroup").GetRawText());
        Assert.Equal(["join", "type", "drCr"], storedRule.EnumerateObject().Select(property => property.Name));

        var loaded = await host.DispatchAsync(
            "project.load", JsonSerializer.Serialize(new { projectId = context.ProjectId }));

        var scenario = loaded.GetProperty("filterScenarios")[0];
        var group = scenario.GetProperty("groups")[0];
        var rule = group.GetProperty("conditions")[0];
        Assert.Equal("1.2300", group.GetProperty("unknownGroup").GetRawText());
        Assert.False(rule.TryGetProperty("unknownRule", out _));
        Assert.Equal("debit", rule.GetProperty("drCr").GetString());
        Assert.False(scenario.TryGetProperty("unknownTop", out _));
    }

    [Fact]
    public async Task FilterPreview_AndCommit_ProduceTheSameHitSet()
    {
        using var host = new HandlerTestHost();
        await InlineWorkbookProject.SetupAsync(
            host,
            builder => builder
                .WithColumns("傳票號碼", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標")
                .AddRow("IN-001", "2025-03-05", "1101", "現金", "parity-hit", "100.00", 1)
                .AddRow("IN-001", "2025-03-05", "4101", "收入", "parity-hit", "100.00", 0)
                .AddRow("OUT-001", "2025-04-05", "1101", "現金", "no-match", "80.00", 1)
                .AddRow("OUT-001", "2025-04-05", "4101", "收入", "no-match", "80.00", 0),
            configureTb: tb => tb
                .AddRow("1101", "現金", "180.00")
                .AddRow("4101", "收入", "-180.00"));
        await host.DispatchAsync("validate.run");
        var scenario = ValidScenario(new
        {
            join = "AND",
            type = "fieldValue",
            field = "description",
            @operator = "contains",
            values = new[] { "parity-hit" }
        });

        var preview = await host.DispatchAsync("filter.preview", PreviewPayload(scenario));
        var previewScenario = preview.GetProperty("scenario");

        await host.DispatchAsync(
            "filter.commit", JsonSerializer.Serialize(new { scenarios = new[] { scenario } }));

        var committed = await host.DispatchAsync(
            "query.filterHitsPage",
            JsonSerializer.Serialize(new { scenarioPosition = 1, pageSize = 500 }));

        static string Identity(JsonElement row) =>
            string.Join(
                "|",
                row.GetProperty("voucherNumber").GetString(),
                row.GetProperty("lineItem").GetString(),
                row.GetProperty("accountNumber").GetString());

        var previewIdentities = previewScenario.GetProperty("previewRows")
            .EnumerateArray()
            .Select(Identity)
            .ToArray();
        var committedIdentities = committed.GetProperty("rows")
            .EnumerateArray()
            .Select(Identity)
            .ToArray();

        Assert.Equal(2, previewScenario.GetProperty("count").GetInt64());
        Assert.Equal(1, previewScenario.GetProperty("voucherCount").GetInt64());
        Assert.Equal(previewIdentities, committedIdentities);
        Assert.Equal(JsonValueKind.Null, committed.GetProperty("nextCursor").ValueKind);
    }

    [Fact]
    public async Task ProjectLoad_OutdatedFilterLogicVersion_RecalculatesWithCurrentRules()
    {
        // 開啟案件時不要求使用者逐一重新儲存情境。舊版本但仍符合目前規則的情境，
        // 由 project.load 改成目前版本並清掉舊命中，第一次查詢時才用新規則重算。
        // 這裡斷言已經改版，而且查得到命中。
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);
        await host.DispatchAsync("filter.commit", JsonSerializer.Serialize(new
        {
            scenarios = new object[]
            {
                ValidScenario(new { join = "AND", type = "drCrOnly", drCr = "debit" })
            }
        }));

        await DemoProjectPipeline.QueryScalarAsync(
            host,
            context.ProjectId,
            """
            UPDATE filter_scenario
            SET definition_json = json_set(
                definition_json,
                '$.logicVersion',
                'filter-2026-08-04-v6');
            DELETE FROM filter_hit;
            SELECT 0;
            """);

        var loaded = await host.DispatchAsync(
            "project.load", JsonSerializer.Serialize(new { projectId = context.ProjectId }));

        Assert.Equal(1, loaded.GetProperty("filterScenarios").GetArrayLength());
        var check = loaded.GetProperty("filterScenarioCheck");
        Assert.Equal("recalculated", check.GetProperty("status").GetString());
        Assert.Equal(1, check.GetProperty("recalculatedCount").GetInt32());
        var resultRef = loaded.GetProperty("filterResultRef");
        Assert.Equal(JsonValueKind.Object, resultRef.ValueKind);
        Assert.Equal(RuleLogicVersions.Filter, resultRef.GetProperty("logicVersion").GetString());
        Assert.True(loaded.GetProperty("staleState").GetProperty("filter").GetBoolean());
        Assert.Equal(0, await DemoProjectPipeline.QueryScalarAsync(
            host,
            context.ProjectId,
            "SELECT COUNT(*) FROM filter_hit;"));

        var page = await host.DispatchAsync(
            "query.filterHitsPage",
            JsonSerializer.Serialize(new { scenarioPosition = 1 }));
        Assert.NotEmpty(page.GetProperty("rows").EnumerateArray());
    }

    [Fact]
    public async Task ProjectLoad_LegacyAllProjectedDefinition_ReplaysAsStaleAndResavesToAuditPeriod()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);
        await host.DispatchAsync("filter.commit", JsonSerializer.Serialize(new
        {
            scenarios = new object[]
            {
                ValidScenario(new { join = "AND", type = "drCrOnly", drCr = "debit" })
            }
        }));

        var retainedHitCount = await DemoProjectPipeline.QueryScalarAsync(
            host,
            context.ProjectId,
            """
            UPDATE filter_scenario
            SET definition_json = json_set(definition_json, '$.populationScope', 'allProjected');
            SELECT COUNT(*) FROM filter_hit;
            """);
        Assert.True(retainedHitCount > 0);

        var loaded = await host.DispatchAsync(
            "project.load", JsonSerializer.Serialize(new { projectId = context.ProjectId }));
        var replayed = loaded.GetProperty("filterScenarios")[0];
        Assert.Equal("auditPeriod", replayed.GetProperty("populationScope").GetString());
        Assert.Equal(JsonValueKind.Null, loaded.GetProperty("filterResultRef").ValueKind);
        // 篩選範圍不是查核期間的情境不會自動改版，回應會列出這個情境請使用者修改。
        var check = loaded.GetProperty("filterScenarioCheck");
        Assert.Equal("needsEdit", check.GetProperty("status").GetString());
        Assert.Equal(1, Assert.Single(check.GetProperty("problems").EnumerateArray()).GetProperty("position").GetInt32());

        var stale = await Assert.ThrowsAsync<JetActionException>(() => host.DispatchAsync(
            "query.filterHitsPage",
            JsonSerializer.Serialize(new { scenarioPosition = 1 })));
        Assert.Equal(JetErrorCodes.StaleResult, stale.Code);

        var recommit = await host.DispatchAsync("filter.commit", JsonSerializer.Serialize(new
        {
            populationScope = "auditPeriod",
            scenarios = new[]
            {
                new
                {
                    name = replayed.GetProperty("name").GetString(),
                    rationale = replayed.GetProperty("rationale").GetString(),
                    groups = replayed.GetProperty("groups")
                }
            }
        }));
        Assert.Equal(
            "auditPeriod",
            recommit.GetProperty("resultRef").GetProperty("populationScope").GetString());

        var page = await host.DispatchAsync(
            "query.filterHitsPage",
            JsonSerializer.Serialize(new { scenarioPosition = 1 }));
        Assert.NotEmpty(page.GetProperty("rows").EnumerateArray());
    }

    [Fact]
    public async Task FilterCommit_NonEmptyBatch_ReturnsPersistedUtcRevision()
    {
        // 等價分割（非空批次），並核對寫入資料庫的值：generatedUtc 必須等於同一批每一列寫入的 saved_utc，revision 也由這個時間組成。
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);
        var scenarios = new[]
        {
            new
            {
                name = "借方情境",
                rationale = "revision 測試",
                groups = new[] { new { join = "AND", conditions = new[] { new { join = "AND", type = "drCrOnly", drCr = "debit" } } } }
            },
            new
            {
                name = "貸方情境",
                rationale = "revision 測試",
                groups = new[] { new { join = "AND", conditions = new[] { new { join = "AND", type = "drCrOnly", drCr = "credit" } } } }
            }
        };

        var response = await host.DispatchAsync(
            "filter.commit", JsonSerializer.Serialize(new { scenarios }));

        var resultRef = response.GetProperty("resultRef");
        var revision = resultRef.GetProperty("revision").GetString()!;
        var generatedUtc = resultRef.GetProperty("generatedUtc").GetString()!;
        Assert.Equal(RuleLogicVersions.Filter, resultRef.GetProperty("logicVersion").GetString());
        Assert.Equal("auditPeriod", resultRef.GetProperty("populationScope").GetString());
        var parsed = DateTimeOffset.ParseExact(
            generatedUtc, "O", CultureInfo.InvariantCulture, DateTimeStyles.None);
        Assert.Equal(TimeSpan.Zero, parsed.Offset);

        var persisted = await DemoProjectPipeline.QueryStringListAsync(
            host,
            context.ProjectId,
            "SELECT saved_utc FROM filter_scenario ORDER BY position;");
        Assert.Equal(2, persisted.Count);
        Assert.All(persisted, savedUtc => Assert.Equal(generatedUtc, savedUtc));
        // 每個情境各自儲存，revision 依順序把每個情境的「情境編號@儲存時間」用分號接起來，
        // 儲存時間放在 generatedUtc。一次寫入整批時情境編號就是位置。
        Assert.Equal($"1@{generatedUtc};2@{generatedUtc}", revision);
    }

    [Fact]
    public async Task FilterCommit_EmptyBatch_StillReturnsRevision()
    {
        // 等價分割（空 replace-all 批次）：即使沒有 SavedFilterScenario 列，這次提交仍有可綁定的 revision。
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host);

        var response = await host.DispatchAsync(
            "filter.commit", JsonSerializer.Serialize(new { scenarios = Array.Empty<object>() }));

        Assert.True(response.GetProperty("ok").GetBoolean());
        Assert.Equal(0, response.GetProperty("savedCount").GetInt32());
        var resultRef = response.GetProperty("resultRef");
        var revision = resultRef.GetProperty("revision").GetString()!;
        Assert.Equal(revision, resultRef.GetProperty("generatedUtc").GetString());
        Assert.Equal(RuleLogicVersions.Filter, resultRef.GetProperty("logicVersion").GetString());
        var parsed = DateTimeOffset.ParseExact(
            revision, "O", CultureInfo.InvariantCulture, DateTimeStyles.None);
        Assert.Equal(TimeSpan.Zero, parsed.Offset);
    }

    [Fact]
    public async Task FilterCommit_ElevenScenarios_ThrowsScenarioLimitReached()
    {
        var scenarios = Enumerable.Range(1, 11).Select(i => (object)new
        {
            name = $"情境 {i}",
            rationale = "動機",
            groups = new object[]
            {
                new { join = "AND", conditions = new object[] { new { join = "AND", type = "drCrOnly", drCr = "debit" } } }
            }
        }).ToArray();

        var ex = await Assert.ThrowsAsync<JetActionException>(() => fixture.Host.DispatchAsync(
            "filter.commit", JsonSerializer.Serialize(new { scenarios })));

        Assert.Equal("scenario_limit_reached", ex.Code);
    }

    [Fact]
    public async Task FilterCommit_TenScenarios_Succeeds()
    {
        var scenarios = Enumerable.Range(1, 10).Select(i => (object)new
        {
            name = $"情境 {i}",
            rationale = "動機",
            groups = new object[]
            {
                new { join = "AND", conditions = new object[] { new { join = "AND", type = "drCrOnly", drCr = "debit" } } }
            }
        }).ToArray();

        var result = await fixture.Host.DispatchAsync(
            "filter.commit", JsonSerializer.Serialize(new { scenarios }));

        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.Equal(10, result.GetProperty("savedCount").GetInt32());
    }

    [Fact]
    public async Task FilterCommit_DuplicateNames_ThrowsInvalidScenario()
    {
        var duplicated = ValidScenario(new { join = "AND", type = "drCrOnly", drCr = "debit" });

        var ex = await Assert.ThrowsAsync<JetActionException>(() => fixture.Host.DispatchAsync(
            "filter.commit", JsonSerializer.Serialize(new { scenarios = new[] { duplicated, duplicated } })));

        Assert.Equal("invalid_scenario", ex.Code);
    }

    [Fact]
    public async Task FilterCommit_AdvancesProjectToExportStep()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);

        await host.DispatchAsync("filter.commit", JsonSerializer.Serialize(new
        {
            scenarios = new object[] { ValidScenario(new { join = "AND", type = "drCrOnly", drCr = "debit" }) }
        }));

        var loaded = await host.DispatchAsync(
            "project.load", JsonSerializer.Serialize(new { projectId = context.ProjectId }));

        // 畫面共有六步，currentStep 從 0 起算，5 是匯出底稿。
        Assert.Equal(5, loaded.GetProperty("project").GetProperty("currentStep").GetInt32());
    }

    [Fact]
    public async Task LoadDemo_ExposesDemoScenarioAst()
    {
        using var host = new HandlerTestHost();

        var demo = await DemoProjectPipeline.DispatchDemoFixtureAsync("project.loadDemo");

        var scenario = demo.GetProperty("demoScenario");
        Assert.False(string.IsNullOrWhiteSpace(scenario.GetProperty("name").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(scenario.GetProperty("rationale").GetString()));
        Assert.Equal(2, scenario.GetProperty("groups").GetArrayLength());
    }

    /* ---- 期間內外、摘要關鍵字、金額尾數與科目配對條件 ---------------------- */

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    public async Task FilterPreview_PeriodInOut_ThrowsInvalidScenario(string inPeriod)
    {
        var exception = await Assert.ThrowsAsync<JetActionException>(() => fixture.Host.DispatchAsync(
            "filter.preview",
            PreviewPayloadWithOmittedScope(ValidScenario(
                new { join = "AND", type = "periodInOut", inPeriod }))));

        Assert.Equal(JetErrorCodes.InvalidScenario, exception.Code);
    }

    [Fact]
    public async Task FilterCommit_PeriodInOut_ThrowsInvalidScenarioWithoutReplacingRevision()
    {
        var before = await fixture.Host.DispatchAsync(
            "project.load", JsonSerializer.Serialize(new { projectId = fixture.ProjectId }));
        var previousScenarios = before.GetProperty("filterScenarios").GetRawText();

        var exception = await Assert.ThrowsAsync<JetActionException>(() => fixture.Host.DispatchAsync(
            "filter.commit",
            JsonSerializer.Serialize(new
            {
                scenarios = new[]
                {
                    ValidScenario(new { join = "AND", type = "periodInOut", inPeriod = "true" })
                }
            })));

        Assert.Equal(JetErrorCodes.InvalidScenario, exception.Code);
        var after = await fixture.Host.DispatchAsync(
            "project.load", JsonSerializer.Serialize(new { projectId = fixture.ProjectId }));
        Assert.Equal(previousScenarios, after.GetProperty("filterScenarios").GetRawText());
    }

    [Fact]
    public async Task FilterPreview_DescriptionFieldValueContains_MatchesRecount()
    {
        // 示範資料 R2 種子的借方列摘要含「調整」（KeywordDescription 是調整分錄），用這個關鍵字
        // 一定有命中。filter 的命中數要等於同一條件的獨立摘要重算結果。
        var preview = await fixture.Host.DispatchAsync("filter.preview", PreviewPayload(ValidScenario(
            new { join = "AND", type = "fieldValue", field = "description", @operator = "contains", values = new[] { "調整" } })));

        var recount = await DemoProjectPipeline.QueryScalarAsync(
            fixture.Host, fixture.ProjectId,
            """
            SELECT COUNT(*) FROM gl
            WHERE gl_date BETWEEN '2025-01-01' AND '2025-12-31'
              AND description LIKE '%調整%';
            """);

        Assert.True(recount > 0);
        Assert.Equal(recount, preview.GetProperty("scenario").GetProperty("count").GetInt64());
    }

    [Fact]
    public async Task FilterPreview_EndsWithZeroDigits_FixedDigitsMatchesRecount()
    {
        // 固定 4 位尾數：先取金額的整數部分，再對 10^4 取餘數。
        var preview = await fixture.Host.DispatchAsync("filter.preview", PreviewPayload(ValidScenario(
            ZeroRule(4))));

        var recount = await DemoProjectPipeline.QueryScalarAsync(
            fixture.Host, fixture.ProjectId,
            "SELECT COUNT(*) FROM gl "
            + "WHERE gl_date BETWEEN '2025-01-01' AND '2025-12-31' "
            + "AND CAST(ABS(amount_scaled) / 10000 AS INTEGER) <> 0 "
            + "AND CAST(ABS(amount_scaled) / 10000 AS INTEGER) % 10000 = 0;");

        Assert.Equal(recount, preview.GetProperty("scenario").GetProperty("count").GetInt64());
    }

    [Fact]
    public async Task FilterPreview_EndsWithZeroDigits_UsesMajorUnitIntegerAndExcludesSubunitZero()
    {
        using var host = new HandlerTestHost();
        await InlineWorkbookProject.SetupAsync(host, builder => builder
            .WithColumns("傳票號碼", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標")
            .AddRow("ROUND-1", "2025-03-05", "1101", "現金", "小數尾零", "1000000.25", 1)
            .AddRow("ROUND-1", "2025-03-05", "4101", "收入", "小數尾零", "1000000.25", 0)
            .AddRow("SUB-1", "2025-03-06", "1101", "現金", "次單位", "0.25", 1)
            .AddRow("SUB-1", "2025-03-06", "4101", "收入", "次單位", "0.25", 0)
            .AddRow("ZERO", "2025-03-06", "1101", "現金", "零值", "0", 1)
            .AddRow("ZERO", "2025-03-06", "4101", "收入", "零值", "0", 0)
            .AddRow("ROUND-2", "2025-03-07", "1101", "現金", "小數尾零", "2000000.99", 1)
            .AddRow("ROUND-2", "2025-03-07", "4101", "收入", "小數尾零", "2000000.99", 0));

        var preview = await host.DispatchAsync("filter.preview", PreviewPayload(ValidScenario(
            ZeroRule(6))));

        Assert.Equal(4, preview.GetProperty("scenario").GetProperty("count").GetInt64());
        var docs = preview.GetProperty("scenario").GetProperty("previewRows")
            .EnumerateArray()
            .Select(row => row.GetProperty("voucherNumber").GetString()!)
            .Distinct()
            .Order()
            .ToArray();
        Assert.Equal(["ROUND-1", "ROUND-2"], docs);
    }

    [Fact]
    public async Task FilterPreview_TrailingZerosAndAmountThreshold_ComposesAuthorizationGate()
    {
        // 組合「金額整數部分以六個 0 結尾」與「金額不低於授權門檻」兩個條件（ZeroRule(6) 搭配金額的 fieldValue 條件）。
        // 預覽筆數要等於獨立重算結果，才抓得到 AND 或述詞組合錯誤的問題。
        var preview = await fixture.Host.DispatchAsync("filter.preview", JsonSerializer.Serialize(new
        {
            populationScope = GlPopulationScopeValues.AuditPeriod,
            scenario = new
            {
                name = "授權閘",
                rationale = "圓整數且超過授權門檻",
                groups = new object[]
                {
                    new
                    {
                        join = "AND",
                        conditions = new object[]
                        {
                            ZeroRule(6),
                            new { join = "AND", type = "fieldValue", field = "amount", @operator = "greaterThanOrEqual", value = "5000000", amountBasis = "absolute" }
                        }
                    }
                }
            }
        }));

        // ZeroRule(6) 是金額的整數部分不為 0，而且除以 10^6 的餘數為 0。金額條件是 ABS(amount_scaled) ≥ 5,000,000 × 10000。
        var recount = await DemoProjectPipeline.QueryScalarAsync(
            fixture.Host, fixture.ProjectId,
            "SELECT COUNT(*) FROM gl "
            + "WHERE gl_date BETWEEN '2025-01-01' AND '2025-12-31' "
            + "AND CAST(ABS(amount_scaled) / 10000 AS INTEGER) <> 0 "
            + "AND CAST(ABS(amount_scaled) / 10000 AS INTEGER) % 1000000 = 0 "
            + "AND ABS(amount_scaled) >= 50000000000;");

        Assert.Equal(recount, preview.GetProperty("scenario").GetProperty("count").GetInt64());
    }

    [Fact]
    public async Task FilterPreview_EndsWithZeroDigitsOutOfRange_ThrowsInvalidScenario()
    {
        var ex = await Assert.ThrowsAsync<JetActionException>(() => fixture.Host.DispatchAsync(
            "filter.preview", PreviewPayload(ValidScenario(
                ZeroRule(13)))));

        Assert.Equal("invalid_scenario", ex.Code);
    }

    [Fact]
    public async Task FilterPreview_AccountPairCreditAnchor_MatchesRecount()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);
        var file = await DemoProjectPipeline.DispatchDemoFixtureAsync(
            "demo.exportAccountMappingFile");
        await host.DispatchAsync("import.accountMapping.fromFile", JsonSerializer.Serialize(new
        {
            filePath = file.GetProperty("filePath").GetString()
        }));

        var preview = await host.DispatchAsync("filter.preview", PreviewPayload(ValidScenario(
            // 只認分類身分陣列，單選分類寫成同一分類的陣列。
            new { join = "AND", type = "accountPair", pairMode = "creditAnchor", creditCategoryIds = new[] { AccountCategoryBuiltIns.RevenueId } })));

        // 貸方錨定：輸出貸方錨定列與同一張傳票的借方列（金額大於等於 0）。
        var recount = await DemoProjectPipeline.QueryScalarAsync(
            host, context.ProjectId,
            """
            SELECT COUNT(*) FROM gl g
            WHERE g.gl_date BETWEEN '2025-01-01' AND '2025-12-31'
              AND EXISTS (SELECT 1 FROM gl c
                          JOIN account_mapping mc ON mc.account_number = c.account_number
                          WHERE c.voucher_number = g.voucher_number
                            AND c.gl_date BETWEEN '2025-01-01' AND '2025-12-31'
                            AND mc.standardized_category = 'Revenue' AND c.amount_scaled < 0)
              AND ((EXISTS (SELECT 1 FROM account_mapping m
                            WHERE m.account_number = g.account_number AND m.standardized_category = 'Revenue')
                    AND g.amount_scaled < 0)
                   OR g.amount_scaled >= 0);
            """);

        Assert.True(recount > 0);
        Assert.Equal(recount, preview.GetProperty("scenario").GetProperty("count").GetInt64());
    }

    /* ---- 考量特殊科目類別配對（specialAccountCategoryPair）：從送出的資料到命中結果的端到端測試 --- */

    [Fact]
    public async Task FilterPreview_SpecialAccountCategoryPairDrAndCr_WithMapping_MatchesRecount()
    {
        // 共用 fixture 已匯入科目配對，所以允許執行。A 是 Receivables 借方，B 是 Revenue 貸方。示範資料的
        // 賒銷種子傳票（DemoDataFactory.CreditSaleVouchers）在同一張傳票借記應收 1131、貸記收入 4101，一定有命中。
        // drAndCr 的命中數要等於同一條件的獨立重算，也就是標記 Receivables 借方或 Revenue 貸方的列。
        var preview = await fixture.Host.DispatchAsync("filter.preview", PreviewPayload(ValidScenario(
            // 只認分類身分陣列，單選分類寫成同一分類的陣列。
            new { join = "AND", type = "specialAccountCategoryPair", pairMode = "drAndCr", debitCategoryIds = new[] { AccountCategoryBuiltIns.ReceivablesId }, creditCategoryIds = new[] { AccountCategoryBuiltIns.RevenueId } })));

        var recount = await DemoProjectPipeline.QueryScalarAsync(
            fixture.Host, fixture.ProjectId,
            """
            SELECT COUNT(*) FROM gl g
            WHERE g.gl_date BETWEEN '2025-01-01' AND '2025-12-31'
              AND EXISTS (SELECT 1 FROM gl d
                          JOIN account_mapping md ON md.account_number = d.account_number
                          WHERE d.voucher_number = g.voucher_number
                            AND d.gl_date BETWEEN '2025-01-01' AND '2025-12-31'
                            AND md.standardized_category = 'Receivables' AND d.amount_scaled >= 0)
              AND EXISTS (SELECT 1 FROM gl c
                          JOIN account_mapping mc ON mc.account_number = c.account_number
                          WHERE c.voucher_number = g.voucher_number
                            AND c.gl_date BETWEEN '2025-01-01' AND '2025-12-31'
                            AND mc.standardized_category = 'Revenue' AND c.amount_scaled < 0)
              AND ((EXISTS (SELECT 1 FROM account_mapping m
                            WHERE m.account_number = g.account_number AND m.standardized_category = 'Receivables')
                    AND g.amount_scaled >= 0)
                   OR (EXISTS (SELECT 1 FROM account_mapping m
                              WHERE m.account_number = g.account_number AND m.standardized_category = 'Revenue')
                       AND g.amount_scaled < 0));
            """);

        Assert.True(recount > 0, "demo R3 種子應有 Receivables 借 + Revenue 貸的傳票");
        Assert.Equal(recount, preview.GetProperty("scenario").GetProperty("count").GetInt64());
    }

    [Fact]
    public async Task FilterPreview_SpecialAccountCategoryPairWithoutAccountMapping_ThrowsInvalidScenario()
    {
        // 前置檢查：科目配對未匯入時，三種模式都必須被擋下並回報 invalid_scenario，這裡用 drAndCr 測。自建 host 並關閉科目配對匯入。
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host, importAccountMapping: false);

        var ex = await Assert.ThrowsAsync<JetActionException>(() => host.DispatchAsync(
            "filter.preview", PreviewPayload(ValidScenario(
                // 條件只認分類身分陣列，用陣列帶分類，才能讓「科目配對未匯入」成為唯一的失敗原因。
                new { join = "AND", type = "specialAccountCategoryPair", pairMode = "drAndCr", debitCategoryIds = new[] { AccountCategoryBuiltIns.CashId }, creditCategoryIds = new[] { AccountCategoryBuiltIns.RevenueId } }))));

        Assert.Equal("invalid_scenario", ex.Code);
    }

    [Fact]
    public async Task FilterPreview_SpecialAccountCategoryPairNonWhitelistCategory_ThrowsInvalidScenario()
    {
        // 分類不在白名單。共用 fixture 已匯入科目配對，所以錯誤只會來自分類不存在。
        var ex = await Assert.ThrowsAsync<JetActionException>(() => fixture.Host.DispatchAsync(
            "filter.preview", PreviewPayload(ValidScenario(
                // 條件只認分類身分陣列，用陣列帶分類，才能讓「分類不存在」成為唯一的失敗原因。
                new { join = "AND", type = "specialAccountCategoryPair", pairMode = "drAndCr", debitCategoryIds = new[] { "NotACategory" }, creditCategoryIds = new[] { AccountCategoryBuiltIns.RevenueId } }))));

        Assert.Equal("invalid_scenario", ex.Code);
    }

    [Fact]
    public async Task FilterPreview_SpecialAccountCategoryPairIllegalPairMode_ThrowsInvalidScenario()
    {
        // pairMode 不合法。accountPair 的模式名 exact 在這裡也不合法，因為兩種條件的模式刻意分開定義。
        var ex = await Assert.ThrowsAsync<JetActionException>(() => fixture.Host.DispatchAsync(
            "filter.preview", PreviewPayload(ValidScenario(
                // 條件只認分類身分陣列，用陣列帶分類，才能讓「模式不合法」成為唯一的失敗原因。
                new { join = "AND", type = "specialAccountCategoryPair", pairMode = "exact", debitCategoryIds = new[] { AccountCategoryBuiltIns.CashId }, creditCategoryIds = new[] { AccountCategoryBuiltIns.RevenueId } }))));

        Assert.Equal("invalid_scenario", ex.Code);
    }

    [Fact]
    public async Task FilterPreview_MissingScenario_ThrowsInvalidPayload()
    {
        // 等價分割：payload 為物件但缺少必填的 scenario 欄位。
        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => fixture.Host.DispatchAsync("filter.preview", "{}"));

        Assert.Equal("invalid_payload", ex.Code);
    }

    [Fact]
    public async Task FilterPreview_NonObjectPayload_ThrowsInvalidPayload()
    {
        // 等價分割：payload 不是物件時同樣缺少可讀取的 scenario 欄位。
        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => fixture.Host.DispatchAsync("filter.preview", "[]"));

        Assert.Equal("invalid_payload", ex.Code);
    }

    [Fact]
    public async Task FilterCommit_MissingScenarios_ThrowsInvalidPayload()
    {
        // 等價分割：payload 為物件但缺少必填的 scenarios 陣列欄位。
        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => fixture.Host.DispatchAsync("filter.commit", "{}"));

        Assert.Equal("invalid_payload", ex.Code);
    }

    [Fact]
    public async Task FilterCommit_ScenariosNotArray_ThrowsInvalidPayload()
    {
        // 等價分割：scenarios 存在但不是陣列時必須拒絕。
        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => fixture.Host.DispatchAsync("filter.commit", "{\"scenarios\":{}}"));

        Assert.Equal("invalid_payload", ex.Code);
    }

    /* ---- 常用篩選條件專用的型別與特定金額尾數：從送出的資料到命中結果的端到端測試 ---------------- */

    [Fact]
    public async Task FilterPreview_EndsWithDigits_MatchesControlledHits()
    {
        // 特定金額尾數的端到端測試：fieldValue 的 endsWithDigits 用 value 帶尾數樣態，再執行述詞，尾數條件不需要科目配對。
        // MoneyScale 預設 10000，1,999,999.00 的整數部分是 1,999,999，尾數是 999999，而 500.00 不符合。
        using var host = new HandlerTestHost();
        await InlineWorkbookProject.SetupAsync(host, builder => builder
            .WithColumns("傳票號碼", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標")
            .AddRow("JV-1", "2025-03-05", "5101", "其他", "尾數九", "1999999.00", 1)
            .AddRow("JV-1", "2025-03-05", "1101", "現金", "尾數九", "1999999.00", 0)
            .AddRow("JV-2", "2025-03-06", "5101", "其他", "一般金額", "500.00", 1)
            .AddRow("JV-2", "2025-03-06", "1101", "現金", "一般金額", "500.00", 0));

        var preview = await host.DispatchAsync("filter.preview", PreviewPayload(ValidScenario(
            TailRule("999999"))));

        var scenario = preview.GetProperty("scenario");
        Assert.Equal(2, scenario.GetProperty("count").GetInt64());        // JV-1 兩列（借方與貸方的絕對值都是 1,999,999）
        Assert.Equal(1, scenario.GetProperty("voucherCount").GetInt64()); // 一張傳票
    }

    [Theory]
    [InlineData("revenueWithoutNormalCounterpart", 30L, 30L)]
    [InlineData("manualRevenueEntry", 0L, 0L)]
    public async Task FilterPreview_CommonParameterlessType_RunsEndToEnd(string type, long expectedCount, long expectedVouchers)
    {
        // 核對正式示範資料的手算答案。
        // 30 張 Others 借方、Revenue 貸方的傳票各命中一列，12 張應收借方、Revenue 貸方的傳票不命中。
        // Revenue 種子全是自動分錄，人工分錄只出現在不含 Revenue 的一般傳票，所以人工收入固定為零。
        var preview = await fixture.Host.DispatchAsync("filter.preview", PreviewPayload(ValidScenario(
            new { join = "AND", type })));

        Assert.Equal(expectedCount, preview.GetProperty("scenario").GetProperty("count").GetInt64());
        Assert.Equal(expectedVouchers, preview.GetProperty("scenario").GetProperty("voucherCount").GetInt64());
    }

    [Fact]
    public async Task FilterPreview_RevenueDebitNearQuarterEnd_WithoutAccountMapping_ThrowsInvalidScenario()
    {
        // 季末前借記收入的前置檢查：科目配對未匯入時，validator 必須擋下。這裡自建 host 並關閉科目配對匯入。
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host, importAccountMapping: false);

        var ex = await Assert.ThrowsAsync<JetActionException>(() => host.DispatchAsync(
            "filter.preview", PreviewPayload(ValidScenario(
                new { join = "AND", type = "revenueDebitNearQuarterEnd", windowDays = 5 }))));

        Assert.Equal("invalid_scenario", ex.Code);
    }

    [Fact]
    public async Task FilterPreview_RevenueDebitNearQuarterEnd_WindowDaysOutOfRange_ThrowsInvalidScenario()
    {
        // 科目配對已匯入（共用 fixture），因此只有 windowDays 為 0 超出範圍會觸發 invalid_scenario。
        var ex = await Assert.ThrowsAsync<JetActionException>(() => fixture.Host.DispatchAsync(
            "filter.preview", PreviewPayload(ValidScenario(
                new { join = "AND", type = "revenueDebitNearQuarterEnd", windowDays = 0 }))));

        Assert.Equal("invalid_scenario", ex.Code);
    }

    [Fact]
    public async Task FilterPreview_EndsWithDigits_NonDigitPattern_ThrowsInvalidScenario()
    {
        var ex = await Assert.ThrowsAsync<JetActionException>(() => fixture.Host.DispatchAsync(
            "filter.preview", PreviewPayload(ValidScenario(
                TailRule("12ab")))));

        Assert.Equal("invalid_scenario", ex.Code);
    }

    /* ---- 常用篩選條件來源的情境不必填名稱與動機（scenario.source）---- */

    // 來源是常用篩選條件，名稱與動機都留空。測 metadata 時用不需要配對前置條件的特定金額尾數。
    // 需要 GL 欄位的四張卡，前置條件與命中另由 CommonFilterPrerequisiteProviderTests 與 CommonFilterPredicateProviderTests 核對。
    private static object CommonScenario(params object[] rules) => new
    {
        source = "common",
        name = "",
        rationale = "",
        groups = new object[] { new { join = "AND", conditions = rules } }
    };

    private static object TailRule(string value) => new
    {
        join = "AND", type = "fieldValue", field = "amount", @operator = "endsWithDigits", value, amountBasis = "absolute"
    };
    private static object ZeroRule(int digits) => new
    {
        join = "AND", type = "group", conditions = new object[]
        {
            TailRule(new string('0', digits)),
            new { type = "fieldValue", field = "amount", @operator = "greaterThanOrEqual", value = "1", amountBasis = "absolute" }
        }
    };

    private async Task<(string Scenarios, string ResultRef)> LoadFilterStateAsync()
    {
        var loaded = await fixture.Host.DispatchAsync("project.load", JsonSerializer.Serialize(new
        {
            projectId = fixture.ProjectId
        }));
        return (
            loaded.GetProperty("filterScenarios").GetRawText(),
            loaded.GetProperty("filterResultRef").GetRawText());
    }

    [Fact]
    public async Task FilterPreview_CommonSourceWithEmptyNameAndRationale_IsAccepted()
    {
        // source:"common" 的情境不必填名稱與動機，兩者都空白時也不應丟出 invalid_scenario。
        // 金額尾數條件不需要額外的配對前置條件，這個測試就能只看 source metadata。
        var preview = await fixture.Host.DispatchAsync("filter.preview", PreviewPayload(CommonScenario(
            TailRule("000000"))));

        // 示範資料只有 15 張金額 2,000,000 的傳票符合六位零尾數，借貸兩列都命中。
        // 其餘金額的零尾數不足六位，所以固定是 30 列、15 張。
        Assert.Equal(30, preview.GetProperty("scenario").GetProperty("count").GetInt64());
        Assert.Equal(15, preview.GetProperty("scenario").GetProperty("voucherCount").GetInt64());
    }

    // 自訂條件的名稱與動機留白也能儲存，系統會依條件補上。這裡斷言存下的是自動產生的文字。
    [Fact]
    public async Task FilterPreview_NonCommonSourceWithEmptyNameAndRationale_PreviewsAndSavesGeneratedText()
    {
        var payload = PreviewPayload(new
        {
            name = "",
            rationale = "",
            groups = new object[]
            {
                new { join = "AND", conditions = new object[] { TailRule("000000") } }
            }
        });

        var preview = await fixture.Host.DispatchAsync("filter.preview", payload);
        Assert.True(preview.GetProperty("scenario").GetProperty("count").GetInt64() > 0);
        var saved = await CommitAloneAsync(payload);
        Assert.Equal("金額 整數尾數符合「000000」", saved.GetProperty("name").GetString());
        Assert.Equal("檢視符合以下條件的分錄：金額 整數尾數符合「000000」。", saved.GetProperty("rationale").GetString());
    }

    [Fact]
    public async Task FilterCommit_CommonSourceWithEmptyNameAndRationale_PersistsNonEmptyAuditTrail()
    {
        // 寫入時自動補值：常用篩選條件來源的名稱與動機留空時，提交後由 project.load 讀回的情境
        // 名稱與動機都不是空的，filter_scenario.name 與 rationale 不為 NULL 的規則因此維持成立。
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);

        await host.DispatchAsync("filter.commit", JsonSerializer.Serialize(new
        {
            scenarios = new object[] { CommonScenario(TailRule("000000")) }
        }));

        var loaded = await host.DispatchAsync(
            "project.load", JsonSerializer.Serialize(new { projectId = context.ProjectId }));

        var scenarios = loaded.GetProperty("filterScenarios");
        Assert.Equal(1, scenarios.GetArrayLength());
        Assert.False(string.IsNullOrWhiteSpace(scenarios[0].GetProperty("name").GetString()),
            "常用篩選條件情境的留痕名稱不得為空");
        Assert.False(string.IsNullOrWhiteSpace(scenarios[0].GetProperty("rationale").GetString()),
            "常用篩選條件情境的留痕動機不得為空");
        Assert.Equal("common", scenarios[0].GetProperty("source").GetString());

        // 用 project.load 回傳的情境摘要再存一次後，source 仍要保留，不能變回一般情境。
        await host.DispatchAsync("filter.commit", JsonSerializer.Serialize(new
        {
            scenarios = new object[]
            {
                new
                {
                    source = scenarios[0].GetProperty("source").GetString(),
                    name = scenarios[0].GetProperty("name").GetString(),
                    rationale = scenarios[0].GetProperty("rationale").GetString(),
                    groups = scenarios[0].GetProperty("groups")
                }
            }
        }));
        var reloaded = await host.DispatchAsync(
            "project.load", JsonSerializer.Serialize(new { projectId = context.ProjectId }));
        Assert.Equal(
            "common",
            reloaded.GetProperty("filterScenarios")[0].GetProperty("source").GetString());
    }

    [Fact]
    public async Task FilterCommit_PaddedCommonSource_ReturnsAndLoadsCanonicalSource()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);
        var scenario = new
        {
            source = " common ",
            name = "",
            rationale = "",
            groups = new object[]
            {
                new
                {
                    join = "AND",
                    conditions = new object[]
                    {
                        TailRule("000000")
                    }
                }
            }
        };

        var committed = await host.DispatchAsync(
            "filter.commit",
            JsonSerializer.Serialize(new { scenarios = new[] { scenario } }));
        Assert.Equal(
            FilterScenarioSources.Common,
            committed.GetProperty("scenarios")[0].GetProperty("source").GetString());

        var loaded = await host.DispatchAsync(
            "project.load",
            JsonSerializer.Serialize(new { projectId = context.ProjectId }));
        Assert.Equal(
            FilterScenarioSources.Common,
            loaded.GetProperty("filterScenarios")[0].GetProperty("source").GetString());
    }

    [Fact]
    // 常用篩選條件的名稱與動機留白時，系統會依條件產生和第五步畫面相同的文字，不會一律補上同一段固定文字。
    // 這兩個情境沒有卡片的編輯來源，所以照自訂條件的寫法產生。
    public async Task FilterCommit_TwoCommonScenariosWithEmptyMetadata_UsesConditionGeneratedNames()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);

        await host.DispatchAsync("filter.commit", JsonSerializer.Serialize(new
        {
            scenarios = new object[]
            {
                CommonScenario(TailRule("999999")),
                CommonScenario(TailRule("000000"))
            }
        }));

        var loaded = await host.DispatchAsync(
            "project.load", JsonSerializer.Serialize(new { projectId = context.ProjectId }));
        var scenarios = loaded.GetProperty("filterScenarios");

        Assert.Equal(2, scenarios.GetArrayLength());
        Assert.Equal("金額 整數尾數符合「999999」", scenarios[0].GetProperty("name").GetString());
        Assert.Equal("金額 整數尾數符合「000000」", scenarios[1].GetProperty("name").GetString());
        Assert.Equal("檢視符合以下條件的分錄：金額 整數尾數符合「999999」。", scenarios[0].GetProperty("rationale").GetString());
        Assert.Equal("檢視符合以下條件的分錄：金額 整數尾數符合「000000」。", scenarios[1].GetProperty("rationale").GetString());
    }
}
