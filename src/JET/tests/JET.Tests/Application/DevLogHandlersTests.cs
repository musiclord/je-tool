using System.Text.Json;
using JET.Domain;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// dev.log.exportFile 的 Application 層測試：輸出檔每行都是可被 System.Text.Json 解析的完整 JSON。
/// 原始診斷日誌只在開發工具啟用時才有。匯出檔案時只接受一個既有案件，並直接寫進那個案件的資料夾。
/// </summary>
public sealed class DevLogHandlersTests
{
    [Fact]
    public async Task DevLogExportFile_WritesSinkContentToTxt_WhenSinkPresent()
    {
        using var host = new HandlerTestHost(enableDevTools: true, withDiagnosticLogFile: true);
        var projectId = await CreateProjectAsync(host);

        await host.DispatchAsync("system.ping"); // 產生 action.start/end 診斷日誌

        var export = await host.DispatchAsync(
            "dev.log.exportFile",
            JsonSerializer.Serialize(new { projectId }));

        Assert.Equal("fileSink", export.GetProperty("source").GetString());
        var filePath = export.GetProperty("filePath").GetString()!;
        Assert.StartsWith(
            Path.Combine(host.ProjectsRoot, projectId) + Path.DirectorySeparatorChar,
            filePath,
            StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(".txt", filePath, StringComparison.Ordinal);
        Assert.True(File.Exists(filePath));

        var lines = (await File.ReadAllTextAsync(filePath))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(export.GetProperty("lineCount").GetInt32(), lines.Length);
        foreach (var line in lines)
        {
            using var document = JsonDocument.Parse(line); // 內容維持 NDJSON：每行一筆完整 JSON 物件
            Assert.True(document.RootElement.TryGetProperty("eventName", out _));
        }

        Assert.Contains(lines, l => l.Contains("action.start"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DevLogExportFile_StartsWithASnapshotLineDescribingTheBuildAndMonitorSettings(bool withSink)
    {
        using var host = new HandlerTestHost(enableDevTools: true, withDiagnosticLogFile: withSink);
        var projectId = await CreateProjectAsync(host);

        var export = await host.DispatchAsync(
            "dev.log.exportFile",
            JsonSerializer.Serialize(new { projectId }));

        var lines = (await File.ReadAllTextAsync(export.GetProperty("filePath").GetString()!))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(export.GetProperty("lineCount").GetInt32(), lines.Length);
        using var header = JsonDocument.Parse(lines[0]);
        Assert.Equal("dev.snapshot", header.RootElement.GetProperty("eventName").GetString());
        var fields = header.RootElement.GetProperty("fields");
        Assert.False(string.IsNullOrWhiteSpace(fields.GetProperty("app_version").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(fields.GetProperty("build_configuration").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(fields.GetProperty("module_version_id").GetString()));
        Assert.Equal(export.GetProperty("source").GetString(), fields.GetProperty("source").GetString());
        Assert.Equal(projectId, fields.GetProperty("filter_project_id").GetString());
        Assert.True(fields.TryGetProperty("process_started_at", out _));
        Assert.Equal(host.MonitorOptions.SlowSqlThreshold.TotalMilliseconds, fields.GetProperty("slow_sql_threshold_ms").GetDouble());
        Assert.Equal(host.MonitorOptions.StillRunningAfter.TotalMilliseconds, fields.GetProperty("still_running_after_ms").GetDouble());
        if (withSink)
        {
            var sinkFileName = fields.GetProperty("sink_file_name").GetString()!;
            Assert.EndsWith(".ndjson", sinkFileName, StringComparison.Ordinal);
            Assert.DoesNotContain(Path.DirectorySeparatorChar, sinkFileName);
        }
    }

    [Fact]
    public async Task DevLogExportFile_FallsBackToRingBuffer_WhenNoSink()
    {
        // 預設 host 沒有掛檔案 sink，內容改從 ring buffer 取得，但輸出位置仍只能是目前案件的資料夾。
        using var host = new HandlerTestHost(enableDevTools: true);
        var projectId = await CreateProjectAsync(host);

        await host.DispatchAsync("system.ping");

        var export = await host.DispatchAsync(
            "dev.log.exportFile",
            JsonSerializer.Serialize(new { projectId }));

        Assert.Equal("ringBuffer", export.GetProperty("source").GetString());
        var filePath = export.GetProperty("filePath").GetString()!;
        Assert.StartsWith(
            Path.Combine(host.ProjectsRoot, projectId) + Path.DirectorySeparatorChar,
            filePath,
            StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(filePath));
        Assert.Contains("action.start", await File.ReadAllTextAsync(filePath));
    }

    [Fact]
    public async Task DevLogExportFile_CorruptSinkFallsBackAndRemovesPartialTemporaryFile()
    {
        using var host = new HandlerTestHost(enableDevTools: true, withDiagnosticLogFile: true);
        var projectId = await CreateProjectAsync(host);
        await host.DispatchAsync("system.ping");
        var sinkPath = Assert.Single(Directory.GetFiles(host.DiagnosticLogDirectory!, "*.ndjson"));
        await File.AppendAllTextAsync(sinkPath, "not-json\n");

        var export = await host.DispatchAsync(
            "dev.log.exportFile",
            JsonSerializer.Serialize(new { projectId }));

        Assert.Equal("ringBuffer", export.GetProperty("source").GetString());
        var projectDirectory = Path.Combine(host.ProjectsRoot, projectId);
        Assert.Empty(Directory.GetFiles(projectDirectory, ".JET-dev-log-*.tmp"));
        var filePath = export.GetProperty("filePath").GetString()!;
        Assert.True(File.Exists(filePath));
        Assert.Contains("action.start", await File.ReadAllTextAsync(filePath));
    }

    [Fact]
    public async Task DevLogExportFile_LockedSinkFallsBackToRingBufferAndRemovesPartialTemporaryFile()
    {
        // sink 檔存在，但被其他 handle 以 FileShare.None 占住時，開啟失敗屬於讀取來源端的 I/O 例外，
        // 應改從 ring buffer 取得內容，不能被 ProjectLogFileWriter 包成寫入失敗回給使用者。
        using var host = new HandlerTestHost(enableDevTools: true, withDiagnosticLogFile: true);
        var projectId = await CreateProjectAsync(host);
        await host.DispatchAsync("system.ping");
        var sinkPath = Assert.Single(Directory.GetFiles(host.DiagnosticLogDirectory!, "*.ndjson"));

        JsonElement export;
        await using (new FileStream(sinkPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            export = await host.DispatchAsync(
                "dev.log.exportFile",
                JsonSerializer.Serialize(new { projectId }));
        }

        Assert.Equal("ringBuffer", export.GetProperty("source").GetString());
        var projectDirectory = Path.Combine(host.ProjectsRoot, projectId);
        Assert.Empty(Directory.GetFiles(projectDirectory, ".JET-dev-log-*.tmp"));
        var filePath = export.GetProperty("filePath").GetString()!;
        Assert.True(File.Exists(filePath));
        Assert.Contains("action.start", await File.ReadAllTextAsync(filePath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DevLogExportFile_IncludesFailedActionLinesByCorrelation_WhenNoProjectIsOpen(bool withSink)
    {
        // picker 上載入失敗時案件尚未開啟，那次 action 的診斷紀錄沒有 projectId，只有 correlationId。
        // 匯出要能靠 correlationId 把這些行一起帶出，否則最需要診斷的那次失敗反而不在檔案裡。
        using var host = new HandlerTestHost(enableDevTools: true, withDiagnosticLogFile: withSink);
        var projectId = await CreateProjectAsync(host);
        // project.create 會把新案件設成目前案件；回到 picker 時前端會呼叫 project.releaseLock 離開案件，
        // 之後的 action 才像真實 picker 一樣沒有 project_id scope。
        await host.DispatchAsync("project.releaseLock");
        const string correlationId = "picker-load-failure";
        await Assert.ThrowsAsync<JetActionException>(() => host.DispatchAsync(
            "project.load",
            JsonSerializer.Serialize(new { projectId = "missing-project" }),
            CancellationToken.None,
            correlationId));

        var without = await host.DispatchAsync(
            "dev.log.exportFile",
            JsonSerializer.Serialize(new { projectId }));
        var withoutText = await File.ReadAllTextAsync(without.GetProperty("filePath").GetString()!);
        Assert.DoesNotContain(correlationId, withoutText, StringComparison.Ordinal);

        var export = await host.DispatchAsync(
            "dev.log.exportFile",
            JsonSerializer.Serialize(new { projectId, correlationId }));
        var text = await File.ReadAllTextAsync(export.GetProperty("filePath").GetString()!);

        Assert.Equal(withSink ? "fileSink" : "ringBuffer", export.GetProperty("source").GetString());
        Assert.Contains(correlationId, text, StringComparison.Ordinal);
        Assert.Contains("action.error", text, StringComparison.Ordinal);
        Assert.Contains("\"action\":\"project.load\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SupportLogExport_IsAvailableInReleaseAndWritesOnlySafeNdjsonToProject()
    {
        using var host = new HandlerTestHost(enableDevTools: false);
        var projectId = await CreateProjectAsync(host);
        await host.DispatchAsync("system.ping");

        var export = await host.DispatchAsync(
            "support.log.export",
            JsonSerializer.Serialize(new { projectId }));

        var filePath = export.GetProperty("filePath").GetString()!;
        Assert.StartsWith(
            Path.Combine(host.ProjectsRoot, projectId) + Path.DirectorySeparatorChar,
            filePath,
            StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(".txt", filePath, StringComparison.Ordinal);

        var lines = (await File.ReadAllLinesAsync(filePath))
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .ToArray();
        Assert.Equal(export.GetProperty("lineCount").GetInt32(), lines.Length);
        Assert.True(lines.Length >= 3, "metadata 加上 system.ping 的 start/end 至少應有三行。");
        foreach (var line in lines)
        {
            using var document = JsonDocument.Parse(line);
            Assert.True(document.RootElement.TryGetProperty("eventName", out _));
            Assert.DoesNotContain("projectId", line, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("parameters", line, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(host.ProjectsRoot, line, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains(lines, line => line.Contains("support.snapshot", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("action.start", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("action.end", StringComparison.Ordinal));
    }

    private static async Task<string> CreateProjectAsync(HandlerTestHost host)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var created = await host.DispatchAsync("project.create", JsonSerializer.Serialize(new
        {
            projectCode = $"LOG-{suffix}",
            clientName = "Diagnostic Test",
            operatorId = "tester",
            periodStart = "2025-01-01",
            periodEnd = "2025-12-31",
            databaseProvider = "sqlite",
        }));
        return created.GetProperty("projectId").GetString()!;
    }
}
