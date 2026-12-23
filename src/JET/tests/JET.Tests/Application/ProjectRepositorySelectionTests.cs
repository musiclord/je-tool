using System.Text.Json;
using System.Text.Json.Nodes;
using JET.Domain;
using JET.Infrastructure;
using JET.Tests.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 同一個 host 內切換案件時，建立案件、載入與刪除都必須用那個案件自己的資料庫。
/// 斷言只看檔案、錯誤碼與 session 是否仍指向原案件，不看內部物件。
/// 作用中案件與另一個案件都是 SQLite 案件。
/// </summary>
public sealed class ProjectRepositorySelectionTests
{
    private const string UnknownProvider = "synthetic-engine";

    [Fact]
    public async Task LoadOtherCaseFails_KeepsPreviousSessionAndReleasesTargetLock()
    {
        using var root = new TempProjectRoot();
        var sqliteCase = NewProjectId("sqlite-b");
        var activeCase = NewProjectId("sqlite-a");
        using (var creator = new HandlerTestHost(projectsRootPath: root.Path))
        {
            await creator.DispatchAsync("project.create", CreatePayload(sqliteCase, ProjectDocument.DefaultDatabaseProvider));
        }

        using var host = new HandlerTestHost(projectsRootPath: root.Path);
        await host.DispatchAsync("project.create", CreatePayload(activeCase, ProjectDocument.DefaultDatabaseProvider));

        // 其他程式開著 project.json、不讓 JET 換檔時，載入在取得案件鎖之後、寫回最近開啟時間時失敗。
        var projectJson = Path.Combine(root.Path, sqliteCase, JetProjectFolder.ProjectJsonFileName);
        using (new FileStream(projectJson, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var loadError = await Assert.ThrowsAsync<JetActionException>(
                () => host.DispatchAsync("project.load", LoadPayload(sqliteCase)));
            Assert.Equal(JetErrorCodes.FileReadError, loadError.Code);
        }

        var overview = await host.DispatchAsync("dev.db.overview");
        Assert.Equal(ProjectDocument.DefaultDatabaseProvider, overview.GetProperty("databaseProvider").GetString());
        AssertDatabaseUnder(overview, root.Path, activeCase);
        AssertLockFree(root.Path, sqliteCase);
    }

    [Fact]
    public async Task CreateOtherCaseFails_KeepsPreviousSession()
    {
        using var root = new TempProjectRoot();
        var activeCase = NewProjectId("sqlite-a");
        var blockedCase = NewProjectId("sqlite-blocked");
        using var host = new HandlerTestHost(projectsRootPath: root.Path);
        await host.DispatchAsync("project.create", CreatePayload(activeCase, ProjectDocument.DefaultDatabaseProvider));

        // 同名的空資料夾沒有設定檔，通過名稱檢查，要到建立案件資料夾時才失敗。
        Directory.CreateDirectory(Path.Combine(root.Path, blockedCase));
        await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync("project.create", CreatePayload(blockedCase, ProjectDocument.DefaultDatabaseProvider)));

        var overview = await host.DispatchAsync("dev.db.overview");
        AssertDatabaseUnder(overview, root.Path, activeCase);
        using var contender = new HandlerTestHost(projectsRootPath: root.Path);
        var held = await Assert.ThrowsAsync<JetActionException>(
            () => contender.DispatchAsync("project.load", LoadPayload(activeCase)));
        Assert.Equal(JetErrorCodes.ProjectLocked, held.Code);
    }

    [Fact]
    public async Task LoadCaseWithUnknownProvider_RejectsBeforeLockingAndKeepsActiveCase()
    {
        using var root = new TempProjectRoot();
        var unknownCase = NewProjectId("unknown");
        var activeCase = NewProjectId("sqlite-a");
        using (var creator = new HandlerTestHost(projectsRootPath: root.Path))
        {
            await creator.DispatchAsync("project.create", CreatePayload(unknownCase, ProjectDocument.DefaultDatabaseProvider));
        }

        RewriteProvider(root.Path, unknownCase, UnknownProvider);
        using var host = new HandlerTestHost(projectsRootPath: root.Path);
        await host.DispatchAsync("project.create", CreatePayload(activeCase, ProjectDocument.DefaultDatabaseProvider));

        // 即使另一個執行個體持有案件鎖，也會先回報資料庫種類不支援，不會回報案件被鎖定。
        using (var external = new LocalFileLockService(new JetProjectFolder(root.Path)))
        {
            Assert.IsType<LockOutcome.Acquired>(
                await external.AcquireAsync(unknownCase, "external-holder", CancellationToken.None));
            var whileHeld = await Assert.ThrowsAsync<JetActionException>(
                () => host.DispatchAsync("project.load", LoadPayload(unknownCase)));
            Assert.Equal(JetErrorCodes.UnsupportedProvider, whileHeld.Code);
        }

        var rejected = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync("project.load", LoadPayload(unknownCase)));

        Assert.Equal(JetErrorCodes.UnsupportedProvider, rejected.Code);
        AssertLockFree(root.Path, unknownCase);
        var overview = await host.DispatchAsync("dev.db.overview");
        AssertDatabaseUnder(overview, root.Path, activeCase);
    }

    [Fact]
    public async Task DeleteCaseWithUnknownProvider_RejectsBeforeDeletingAnything()
    {
        using var root = new TempProjectRoot();
        var unknownCase = NewProjectId("unknown");
        using (var creator = new HandlerTestHost(projectsRootPath: root.Path))
        {
            await creator.DispatchAsync("project.create", CreatePayload(unknownCase, ProjectDocument.DefaultDatabaseProvider));
        }

        RewriteProvider(root.Path, unknownCase, UnknownProvider);
        var projectJson = Path.Combine(root.Path, unknownCase, JetProjectFolder.ProjectJsonFileName);
        var databasePath = Path.Combine(root.Path, unknownCase, JetProjectFolder.DatabaseFileName);
        using var host = new HandlerTestHost(projectsRootPath: root.Path);

        using (var external = new LocalFileLockService(new JetProjectFolder(root.Path)))
        {
            Assert.IsType<LockOutcome.Acquired>(
                await external.AcquireAsync(unknownCase, "external-holder", CancellationToken.None));
            var whileHeld = await Assert.ThrowsAsync<JetActionException>(
                () => host.DispatchAsync("project.delete", LoadPayload(unknownCase)));
            Assert.Equal(JetErrorCodes.UnsupportedProvider, whileHeld.Code);
        }

        var rejected = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync("project.delete", LoadPayload(unknownCase)));

        Assert.Equal(JetErrorCodes.UnsupportedProvider, rejected.Code);
        Assert.True(File.Exists(projectJson));
        Assert.True(File.Exists(databasePath));
        AssertLockFree(root.Path, unknownCase);
    }

    private static void AssertLockFree(string rootPath, string projectId)
    {
        using var probe = new LocalFileLockService(new JetProjectFolder(rootPath));
        var outcome = probe.AcquireAsync(projectId, "lock-probe", CancellationToken.None).GetAwaiter().GetResult();
        var acquired = Assert.IsType<LockOutcome.Acquired>(outcome);
        Assert.True(acquired.NewlyAcquired);
    }

    private static void AssertDatabaseUnder(JsonElement overview, string rootPath, string projectId)
    {
        var databasePath = Path.GetFullPath(overview.GetProperty("databasePath").GetString()!);
        var projectDirectory = Path.GetFullPath(Path.Combine(rootPath, projectId)) + Path.DirectorySeparatorChar;
        Assert.StartsWith(projectDirectory, databasePath, StringComparison.OrdinalIgnoreCase);
    }

    private static void RewriteProvider(string rootPath, string projectId, string provider)
    {
        var path = Path.Combine(rootPath, projectId, JetProjectFolder.ProjectJsonFileName);
        var node = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var propertyName = node
            .Select(property => property.Key)
            .Single(key => string.Equals(key, "databaseProvider", StringComparison.OrdinalIgnoreCase));
        node[propertyName] = provider;
        ProjectJsonEdits.WriteAllText(path, node.ToJsonString());
    }

    private static string DatabaseFileName(string provider) =>
        JetProjectFolder.DatabaseFileName;

    private static string NewProjectId(string scenario) =>
        $"repo-select-{scenario}-{Guid.NewGuid():N}";

    private static string CreatePayload(string projectId, string provider) =>
        JsonSerializer.Serialize(new
        {
            projectName = projectId,
            projectCode = "REPO-SELECT",
            clientName = "資料庫選定測試",
            operatorId = "auditor",
            periodStart = "2025-01-01",
            periodEnd = "2025-12-31",
            databaseProvider = provider,
        });

    private static string LoadPayload(string projectId) =>
        JsonSerializer.Serialize(new { projectId });

    private static string WriteGlWorkbook() =>
        TestWorkbookBuilder.WriteWorkbook(ws =>
        {
            ws.Cell(1, 1).Value = "傳票號碼"; ws.Cell(1, 2).Value = "傳票日期"; ws.Cell(1, 3).Value = "科目代號"; ws.Cell(1, 4).Value = "金額";
            ws.Cell(2, 1).Value = "JV-1"; ws.Cell(2, 2).Value = "2025-03-01"; ws.Cell(2, 3).Value = "1101"; ws.Cell(2, 4).Value = "100";
            ws.Cell(3, 1).Value = "JV-2"; ws.Cell(3, 2).Value = "2025-03-02"; ws.Cell(3, 3).Value = "4101"; ws.Cell(3, 4).Value = "100";
        });
}
