using System.Text.Json;
using JET.AuditCore;
using JET.Domain;
using JET.Infrastructure;
using JET.Tests.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// SQLite 案件資料夾的可攜性測試：整個資料夾複製到新的案件根目錄後，仍要能列出、載入，資料也查得回。
/// </summary>
public sealed class ProjectFolderCopyTests
{
    private static string Tag() => Guid.NewGuid().ToString("N")[..10];

    // ---- SQLite 可攜性：整個資料夾複製到新的 projects 根之後，仍要能列出、載入，資料也查得回 ----

    [Fact]
    public async Task Portability_SqliteFolderCopiedToNewRoot_ListsAndLoadsWithImportedData()
    {
        using var source = new HandlerTestHost();
        var name = $"可攜案-{Tag()}";
        var created = await source.DispatchAsync(
            "project.create",
            $$"""
            { "projectName": "{{name}}", "projectCode": "PORT-1", "clientName": "可攜實體", "operatorId": "op",
              "periodStart": "2024-01-01", "periodEnd": "2024-12-31" }
            """);
        var id = created.GetProperty("projectId").GetString()!;

        // 只匯入兩列 GL，確認 jet.db 連同 staging 會跟著資料夾一起搬。
        var glFile = TestWorkbookBuilder.WriteWorkbook(ws =>
        {
            ws.Cell(1, 1).Value = "傳票號碼"; ws.Cell(1, 2).Value = "傳票日期"; ws.Cell(1, 3).Value = "科目代號"; ws.Cell(1, 4).Value = "金額";
            ws.Cell(2, 1).Value = "JV-1"; ws.Cell(2, 2).Value = "2024-03-01"; ws.Cell(2, 3).Value = "1101"; ws.Cell(2, 4).Value = "100";
            ws.Cell(3, 1).Value = "JV-2"; ws.Cell(3, 2).Value = "2024-03-02"; ws.Cell(3, 3).Value = "4101"; ws.Cell(3, 4).Value = "100";
        });
        try
        {
            var imported = await source.DispatchAsync(
                "import.gl.fromFile", JsonSerializer.Serialize(new { filePath = glFile }));
            Assert.Equal(2, imported.GetProperty("rowCount").GetInt32());

            // 整個資料夾複製到第二個 projects 根，目標端用全新的 store 與組裝。
            using var target = new HandlerTestHost();
            SqliteTestPool.Clear(source.ProjectsRoot, id); // 只釋放來源 jet.db 的連線池，讓檔案可以複製
            CopyDirectory(Path.Combine(source.ProjectsRoot, id), Path.Combine(target.ProjectsRoot, id));

            // 新根要列得出案件。
            var list = await target.DispatchAsync("project.listLocal");
            Assert.Contains(
                list.GetProperty("projects").EnumerateArray(),
                p => p.GetProperty("projectId").GetString() == id);

            // 新根要能載入，資料也查得回來，匯入的兩列就在 jet.db 裡。
            var loaded = await target.DispatchAsync("project.load", $$"""{ "projectId": "{{id}}" }""");
            Assert.Equal("sqlite", loaded.GetProperty("project").GetProperty("databaseProvider").GetString());
            Assert.Equal(2, loaded.GetProperty("importState").GetProperty("gl").GetProperty("rowCount").GetInt32());

            // INF 的案件種子跟著 project.json 一起搬：搬移前後 sampleSeed 不變，同一份 GL 才會抽出同一組樣本。
            var sourceSeed = ReadSampleSeed(source.ProjectsRoot, id);
            var targetSeed = ReadSampleSeed(target.ProjectsRoot, id);
            Assert.Equal(sourceSeed, targetSeed);
            Assert.InRange(targetSeed, 1L, ProjectDocument.SampleSeedExclusiveUpperBound - 1);
            Assert.Equal(
                ReadSampleSeedVersion(source.ProjectsRoot, id),
                ReadSampleSeedVersion(target.ProjectsRoot, id));
        }
        finally
        {
            TestWorkbookBuilder.Delete(glFile);
        }
    }

    private static long ReadSampleSeed(string projectsRoot, string projectId)
    {
        using var doc = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(projectsRoot, projectId, "project.json")));
        return doc.RootElement.GetProperty("sampleSeed").GetInt64();
    }

    private static int ReadSampleSeedVersion(string projectsRoot, string projectId)
    {
        using var doc = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(projectsRoot, projectId, "project.json")));
        return doc.RootElement.GetProperty("sampleSeedVersion").GetInt32();
    }

    private static void CopyDirectory(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            File.Copy(file, Path.Combine(targetDir, Path.GetFileName(file)), overwrite: true);
        }
        foreach (var sub in Directory.EnumerateDirectories(sourceDir))
        {
            CopyDirectory(sub, Path.Combine(targetDir, Path.GetFileName(sub)));
        }
    }
}
