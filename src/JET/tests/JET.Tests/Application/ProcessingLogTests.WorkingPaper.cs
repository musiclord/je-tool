using System.Text.Json;
using System.Text.Json.Nodes;
using JET.Domain;
using JET.Tests.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

public sealed partial class ProcessingLogTests
{
    [Fact]
    public async Task WorkingPaper_VersionAndFileNameAreRecordedOnlyAfterPublication()
    {
        using var host = new HandlerTestHost(userFullName: Operator);
        var id = await SetupFourVoucherCaseAsync(host);
        var directory = Path.Combine(host.ProjectsRoot, id);
        var path = Path.Combine(directory, "案件記錄.txt");
        Assert.Equal(["案件記錄.txt"], Directory.GetFiles(directory, "*.txt").Select(Path.GetFileName));
        var before = await File.ReadAllTextAsync(path);
        Assert.Contains("匯入 PBC-GL", before);
        Assert.Contains("匯入 PBC-TB", before);
        Assert.DoesNotContain("匯出版本", before);
        await Assert.ThrowsAnyAsync<Exception>(() => host.DispatchAsync("export.workingPaperStream",
            JsonSerializer.Serialize(new { validationResultId = "unknown", scenarioPositions = Array.Empty<int>() })));
        Assert.Equal(before, await File.ReadAllTextAsync(path));

        var paper = await ExportPaperAsync(host, id);
        var name = paper.GetProperty("fileName").GetString()!;
        Assert.True(File.Exists(Path.Combine(directory, name)));
        var text = await File.ReadAllTextAsync(path);
        var version = typeof(SupportBuildInfo).Assembly.GetName().Version!.ToString();
        Assert.StartsWith($"匯出版本:      JET {version}\r\n工作底稿:      {name}\r\n", text);
        Assert.Contains($"案件名稱:      {id}", text);
        Assert.Contains("案件編號:      INLINE-2025-001", text);
        Assert.Contains($"匯出人員:      {Operator}", text);
        Assert.Contains($"匯出日期:      {paper.GetProperty("generatedUtc").GetDateTimeOffset().ToLocalTime():yyyy-MM-dd}", text);
        Assert.Contains(before, text);
        Assert.DoesNotContain("底稿內容", text);
        Assert.DoesNotContain("各工作表的資料列數", text);
        Assert.DoesNotContain(directory, text);
        var saved = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Path.Combine(directory, "reports.json")));
        var entry = Assert.Single(saved.EnumerateArray(), e => e.GetProperty("relativeFileName").GetString() == name);
        Assert.Equal(version, entry.GetProperty("workingPaperExport").GetProperty("appVersion").GetString());
    }

    [Fact]
    public async Task LockedRecord_ReopenAndExport_PreservesEachPapersOwnVersionAndOperator()
    {
        using var root = new TempProjectRoot();
        string id;
        string path;
        string firstName;
        using (var first = new HandlerTestHost(projectsRootPath: root.Path, userFullName: "先前人員"))
        {
            id = await SetupFourVoucherCaseAsync(first);
            path = Path.Combine(root.Path, id, "案件記錄.txt");
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                firstName = (await ExportPaperAsync(first, id)).GetProperty("fileName").GetString()!;
            }

            await first.DispatchAsync("project.releaseLock");
        }

        Assert.DoesNotContain(firstName, await File.ReadAllTextAsync(path));
        var manifest = Path.Combine(root.Path, id, "reports.json");
        var saved = JsonNode.Parse(await File.ReadAllTextAsync(manifest))!.AsArray();
        var earlier = saved.Single(e => e!["relativeFileName"]!.GetValue<string>() == firstName)!;
        earlier["workingPaperExport"]!["appVersion"] = "0.9.4.2";
        earlier["workingPaperExport"]!["projectCode"] = "EARLIER";
        await File.WriteAllTextAsync(manifest, saved.ToJsonString());

        using var second = new HandlerTestHost(projectsRootPath: root.Path, userFullName: "本次人員");
        await second.DispatchAsync("project.load", JsonSerializer.Serialize(new { projectId = id }));
        var restored = await File.ReadAllTextAsync(path);
        Assert.StartsWith($"匯出版本:      JET 0.9.4.2\r\n工作底稿:      {firstName}\r\n", restored);
        Assert.Contains("匯出人員:      先前人員", restored);
        Assert.Contains("案件編號:      EARLIER", restored);
        Assert.DoesNotContain("本次人員", restored);
        var next = (await ExportPaperAsync(second, id)).GetProperty("fileName").GetString()!;
        Assert.NotEqual(firstName, next);
        var combined = await File.ReadAllTextAsync(path);
        Assert.StartsWith($"匯出版本:      JET {typeof(SupportBuildInfo).Assembly.GetName().Version}\r\n工作底稿:      {next}\r\n", combined);
        Assert.Contains("匯出人員:      本次人員", combined);
        Assert.Contains(restored, combined);
        Assert.Equal(2, combined.Split("匯出版本:      ").Length - 1);
        await second.DispatchAsync("project.load", JsonSerializer.Serialize(new { projectId = id }));
        Assert.Equal(combined, await File.ReadAllTextAsync(path));
        var reloaded = JsonNode.Parse(await File.ReadAllTextAsync(manifest))!.AsArray();
        Assert.Equal("0.9.4.2", reloaded.Single(e => e!["relativeFileName"]!.GetValue<string>() == firstName)!
            ["workingPaperExport"]!["appVersion"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("match", "JET 0.8.3.5")]
    [InlineData("otherProcess", "未記錄")]
    [InlineData("otherReport", "未記錄")]
    [InlineData("failed", "未記錄")]
    [InlineData("conflict", "未記錄")]
    public async Task EarlierPaper_OnlyUsesAnUnambiguousSuccessfulExportFromTheSameProcess(string evidence, string expected)
    {
        using var root = new TempProjectRoot();
        string id;
        JsonElement paper;
        using (var first = new HandlerTestHost(projectsRootPath: root.Path, userFullName: Operator))
        {
            id = await SetupFourVoucherCaseAsync(first);
            paper = await ExportPaperAsync(first, id);
            await first.DispatchAsync("project.releaseLock");
        }

        var dir = Path.Combine(root.Path, id);
        var manifest = Path.Combine(dir, "reports.json");
        var saved = JsonNode.Parse(await File.ReadAllTextAsync(manifest))!.AsArray();
        var name = paper.GetProperty("fileName").GetString()!;
        saved.Single(e => e!["relativeFileName"]!.GetValue<string>() == name)!.AsObject().Remove("workingPaperExport");
        await File.WriteAllTextAsync(manifest, saved.ToJsonString());
        var path = Path.Combine(dir, "案件記錄.txt");
        File.Move(path, Path.Combine(dir, $"{id}_GL處理紀錄.txt"));
        var history = Path.Combine(dir, "support-log", "events.ndjson");
        var lines = (await File.ReadAllLinesAsync(history)).Select(line => JsonNode.Parse(line)!).ToList();
        var success = lines.Single(e => e["eventName"]!.GetValue<string>() == "action.end"
            && e["fields"]!["action"]!.GetValue<string>() == "export.workingPaperStream");
        var process = lines.Single(e => e["eventName"]!.GetValue<string>() == "support.history_process"
            && e["processInstance"]!.GetValue<string>() == success["processInstance"]!.GetValue<string>());
        process["fields"]!["app_version"] = "0.8.3.5";
        if (evidence == "otherProcess") success["processInstance"] = "different";
        if (evidence == "otherReport") success["fields"]!["result_refs"] = $"publishedReport.reportId={paper.GetProperty("reportId").GetString()}0";
        if (evidence == "failed") success["fields"]!["result_status"] = "error";
        if (evidence == "conflict")
        {
            var conflict = process.DeepClone();
            conflict["fields"]!["app_version"] = "0.8.3.6";
            lines.Add(conflict);
        }

        await File.WriteAllLinesAsync(history, lines.Select(e => e.ToJsonString()));
        using var second = new HandlerTestHost(projectsRootPath: root.Path, userFullName: "重開人員");
        await second.DispatchAsync("project.load", JsonSerializer.Serialize(new { projectId = id }));
        var text = await File.ReadAllTextAsync(path);
        Assert.StartsWith($"匯出版本:      {expected}\r\n工作底稿:      {name}\r\n", text);
        Assert.DoesNotContain("重開人員", text);
        Assert.True(File.Exists(Path.Combine(dir, $"{id}_GL處理紀錄.txt")));
    }

    [Fact]
    public async Task CaseRecord_Format_SeparatesPaperFieldsAndSteps()
    {
        using var host = new HandlerTestHost(userFullName: Operator);
        var id = await SetupFourVoucherCaseAsync(host);
        var paper = await ExportPaperAsync(host, id);
        var path = Path.Combine(host.ProjectsRoot, id, "案件記錄.txt");
        var text = (await File.ReadAllTextAsync(path)).ReplaceLineEndings("\n");
        var header = text[..text.IndexOf(SectionRule, StringComparison.Ordinal)];
        var lines = header.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(["匯出版本", "工作底稿", "案件名稱", "案件編號", "匯出人員", "匯出日期"],
            lines.Select(line => line.Split(':', 2)[0]).ToArray());
        Assert.All(lines, line => Assert.Matches(@"^[^:]+: {6}\S", line));
        Assert.Equal("工作底稿:      " + paper.GetProperty("fileName").GetString(), lines[1]);
        Assert.Equal("案件名稱:      " + id, lines[2]);
        Assert.Equal("匯出人員:      " + Operator, lines[4]);
        Assert.DoesNotContain('\t', text);
        foreach (var kind in new[] { "GL", "TB" })
        {
            Assert.Contains($"\n\n■ 匯入 PBC-{kind}\n\n    匯入方式:      取代原有資料\n", text);
            Assert.Contains($"\n\n■ 確認 {kind} 欄位配對\n\n", text);
        }
        Assert.Equal(2, text.Split("\n    欄位轉換（以 SQL 表示）:\n        SELECT ").Length - 1);
        Assert.Contains("\n    納入 GL 的條件:\n        WHERE ", text);
    }

    [Fact]
    public async Task CaseRecord_Layout_OnlyGlAndTbHaveSectionLinesAfterTwoExports()
    {
        using var host = new HandlerTestHost(userFullName: Operator);
        var id = await SetupFourVoucherCaseAsync(host);
        var first = await ExportPaperAsync(host, id);
        var next = await ExportPaperAsync(host, id);
        var path = Path.Combine(host.ProjectsRoot, id, "案件記錄.txt");
        var before = await File.ReadAllBytesAsync(path);
        await host.DispatchAsync("import.holiday", JsonSerializer.Serialize(new { dates = new[] { "2025-02-28" } }));
        var text = (await File.ReadAllTextAsync(Path.Combine(host.ProjectsRoot, id, "案件記錄.txt"))).ReplaceLineEndings("\n");

        const string rule = "========================================";
        Assert.Equal(4, text.Split('\n').Count(line => line == rule));
        Assert.Contains($"\n\n\n{rule}\n  GL 處理記錄\n{rule}\n\n處理日期:      ", text);
        Assert.Contains($"\n\n\n{rule}\n  TB 處理記錄\n{rule}\n\n處理日期:      ", text);
        Assert.DoesNotContain("匯入 PBC-GL  --", text);
        Assert.Contains("\n■ 匯入 PBC-GL\n\n    匯入方式:      取代原有資料\n", text);
        Assert.Contains("\n■ 匯入 PBC-TB\n\n    匯入方式:      取代原有資料\n", text);
        Assert.DoesNotContain("匯入國定假日", text);
        Assert.Equal(before, await File.ReadAllBytesAsync(path));
        var headers = text[..text.IndexOf(rule, StringComparison.Ordinal)];
        Assert.Equal(2, headers.Split("匯出版本:      ").Length - 1);
        Assert.Equal(1, headers.Split("\n\n--------------------------\n\n").Length - 1);
        Assert.Contains("工作底稿:      " + next.GetProperty("fileName").GetString(), headers.Split("--------------------------")[0]);
        Assert.Contains("工作底稿:      " + first.GetProperty("fileName").GetString(), headers.Split("--------------------------")[1]);
    }

    [Fact]
    public async Task CaseRecord_SavedSqlAndLiteralTextStayOnTheFilterScreen()
    {
        using var host = new HandlerTestHost(userFullName: Operator);
        var id = await SetupFourVoucherCaseAsync(host);
        var path = Path.Combine(host.ProjectsRoot, id, "案件記錄.txt");
        var before = await File.ReadAllBytesAsync(path);
        const string keyword = "調整\n\n-- 這是摘要的一部分";
        var saved = await host.DispatchAsync("filter.scenario.save", JsonSerializer.Serialize(new
        {
            populationScope = "auditPeriod",
            scenario = KeywordScenario("月底調整", keyword)
        }));
        var screen = await ReadFilterPageAsync(host, saved, 1);
        var sql = screen.GetProperty("conditionSql").GetString()!.ReplaceLineEndings("\n");
        Assert.Contains("FROM gl", sql);
        Assert.Contains(keyword, sql);
        Assert.Contains("-- gl：", sql);
        Assert.Equal(before, await File.ReadAllBytesAsync(path));
        var text = await File.ReadAllTextAsync(path);
        Assert.DoesNotContain("篩選情境與資料庫條件式", text);
        Assert.DoesNotContain("資料庫條件式說明", text);
        Assert.DoesNotContain("見檔尾", text);
        Assert.DoesNotContain("-- gl：", text);
        Assert.DoesNotContain("月底調整", text);
        Assert.DoesNotContain("FROM gl", text);
        Assert.DoesNotContain("這是摘要的一部分", text);
    }

    [Fact]
    public async Task CaseRecord_Recheck_LeavesBothPbcSectionsUnchanged()
    {
        using var host = new HandlerTestHost(userFullName: Operator);
        var id = await SetupFourVoucherCaseAsync(host);
        var path = Path.Combine(host.ProjectsRoot, id, "案件記錄.txt");
        var before = await File.ReadAllBytesAsync(path);
        var saved = await host.DispatchAsync("filter.scenario.save", JsonSerializer.Serialize(new
        {
            populationScope = "auditPeriod",
            scenario = KeywordScenario("摘要調整", "調整")
        }));
        await CheckResultAsync(saved);
        var rechecked = await host.DispatchAsync("filter.scenario.recheck", JsonSerializer.Serialize(new { populationScope = "auditPeriod" }));
        await CheckResultAsync(rechecked);

        async Task CheckResultAsync(JsonElement result)
        {
            var screen = await ReadFilterPageAsync(host, result, 1);
            Assert.Contains("調整", screen.GetProperty("conditionSql").GetString());
            Assert.Equal(2, screen.GetProperty("voucherCount").GetInt32());
            Assert.Equal(2, screen.GetProperty("summaryRowCount").GetInt32());
            Assert.Equal(before, await File.ReadAllBytesAsync(path));
        }
    }

    private static Task<JsonElement> ReadFilterPageAsync(HandlerTestHost host, JsonElement saved, int position)
        => host.DispatchAsync("query.filterVoucherPage", JsonSerializer.Serialize(new
        {
            scenarioPosition = position,
            scenarioRevision = saved.GetProperty("resultRef").GetProperty("revision").GetString(),
            populationScope = "auditPeriod",
            pageSize = 1
        }));

    [Fact]
    public async Task CaseRecord_SavedTogether_LeavesSqlAndNotesOnScreenOnly()
    {
        using var host = new HandlerTestHost(userFullName: Operator);
        var id = await SetupFourVoucherCaseAsync(host);
        var file = Path.Combine(host.ProjectsRoot, id, "案件記錄.txt");
        var before = await File.ReadAllBytesAsync(file);
        var saved = await host.DispatchAsync("filter.commit", JsonSerializer.Serialize(new
        {
            populationScope = "auditPeriod",
            scenarios = new[] { KeywordScenario("摘要調整", "調整"), KeywordScenario("摘要結轉", "結轉") }
        }));
        var sql = new List<string>();
        var notes = new HashSet<string>();
        for (var i = 1; i <= 2; i++)
        {
            var screen = await ReadFilterPageAsync(host, saved, i);
            var rendered = screen.GetProperty("conditionSql").GetString()!.ReplaceLineEndings("\n");
            var parts = rendered.Split("\n\n-- ", 2);
            sql.Add(parts[0]);
            notes.UnionWith(("-- " + parts[1]).Split('\n'));
        }

        Assert.Equal(before, await File.ReadAllBytesAsync(file));
        var result = (await File.ReadAllTextAsync(file)).ReplaceLineEndings("\n");
        Assert.DoesNotContain("FROM gl", result);
        Assert.NotEqual(sql[0], sql[1]);
        Assert.All(sql, statement => Assert.DoesNotContain(statement, result, StringComparison.Ordinal));
        Assert.NotEmpty(notes);
        Assert.All(notes, note => Assert.DoesNotContain(note, result, StringComparison.Ordinal));
        Assert.DoesNotContain("資料庫條件式說明", result);
        Assert.DoesNotContain("篩選情境與資料庫條件式", result);
    }

    [Fact]
    public async Task CaseRecord_SeparatorInRationaleDoesNotInterruptLaterExports()
    {
        using var host = new HandlerTestHost(userFullName: Operator);
        var id = await SetupFourVoucherCaseAsync(host);
        var path = Path.Combine(host.ProjectsRoot, id, "案件記錄.txt");
        var before = await File.ReadAllTextAsync(path);
        var scenario = JsonSerializer.SerializeToNode(KeywordScenario("調整", "調整"))!;
        scenario["rationale"] = "期末調整\n====\n查核原因";
        var saved = await host.DispatchAsync("filter.scenario.save", JsonSerializer.Serialize(new
        {
            populationScope = "auditPeriod",
            scenario
        }));

        Assert.Equal(before, await File.ReadAllTextAsync(path));
        var paper = await ExportPaperAsync(host, id, saved.GetProperty("resultRef").GetProperty("revision").GetString());
        var combined = await File.ReadAllTextAsync(path);
        Assert.Contains($"工作底稿:      {paper.GetProperty("fileName").GetString()}", combined);
        Assert.Contains(before, combined);
        await host.DispatchAsync("import.holiday", JsonSerializer.Serialize(new { dates = new[] { "2025-02-28" } }));
        var updated = await File.ReadAllTextAsync(path);
        Assert.Equal(combined, updated);
        Assert.DoesNotContain("2025-02-28", updated);
        Assert.DoesNotContain("期末調整\r\n====\r\n查核原因", updated);
    }

    [Fact]
    public async Task CaseRecord_NewCaseWithReusedNameDoesNotReceivePreviousPendingSteps()
    {
        using var host = new HandlerTestHost(userFullName: Operator);
        const string name = "重建的合成案件";
        var id = await SupportCaseHistoryTests.CreateAsync(host, "sqlite", name, "first");
        var path = Path.Combine(host.ProjectsRoot, id, "案件記錄.txt");
        await ImportPbcAsync(host, "tb", new InlineGlWorkbookBuilder().WithColumns("科目").AddRow("甲"));
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await ImportPbcAsync(host, "gl", new InlineGlWorkbookBuilder().WithColumns("傳票").AddRow("A"));
        }

        await host.DispatchAsync("project.releaseLock");
        await host.DispatchAsync("project.delete", JsonSerializer.Serialize(new { projectId = id }));
        Assert.Equal(id, await SupportCaseHistoryTests.CreateAsync(host, "sqlite", name, "second"));
        Assert.False(File.Exists(path));
        await ImportPbcAsync(host, "tb", new InlineGlWorkbookBuilder().WithColumns("科目").AddRow("乙"));
        var text = await File.ReadAllTextAsync(path);
        Assert.DoesNotContain("PBC-GL", text);
        Assert.Equal(["匯入 PBC-TB"], Titles(Normalize(text)));
    }

    [Fact]
    public async Task CaseRecord_WithoutTbComparison_LeavesTheReasonOnTheValidationScreen()
    {
        using var host = new HandlerTestHost(userFullName: Operator);
        var context = await DemoProjectPipeline.SetupAsync(host, commitTb: false, fromScratch: true);
        var path = Path.Combine(host.ProjectsRoot, context.ProjectId, "案件記錄.txt");
        var before = await File.ReadAllBytesAsync(path);
        var data = await host.DispatchAsync("validate.run");
        var reason = data.GetProperty("completenessTest").GetProperty("naReason").GetString();
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.Equal(before, await File.ReadAllBytesAsync(path));
        var text = await File.ReadAllTextAsync(path);
        Assert.DoesNotContain(reason, text);
        Assert.DoesNotContain("差異科目      0 個", text);
        Assert.DoesNotContain("差異科目 0 個", text);
        Assert.DoesNotContain("tb_s <> gl_s", text);
    }

    private static async Task<JsonElement> ExportPaperAsync(HandlerTestHost host, string id, string? scenarioRevision = null)
    {
        var loaded = await host.DispatchAsync("project.load", JsonSerializer.Serialize(new { projectId = id }));
        var validationResultId = loaded.GetProperty("validationResult").GetProperty("resultRef").GetProperty("resultId").GetString();
        var result = await host.DispatchAsync("export.workingPaperStream",
            JsonSerializer.Serialize(new { validationResultId, scenarioRevision, scenarioPositions = Array.Empty<int>() }));
        return result.GetProperty("publishedReport");
    }
}
