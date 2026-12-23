using System.Text.Json;
using System.Text.Json.Nodes;
using JET.Domain;
using Xunit;
using JET.Tests.Infrastructure;

namespace JET.Tests.Application;

public sealed class UsageScenarioProjectBoundaryTests
{
    // Both audit dates are required.
    [Theory]
    [InlineData("sqlite", "periodStart")]
    [InlineData("sqlite", "periodEnd")]
    public async Task MissingAuditDate_IsRejectedWithoutCreatingProject(string provider, string missing)
    {
        using var host = new HandlerTestHost();
        Directory.CreateDirectory(host.ProjectsRoot);
        var payload = new JsonObject
        {
            ["projectName"] = "Synthetic missing period", ["databaseProvider"] = provider,
            ["periodStart"] = "2025-01-01", ["periodEnd"] = "2025-12-31"
        };
        payload.Remove(missing);
        var error = await Assert.ThrowsAsync<JetActionException>(() =>
            host.DispatchAsync("project.create", payload.ToJsonString()));
        Assert.Equal(JetErrorCodes.InvalidPayload, error.Code);
        // 畫面上的訊息不露出系統內部用詞。建立案件的畫面會先擋下空白日期，走到這裡代表是程式送錯資料，所以訊息用非預期錯誤那一句。
        // 這裡比對完整訊息，並核對支援日誌記下的檢查代號。
        Assert.Equal(JetPayloadRejection.UnexpectedErrorMessage, error.Message);
        Assert.Equal("payload_required_text_missing", JetPayloadRejection.CheckOf(error));
        Assert.False(Directory.Exists(Path.Combine(host.ProjectsRoot, "Synthetic missing period")));
        Assert.Empty(Directory.GetFiles(host.ProjectsRoot, "project.json", SearchOption.AllDirectories));
    }

    // A failed project load still lets support.log.export write a safe support log.
    [Theory]
    [InlineData("sqlite")]
    public async Task FailedProjectLoad_ExportsSafeSupportLogWithoutOpeningProject(string provider)
    {
        using var host = new HandlerTestHost(enableDevTools: false);
        var created = await host.DispatchAsync("project.create", JsonSerializer.Serialize(new
        { projectName = "Synthetic support case", periodStart = "2025-01-01", periodEnd = "2025-12-31", databaseProvider = provider }));
        var id = created.GetProperty("projectId").GetString()!;
        await host.DispatchAsync("project.releaseLock");
        var projectPath = Path.Combine(host.ProjectsRoot, id, "project.json");
        var document = JsonNode.Parse(await File.ReadAllTextAsync(projectPath))!;
        document["periodStart"] = "synthetic-invalid-date";
        await ProjectJsonEdits.WriteAllTextAsync(projectPath, document.ToJsonString());
        const string correlationId = "synthetic-picker-load-failure";
        await Assert.ThrowsAsync<JetActionException>(() => host.DispatchAsync("project.load",
            JsonSerializer.Serialize(new { projectId = id }), correlationId: correlationId));
        var noProject = await Assert.ThrowsAsync<JetActionException>(() => host.DispatchAsync("query.blankRecordsPage"));
        Assert.Equal(JetErrorCodes.NoActiveProject, noProject.Code);

        var exported = await host.DispatchAsync("support.log.export", JsonSerializer.Serialize(new { projectId = id, correlationId }));
        var file = exported.GetProperty("filePath").GetString()!;
        Assert.StartsWith(Path.Combine(host.ProjectsRoot, id) + Path.DirectorySeparatorChar, file, StringComparison.OrdinalIgnoreCase);
        var lines = (await File.ReadAllLinesAsync(file)).Where(line => !string.IsNullOrWhiteSpace(line)).ToArray();
        Assert.Equal(exported.GetProperty("lineCount").GetInt32(), lines.Length);
        var events = lines.Select(line => JsonDocument.Parse(line).RootElement.Clone()).ToArray();
        Assert.Contains(events, row => row.GetProperty("eventName").GetString() == "action.error"
            && row.GetRawText().Contains(correlationId, StringComparison.Ordinal)
            && row.GetRawText().Contains("project.load", StringComparison.Ordinal));
        Assert.All(lines, line =>
        {
            Assert.DoesNotContain(host.ProjectsRoot, line, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("synthetic-invalid-date", line, StringComparison.Ordinal);
            Assert.DoesNotContain(id, line, StringComparison.Ordinal);
            Assert.DoesNotContain("parameters", line, StringComparison.OrdinalIgnoreCase);
        });
    }
}
