using System.Text.Json;
using JET.Application;
using JET.AuditCore;
using JET.Domain;
using JET.Infrastructure;
using JET.Tests.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

public sealed class ProjectHandlersTests
{
    private const string CreatePayload =
        """
        {
          "projectCode": "ENG-2024-001",
          "clientName": "範例股份有限公司",
          "operatorId": "auditor01",
          "periodStart": "2024-01-01",
          "periodEnd": "2024-12-31",
          "prepStartDate": "2024-12-31"
        }
        """;

    [Fact]
    public async Task Create_WritesFolderJsonDbAndReturnsProjectId()
    {
        using var host = new HandlerTestHost();

        var data = await host.DispatchAsync("project.create", CreatePayload);

        Assert.True(data.GetProperty("ok").GetBoolean());
        var projectId = data.GetProperty("projectId").GetString();
        Assert.NotNull(projectId);
        Assert.Matches("^[0-9a-f]{32}$", projectId);

        var projectDir = Path.Combine(host.ProjectsRoot, projectId);
        Assert.True(File.Exists(Path.Combine(projectDir, "project.json")));
        Assert.True(File.Exists(Path.Combine(projectDir, "jet.db")));

        // 建立案件後 session 已經設定好，不必先 load 就能使用 dev.db.overview。
        var overview = await host.DispatchAsync("dev.db.overview");
        Assert.True(overview.GetProperty("tables").GetArrayLength() >= 7);
    }

    /// <summary>
    /// 每個案件各自的 INF 抽樣種子在建立案件時隨機產生一次，寫進 project.json 的 sampleSeed，
    /// 值落在 [1, 2147483646]，避開 0 與 SQL 模數 2147483647 的倍數，同時寫入
    /// 目前的 sampleSeedVersion。缺少版本的 project.json 在讀取時就會被拒絕。
    /// 這裡直接讀 project.json 的原始 JSON 來斷言，不依賴 ProjectDocument 型別。
    /// </summary>
    [Fact]
    public async Task Create_PersistsSampleSeedWithinRange()
    {
        using var host = new HandlerTestHost();

        var created = await host.DispatchAsync("project.create", CreatePayload);
        var projectId = created.GetProperty("projectId").GetString()!;

        var json = await File.ReadAllTextAsync(
            Path.Combine(host.ProjectsRoot, projectId, "project.json"));
        using var doc = JsonDocument.Parse(json);

        Assert.True(doc.RootElement.TryGetProperty("sampleSeed", out var seed),
            "project.json 應含 sampleSeed 欄位");
        Assert.Equal(JsonValueKind.Number, seed.ValueKind);
        var value = seed.GetInt64();
        Assert.InRange(value, 1L, ProjectDocument.SampleSeedExclusiveUpperBound - 1);
        Assert.Equal(
            JetAuditProgram.CurrentInfSamplingAlgorithmVersion,
            doc.RootElement.GetProperty("sampleSeedVersion").GetInt32());
    }

    /// <summary>兩次獨立建立案件的種子不同，表示每次建立案件都重新隨機產生，沒有共用一個全域常數。兩個種子剛好相同的機率極小，可以接受，遇到時重跑就會通過。</summary>
    [Fact]
    public async Task Create_TwoProjects_HaveDistinctSampleSeeds()
    {
        using var host = new HandlerTestHost();

        var a = (await host.DispatchAsync("project.create", CreatePayload)).GetProperty("projectId").GetString()!;
        var b = (await host.DispatchAsync(
            "project.create", CreatePayload.Replace("ENG-2024-001", "ENG-2024-002"))).GetProperty("projectId").GetString()!;

        var seedA = ReadSampleSeed(host.ProjectsRoot, a);
        var seedB = ReadSampleSeed(host.ProjectsRoot, b);
        Assert.NotEqual(seedA, seedB);
    }

    private static long ReadSampleSeed(string projectsRoot, string projectId)
    {
        using var doc = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(projectsRoot, projectId, "project.json")));
        return doc.RootElement.GetProperty("sampleSeed").GetInt64();
    }

    [Fact]
    public async Task Create_MissingOptionalClientName_Succeeds()
    {
        using var host = new HandlerTestHost();

        var created = await host.DispatchAsync(
            "project.create",
            """{ "projectCode": "X", "periodStart": "2024-01-01", "periodEnd": "2024-12-31" }""");

        Assert.True(created.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Create_BadDateFormat_ThrowsInvalidPayload()
    {
        using var host = new HandlerTestHost();

        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync(
                "project.create",
                """
                { "projectCode": "X", "clientName": "E", "operatorId": "op",
                  "periodStart": "2024/01/01", "periodEnd": "2024-12-31" }
                """));

        Assert.Equal(JetErrorCodes.InvalidPayload, ex.Code);
        // 畫面的日期欄只送得出 yyyy-MM-dd，格式不對一定是程式送錯資料，所以訊息用非預期錯誤那一句，
        // 不讓使用者看到系統內部的用詞。這裡比對整句訊息，並核對支援日誌記下的檢查代號。
        Assert.Equal(JetPayloadRejection.UnexpectedErrorMessage, ex.Message);
        Assert.Equal("payload_date_invalid", JetPayloadRejection.CheckOf(ex));
        Assert.Null(ex.Field);
    }

    // ---- 案件名稱（projectName）會成為 projectId 與資料夾名稱。這個欄位可以不填，沒填時改用 GUID ----

    private const string CreateWithProjectName =
        """
        {
          "projectName": "2025年度甲公司查核",
          "projectCode": "ENG-2024-001",
          "clientName": "範例股份有限公司",
          "operatorId": "auditor01",
          "periodStart": "2024-01-01",
          "periodEnd": "2024-12-31"
        }
        """;

    [Fact]
    public async Task Create_WithProjectName_UsesItAsProjectIdAndFolderName()
    {
        using var host = new HandlerTestHost();

        var data = await host.DispatchAsync("project.create", CreateWithProjectName);

        Assert.Equal("2025年度甲公司查核", data.GetProperty("projectId").GetString());
        Assert.True(File.Exists(
            Path.Combine(host.ProjectsRoot, "2025年度甲公司查核", "project.json")));
    }

    [Fact]
    public async Task Create_WithoutProjectName_FallsBackToGuidProjectId()
    {
        using var host = new HandlerTestHost();

        var data = await host.DispatchAsync("project.create", CreatePayload);

        Assert.Matches("^[0-9a-f]{32}$", data.GetProperty("projectId").GetString());
    }

    [Fact]
    public async Task Create_WithIllegalProjectName_ThrowsInvalidPayload()
    {
        using var host = new HandlerTestHost();

        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync(
                "project.create", CreateWithProjectName.Replace("2025年度甲公司查核", "壞/名稱")));

        Assert.Equal(JetErrorCodes.InvalidPayload, ex.Code);
        Assert.Equal(JetErrorFields.ProjectName, ex.Field);
    }

    [Fact]
    public async Task Create_DuplicateProjectName_ThrowsInvalidPayload()
    {
        using var host = new HandlerTestHost();

        await host.DispatchAsync("project.create", CreateWithProjectName);
        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync("project.create", CreateWithProjectName));

        Assert.Equal(JetErrorCodes.InvalidPayload, ex.Code);
        Assert.Contains("已存在", ex.Message);
        Assert.Equal(JetErrorFields.ProjectName, ex.Field);
    }

    [Fact]
    public async Task List_ReturnsCreatedProjectsNewestFirst()
    {
        using var host = new HandlerTestHost();

        await host.DispatchAsync("project.create", CreatePayload);
        await host.DispatchAsync(
            "project.create",
            CreatePayload.Replace("ENG-2024-001", "ENG-2024-002"));

        var data = await host.DispatchAsync("project.listLocal");
        var projects = data.GetProperty("projects");

        Assert.Equal(2, projects.GetArrayLength());
        Assert.Equal("ENG-2024-002", projects[0].GetProperty("projectCode").GetString());
    }

    [Fact]
    public async Task Create_RecordsSqliteDatabaseProvider()
    {
        using var host = new HandlerTestHost();

        var created = await host.DispatchAsync("project.create", CreatePayload);
        var projectId = created.GetProperty("projectId").GetString()!;

        var loaded = await host.DispatchAsync("project.load", $$"""{ "projectId": "{{projectId}}" }""");

        // 本地案件的資料庫 provider 固定是 sqlite。
        Assert.Equal("sqlite", loaded.GetProperty("project").GetProperty("databaseProvider").GetString());
    }

    [Fact]
    public async Task Load_LegacyProjectJsonWithoutProvider_RejectsAsOldProject()
    {
        using var host = new HandlerTestHost();

        // project.json 沒有 databaseProvider 欄位時要明確拒絕開啟，不能自己當成 sqlite。
        var projectId = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        var projectDir = Path.Combine(host.ProjectsRoot, projectId);
        Directory.CreateDirectory(projectDir);
        await File.WriteAllTextAsync(Path.Combine(projectDir, "project.json"), $$"""
            {
              "projectId": "{{projectId}}",
              "projectCode": "LEGACY-001",
              "clientName": "舊版專案",
              "operatorId": "op",
              "periodStart": "2025-01-01",
              "periodEnd": "2025-12-31",
              "lastAccountingPeriodDate": null,
              "moneyScale": 10000,
              "roundingMode": "AwayFromZero",
              "createdUtc": "2026-06-01T00:00:00+00:00",
              "currentStep": 1,
              "schemaVersion": 1
            }
            """);

        var exception = await Assert.ThrowsAsync<JetActionException>(() =>
            host.DispatchAsync("project.load", $$"""{ "projectId": "{{projectId}}" }"""));

        Assert.Equal(JetErrorCodes.InvalidProjectSchema, exception.Code);
        // 訊息不寫出檔名，也不寫缺了哪個設定。
        // 是否為較早版本 JET 建立的案件，由設定檔版本判斷（這裡是第 1 版），訊息請使用者刪除後重建。
        Assert.Equal(
            $"案件「{projectId}」是較早版本的 JET 建立的，目前版本無法開啟，請刪除後重新建立案件並匯入資料。",
            exception.Message);
    }

    [Fact]
    public async Task Load_UnknownOrTraversalId_ThrowsProjectNotFound()
    {
        using var host = new HandlerTestHost();

        var unknown = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync("project.load", $$"""{ "projectId": "{{new string('0', 32)}}" }"""));
        Assert.Equal(JetErrorCodes.ProjectNotFound, unknown.Code);

        var traversal = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync("project.load", """{ "projectId": "..\\..\\evil" }"""));
        Assert.Equal(JetErrorCodes.ProjectNotFound, traversal.Code);
    }

    [Fact]
    public async Task Delete_RemovesFolderAndDatabase_AndDropsFromList()
    {
        using var host = new HandlerTestHost();

        var created = await host.DispatchAsync("project.create", CreatePayload);
        var projectId = created.GetProperty("projectId").GetString()!;
        var projectDir = Path.Combine(host.ProjectsRoot, projectId);
        Assert.True(File.Exists(Path.Combine(projectDir, "jet.db")));

        var deleted = await host.DispatchAsync("project.delete", $$"""{ "projectId": "{{projectId}}" }""");

        Assert.True(deleted.GetProperty("ok").GetBoolean());
        Assert.Equal(projectId, deleted.GetProperty("projectId").GetString());
        // 資料夾（含 jet.db）應整個移除，且不再出現在清單中。
        Assert.False(Directory.Exists(projectDir));
        var list = await host.DispatchAsync("project.listLocal");
        Assert.Equal(0, list.GetProperty("projects").GetArrayLength());
    }

    [Fact]
    public async Task Delete_UnknownProjectId_ThrowsProjectNotFound()
    {
        using var host = new HandlerTestHost();

        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync("project.delete", $$"""{ "projectId": "{{new string('0', 32)}}" }"""));

        Assert.Equal(JetErrorCodes.ProjectNotFound, ex.Code);
    }

    [Fact]
    public async Task List_AfterCreate_IncludesProviderAndNullLastOpened()
    {
        using var host = new HandlerTestHost();

        await host.DispatchAsync("project.create", CreatePayload);

        var project = (await host.DispatchAsync("project.listLocal")).GetProperty("projects")[0];

        Assert.Equal("sqlite", project.GetProperty("databaseProvider").GetString());
        // 從未開啟過的案件，lastOpenedUtc 為 null（前端據此改顯示建立時間）。
        Assert.Equal(JsonValueKind.Null, project.GetProperty("lastOpenedUtc").ValueKind);
    }

    [Fact]
    public async Task Load_StampsLastOpenedUtc_VisibleInList()
    {
        using var host = new HandlerTestHost();

        var created = await host.DispatchAsync("project.create", CreatePayload);
        var projectId = created.GetProperty("projectId").GetString()!;

        await host.DispatchAsync("project.load", $$"""{ "projectId": "{{projectId}}" }""");

        var project = (await host.DispatchAsync("project.listLocal")).GetProperty("projects")[0];
        // 載入後 lastOpenedUtc 應記錄為可解析的時間戳（非 null）。
        Assert.Equal(JsonValueKind.String, project.GetProperty("lastOpenedUtc").ValueKind);
        Assert.True(DateTimeOffset.TryParse(project.GetProperty("lastOpenedUtc").GetString(), out _));
    }

    // ---- 端到端流程（驅動 GUI 按鈕背後的同一組 project.* actions） ----

    /// <summary>SQLite 案件依序建立、載入（currentStep=1，前端據此自動進入匯入）、出現在清單中，並在刪除後從清單移除。</summary>
    [Fact]
    public async Task Flow_Sqlite_CreateLoadListDelete()
    {
        using var host = new HandlerTestHost();

        // 建立案件時和畫面一樣不送 databaseProvider，案件一律建成 sqlite。
        var created = await host.DispatchAsync("project.create", CreatePayload);
        Assert.True(created.GetProperty("ok").GetBoolean());
        var projectId = created.GetProperty("projectId").GetString()!;
        Assert.True(File.Exists(Path.Combine(host.ProjectsRoot, projectId, "jet.db")));

        // 載入時 currentStep=1，前端 applyLoadedProject 會據此直接進入「匯入」步驟，不會停在建立畫面。
        var loaded = await host.DispatchAsync("project.load", $$"""{ "projectId": "{{projectId}}" }""");
        Assert.Equal(1, loaded.GetProperty("project").GetProperty("currentStep").GetInt32());
        Assert.Equal("sqlite", loaded.GetProperty("project").GetProperty("databaseProvider").GetString());

        // 確認案件出現在清單中，且 provider 標籤正確。
        var before = await host.DispatchAsync("project.listLocal");
        var row = SingleProject(before, projectId);
        Assert.Equal("sqlite", row.GetProperty("databaseProvider").GetString());

        // 刪除後立即從清單移除，且案件資料夾也會消失。
        await host.DispatchAsync("project.delete", $$"""{ "projectId": "{{projectId}}" }""");
        Assert.False(Directory.Exists(Path.Combine(host.ProjectsRoot, projectId)));
        Assert.False(ProjectInList(await host.DispatchAsync("project.listLocal"), projectId));
    }


    [Fact]
    public async Task Create_UnsupportedDatabaseProvider_ThrowsInvalidPayload()
    {
        using var host = new HandlerTestHost();

        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync(
                "project.create",
                CreatePayload.Insert(CreatePayload.LastIndexOf('}'), """, "databaseProvider": "postgres" """)));

        Assert.Equal(JetErrorCodes.InvalidPayload, ex.Code);
        // 畫面送不出這種值，只有程式送錯資料時才會出現，所以顯示非預期錯誤那一句，也不把送出的值寫進訊息。
        Assert.Equal(JetPayloadRejection.UnexpectedErrorMessage, ex.Message);
        Assert.Equal("database_provider_unsupported", JetPayloadRejection.CheckOf(ex));
        Assert.DoesNotContain("postgres", ex.Message);
        Assert.Null(ex.Field);
    }

    private static JsonElement SingleProject(JsonElement listResponse, string projectId)
    {
        var match = listResponse.GetProperty("projects").EnumerateArray()
            .Where(p => p.GetProperty("projectId").GetString() == projectId)
            .ToList();
        Assert.Single(match);
        return match[0];
    }

    private static bool ProjectInList(JsonElement listResponse, string projectId)
    {
        return listResponse.GetProperty("projects").EnumerateArray()
            .Any(p => p.GetProperty("projectId").GetString() == projectId);
    }
}
