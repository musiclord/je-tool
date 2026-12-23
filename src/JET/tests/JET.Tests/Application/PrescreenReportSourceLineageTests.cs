using System.Text.Json;
using ClosedXML.Excel;
using JET.AuditCore;
using JET.Domain;
using JET.Infrastructure;
using JET.Tests.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 用合成資料檢查預篩選報告的欄位是否忠實沿用來源欄位。
/// R2 的欄位集合與 ordinal，用另外從資料庫 schema metadata 讀出的結果核對
/// （field_info 的 source scope，依 ordinal 排列），而且必須包含沒有被欄位配對選中的來源欄位。
/// R2 是明細，已配對的來源欄寫配對後的名稱，沒有配對的來源欄照舊寫來源欄名。
/// R6 是彙總表，取自 GL 來源欄位的標題寫來源欄名，
/// 任何合法的來源欄名都不能被改寫成 ACCOUNT_CODE 或 ACCOUNT_NAME 這類固定 alias。
/// 彙總結果本身算出的欄位維持既有的輸出欄名，不能當成來源欄位。
/// </summary>
public sealed class PrescreenReportSourceLineageTests
{
    private const string VoucherNumberColumn = "傳票 No.";
    private const string GlDateColumn = "過帳日※";
    private const string UnmappedNoteColumn = "備註-未配對";
    private const string DescriptionColumn = "摘要說明";
    private const string AmountColumn = "金額NTD";
    private const string DebitFlagColumn = "借方旗標X";

    [Fact]
    public async Task SuspiciousKeywordsSheet_EmitsCompleteSourceSchemaCatalogIncludingUnmappedColumns()
    {
        using var host = new HandlerTestHost();
        var project = await SetupAndExportAsync(
            host,
            accountNumberColumn: "科目代號#1",
            accountNameColumn: "科目名稱※中",
            unmappedTrapColumn: "ACCOUNT_NAME");

        // 另外從 field_info 的 source scope 依 ordinal 讀出欄位，當作獨立的預期答案。
        var catalog = await ReadSourceSchemaCatalogAsync(host, project.ProjectId);
        Assert.Equal(project.Columns, catalog);

        using var workbook = new XLWorkbook(project.ReportPath);
        var r2 = workbook.Worksheet("R2");
        var headers = Enumerable.Range(1, catalog.Count)
            .Select(column => r2.Cell(1, column).GetString())
            .ToArray();
        // 每一個來源欄照來源檔的位置出現一次。已配對的來源欄寫配對後的名稱，沒有配對的照舊寫來源欄名。
        // 這份配對的金額用借方旗標判斷借貸，金額與借方旗標兩欄沒有在原位置改名，所以也寫來源欄名。
        var expected = catalog.Select(name => name switch
            {
                VoucherNumberColumn => "傳票號碼_JE",
                GlDateColumn => "總帳日期_JE",
                "科目代號#1" => "會計科目編號_JE",
                "科目名稱※中" => "會計科目名稱_JE",
                DescriptionColumn => "傳票摘要_JE",
                _ => name
            })
            .ToArray();
        Assert.Equal(expected, headers);
        Assert.Equal(string.Empty, r2.Cell(1, catalog.Count + 1).GetString());

        // 沒有配對的來源欄位，值也要逐格照原樣寫出，包括名稱剛好是固定 alias 的來源欄。
        var hitRow = FindRowByCell(
            r2,
            Array.IndexOf(project.Columns.ToArray(), DescriptionColumn) + 1,
            "調整移轉分錄");
        Assert.Equal(
            "自由文字A",
            r2.Cell(hitRow, Array.IndexOf(project.Columns.ToArray(), UnmappedNoteColumn) + 1)
                .GetString());
        Assert.Equal(
            "陷阱值1",
            r2.Cell(hitRow, Array.IndexOf(project.Columns.ToArray(), "ACCOUNT_NAME") + 1)
                .GetString());
    }

    [Theory]
    [InlineData("科目代號#1", "科目名稱※中")]
    [InlineData("Acct No.(1)", "Acct Desc-中文")]
    public async Task RareAccountsSheet_SourceDerivedHeaders_UseActualMappedSourceColumnNames(
        string accountNumberColumn,
        string accountNameColumn)
    {
        using var host = new HandlerTestHost();
        var project = await SetupAndExportAsync(
            host,
            accountNumberColumn,
            accountNameColumn,
            unmappedTrapColumn: "ACCOUNT_NAME");

        using var workbook = new XLWorkbook(project.ReportPath);
        var r6 = workbook.Worksheet("R6");
        var headers = Enumerable.Range(1, 5)
            .Select(column => r6.Cell(1, column).GetString())
            .ToArray();

        // 取自 GL 來源欄位的標題沿用 R2 的 schema lineage，彙總算出的欄位維持既有的輸出欄名。
        Assert.Equal(
            new[]
            {
                accountNumberColumn,
                accountNameColumn,
                "ENTRY_COUNT",
                "DEBIT_TOTAL",
                "CREDIT_TOTAL"
            },
            headers);
        Assert.DoesNotContain("ACCOUNT_CODE", headers);
        Assert.Equal(string.Empty, r6.Cell(1, 6).GetString());

        // 彙總資料本身是科目彙總。
        var firstAccounts = new[]
        {
            r6.Cell(2, 1).GetString(),
            r6.Cell(3, 1).GetString()
        };
        Assert.Equal(
            new[] { "1101", "4101" },
            firstAccounts.Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task RareAccountsSheet_EmitsAliasNamesOnlyWhenSourceColumnsActuallyBearThem()
    {
        using var host = new HandlerTestHost();
        var project = await SetupAndExportAsync(
            host,
            accountNumberColumn: "ACCOUNT_CODE",
            accountNameColumn: "ACCOUNT_NAME",
            unmappedTrapColumn: "OTHER_NOTE");

        using var workbook = new XLWorkbook(project.ReportPath);
        var r6 = workbook.Worksheet("R6");

        // 底層資料表真的有同名欄位時，標題同名是沿用來源欄名的結果，並沒有改寫成 alias。
        Assert.Equal("ACCOUNT_CODE", r6.Cell(1, 1).GetString());
        Assert.Equal("ACCOUNT_NAME", r6.Cell(1, 2).GetString());
    }

    [Fact]
    public async Task RareAccountsSheet_MissingGlMapping_FailsClosedInsteadOfEmittingAliases()
    {
        var projectId = $"lineage-fail-closed-{Guid.NewGuid():N}";
        var projectsRoot = Path.Combine(
            Path.GetTempPath(),
            $"jet-lineage-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(projectsRoot);
        try
        {
            var database = new SqliteProjectDatabase(new JetProjectFolder(projectsRoot));
            // 案件資料庫只在建立案件時產生，讀寫前的檢查不順便建表，所以照建立案件的做法先建表。
            await database.EnsureCreatedAsync(projectId, CancellationToken.None);
            var writer = CreateWriter(database);
            var projection = ZeroHitProjection();
            var plan = ZeroHitPlan(projectId, projection);
            await using var output = new MemoryStream();

            // 案件沒有 committed GL mapping 時，R6 沒有可沿用的 schema lineage，
            // 必須直接回報失敗，不得退回使用固定 alias 標題。
            var exception = await Assert.ThrowsAsync<JetActionException>(() =>
                ((IPrescreenReportWriter)writer).WriteAsync(
                    output,
                    Context(projectId),
                    projection,
                    plan,
                    ReportWriterTestSupport.SyntheticMetadata(),
                    "tester",
                    CancellationToken.None));
            Assert.Equal(JetErrorCodes.StaleResult, exception.Code);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(projectsRoot, recursive: true);
        }
    }

    private sealed record LineageProject(
        string ProjectId,
        string ReportPath,
        IReadOnlyList<string> Columns);

    private static async Task<LineageProject> SetupAndExportAsync(
        HandlerTestHost host,
        string accountNumberColumn,
        string accountNameColumn,
        string unmappedTrapColumn)
    {
        var columns = new[]
        {
            VoucherNumberColumn,
            GlDateColumn,
            accountNumberColumn,
            UnmappedNoteColumn,
            accountNameColumn,
            unmappedTrapColumn,
            DescriptionColumn,
            AmountColumn,
            DebitFlagColumn
        };
        var created = await host.DispatchAsync("project.create", JsonSerializer.Serialize(new
        {
            projectCode = "LINEAGE-2025-001",
            clientName = "欄位來源忠實性案件",
            operatorId = "tester",
            periodStart = "2025-01-01",
            periodEnd = "2025-12-31",
            databaseProvider = "sqlite"
        }));
        var projectId = created.GetProperty("projectId").GetString()!;

        var gl = new InlineGlWorkbookBuilder()
            .WithColumns(columns)
            .AddRow("JV-001", "2025-03-05", "1101", "自由文字A", "現金", "陷阱值1", "調整移轉分錄", "100.00", 1)
            .AddRow("JV-001", "2025-03-05", "4101", "自由文字B", "收入", "陷阱值2", "一般摘要甲", "100.00", 0)
            .AddRow("JV-002", "2025-03-06", "1101", "自由文字C", "現金", "陷阱值3", "一般摘要乙", "200.00", 1)
            .AddRow("JV-002", "2025-03-06", "4101", "自由文字D", "收入", "陷阱值4", "調整回沖", "200.00", 0);
        var glPath = gl.WriteWorkbook();
        try
        {
            await host.DispatchAsync("import.gl.fromFile", JsonSerializer.Serialize(new
            {
                filePath = glPath,
                fileName = "lineage-gl.xlsx"
            }));
        }
        finally
        {
            TestWorkbookBuilder.Delete(glPath);
        }

        var tb = new InlineTbWorkbookBuilder()
            .AddRow("1101", "現金", 300m)
            .AddRow("4101", "收入", -300m);
        var tbPath = tb.WriteWorkbook();
        try
        {
            await host.DispatchAsync("import.tb.fromFile", JsonSerializer.Serialize(new
            {
                filePath = tbPath,
                fileName = "lineage-tb.xlsx"
            }));
        }
        finally
        {
            TestWorkbookBuilder.Delete(tbPath);
        }

        await host.DispatchAsync("mapping.commit.gl", JsonSerializer.Serialize(new
        {
            mapping = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["voucherNumber"] = VoucherNumberColumn,
                ["glDate"] = GlDateColumn,
                ["accountNumber"] = accountNumberColumn,
                ["accountName"] = accountNameColumn,
                ["description"] = DescriptionColumn,
                ["amount"] = AmountColumn,
                ["drCr"] = DebitFlagColumn,
                // 上方合成來源明確使用借方 1、貸方 0，配對同時寫出借方與貸方代碼。
                ["drCrDebitCode"] = "1",
                ["drCrCreditCode"] = "0"
            },
            amountMode = "flag"
        }));
        await host.DispatchAsync("mapping.commit.tb", JsonSerializer.Serialize(new
        {
            mapping = InlineTbWorkbookBuilder.BuildDirectModeMapping(),
            changeMode = "direct"
        }));

        await host.DispatchAsync("validate.run");
        var prescreen = await host.DispatchAsync("prescreen.run");
        var resultId = prescreen.GetProperty("resultRef").GetProperty("resultId").GetString();
        var exported = await host.DispatchAsync(
            "export.prescreenReport",
            JsonSerializer.Serialize(new { resultId }));
        var fileName = exported.GetProperty("publishedReport").GetProperty("fileName").GetString()!;

        return new LineageProject(
            projectId,
            Path.Combine(host.ProjectsRoot, projectId, fileName),
            columns);
    }

    private static async Task<IReadOnlyList<string>> ReadSourceSchemaCatalogAsync(
        HandlerTestHost host,
        string projectId)
    {
        var database = new SqliteProjectDatabase(new JetProjectFolder(host.ProjectsRoot));
        await using var connection = database.CreateConnection(projectId);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT d.field_name
            FROM field_info d
            JOIN import_batch b ON b.batch_id = d.batch_id
            WHERE b.dataset_kind = 'gl' AND d.definition_scope = 'source'
            ORDER BY d.ordinal;
            """;
        var names = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private static int FindRowByCell(IXLWorksheet sheet, int column, string value)
    {
        for (var row = 2; row <= sheet.LastRowUsed()!.RowNumber(); row++)
        {
            if (string.Equals(sheet.Cell(row, column).GetString(), value, StringComparison.Ordinal))
            {
                return row;
            }
        }

        throw new InvalidOperationException($"找不到值為 '{value}' 的資料列。");
    }

    private static LegacyReportWriter CreateWriter(SqliteProjectDatabase database) =>
        new(
            new LocalCompletenessAccountPageRepository(database),
            new LocalCompletenessDiffPageRepository(database),
            new LocalUnbalancedVoucherEntryStreamRepository(database),
            new LocalBlankRecordsPageRepository(database),
            new LocalInfSamplePageRepository(database),
            new LocalPrescreenPageRepository(database),
            new LocalRawGlExportRepository(database),
            new LocalImportRepository(database),
            new LocalMappingStateStore(database),
            new LocalPreparerSummaryExportRepository(database),
            new LocalAccountUsageExportRepository(database),
            new LocalHighRiskSummaryScenariosRepository(database),
            new LocalSourceQualityPageRepository(database),
            new LocalHighRiskSummaryRowPageRepository(database));

    private static PrescreenReportProjection ZeroHitProjection()
    {
        var notApplicable = new PrescreenReportRuleProjection("na", "測試未執行");
        return new PrescreenReportProjection(
            PrepPeriodApproval: new("V", null, 0),
            SuspiciousKeywords: notApplicable,
            UnexpectedAccountPair: notApplicable,
            TrailingZeros: notApplicable,
            PreparerSummary: new("V", null, 0),
            RareAccounts: new("V", null, 0),
            BlankDescription: notApplicable)
        {
            // 0 的個數照舊版由 GL 算出，投影帶的是那次預篩選用的個數。這裡不執行尾數 0 的規則，帶 6 只是為了組出完整的投影。
            ZerosThreshold = 6
        };
    }

    private static PrescreenReportPlan ZeroHitPlan(
        string projectId,
        PrescreenReportProjection projection)
    {
        var unfinalized = JetAuditProgram.Plan(new PrescreenReportRequest(
            projectId,
            new FilterConditionContext(10_000, "2025-12-31", "2025-01-01", "2025-12-31"),
            projection.PrepPeriodApproval.NaReason,
            projection.SuspiciousKeywords.NaReason,
            projection.UnexpectedAccountPair.NaReason,
            projection.TrailingZeros.NaReason,
            projection.BlankDescription.NaReason));
        return JetAuditProgram.Finalize(
            unfinalized,
            new PrescreenReportPlanningFacts(
                new Dictionary<PrescreenReportDetailKind, PrescreenHitCounts>
                {
                    [PrescreenReportDetailKind.PrepPeriodApproval] = new(0, 0)
                }));
    }

    private static PrescreenReportContext Context(string projectId) => new(
        new ReportDocumentContext(
            projectId,
            "欄位來源忠實性公司",
            "2025-01-01",
            "2025-12-31",
            "2025-12-31",
            10_000),
        "prescreen-run",
        new DateOnly(2025, 12, 31),
        "{}");
}
