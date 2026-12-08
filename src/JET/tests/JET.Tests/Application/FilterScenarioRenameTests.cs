using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using JET.Domain;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 只改已儲存情境的名稱與篩選動機（filter.scenario.rename）。條件沒有改變，所以不重新計算命中，
/// 存好的命中、命中條件與結果過期旗標都照原樣。名稱與動機會印在條件篩選報告與工作底稿上，
/// 所以這個情境的儲存時間會更新，已經產生的報告依版本判斷要重新產生。
/// 合成 GL 固定四列：兩列借方、兩列貸方，借方情境與貸方情境各命中 2 筆。
/// </summary>
public sealed class FilterScenarioRenameTests
{
    private const string ListOutOfDateMessage = "情境清單與已儲存的內容不一致，請重新開啟案件。";
    private static readonly string[] ResultTables = ["filter_hit", "filter_hit_condition", "result_stale_state", "schema_info"];

    private sealed record StoredScenario(int ScenarioId, int Position, string Name, string Rationale, string DefinitionJson, string SavedUtc);

    [Fact]
    public async Task Rename_ChangesOnlyNameAndRationale_KeepsTheHits_AndRefreshesOnlyThatScenarioVersion()
    {
        using var host = new HandlerTestHost();
        var projectId = await PrepareAsync(host);
        await SaveAsync(host, Scenario("情境甲", "debit"));
        var saved = await SaveAsync(host, Scenario("情境乙", "credit"));
        var before = await ReadScenariosAsync(host, projectId);
        var results = await SnapshotAsync(host, projectId);
        var revisionBefore = saved.GetProperty("resultRef").GetProperty("revision").GetString()!;
        Assert.Equal(4, await ScalarAsync(host, projectId, "SELECT COUNT(*) FROM filter_hit;"));

        var response = await RenameAsync(host, 1, "情境甲", "情境甲改名", "改過的合成動機");

        Assert.True(response.GetProperty("ok").GetBoolean());
        Assert.Equal(1, response.GetProperty("position").GetInt32());
        Assert.Equal(2, response.GetProperty("savedCount").GetInt32());
        var scenarios = response.GetProperty("scenarios").EnumerateArray().ToArray();
        Assert.Equal(["情境甲改名", "情境乙"], scenarios.Select(item => item.GetProperty("name").GetString()));
        Assert.Equal("改過的合成動機", scenarios[0].GetProperty("rationale").GetString());
        Assert.Equal("current", response.GetProperty("filterScenarioCheck").GetProperty("status").GetString());
        Assert.False(response.GetProperty("staleState").GetProperty("filter").GetBoolean());

        var after = await ReadScenariosAsync(host, projectId);
        Assert.Equal("情境甲改名", after[0].Name);
        Assert.Equal("改過的合成動機", after[0].Rationale);
        Assert.Equal(before[0].ScenarioId, after[0].ScenarioId);
        var definitionBefore = JsonNode.Parse(before[0].DefinitionJson)!.AsObject();
        var definitionAfter = JsonNode.Parse(after[0].DefinitionJson)!.AsObject();
        Assert.Equal("情境甲改名", definitionAfter["name"]!.GetValue<string>());
        Assert.Equal("改過的合成動機", definitionAfter["rationale"]!.GetValue<string>());
        // 條件、篩選範圍與規則版本一字不改，所以命中不必重算。
        definitionBefore.Remove("name");
        definitionBefore.Remove("rationale");
        definitionAfter.Remove("name");
        definitionAfter.Remove("rationale");
        Assert.Equal(definitionBefore.ToJsonString(), definitionAfter.ToJsonString());
        Assert.NotEqual(before[0].SavedUtc, after[0].SavedUtc);
        Assert.Equal(before[1], after[1]);

        await AssertUnchangedAsync(host, projectId, results);
        var revisionAfter = response.GetProperty("resultRef").GetProperty("revision").GetString()!;
        Assert.Equal(
            string.Join(";", after.Select(row => row.ScenarioId + "@" + row.SavedUtc)),
            revisionAfter);
        // 只有改名的那一個換版本，另一個情境的版本和改名前相同。
        Assert.NotEqual(revisionBefore.Split(';')[0], revisionAfter.Split(';')[0]);
        Assert.Equal(revisionBefore.Split(';')[1], revisionAfter.Split(';')[1]);
    }

    [Fact]
    public async Task BlankNameAndRationale_AreFilledFromTheConditions_AndMarkedAutomatic()
    {
        using var host = new HandlerTestHost();
        var projectId = await PrepareAsync(host);
        var scenario = Scenario("情境甲", "debit");
        scenario["editorOrigins"] = JsonNode.Parse(
            """{"version":2,"nameIsAutomatic":false,"rationaleIsAutomatic":false,"groups":[{"cards":[null]}]}""");
        await SaveAsync(host, scenario);
        await SaveAsync(host, Scenario("情境乙", "credit"));

        var blank = await RenameAsync(host, 1, "情境甲", "  ", "");

        Assert.Equal("僅借方", blank.GetProperty("scenarios")[0].GetProperty("name").GetString());
        Assert.Equal("檢視符合以下條件的分錄：僅借方。", blank.GetProperty("scenarios")[0].GetProperty("rationale").GetString());
        var origins = blank.GetProperty("scenarios")[0].GetProperty("editorOrigins");
        Assert.True(origins.GetProperty("nameIsAutomatic").GetBoolean());
        Assert.True(origins.GetProperty("rationaleIsAutomatic").GetBoolean());
        var stored = await ReadScenariosAsync(host, projectId);
        Assert.Equal("僅借方", stored[0].Name);

        // 只改動機時，名稱沿用原本自動產生的標記，改了的動機則標成使用者寫的。
        var typed = await RenameAsync(host, 1, "僅借方", "僅借方", "使用者寫的合成動機");

        var typedOrigins = typed.GetProperty("scenarios")[0].GetProperty("editorOrigins");
        Assert.True(typedOrigins.GetProperty("nameIsAutomatic").GetBoolean());
        Assert.False(typedOrigins.GetProperty("rationaleIsAutomatic").GetBoolean());
        Assert.Equal("使用者寫的合成動機", typed.GetProperty("scenarios")[0].GetProperty("rationale").GetString());
    }

    [Fact]
    public async Task DuplicateName_TooLongName_AndOutdatedList_AreRejected_AndWriteNothing()
    {
        using var host = new HandlerTestHost();
        var projectId = await PrepareAsync(host);
        await SaveAsync(host, Scenario("情境甲", "debit"));
        await SaveAsync(host, Scenario("情境乙", "credit"));
        var scenarios = await ReadScenariosAsync(host, projectId);
        var results = await SnapshotAsync(host, projectId);

        var duplicate = await Assert.ThrowsAsync<JetActionException>(() => RenameAsync(host, 1, "情境甲", "情境乙", "合成動機"));
        var tooLong = await Assert.ThrowsAsync<JetActionException>(() => RenameAsync(host, 1, "情境甲", new string('名', 401), "合成動機"));
        var outdated = await Assert.ThrowsAsync<JetActionException>(() => RenameAsync(host, 1, "不是這個名稱", "情境丙", "合成動機"));
        var beyond = await Assert.ThrowsAsync<JetActionException>(() => RenameAsync(host, 3, "情境甲", "情境丙", "合成動機"));

        Assert.Equal(JetErrorCodes.InvalidScenario, duplicate.Code);
        Assert.Equal("情境名稱重複：「情境乙」。", duplicate.Message);
        Assert.Equal(JetErrorCodes.InvalidScenario, tooLong.Code);
        Assert.Equal("情境名稱不可超過 400 字", tooLong.Message);
        Assert.Equal(JetErrorCodes.StaleResult, outdated.Code);
        Assert.Equal(ListOutOfDateMessage, outdated.Message);
        Assert.Equal(JetErrorCodes.StaleResult, beyond.Code);
        Assert.Equal(ListOutOfDateMessage, beyond.Message);
        Assert.Equal(scenarios, await ReadScenariosAsync(host, projectId));
        await AssertUnchangedAsync(host, projectId, results);
    }

    [Fact]
    public async Task SameNameAndRationale_WritesNothing_AndKeepsTheVersion()
    {
        using var host = new HandlerTestHost();
        var projectId = await PrepareAsync(host);
        var saved = await SaveAsync(host, Scenario("情境甲", "debit"));
        var scenarios = await ReadScenariosAsync(host, projectId);

        var response = await RenameAsync(host, 1, "情境甲", "情境甲", "情境甲的合成動機");

        Assert.Equal(scenarios, await ReadScenariosAsync(host, projectId));
        Assert.Equal(
            saved.GetProperty("resultRef").GetProperty("revision").GetString(),
            response.GetProperty("resultRef").GetProperty("revision").GetString());
    }

    [Fact]
    public async Task RenameWhileAnotherScenarioNeedsEdit_KeepsTheResultsLocked()
    {
        using var host = new HandlerTestHost();
        var projectId = await PrepareAsync(host);
        await SaveAsync(host, Scenario("情境甲", "debit"));
        await SaveAsync(host, Scenario("情境乙", "credit"));
        // 情境乙仍是目前的規則版本，只是多了一條配對裡沒有的攸關資料元素欄位條件，模擬其他資料改變後不再合格。
        await AddUnknownFieldConditionAsync(host, projectId, 2);

        var response = await RenameAsync(host, 1, "情境甲", "情境甲改名", "改過的合成動機");

        var check = response.GetProperty("filterScenarioCheck");
        Assert.Equal("needsEdit", check.GetProperty("status").GetString());
        Assert.Equal(2, Assert.Single(check.GetProperty("problems").EnumerateArray()).GetProperty("position").GetInt32());
        Assert.Equal(JsonValueKind.Null, response.GetProperty("resultRef").ValueKind);
        Assert.True(response.GetProperty("staleState").GetProperty("filter").GetBoolean());
    }

    [Fact]
    public async Task ExportedCriteriaReport_IsMarkedForRegeneration_AndTheProcessingLogRecordsTheRename()
    {
        using var host = new HandlerTestHost();
        var projectId = await PrepareAsync(host);
        var saved = await SaveAsync(host, Scenario("情境甲", "debit"));
        var loaded = await host.DispatchAsync("project.load", JsonSerializer.Serialize(new { projectId }));
        var validationResultId = loaded.GetProperty("validationResult").GetProperty("resultRef").GetProperty("resultId").GetString();
        var revision = saved.GetProperty("resultRef").GetProperty("revision").GetString();
        await host.DispatchAsync("export.criteriaSelectionReport", JsonSerializer.Serialize(new { validationResultId, revision }));
        Assert.False(CriteriaReport(await host.DispatchAsync("project.load", JsonSerializer.Serialize(new { projectId }))).GetProperty("stale").GetBoolean());

        await RenameAsync(host, 1, "情境甲", "情境甲改名", "改過的合成動機");

        Assert.True(CriteriaReport(await host.DispatchAsync("project.load", JsonSerializer.Serialize(new { projectId }))).GetProperty("stale").GetBoolean());
        var logPath = Path.Combine(host.ProjectsRoot, projectId, $"{projectId}_GL處理紀錄.txt");
        var log = Encoding.UTF8.GetString(await File.ReadAllBytesAsync(logPath)).Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Contains("修改篩選情境名稱與動機", log, StringComparison.Ordinal);
        Assert.Contains("情境 1：情境甲改名\n", log, StringComparison.Ordinal);
        Assert.Contains("原本的名稱：情境甲\n", log, StringComparison.Ordinal);
        Assert.Contains("篩選動機：改過的合成動機\n", log, StringComparison.Ordinal);
    }

    // ── 佈置 ────────────────────────────────────────────────────────────────────

    /// <summary>合成 GL 有兩張傳票，各一借一貸，共四列。TB、配對與驗證都已做完，每個測試複製一份範本再開啟。</summary>
    private static async Task<string> PrepareAsync(HandlerTestHost host)
    {
        var copied = await CaseTemplates.CopyIntoAsync(host, "filter-rename:sqlite", async templateHost =>
        {
            var id = await InlineWorkbookProject.SetupAsync(templateHost, builder => builder
                .WithColumns("傳票號碼", "傳票日期", "核准日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標")
                .AddRow("V1", "2025-06-01", "2025-06-02", "1000", "合成資產", "synthetic", 10, 1)
                .AddRow("V1", "2025-06-01", "2025-06-02", "4000", "合成收入", "synthetic", 10, 0)
                .AddRow("V2", "2025-07-01", "2025-07-02", "1100", "合成現金", "synthetic", 25, 1)
                .AddRow("V2", "2025-07-01", "2025-07-02", "4100", "合成其他收入", "synthetic", 25, 0),
                databaseProvider: "sqlite", validateForDownstream: true);
            return (id, (object?)null);
        });
        return copied.ProjectId;
    }

    private static JsonObject Scenario(string name, string drCr) => new()
    {
        ["name"] = name,
        ["rationale"] = name + "的合成動機",
        ["groups"] = new JsonArray(new JsonObject
        {
            ["join"] = "AND",
            ["conditions"] = new JsonArray(new JsonObject { ["join"] = "AND", ["type"] = "drCrOnly", ["drCr"] = drCr })
        })
    };

    private static Task<JsonElement> SaveAsync(HandlerTestHost host, JsonNode scenario) =>
        host.DispatchAsync("filter.scenario.save", new JsonObject
        {
            ["populationScope"] = "auditPeriod",
            ["position"] = null,
            ["expectedName"] = null,
            ["scenario"] = scenario
        }.ToJsonString());

    private static Task<JsonElement> RenameAsync(HandlerTestHost host, int position, string expectedName, string name, string rationale) =>
        host.DispatchAsync("filter.scenario.rename", new JsonObject
        {
            ["populationScope"] = "auditPeriod",
            ["position"] = position,
            ["expectedName"] = expectedName,
            ["name"] = name,
            ["rationale"] = rationale
        }.ToJsonString());

    private static JsonElement CriteriaReport(JsonElement loaded) =>
        loaded.GetProperty("reports").EnumerateArray()
            .Single(item => item.GetProperty("kind").GetString() == "criteriaSelectionReport");

    // ── 資料庫讀取 ──────────────────────────────────────────────────────────────

    private static Task<long> ScalarAsync(HandlerTestHost host, string projectId, string sql) =>
        WriteFailureRollbackTests.ScalarAsync(host, projectId, "sqlite", sql);

    /// <summary>命中、命中條件、結果過期旗標與資料版本各自整表排序後的快照，用來斷言改名沒有動到結果。</summary>
    private static async Task<Dictionary<string, string[]>> SnapshotAsync(HandlerTestHost host, string projectId)
    {
        var tables = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var table in ResultTables)
        {
            tables[table] = await UsageScenarioMutationRollbackTests.ReadTableAsync(host, projectId, "sqlite", table);
        }

        return tables;
    }

    private static async Task AssertUnchangedAsync(HandlerTestHost host, string projectId, Dictionary<string, string[]> before)
    {
        var after = await SnapshotAsync(host, projectId);
        foreach (var table in ResultTables)
        {
            Assert.Equal(before[table], after[table]);
        }
    }

    private static async Task<IReadOnlyList<StoredScenario>> ReadScenariosAsync(HandlerTestHost host, string projectId)
    {
        ILocalProjectDatabase database = new SqliteProjectDatabase(new JetProjectFolder(host.ProjectsRoot));
        await using var connection = database.CreateConnection(projectId);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT scenario_id, position, name, rationale, definition_json, saved_utc FROM filter_scenario ORDER BY position;";
        var rows = new List<StoredScenario>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new StoredScenario(
                Convert.ToInt32(reader.GetValue(0)),
                Convert.ToInt32(reader.GetValue(1)),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5)));
        }

        return rows;
    }

    /// <summary>直接改資料庫裡的情境定義，在第 1 組最前面插一條配對裡沒有的攸關資料元素欄位條件，規則版本與儲存時間維持原樣。</summary>
    private static async Task AddUnknownFieldConditionAsync(HandlerTestHost host, string projectId, int position)
    {
        var stored = (await ReadScenariosAsync(host, projectId)).Single(item => item.Position == position);
        var definition = JsonNode.Parse(stored.DefinitionJson)!.AsObject();
        definition["groups"]![0]!["conditions"]!.AsArray().Insert(0, JsonNode.Parse(
            """{"join":"AND","type":"fieldValue","fieldId":"rde.aaaa0000aaaa0000aaaa0000aaaa0000","operator":"isBlank"}"""));
        ILocalProjectDatabase database = new SqliteProjectDatabase(new JetProjectFolder(host.ProjectsRoot));
        await using var connection = database.CreateConnection(projectId);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE filter_scenario SET definition_json = @definition WHERE position = @position;";
        command.AddWithValue("@definition", definition.ToJsonString());
        command.AddWithValue("@position", (long)position);
        await command.ExecuteNonQueryAsync();
    }
}
