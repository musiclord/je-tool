using System.Text.Json;
using JET.AuditCore;
using JET.Application;
using JET.Domain;
using JET.Tests.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// query.dataPreview 契約測試。
/// 預期值來自 5 列固定資料，金額與日期都能用手算出來。
/// </summary>
public sealed class QueryDataPreviewHandlerTests
{
    [Theory]
    [InlineData("sqlite")]
    public async Task ManualAutoPreview_AppendsCanonicalValuesAndPreservesBlank(string provider)
    {
        using var host = new HandlerTestHost();
        await InlineWorkbookProject.SetupAsync(host, ManualAutoFixture, databaseProvider: provider, manualBlankValueKind: "unclassified");
        var data = await host.DispatchAsync("query.dataPreview", """{"dataset":"gl"}""");
        Assert.Equal(new[] { "voucherNumber", "lineItem", "glDate", "accountNumber", "accountName", "description", "amount", "drCr", "manualAuto" },
            data.GetProperty("columns").EnumerateArray().Select(c => c.GetString()));
        Assert.Equal(new string?[] { "manual", "automatic", null }, data.GetProperty("rows").EnumerateArray().Select(r => r[8].GetString()));
        // 資料預覽的 GL 與 GL(未納入測試) 列同一組欄位，人工或自動分錄有配對就兩頁都列。
        var excluded = await host.DispatchAsync("query.dataPreview", """{"dataset":"glExcluded"}""");
        Assert.Contains("manualAuto", excluded.GetProperty("columns").EnumerateArray().Select(c => c.GetString()));
    }

    internal static void ManualAutoFixture(InlineGlWorkbookBuilder b) => b
        .WithColumns("傳票號碼", "傳票項次", "傳票日期", "科目代號", "科目名稱", "摘要", "人工傳票", "金額", "借方旗標")
        .AddRow("M1", "1", "2025-01-02", "A", "合成科目", "命中", "1", 100, "1")
        .AddRow("M1", "2", "2025-01-02", "B", "合成科目", "命中", "0", 100, "0")
        .AddRow("M2", "1", "2025-01-03", "C", "合成科目", "命中", null, 0, "1");

    private const string CreatePayload =
        """
        {
          "projectCode": "ENG-2024-001",
          "clientName": "範例股份有限公司",
          "operatorId": "auditor01",
          "periodStart": "2024-01-01",
          "periodEnd": "2024-12-31"
        }
        """;

    private const string GlCommitPayload =
        """
        {
          "mapping": {
            "voucherNumber": "傳票號碼",
            "glDate": "日期",
            "accountNumber": "會計項目",
            "accountName": "項目名稱",
            "description": "摘要",
            "debitAmount": "借方金額",
            "creditAmount": "貸方金額"
          },
          "amountMode": "dual"
        }
        """;

    /// <summary>5 列、兩張借貸平衡的傳票。r2 的貸方欄刻意留空，這種不存在的儲存格在預覽時回傳 null。</summary>
    private static string WriteGlWorkbook()
    {
        return TestWorkbookBuilder.WriteWorkbook(ws =>
        {
            string[] headers = ["日期", "傳票號碼", "會計項目", "項目名稱", "摘要", "借方金額", "貸方金額"];
            for (var i = 0; i < headers.Length; i++)
            {
                ws.Cell(1, i + 1).Value = headers[i];
            }

            void Row(int r, string doc, string acc, string name, string desc, double? debit, double? credit)
            {
                ws.Cell(r, 1).Value = new DateTime(2024, 1, r - 1);
                ws.Cell(r, 2).Value = doc;
                ws.Cell(r, 3).Value = acc;
                ws.Cell(r, 4).Value = name;
                ws.Cell(r, 5).Value = desc;
                if (debit is not null) { ws.Cell(r, 6).Value = debit.Value; }
                if (credit is not null) { ws.Cell(r, 7).Value = credit.Value; }
            }

            Row(2, "D001", "5100", "進貨", "期初轉入", 100.50, null);
            Row(3, "D001", "1101", "現金", "期初轉入", null, 100.50);
            Row(4, "D002", "5100", "進貨", "採購", 250.00, null);
            Row(5, "D002", "2101", "應付帳款", "採購", null, 200.00);
            Row(6, "D002", "1101", "現金", "採購", null, 50.00);
        });
    }

    private static async Task<HandlerTestHost> CreateImportedHostAsync(string glPath)
    {
        var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);
        await host.DispatchAsync("import.gl.fromFile", JsonSerializer.Serialize(new { filePath = glPath }));
        return host;
    }

    [Fact]
    public async Task Preview_WithoutActiveProject_ThrowsNoActiveProject()
    {
        using var host = new HandlerTestHost();

        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync("query.dataPreview", """{ "dataset": "pbcGl" }"""));

        Assert.Equal(JetErrorCodes.NoActiveProject, ex.Code);
    }

    [Fact]
    public async Task Preview_InvalidDataset_ThrowsInvalidPayload()
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);

        // dataset 不在白名單內就一律拒絕，實體資料表名稱也一樣，使用者的預覽不會直接看到資料表。
        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync("query.dataPreview", """{ "dataset": "schema_info" }"""));

        Assert.Equal(JetErrorCodes.InvalidPayload, ex.Code);
    }

    [Fact]
    public async Task Preview_GlExcluded_EmptyReturnsFixedColumnsAndZeroStats()
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);

        var data = await host.DispatchAsync(
            "query.dataPreview",
            """{ "dataset": "glExcluded" }""");

        // 資料預覽依配對列欄位：還沒確認 GL 配對時只列核心欄位與未納入原因，
        // 過帳狀態要有配對才列。
        Assert.Equal(
            [
                "voucherNumber", "lineItem", "glDate", "accountNumber", "accountName",
                "description", "amount", "drCr", "exclusionReason"
            ],
            data.GetProperty("columns").EnumerateArray().Select(column => column.GetString()).ToList());
        Assert.Equal(0, data.GetProperty("rows").GetArrayLength());
        Assert.Equal(0, data.GetProperty("totalCount").GetInt64());
        // 日期不符的各種原因與過帳狀態各有自己的計數，沒有資料時都是 0。
        var stats = data.GetProperty("stats");
        Assert.Equal(0, stats.GetProperty("blankGlDateCount").GetInt64());
        Assert.Equal(0, stats.GetProperty("beforePeriodCount").GetInt64());
        Assert.Equal(0, stats.GetProperty("afterPeriodCount").GetInt64());
        Assert.Equal(0, stats.GetProperty("postingStatusCount").GetInt64());
    }

    [Fact]
    public async Task Preview_EmptyDataset_ReturnsZeroCountNotError()
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);

        // 尚未匯入或投影時，回應照常成功並回傳空的結果，讓前端顯示提示。
        var data = await host.DispatchAsync("query.dataPreview", """{ "dataset": "gl" }""");

        Assert.Equal(0, data.GetProperty("totalCount").GetInt64());
        Assert.Equal(0, data.GetProperty("columns").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("stats").ValueKind);
    }

    [Fact]
    public async Task Preview_PbcGl_ReturnsSourceColumnsAndRawCells()
    {
        var glPath = WriteGlWorkbook();
        try
        {
            using var host = await CreateImportedHostAsync(glPath);

            var data = await host.DispatchAsync("query.dataPreview", """{ "dataset": "pbcGl" }""");

            // columns 是正規化後的來源欄名，和欄位配對下拉選單的文字完全相同。
            var columns = data.GetProperty("columns").EnumerateArray().Select(c => c.GetString()).ToList();
            Assert.Equal(["日期", "傳票號碼", "會計項目", "項目名稱", "摘要", "借方金額", "貸方金額"], columns);

            Assert.Equal(5, data.GetProperty("totalCount").GetInt64());
            var rows = data.GetProperty("rows").EnumerateArray().ToList();
            Assert.Equal(5, rows.Count);

            // 第一列的傳票號碼是 D001，確認讀到的是正確的列。這一列的貸方欄沒有儲存格，所以回傳 null。
            Assert.Equal("D001", rows[0][columns.IndexOf("傳票號碼")].GetString());
            Assert.Equal(JsonValueKind.Null, rows[0][columns.IndexOf("貸方金額")].ValueKind);
            Assert.Equal(JsonValueKind.Null, data.GetProperty("stats").ValueKind);
        }
        finally
        {
            TestWorkbookBuilder.Delete(glPath);
        }
    }

    [Fact]
    public async Task Preview_Gl_ReturnsFixedColumnsAndStats()
    {
        var glPath = WriteGlWorkbook();
        try
        {
            using var host = await CreateImportedHostAsync(glPath);
            await host.DispatchAsync("mapping.commit.gl", GlCommitPayload);

            var data = await host.DispatchAsync("query.dataPreview", """{ "dataset": "gl" }""");

            Assert.Equal(5, data.GetProperty("totalCount").GetInt64());
            Assert.Equal("voucherNumber", data.GetProperty("columns")[0].GetString());
            Assert.Equal("drCr", data.GetProperty("columns")[7].GetString());

            // GL 金額方式是 dual，金額以帶正負號的值顯示：借方 100.5、貸方 −100.5。
            var rows = data.GetProperty("rows").EnumerateArray().ToList();
            Assert.Equal("100.5", rows[0][6].GetString());
            Assert.Equal("-100.5", rows[1][6].GetString());
            Assert.Equal("DEBIT", rows[0][7].GetString());

            // stats 的預期值是手算的：金額絕對值介於 50 到 250，日期從 01-01 到 01-05，傳票 2 張。
            // 資料預覽的金額固定顯示四位小數，所以統計列的金額照存下的值以字串傳送，
            // 畫面補到四位時不經過浮點數。
            var stats = data.GetProperty("stats");
            Assert.Equal("50", stats.GetProperty("amountAbsMin").GetString());
            Assert.Equal("250", stats.GetProperty("amountAbsMax").GetString());
            Assert.Equal("2024-01-01", stats.GetProperty("glDateMin").GetString());
            Assert.Equal("2024-01-05", stats.GetProperty("glDateMax").GetString());
            Assert.Equal(2, stats.GetProperty("voucherCount").GetInt64());
        }
        finally
        {
            TestWorkbookBuilder.Delete(glPath);
        }
    }

    [Fact]
    public async Task Preview_GlAndGlExcluded_UsePartitionedPopulationAndBoundedRows()
    {
        using var host = new HandlerTestHost();
        var builder = new InlineGlWorkbookBuilder()
            .WithColumns(
                "傳票號碼", "傳票項次", "傳票日期", "科目代號", "科目名稱", "摘要",
                "金額", "借方旗標", "過帳狀態")
            .AddRow("JV-100", "1", "2024-01-15", "1101", "現金", "有效", 100m, "1", "POSTED")
            .AddRow("JV-200", "1", "2025-01-15", "5200", "一般費用", "期外", 75m, "1", "VOID")
            .AddRow("JV-300", "1", "2024-02-15", "6100", "其他費用", "未過帳", 50m, "0", "DRAFT");

        await host.DispatchAsync("project.create", CreatePayload);
        var filePath = builder.WriteWorkbook();
        try
        {
            await host.DispatchAsync("import.gl.fromFile", JsonSerializer.Serialize(new { filePath }));
        }
        finally
        {
            TestWorkbookBuilder.Delete(filePath);
        }

        var mapping = builder.BuildFlagModeMapping();
        mapping[GlMappingKeys.PostingStatus] = "過帳狀態";
        await host.DispatchAsync("mapping.commit.gl", JsonSerializer.Serialize(new
        {
            mapping,
            amountMode = "flag",
            postingStatusPolicy = new
            {
                acceptedValues = new[] { "POSTED" },
                includeBlank = false
            }
        }));

        var effective = await host.DispatchAsync(
            "query.dataPreview",
            """{ "dataset": "gl", "limit": 1 }""");
        Assert.Equal(1, effective.GetProperty("totalCount").GetInt64());
        Assert.Equal("JV-100", effective.GetProperty("rows")[0][0].GetString());

        var excluded = await host.DispatchAsync(
            "query.dataPreview",
            """{ "dataset": "glExcluded", "limit": 1 }""");
        Assert.Equal(2, excluded.GetProperty("totalCount").GetInt64());
        Assert.Equal(1, excluded.GetProperty("rows").GetArrayLength());
        var firstRow = excluded.GetProperty("rows")[0];
        Assert.Equal("JV-200", firstRow[0].GetString());
        // 資料預覽依配對列欄位：過帳狀態是選填欄位，接在核心八欄後面。
        Assert.Equal("VOID", firstRow[8].GetString());
        // JV-200 的總帳日期在 2024 年查核期間之後，所以原因是 afterPeriod。
        // 日期不符的各種原因與過帳狀態各自計數。
        Assert.Equal("afterPeriod", firstRow[9].GetString());
        var stats = excluded.GetProperty("stats");
        Assert.Equal(0, stats.GetProperty("blankGlDateCount").GetInt64());
        Assert.Equal(0, stats.GetProperty("beforePeriodCount").GetInt64());
        Assert.Equal(1, stats.GetProperty("afterPeriodCount").GetInt64());
        Assert.Equal(1, stats.GetProperty("postingStatusCount").GetInt64());
    }

    /// <summary>
    /// GL(未納入測試) 的「日期不符」分成總帳日期空白、總帳日期無法辨識、早於查核期間、晚於查核期間四種原因，
    /// 各自計數，資料預覽可以只看其中一種。這個分法不影響 GL 範圍與驗證結果。
    /// 預期值：查核期間 2025-01-01 到 2025-12-31，下列 12 列逐列手算原因。日期先於過帳狀態判斷，
    /// 所以日期不符又是草稿的列算日期原因。這些列都沒有無法辨識的日期，其他三種日期原因與過帳狀態的筆數刻意各不相同（1、2、3、4），計數放錯欄位就會失敗。
    /// </summary>
    [Theory]
    [InlineData("sqlite")]
    public async Task Preview_GlExcluded_SplitsDateMismatchIntoThreeReasons_AndFiltersByReason(string provider)
    {
        using var host = new HandlerTestHost();
        var builder = new InlineGlWorkbookBuilder()
            .WithColumns(
                "傳票號碼", "傳票項次", "傳票日期", "科目代號", "科目名稱", "摘要",
                "金額", "借方旗標", "過帳狀態")
            .AddRow("JV-01", "1", "2025-01-01", "1101", "合成科目", "期初當日", 100m, "1", "POSTED")
            .AddRow("JV-02", "1", "2025-12-31", "1101", "合成科目", "期末當日", 100m, "0", "POSTED")
            .AddRow("JV-03", "1", null, "1101", "合成科目", "日期空白", 100m, "1", "DRAFT")
            .AddRow("JV-04", "1", "2024-12-31", "1101", "合成科目", "期初前一日", 100m, "1", "POSTED")
            .AddRow("JV-05", "1", "2026-01-01", "1101", "合成科目", "期末後一日", 100m, "1", "POSTED")
            .AddRow("JV-06", "1", "2025-06-30", "1101", "合成科目", "期中草稿", 100m, "1", "DRAFT")
            .AddRow("JV-07", "1", "2024-06-30", "1101", "合成科目", "期前草稿", 100m, "1", "DRAFT")
            .AddRow("JV-08", "1", "2026-02-01", "1101", "合成科目", "期後", 100m, "1", "POSTED")
            .AddRow("JV-09", "1", "2027-03-15", "1101", "合成科目", "期後草稿", 100m, "1", "DRAFT")
            .AddRow("JV-10", "1", "2025-03-01", "1101", "合成科目", "期中草稿", 100m, "1", "DRAFT")
            .AddRow("JV-11", "1", "2025-09-30", "1101", "合成科目", "期中作廢", 100m, "1", "VOID")
            .AddRow("JV-12", "1", "2025-11-15", "1101", "合成科目", "期中草稿", 100m, "1", "DRAFT");

        await host.DispatchAsync("project.create", JsonSerializer.Serialize(new
        {
            projectCode = "SPLIT-2025-001",
            clientName = "合成案件",
            operatorId = "tester",
            periodStart = "2025-01-01",
            periodEnd = "2025-12-31",
            databaseProvider = provider
        }));
        var filePath = builder.WriteWorkbook();
        try
        {
            await host.DispatchAsync("import.gl.fromFile", JsonSerializer.Serialize(new { filePath }));
        }
        finally
        {
            TestWorkbookBuilder.Delete(filePath);
        }

        var mapping = builder.BuildFlagModeMapping();
        mapping[GlMappingKeys.PostingStatus] = "過帳狀態";
        await host.DispatchAsync("mapping.commit.gl", JsonSerializer.Serialize(new
        {
            mapping,
            amountMode = "flag",
            postingStatusPolicy = new
            {
                acceptedValues = new[] { "POSTED" },
                includeBlank = false
            }
        }));

        // GL 範圍不變：只有期初與期末當日兩列。
        var effective = await host.DispatchAsync("query.dataPreview", """{ "dataset": "gl" }""");
        Assert.Equal(2, effective.GetProperty("totalCount").GetInt64());
        Assert.Equal(new string?[] { "JV-01", "JV-02" }, VoucherNumbers(effective));

        var excluded = await host.DispatchAsync("query.dataPreview", """{ "dataset": "glExcluded" }""");
        Assert.Equal(10, excluded.GetProperty("totalCount").GetInt64());
        Assert.Equal(
            new (string?, string?)[]
            {
                ("JV-03", "blankGlDate"), ("JV-04", "beforePeriod"), ("JV-05", "afterPeriod"),
                ("JV-06", "postingStatus"), ("JV-07", "beforePeriod"), ("JV-08", "afterPeriod"),
                ("JV-09", "afterPeriod"), ("JV-10", "postingStatus"), ("JV-11", "postingStatus"),
                ("JV-12", "postingStatus")
            },
            excluded.GetProperty("rows").EnumerateArray()
                .Select(row => (row[0].GetString(), row[9].GetString())));
        AssertExclusionReasonCounts(excluded.GetProperty("stats"));

        // 只看一種原因：總筆數是這種原因的筆數，五個計數仍描述全部未納入測試的分錄。
        foreach (var (reason, documents) in new (string, string?[])[]
        {
            ("blankGlDate", new string?[] { "JV-03" }),
            ("beforePeriod", new string?[] { "JV-04", "JV-07" }),
            ("afterPeriod", new string?[] { "JV-05", "JV-08", "JV-09" }),
            ("postingStatus", new string?[] { "JV-06", "JV-10", "JV-11", "JV-12" })
        })
        {
            var filtered = await host.DispatchAsync(
                "query.dataPreview",
                JsonSerializer.Serialize(new { dataset = "glExcluded", exclusionReason = reason }));
            Assert.Equal(documents.Length, filtered.GetProperty("totalCount").GetInt64());
            Assert.Equal(documents, VoucherNumbers(filtered));
            Assert.All(
                filtered.GetProperty("rows").EnumerateArray(),
                row => Assert.Equal(reason, row[9].GetString()));
            AssertExclusionReasonCounts(filtered.GetProperty("stats"));
        }

        // 換頁時沿用同一種原因。
        var firstPage = await host.DispatchAsync(
            "query.dataPreview",
            """{ "dataset": "glExcluded", "exclusionReason": "postingStatus", "limit": 3 }""");
        Assert.Equal(4, firstPage.GetProperty("totalCount").GetInt64());
        Assert.Equal(new string?[] { "JV-06", "JV-10", "JV-11" }, VoucherNumbers(firstPage));
        var secondPage = await host.DispatchAsync(
            "query.dataPreview",
            """{ "dataset": "glExcluded", "exclusionReason": "postingStatus", "limit": 3, "offset": 3 }""");
        Assert.Equal(new string?[] { "JV-12" }, VoucherNumbers(secondPage));

        // 原因只能是五種之一，也只適用於 GL(未納入測試)，所以 period 和用在 gl 上的原因都會被拒絕。
        foreach (var payload in new[]
        {
            """{ "dataset": "glExcluded", "exclusionReason": "period" }""",
            """{ "dataset": "gl", "exclusionReason": "beforePeriod" }"""
        })
        {
            var rejected = await Assert.ThrowsAsync<JetActionException>(
                () => host.DispatchAsync("query.dataPreview", payload));
            Assert.Equal(JetErrorCodes.InvalidPayload, rejected.Code);
            Assert.Equal("preview_exclusion_reason_invalid", JetPayloadRejection.CheckOf(rejected));
        }

        // 驗證結果不變：驗證摘要的日期不符仍是各種日期原因的合計。
        var validation = await host.DispatchAsync("validate.run");
        var excludedSummary = validation.GetProperty("populationSummary").GetProperty("excluded");
        Assert.Equal(10, excludedSummary.GetProperty("rowCount").GetInt64());
        Assert.Equal(6, excludedSummary.GetProperty("byPeriodCount").GetInt64());
        Assert.Equal(4, excludedSummary.GetProperty("byPostingStatusCount").GetInt64());
    }

    private static List<string?> VoucherNumbers(JsonElement preview) =>
        preview.GetProperty("rows").EnumerateArray().Select(row => row[0].GetString()).ToList();

    private static void AssertExclusionReasonCounts(JsonElement stats)
    {
        Assert.Equal(
            new[] { "afterPeriodCount", "beforePeriodCount", "blankGlDateCount", "postingStatusCount", "unrecognizedGlDateCount" },
            stats.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(1, stats.GetProperty("blankGlDateCount").GetInt64());
        Assert.Equal(0, stats.GetProperty("unrecognizedGlDateCount").GetInt64());
        Assert.Equal(2, stats.GetProperty("beforePeriodCount").GetInt64());
        Assert.Equal(3, stats.GetProperty("afterPeriodCount").GetInt64());
        Assert.Equal(4, stats.GetProperty("postingStatusCount").GetInt64());
    }

    [Fact]
    public async Task Preview_Tb_ReturnsChangeAmounts()
    {
        var tbPath = TestWorkbookBuilder.WriteWorkbook(ws =>
        {
            string[] headers = ["會計科目編號", "會計科目名稱", "借方金額", "貸方金額"];
            for (var i = 0; i < headers.Length; i++)
            {
                ws.Cell(1, i + 1).Value = headers[i];
            }

            ws.Cell(2, 1).Value = "110201";
            ws.Cell(2, 2).Value = "現金-台幣";
            ws.Cell(2, 3).Value = 418509;
            ws.Cell(2, 4).Value = 418509;

            ws.Cell(3, 1).Value = "110202";
            ws.Cell(3, 2).Value = "現金-美元";
            ws.Cell(3, 3).Value = 107228;
            ws.Cell(3, 4).Value = 108719;
        });

        try
        {
            using var host = new HandlerTestHost();
            await host.DispatchAsync("project.create", CreatePayload);
            await host.DispatchAsync("import.tb.fromFile", JsonSerializer.Serialize(new { filePath = tbPath }));
            await host.DispatchAsync(
                "mapping.commit.tb",
                """
                {
                  "mapping": {
                    "accountNumber": "會計科目編號", "accountName": "會計科目名稱",
                    "debitAmount": "借方金額", "creditAmount": "貸方金額"
                  },
                  "changeMode": "debitCredit"
                }
                """);

            var data = await host.DispatchAsync("query.dataPreview", """{ "dataset": "tb" }""");

            Assert.Equal(2, data.GetProperty("totalCount").GetInt64());
            Assert.Equal("changeAmount", data.GetProperty("columns")[2].GetString());

            // 變動金額等於借方減貸方，手算結果是 110201 為 0、110202 為 −1491。
            var rows = data.GetProperty("rows").EnumerateArray().ToList();
            Assert.Equal("0", rows[0][2].GetString());
            Assert.Equal("-1491", rows[1][2].GetString());
            Assert.Equal(JsonValueKind.Null, data.GetProperty("stats").ValueKind);
        }
        finally
        {
            TestWorkbookBuilder.Delete(tbPath);
        }
    }

    // TB 與 PBC-TB 也帶 columnDetails。PBC-TB 的欄名是來源欄名，確認配對前全部是文字，
    // 確認後只有配到金額位置的來源欄是金額。TB 的欄名和報告上的配對後欄位名稱相同，例如「會計科目編號_TB」，科目編號是文字。
    [Fact]
    public async Task Preview_TbAndPbcTb_DescribeColumnsAndMarkOnlyMappedAmountSourcesAsAmounts()
    {
        var tbPath = TestWorkbookBuilder.WriteWorkbook(ws =>
        {
            string[] headers = ["科目代號", "科目名稱", "借方金額", "貸方金額"];
            for (var i = 0; i < headers.Length; i++)
            {
                ws.Cell(1, i + 1).Value = headers[i];
            }

            ws.Cell(2, 1).Value = "1111";
            ws.Cell(2, 2).Value = "庫存現金";
            ws.Cell(2, 3).Value = 410832;
            ws.Cell(2, 4).Value = 440758;
        });

        try
        {
            using var host = new HandlerTestHost();
            await host.DispatchAsync("project.create", CreatePayload);
            await host.DispatchAsync("import.tb.fromFile", JsonSerializer.Serialize(new { filePath = tbPath }));

            var beforeMapping = await host.DispatchAsync("query.dataPreview", """{ "dataset": "pbcTb" }""");
            Assert.Equal(
                [("科目代號", "科目代號", "text"), ("科目名稱", "科目名稱", "text"), ("借方金額", "借方金額", "text"), ("貸方金額", "貸方金額", "text")],
                Details(beforeMapping));

            await host.DispatchAsync(
                "mapping.commit.tb",
                """
                {
                  "mapping": {
                    "accountNumber": "科目代號", "accountName": "科目名稱",
                    "debitAmount": "借方金額", "creditAmount": "貸方金額"
                  },
                  "changeMode": "debitCredit"
                }
                """);

            var afterMapping = await host.DispatchAsync("query.dataPreview", """{ "dataset": "pbcTb" }""");
            Assert.Equal(
                [("科目代號", "科目代號", "text"), ("科目名稱", "科目名稱", "text"), ("借方金額", "借方金額", "amount"), ("貸方金額", "貸方金額", "amount")],
                Details(afterMapping));

            var tb = await host.DispatchAsync("query.dataPreview", """{ "dataset": "tb" }""");
            Assert.Equal(
                [("accountNumber", "會計科目編號_TB", "text"), ("accountName", "會計科目名稱_TB", "text"), ("changeAmount", "試算表變動金額_TB", "amount")],
                Details(tb));
        }
        finally
        {
            TestWorkbookBuilder.Delete(tbPath);
        }

        static (string, string, string)[] Details(JsonElement data) =>
            data.GetProperty("columnDetails").EnumerateArray()
                .Select(detail => (
                    detail.GetProperty("key").GetString()!,
                    detail.GetProperty("label").GetString()!,
                    detail.GetProperty("valueType").GetString()!))
                .ToArray();
    }

    [Fact]
    public async Task Preview_Limit_CapsRowsButReportsTotalCount()
    {
        var glPath = WriteGlWorkbook();
        try
        {
            using var host = await CreateImportedHostAsync(glPath);

            // 預覽回傳的 rows 筆數受 limit 限制，totalCount 仍回傳全部筆數。
            var data = await host.DispatchAsync(
                "query.dataPreview", """{ "dataset": "pbcGl", "limit": 2 }""");

            Assert.Equal(2, data.GetProperty("rows").GetArrayLength());
            Assert.Equal(5, data.GetProperty("totalCount").GetInt64());
        }
        finally
        {
            TestWorkbookBuilder.Delete(glPath);
        }
    }

    [Fact]
    public async Task Preview_AuthorizedPreparers_ReturnsNamesWithCount()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);

        var data = await host.DispatchAsync("query.dataPreview", """{ "dataset": "authorizedPreparer" }""");

        Assert.Equal("authorizedPreparer", data.GetProperty("dataset").GetString());
        Assert.Equal(["preparerName"],
            data.GetProperty("columns").EnumerateArray().Select(c => c.GetString()).ToList());

        // 預期值是另外用 SQL 直接數 authorized_preparer 的筆數，也就是示範資料的授權名單。
        var expected = await DemoProjectPipeline.QueryScalarAsync(
            host, context.ProjectId, "SELECT COUNT(*) FROM authorized_preparer;");
        Assert.True(expected > 0);
        Assert.Equal(expected, data.GetProperty("totalCount").GetInt64());
        Assert.Equal((int)expected, data.GetProperty("rows").GetArrayLength());

        var rows = data.GetProperty("rows").EnumerateArray().ToList();
        Assert.False(string.IsNullOrWhiteSpace(rows[0][0].GetString()));
        Assert.Equal(JsonValueKind.Null, data.GetProperty("stats").ValueKind);
    }

    [Fact]
    public async Task Preview_Calendar_ReturnsImportedDaysWithCanonicalColumns()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);

        var data = await host.DispatchAsync("query.dataPreview", """{ "dataset": "calendar" }""");

        Assert.Equal("calendar", data.GetProperty("dataset").GetString());
        Assert.Equal(["date", "dayType", "dayName"],
            data.GetProperty("columns").EnumerateArray().Select(c => c.GetString()).ToList());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("stats").ValueKind);

        // 預期值是另外用 SQL 直接數 calendar_day 的筆數，包含示範資料的假日與補班日。
        var expected = await DemoProjectPipeline.QueryScalarAsync(
            host, context.ProjectId, "SELECT COUNT(*) FROM calendar_day;");
        Assert.True(expected > 0);
        Assert.Equal(expected, data.GetProperty("totalCount").GetInt64());

        // dayType 欄回傳原始值 holiday 或 makeup，轉成中文由前端顯示時處理。
        var rows = data.GetProperty("rows").EnumerateArray().Select(r => r[1].GetString()).ToList();
        Assert.All(rows, t => Assert.Contains(t, new[] { "holiday", "makeup" }));
    }

    [Fact]
    public async Task Preview_Calendar_EmptyReturnsZeroCount()
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);

        var data = await host.DispatchAsync("query.dataPreview", """{ "dataset": "calendar" }""");

        Assert.Equal(0, data.GetProperty("totalCount").GetInt64());
        Assert.Equal(0, data.GetProperty("columns").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("stats").ValueKind);
    }

    [Fact]
    public async Task Preview_SchemaOverview_ListsCatalogExposedEntriesWithoutImportingData()
    {
        // schemaOverview 的列來自 catalog，所以剛建立的案件即使還沒匯入任何資料也有列。
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);

        var data = await host.DispatchAsync("query.dataPreview", """{ "dataset": "schemaOverview" }""");

        Assert.Equal("schemaOverview", data.GetProperty("dataset").GetString());
        Assert.Equal(["canonicalName", "physicalName", "layer", "audience", "browsable"],
            data.GetProperty("columns").EnumerateArray().Select(c => c.GetString()).ToList());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("stats").ValueKind);

        var expected = JetSchemaCatalog.All
            .Count(e => e.Audience is SchemaAudience.DataView or SchemaAudience.StructureOnly);
        Assert.Equal(expected, data.GetProperty("totalCount").GetInt64());
        Assert.Equal(expected, data.GetProperty("rows").GetArrayLength());

        // Audience 是 DataView 或 StructureOnly 的資料名稱會出現，Hidden 的不會出現。
        var canonicalNames = data.GetProperty("rows").EnumerateArray().Select(r => r[0].GetString()).ToList();
        // 資料名稱寫成 PBC-GL。
        Assert.Contains("PBC-GL", canonicalNames);
        Assert.DoesNotContain("GL_CONTROL_TOTAL", canonicalNames);
        Assert.DoesNotContain("MESSAGE_LOG", canonicalNames);
    }

    [Fact]
    public async Task Preview_AuthorizedPreparers_EmptyReturnsZeroCount()
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);

        var data = await host.DispatchAsync("query.dataPreview", """{ "dataset": "authorizedPreparer" }""");

        Assert.Equal(0, data.GetProperty("totalCount").GetInt64());
        Assert.Equal(0, data.GetProperty("columns").GetArrayLength());
    }
}
