using System.Text.Json;
using System.Text.Json.Nodes;
using JET.Infrastructure;
using JET.Tests.Infrastructure;
using Microsoft.Data.Sqlite;
using Xunit;

namespace JET.Tests.Application;

public sealed partial class ProcessingLogTests
{
    [Fact]
    public async Task PbcRecord_UsesTheCommittedMappingAndCountsBeforeValidation()
    {
        using var host = new HandlerTestHost(userFullName: Operator);
        var id = await CreatePbcCaseAsync(host);
        var path = Path.Combine(host.ProjectsRoot, id, "案件記錄.txt");
        var book = new InlineGlWorkbookBuilder()
            .WithColumns("單號", "入帳", "科目", "名稱", "說明", "借", "貸", "狀態", "來源", "部門")
            .AddRow("A", "2025/02/01", "1", "測試一", "首列", "1,200", "-", "P'1", "M", "甲")
            .AddRow(null, null, "2", "測試二", "次列", null, 1200, null, "A", null)
            .AddRow("B", "2024-01-01", "3", "測試三", "期間外", 80, null, "N", "A", null)
            .AddRow("C", "2025-03-01", "4", "測試四", "未過帳", 90, null, "N", "M", null);
        await ImportPbcAsync(host, "gl", book);
        await host.DispatchAsync("mapping.commit.gl", JsonSerializer.Serialize(new
        {
            mapping = new
            {
                voucherNumber = "單號", glDate = "入帳", accountNumber = "科目", accountName = "名稱",
                description = "說明", debitAmount = "借", creditAmount = "貸", postingStatus = "狀態", isManual = "來源"
            },
            amountMode = "dual",
            approvalDateMode = "sameAsGlDate",
            fillDownFields = new[] { "voucherNumber", "glDate" },
            postingStatusPolicy = new { acceptedValues = new[] { "P'1" }, includeBlank = true },
            manualAutoPolicy = new { manualValues = new[] { "M" }, automaticValues = new[] { "A" } },
            rdeFields = new[] { new { sourceColumn = "部門", label = "成本中心", valueType = "text" } }
        }));
        var text = Normalize(await File.ReadAllTextAsync(path));
        Assert.Contains("FROM [PBC-GL]", text);
        Assert.Contains("[單號] AS [傳票號碼_JE]", text);
        Assert.Contains("[入帳] AS [總帳日期_JE]", text);
        Assert.Contains("[入帳] AS [傳票核准日_JE]", text);
        Assert.Contains("yyyy-MM-dd", text);
        Assert.Contains("往下填補空白", text);
        Assert.Contains("[單號]、[入帳]", text);
        Assert.Contains("填補格數:      2 格", text);
        Assert.Contains("[借] - [貸]", text);
        Assert.Contains("AS [傳票金額_JE]", text);
        Assert.Contains("ROW_NUMBER() OVER (PARTITION BY [單號]", text);
        Assert.Contains("AS [人工傳票否_JE_S]", text);
        var manual = text.Split('\n').Where(line => line.Contains("TRIM([來源])", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, manual.Length);
        Assert.Contains("IN ('M') THEN 1", manual[0]);
        Assert.Contains("IN ('A') THEN 0", manual[1]);
        Assert.Contains("[部門] AS [成本中心_JE]", text);
        Assert.Contains("WHERE [總帳日期_JE] BETWEEN '2025-02-01' AND '2025-11-30'", text);
        Assert.Contains("'P''1'", text);
        Assert.Contains("IS NULL", text);
        Assert.Contains("PBC-GL:        4 筆", text);
        Assert.Contains("納入 GL:       2 筆", text);
        Assert.Contains("未納入測試:    2 筆", text);
        Assert.Contains("日期不符:      1 筆", text);
        Assert.Contains("過帳狀態不符:  1 筆", text);
        Assert.DoesNotContain("建立案件", text);
        Assert.DoesNotContain("TB 處理記錄", text);

        await host.DispatchAsync("import.holiday", JsonSerializer.Serialize(new { dates = new[] { "2025-02-28" } }));
        Assert.Equal(text, Normalize(await File.ReadAllTextAsync(path)));
    }

    [Theory]
    [InlineData("direct", "[變動]")]
    [InlineData("debitCredit", "[借] - [貸]")]
    [InlineData("openClose", "[期末] - [期初]")]
    [InlineData("openCloseBySide", "([末借] - [末貸]) - ([初借] - [初貸])")]
    public async Task PbcRecord_TbUsesOnlyTheSelectedAmountColumns(string mode, string formula)
    {
        using var host = new HandlerTestHost(userFullName: Operator);
        var id = await CreatePbcCaseAsync(host);
        await ImportPbcAsync(host, "tb", new InlineGlWorkbookBuilder()
            .WithColumns("代號", "科目", "變動", "借", "貸", "期末", "期初", "末借", "末貸", "初借", "初貸")
            .AddRow("1", "測試", 5, 9, 4, 6, 1, 8, 2, 3, 2));
        var mapping = new Dictionary<string, string> { ["accountNumber"] = "代號", ["accountName"] = "科目" };
        switch (mode)
        {
            case "direct": mapping["changeAmount"] = "變動"; break;
            case "debitCredit": mapping["debitAmount"] = "借"; mapping["creditAmount"] = "貸"; break;
            case "openClose": mapping["openingBalance"] = "期初"; mapping["closingBalance"] = "期末"; break;
            case "openCloseBySide":
                mapping["openingDebitBalance"] = "初借";
                mapping["openingCreditBalance"] = "初貸";
                mapping["closingDebitBalance"] = "末借";
                mapping["closingCreditBalance"] = "末貸";
                break;
        }
        await host.DispatchAsync("mapping.commit.tb", JsonSerializer.Serialize(new { mapping, changeMode = mode }));
        var text = Normalize(await File.ReadAllTextAsync(Path.Combine(host.ProjectsRoot, id, "案件記錄.txt")));
        Assert.Contains("FROM [PBC-TB]", text);
        Assert.Contains("[代號] AS [會計科目編號_TB]", text);
        Assert.Contains($"ROUND({formula}, 4) AS [試算表變動金額_TB]", text);
        Assert.Contains("納入 TB:       1 筆", text);
        Assert.Contains("未納入:        0 筆", text);
        Assert.DoesNotContain("GL 處理記錄", text);
        Assert.DoesNotContain("WHERE", text);
    }

    [Theory]
    [InlineData("signed", null, null, "ROUND([金額], 4) AS [傳票金額_JE]")]
    [InlineData("side", "D", null, "ELSE -[金額]")]
    [InlineData("flag", null, "C", "ELSE [金額]")]
    public async Task PbcRecord_UsesMappedItemAndAmountModeAndPreservesOptionalFields(
        string mode, string? debit, string? credit, string formula)
    {
        using var host = new HandlerTestHost(userFullName: Operator);
        var id = await CreatePbcCaseAsync(host);
        await ImportPbcAsync(host, "gl", new InlineGlWorkbookBuilder()
            .WithColumns("單號", "項次", "入帳", "科目", "名稱", "說明", "金額", "方向", "到期", "成本")
            .AddRow("A", "01", "114/03/01", "1", "測試", "借", "-20", "d", "114/04/01", "1,000")
            .AddRow("A", "02", "114/03/01", "2", "測試", "貸", "-20", null, null, null));
        var mapping = new Dictionary<string, string>
        {
            ["voucherNumber"] = "單號", ["lineItem"] = "項次", ["glDate"] = "入帳",
            ["accountNumber"] = "科目", ["accountName"] = "名稱", ["description"] = "說明", ["amount"] = "金額"
        };
        if (mode != "signed") mapping["drCr"] = "方向";
        if (debit != null) mapping["drCrDebitCode"] = debit;
        if (credit != null) mapping["drCrCreditCode"] = credit;
        await host.DispatchAsync("mapping.commit.gl", JsonSerializer.Serialize(new
        {
            mapping, amountMode = mode,
            rdeFields = new[]
            {
                new { sourceColumn = "到期", label = "到期日", valueType = "date" },
                new { sourceColumn = "成本", label = "成本", valueType = "amount" }
            }
        }));
        var text = Normalize(await File.ReadAllTextAsync(Path.Combine(host.ProjectsRoot, id, "案件記錄.txt")));
        Assert.Contains("[項次] AS [傳票文件項次_JE_S]", text);
        Assert.DoesNotContain("ROW_NUMBER", text);
        Assert.Contains(formula, text);
        if (debit != null) Assert.Contains("IN ('D') THEN [金額]", text);
        if (credit != null) Assert.Contains("IN ('C') THEN -[金額]", text);
        Assert.Contains("[到期] AS [到期日_JE]", text);
        Assert.Contains("ROUND([成本], 4) AS [成本_JE]", text);
        Assert.Contains("保留空白", text);
        Assert.Contains("納入 GL:       2 筆", text);
        Assert.Contains("民國年", text);
    }

    [Fact]
    public async Task CaseRecord_Format_KeepsEachSourceWithItsRowCountAndReadSettings()
    {
        using var host = new HandlerTestHost(userFullName: Operator);
        var id = await CreatePbcCaseAsync(host);
        var first = new InlineGlWorkbookBuilder().WithColumns("代號", "金額").AddRow("A", 1).WriteWorkbook();
        var second = new InlineGlWorkbookBuilder().WithColumns("前言", "說明")
            .AddRow("代號", "金額").AddRow("B", 2).AddRow("C", 3).WriteWorkbook();
        try
        {
            await host.DispatchAsync("import.tb.fromFile", JsonSerializer.Serialize(new
            {
                sources = new[] { new { filePath = first, headerRow = 1 }, new { filePath = second, headerRow = 2 } }
            }));
            var path = Path.Combine(host.ProjectsRoot, id, "案件記錄.txt");
            var text = (await File.ReadAllTextAsync(path)).ReplaceLineEndings("\n");
            var groups = text.Split("\n\n");
            foreach (var (file, number) in new[] { (first, 1), (second, 2) })
            {
                var group = Assert.Single(groups, g => g.Contains(Path.GetFileName(file), StringComparison.Ordinal));
                Assert.Matches($@"(?m)^    來源 {number}: +{System.Text.RegularExpressions.Regex.Escape(Path.GetFileName(file))}$", group);
                Assert.Contains($"\n    匯入筆數:      {number} 筆\n", group);
                Assert.Contains($"\n    欄名列:        第 {number} 列", group);
            }
            Assert.Contains("\n    PBC-TB 合計:   3 筆\n    欄位數:        2 欄\n", text);
        }
        finally
        {
            TestWorkbookBuilder.Delete(first);
            TestWorkbookBuilder.Delete(second);
        }
    }

    [Fact]
    public async Task PbcRecord_RepeatedMappingUsesTheSameProtectedSettingsAsGl()
    {
        using var host = new HandlerTestHost(userFullName: Operator);
        var id = await CreatePbcCaseAsync(host);
        await ImportPbcAsync(host, "gl", new InlineGlWorkbookBuilder()
            .WithColumns("單號", "入帳", "科目", "名稱", "說明", "金額")
            .AddRow("A", "114/03/01", "1", "合成", "摘要", "1.2345"));
        await CommitSignedGlAsync(host);
        var folder = new JetProjectFolder(host.ProjectsRoot);
        var path = folder.GetProjectJsonPath(id);
        var settings = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
        settings["periodStart"] = "2024-01-01";
        settings["periodEnd"] = "2024-12-31";
        settings["moneyScale"] = 100;
        settings["rocDateEnabled"] = false;
        await ProjectJsonEdits.WriteAllTextAsync(path, settings.ToJsonString());

        await CommitSignedGlAsync(host);

        var log = await File.ReadAllTextAsync(Path.Combine(host.ProjectsRoot, id, "案件記錄.txt"));
        var entries = Normalize(log).Split("■ 確認 GL 欄位配對");
        Assert.Equal(3, entries.Length);
        var second = entries[2];
        Assert.Equal("1 筆", ImportField(second, "納入 GL"));
        Assert.Contains("WHERE [總帳日期_JE] BETWEEN '2025-02-01' AND '2025-11-30'", second);
        Assert.Contains("ROUND([金額], 4) AS [傳票金額_JE]", second);
        Assert.Equal("啟用", ImportField(second, "民國年辨識"));
    }

    [Fact]
    public async Task PbcRecord_AutoLineItemsFollowBatchOrderAcrossFiles()
    {
        using var host = new HandlerTestHost(userFullName: Operator);
        var id = await CreatePbcCaseAsync(host);
        const string header = "單號,入帳,科目,名稱,說明,金額\n";
        var first = Path.Combine(host.ProjectsRoot, "前段.csv");
        var second = Path.Combine(host.ProjectsRoot, "後段.csv");
        await File.WriteAllTextAsync(first, header + "A,2025-03-01,1,合成,前列,1\nB,2024-12-31,1,合成,期外,2\n");
        await File.WriteAllTextAsync(second, header + "B,2025-03-01,2,合成,期內,-2\n");
        await host.DispatchAsync("import.gl.fromFile", JsonSerializer.Serialize(new
        {
            sources = new[] { new { filePath = first }, new { filePath = second } }
        }));
        await CommitSignedGlAsync(host);

        var database = new JetProjectFolder(host.ProjectsRoot).GetDatabasePath(id);
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT p.source_no, p.source_row_number, g.line_item, g.is_excluded
            FROM pbc_gl p JOIN gl g ON g.source_row_number = p.row_number
            WHERE g.voucher_number = 'B' ORDER BY p.row_number
            """;
        await using var rows = await command.ExecuteReaderAsync();
        var items = new List<(int Source, int Row, string Item, bool Excluded)>();
        while (await rows.ReadAsync())
            items.Add((rows.GetInt32(0), rows.GetInt32(1), rows.GetString(2), rows.GetBoolean(3)));
        Assert.Equal([(1, 3, "1", true), (2, 2, "2", false)], items);

        var log = await File.ReadAllTextAsync(Path.Combine(host.ProjectsRoot, id, "案件記錄.txt"));
        var mapping = Entry(Normalize(log), "確認 GL 欄位配對");
        Assert.Contains("ROW_NUMBER() OVER (PARTITION BY [單號] ORDER BY row_number)", mapping);
        Assert.Contains("整批", mapping);
    }

    private static Task CommitSignedGlAsync(HandlerTestHost host) =>
        host.DispatchAsync("mapping.commit.gl", JsonSerializer.Serialize(new
        {
            amountMode = "signed",
            mapping = new
            {
                voucherNumber = "單號", glDate = "入帳", accountNumber = "科目",
                accountName = "名稱", description = "說明", amount = "金額"
            }
        }));

    private static async Task<string> CreatePbcCaseAsync(HandlerTestHost host)
    {
        var created = await host.DispatchAsync("project.create", JsonSerializer.Serialize(new
        {
            projectCode = "PBC-001", clientName = "合成案件", operatorId = "tester",
            periodStart = "2025-02-01", periodEnd = "2025-11-30", databaseProvider = "sqlite"
        }));
        return created.GetProperty("projectId").GetString()!;
    }

    private static async Task ImportPbcAsync(HandlerTestHost host, string kind, InlineGlWorkbookBuilder book)
    {
        var filePath = book.WriteWorkbook();
        try
        {
            await host.DispatchAsync($"import.{kind}.fromFile", JsonSerializer.Serialize(new { filePath, fileName = Path.GetFileName(filePath) }));
        }
        finally
        {
            TestWorkbookBuilder.Delete(filePath);
        }
    }
}
