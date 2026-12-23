using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using JET.Application;
using JET.Domain;
using Xunit;

namespace JET.Tests.Application;

/// <summary>核對同一份案件記錄的處理順序、配對條件與筆數，以及寫入失敗後的補寫。</summary>
public sealed partial class ProcessingLogTests(ITestOutputHelper testOutput)
{
    private const string Operator = "測試人員";
    private const string SectionRule = "========================================";
    private const string TbHeading = SectionRule + "\n  TB 處理記錄\n" + SectionRule;

    private static readonly string[] GlHeaders =
        ["傳票號碼", "傳票日期", "核准日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標"];

    /// <summary>
    /// 合成案件有四張傳票，每張一借一貸，前兩張的借方摘要有「調整」。從第一步跑到第六步的條件篩選報告後，
    /// 案件記錄只有 GL 和 TB 的匯入及轉換。畫面與報告仍可核對選樣條件及筆數。
    /// </summary>
    [Fact]
    public async Task GlAndTbLogs_RecordEachStep_WithItsConditionsAndCounts()
    {
        using var host = new HandlerTestHost(userFullName: Operator);
        var projectId = await SetupFourVoucherCaseAsync(host);
        var caseDirectory = Path.Combine(host.ProjectsRoot, projectId);
        var path = Path.Combine(caseDirectory, "案件記錄.txt");
        var before = await File.ReadAllBytesAsync(path);
        var result = await host.DispatchAsync("prescreen.run");
        var rules = result.GetProperty("rulePeriod").GetProperty("rules").EnumerateArray()
            .ToDictionary(r => r.GetProperty("key").GetString()!);
        foreach (var (key, rows, vouchers) in new[]
        {
            (PrescreenRuleKeys.SuspiciousKeywords, 2, 2),
            (PrescreenRuleKeys.TrailingZeros, 8, 4),
            (PrescreenRuleKeys.BlankDescription, 0, 0)
        })
        {
            Assert.Equal(rows, rules[key].GetProperty("hitLines").GetInt32());
            Assert.Equal(vouchers, rules[key].GetProperty("hitVouchers").GetInt32());
        }

        var saved = await host.DispatchAsync("filter.scenario.save", JsonSerializer.Serialize(new
        {
            populationScope = "auditPeriod",
            scenario = KeywordScenario("調整情境", "調整"),
        }));
        var revision = saved.GetProperty("resultRef").GetProperty("revision").GetString()!;
        // 第五步的情境條件和選樣筆數只在畫面與報告核對。
        var screen = await host.DispatchAsync("query.filterVoucherPage", JsonSerializer.Serialize(new
        {
            scenarioPosition = 1,
            scenarioRevision = revision,
            populationScope = "auditPeriod",
            pageSize = 1,
        }));
        var loaded = await host.DispatchAsync("project.load", JsonSerializer.Serialize(new { projectId }));
        var validationResultId = loaded.GetProperty("validationResult").GetProperty("resultRef").GetProperty("resultId").GetString()!;
        var exported = await host.DispatchAsync(
            "export.criteriaSelectionReport",
            JsonSerializer.Serialize(new { validationResultId, revision }));
        var reportPath = exported.GetProperty("publishedReport").GetProperty("fullPath").GetString()!;

        Assert.True(File.Exists(reportPath));
        Assert.Equal(before, await File.ReadAllBytesAsync(path));
        Assert.Equal([path], Directory.GetFiles(caseDirectory, "*.txt"));
        var bytes = await File.ReadAllBytesAsync(path);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        var raw = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        Assert.DoesNotMatch(LoneLineFeed(), raw);
        Assert.DoesNotContain("\uFEFF", raw, StringComparison.Ordinal);
        var text = Normalize(raw);
        testOutput.WriteLine(text);
        var sections = text.Split("\n\n" + TbHeading);
        Assert.Equal(2, sections.Length);
        var gl = sections[0];
        var tb = sections[1];
        Assert.StartsWith(SectionRule + "\n  GL 處理記錄\n" + SectionRule + "\n\n", gl);
        foreach (var section in sections)
        {
            Assert.Single(Regex.Matches(section, $@"處理日期:      \d{{4}}-\d{{2}}-\d{{2}}\n執行人員:      {Operator}\n"));
            Assert.DoesNotMatch(@"\d{2}:\d{2}:\d{2}", section);
        }

        Assert.Equal(["匯入 PBC-GL", "確認 GL 欄位配對"], Titles(gl));
        Assert.Equal(["匯入 PBC-TB", "確認 TB 欄位配對"], Titles(tb));
        Assert.DoesNotContain(projectId, text);
        Assert.DoesNotContain("客戶名稱", text);
        Assert.DoesNotMatch(@"(?m)^ *財報準備日", text);
        Assert.DoesNotContain("隨機種子", text);
        Assert.DoesNotContain("各工作表的資料列數", text);
        Assert.DoesNotContain(host.ProjectsRoot, text);
        Assert.Equal(
            "匯入方式:      取代原有資料\n\n來源 1:        <來源檔>\n匯入筆數:      8 筆\n"
            + "工作表:        第一個工作表\n欄名列:        第 1 列\n\nPBC-GL 合計:   8 筆\n欄位數:        8 欄\n", Entry(gl, "匯入 PBC-GL"));
        var mapping = Entry(gl, "確認 GL 欄位配對");
        Assert.Contains("[傳票號碼] AS [傳票號碼_JE]", mapping);
        Assert.Contains("[傳票日期] AS [總帳日期_JE]", mapping);
        Assert.Contains("[核准日期] AS [傳票核准日_JE]", mapping);
        Assert.Contains("[科目代號] AS [會計科目編號_JE]", mapping);
        Assert.Contains("[科目名稱] AS [會計科目名稱_JE]", mapping);
        Assert.Contains("[摘要] AS [傳票摘要_JE]", mapping);
        Assert.Contains("ROW_NUMBER() OVER (PARTITION BY [傳票號碼] ORDER BY row_number)", mapping);
        Assert.Contains("AS [傳票文件項次_JE_S]", mapping);
        Assert.Contains("UPPER(TRIM([借方旗標])) IN ('1') THEN [金額]", mapping);
        Assert.Contains("UPPER(TRIM([借方旗標])) IN ('0') THEN -[金額]", mapping);
        Assert.Contains("AS [傳票金額_JE]", mapping);
        Assert.DoesNotContain("過帳碼_JE", mapping);
        Assert.DoesNotContain("往下填補空白", mapping);
        Assert.Contains("PBC-GL:        8 筆\n納入 GL:       8 筆\n未納入測試:    0 筆", mapping);
        Assert.Contains("FROM gl", screen.GetProperty("conditionSql").GetString());
        Assert.Contains("-- gl：", screen.GetProperty("conditionSql").GetString());
        Assert.Contains("調整", screen.GetProperty("conditionText").GetString());
        Assert.Equal(2, screen.GetProperty("voucherCount").GetInt32());
        Assert.Equal(2, screen.GetProperty("summaryRowCount").GetInt32());
        Assert.DoesNotContain("調整情境", text);
        Assert.DoesNotContain("FROM gl", text);
        Assert.DoesNotContain(Path.GetFileName(reportPath), text);
        var sheet = Assert.Single(host.PublishedEvents.Select(item => item.Payload).OfType<ExportProgressUpdate>(),
            item => item.SheetName == "#Criteria Select 1" && item.CompletedSheetRows != null);
        Assert.Equal(4L, sheet.CompletedSheetRows);
        Assert.Equal(2L, sheet.CompletedSheetMarkedRows);

        Assert.Equal("匯入方式:      取代原有資料\n\n來源 1:        <來源檔>\n匯入筆數:      2 筆\n"
            + "工作表:        第一個工作表\n欄名列:        第 1 列\n\nPBC-TB 合計:   2 筆\n欄位數:        3 欄\n", Entry(tb, "匯入 PBC-TB"));
        var tbMapping = Entry(tb, "確認 TB 欄位配對");
        Assert.Contains("[科目代號] AS [會計科目編號_TB]", tbMapping);
        Assert.Contains("[科目名稱] AS [會計科目名稱_TB]", tbMapping);
        Assert.Contains("ROUND([變動金額], 4) AS [試算表變動金額_TB]", tbMapping);
        Assert.Contains("PBC-TB:        2 筆\n納入 TB:       2 筆\n未納入:        0 筆", tbMapping);
    }

    /// <summary>
    /// 確認 GL 欄位配對後有日期提醒時，每一則寫一行：欄位、來源欄、筆數、哪一種情形，以及 JET 怎麼處理。
    /// 讀不成日期、年份不尋常，以及早於 1900-03-01、在底稿寫成文字的日期，各寫各的情形。
    /// </summary>
    [Fact]
    public async Task MappingDateNotices_AreRecordedWithTheirOwnKind()
    {
        using var host = new HandlerTestHost(userFullName: Operator);
        string[] approved = ["2025-03-06", "not-a-date", "1899-12-31", "1900-01-15"];
        var projectId = await InlineWorkbookProject.SetupAsync(
            host,
            builder =>
            {
                builder.WithColumns(GlHeaders);
                for (var v = 1; v <= approved.Length; v++)
                {
                    builder.AddRow($"JV-{v:0000}", "2025-03-05", approved[v - 1], "1101", "現金", $"借方 {v}", "100.00", 1);
                    builder.AddRow($"JV-{v:0000}", "2025-03-05", approved[v - 1], "4101", "收入", $"貸方 {v}", "100.00", 0);
                }
            });
        var path = Path.Combine(host.ProjectsRoot, projectId, "案件記錄.txt");
        var mapping = Entry(Normalize(await File.ReadAllTextAsync(path)), "確認 GL 欄位配對");

        Assert.Contains("日期提醒:      傳票核准日（核准日期）有 2 筆讀不成日期，那一格當成沒有日期\n", mapping, StringComparison.Ordinal);
        Assert.Contains("日期提醒:      傳票核准日（核准日期）有 2 筆年份不在 1900 到 2100 年之間，照來源資料保留\n", mapping, StringComparison.Ordinal);
        Assert.Contains("日期提醒:      傳票核准日（核准日期）有 2 筆日期早於 1900-03-01、底稿寫成文字，照來源資料保留\n", mapping, StringComparison.Ordinal);
    }

    /// <summary>失敗或取消的操作沒有改動案件，所以不寫進案件記錄，只讀取資料的查詢也不寫。</summary>
    [Fact]
    public async Task FailedActionsAndQueries_AreNotRecorded()
    {
        using var host = new HandlerTestHost(userFullName: Operator);
        var projectId = await SetupFourVoucherCaseAsync(host);
        var path = Path.Combine(host.ProjectsRoot, projectId, "案件記錄.txt");
        Assert.True(File.Exists(path), "案件資料夾裡要有案件記錄。");
        var before = await File.ReadAllTextAsync(path);

        await Assert.ThrowsAnyAsync<Exception>(() => host.DispatchAsync("import.gl.fromFile", JsonSerializer.Serialize(new
        {
            filePath = Path.Combine(host.ProjectsRoot, "不存在的檔案.xlsx"),
        })));
        await host.DispatchAsync("query.dataPreview", JsonSerializer.Serialize(new { dataset = "gl" }));

        Assert.Equal(before, await File.ReadAllTextAsync(path));
    }

    /// <summary>
    /// 紀錄檔被其他程式鎖定時，操作仍照常完成。這次的紀錄會先保留，等下次能寫入時再依原本的順序補上。
    /// </summary>
    [Fact]
    public async Task LockedLogFile_DoesNotFailTheAction_AndTheEntryIsWrittenLaterInOrder()
    {
        using var host = new HandlerTestHost(userFullName: Operator);
        var projectId = await SetupFourVoucherCaseAsync(host);
        var path = Path.Combine(host.ProjectsRoot, projectId, "案件記錄.txt");
        Assert.True(File.Exists(path), "案件資料夾裡要有案件記錄。");

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await ImportPbcAsync(host, "tb", new InlineGlWorkbookBuilder()
                .WithColumns("代號", "科目", "變動")
                .AddRow("123", "合成科目", 10));
        }

        await host.DispatchAsync("mapping.commit.tb", JsonSerializer.Serialize(new
        {
            mapping = new { accountNumber = "代號", accountName = "科目", changeAmount = "變動" },
            changeMode = "direct"
        }));
        var text = Normalize(await File.ReadAllTextAsync(path));
        var tb = text.Split("\n\n" + TbHeading)[1];
        Assert.Equal(["匯入 PBC-TB", "確認 TB 欄位配對", "匯入 PBC-TB", "確認 TB 欄位配對"], Titles(tb));
        Assert.Contains("PBC-TB:        2 筆\n    納入 TB:       2 筆", tb);
        Assert.Contains("PBC-TB:        1 筆\n    納入 TB:       1 筆", tb);

        // 支援日誌只記下是哪一份紀錄寫不進去、還有幾筆沒寫，不會記下紀錄內容與路徑。
        var exported = await host.DispatchAsync("support.log.export", JsonSerializer.Serialize(new { projectId }));
        var failures = (await File.ReadAllLinesAsync(exported.GetProperty("filePath").GetString()!))
            .Where(line => line.Contains("\"processing_log.write_failed\"", StringComparison.Ordinal))
            .Select(line => JsonDocument.Parse(line).RootElement.GetProperty("fields").Clone())
            .ToArray();
        var failure = Assert.Single(failures);
        Assert.Equal("case", failure.GetProperty("log_target").GetString());
        Assert.Equal(1, failure.GetProperty("pending_entries").GetInt32());
        Assert.DoesNotContain(projectId, failure.GetRawText(), StringComparison.Ordinal);
    }

    private static async Task<string> SetupFourVoucherCaseAsync(HandlerTestHost host) =>
        await InlineWorkbookProject.SetupAsync(
            host,
            builder =>
            {
                builder.WithColumns(GlHeaders);
                for (var v = 1; v <= 4; v++)
                {
                    var description = v <= 2 ? $"調整 借方 {v}" : $"借方 {v}";
                    builder.AddRow($"JV-{v:0000}", "2025-03-05", "2025-03-06", "1101", "現金", description, "100.00", 1);
                    builder.AddRow($"JV-{v:0000}", "2025-03-05", "2025-03-06", "4101", "收入", $"結轉 貸方 {v}", "100.00", 0);
                }
            },
            validateForDownstream: true);

    private static string[] Titles(string log) =>
        EntryTitle().Matches(log).Select(match => match.Groups["title"].Value).ToArray();

    private static string Entry(string log, string title)
    {
        var heading = Assert.Single(EntryTitle().Matches(log), m => m.Groups["title"].Value == title);
        var body = log[(heading.Index + heading.Length)..];
        var next = heading.NextMatch();
        var entry = next.Success ? body[..(next.Index - heading.Index - heading.Length)] : body;
        Assert.All(entry.Split('\n').Where(line => line.Length > 0), line => Assert.StartsWith("    ", line));
        return entry[4..].Replace("\n    ", "\n", StringComparison.Ordinal);
    }

    private static string Normalize(string text) =>
        SourceFile().Replace(text.ReplaceLineEndings("\n"), "<來源檔>");

    private static object KeywordScenario(string name, string keyword) => new
    {
        name,
        rationale = $"測試 {name}",
        groups = new[]
        {
            new
            {
                join = "AND",
                conditions = new[]
                {
                    new
                    {
                        join = "AND",
                        type = "fieldValue",
                        field = "description",
                        @operator = "contains",
                        values = new[] { keyword },
                    },
                },
            },
        },
    };

    [GeneratedRegex(@"jet-fixture-[0-9a-f]{32}\.xlsx")]
    private static partial Regex SourceFile();

    [GeneratedRegex(@"(?<!\r)\n")]
    private static partial Regex LoneLineFeed();

    [GeneratedRegex(@"(?<=\n)\n■ (?<title>[^\n]+)\n\n(?=    )")]
    private static partial Regex EntryTitle();
}
