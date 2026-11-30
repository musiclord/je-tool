using System.Security.Cryptography;
using JET.Application;
using JET.Domain;
using JET.Tests.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// dev.db.* 只讀不寫。
/// 檢視時直接讀取磁碟上已儲存的資料，不建立 schema，也不寫入任何東西。
/// 資料庫檔不存在時回報 file_not_found，不會自動建立檔案。
/// 測試核對檔案是否存在，以及檢視前後的檔案位元組是否完全相同。
/// </summary>
public sealed class DevDbHandlersTests
{
    [Fact]
    public async Task DevDbOverview_MissingDatabaseFile_ThrowsFileNotFoundWithoutCreatingIt()
    {
        using var host = new HandlerTestHost();
        var created = await host.DispatchAsync("project.create", """
            { "projectCode": "DEV-001", "clientName": "檢視測試", "operatorId": "op",
              "periodStart": "2025-01-01", "periodEnd": "2025-12-31" }
            """);
        var projectId = created.GetProperty("projectId").GetString()!;

        var databasePath = Path.Combine(host.ProjectsRoot, projectId, "jet.db");
        SqliteTestPool.Clear(host.ProjectsRoot, projectId);
        File.Delete(databasePath);

        var ex = await Assert.ThrowsAsync<JetActionException>(() => host.DispatchAsync("dev.db.overview"));

        Assert.Equal(JetErrorCodes.FileNotFound, ex.Code);
        Assert.False(File.Exists(databasePath)); // 唯讀檢視不得建檔
    }

    [Fact]
    public async Task DevDbViewing_DoesNotModifyDatabaseFile()
    {
        using var host = new HandlerTestHost();
        var projectId = await InlineWorkbookProject.SetupAsync(host, builder => builder
            .WithColumns("傳票號碼", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標")
            .AddRow("JV-001", "2025-03-05", "1101", "現金", "進貨", "100.00", 1)
            .AddRow("JV-001", "2025-03-05", "4101", "銷貨收入", "進貨", "100.00", 0));

        var databasePath = Path.Combine(host.ProjectsRoot, projectId, "jet.db");
        SqliteTestPool.Clear(host.ProjectsRoot, projectId);
        var before = SHA256.HashData(File.ReadAllBytes(databasePath));

        await host.DispatchAsync("dev.db.overview");
        await host.DispatchAsync("dev.db.tableData", """{ "tableName": "gl" }""");

        SqliteTestPool.Clear(host.ProjectsRoot, projectId);
        var after = SHA256.HashData(File.ReadAllBytes(databasePath));

        Assert.Equal(before, after); // 檢視不能改動檔案，前後的位元組要相同
    }

    [Fact]
    public async Task DevDbOverview_ReportsDatabaseProvider()
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", """
            { "projectCode": "DEV-002", "clientName": "檢視測試", "operatorId": "op",
              "periodStart": "2025-01-01", "periodEnd": "2025-12-31" }
            """);

        var overview = await host.DispatchAsync("dev.db.overview");

        Assert.Equal("sqlite", overview.GetProperty("databaseProvider").GetString());
        Assert.False(string.IsNullOrWhiteSpace(overview.GetProperty("engineVersion").GetString()));
        Assert.False(overview.TryGetProperty("sqliteVersion", out _));
    }

    [Fact]
    public async Task DevDbOverview_ReadsPersistedRowCounts()
    {
        using var host = new HandlerTestHost();
        await InlineWorkbookProject.SetupAsync(host, builder => builder
            .WithColumns("傳票號碼", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標")
            .AddRow("JV-001", "2025-03-05", "1101", "現金", "進貨", "100.00", 1)
            .AddRow("JV-001", "2025-03-05", "4101", "銷貨收入", "進貨", "100.00", 0)
            .AddRow("JV-002", "2025-03-06", "1101", "現金", "銷貨", "80.00", 1)
            .AddRow("JV-002", "2025-03-06", "4101", "銷貨收入", "銷貨", "80.00", 0));

        var overview = await host.DispatchAsync("dev.db.overview");

        var staging = overview.GetProperty("tables").EnumerateArray()
            .Single(t => t.GetProperty("name").GetString() == "pbc_gl");
        Assert.Equal(4, staging.GetProperty("rowCount").GetInt64());
    }

    [Fact]
    public async Task DevDbTableData_UnknownTable_ThrowsTableNotAllowed()
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", """
            { "projectCode": "DEV-003", "clientName": "檢視測試", "operatorId": "op",
              "periodStart": "2025-01-01", "periodEnd": "2025-12-31" }
            """);

        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync("dev.db.tableData", """{ "tableName": "sqlite_master; DROP TABLE x" }"""));

        Assert.Equal(JetErrorCodes.TableNotAllowed, ex.Code);
    }
}
