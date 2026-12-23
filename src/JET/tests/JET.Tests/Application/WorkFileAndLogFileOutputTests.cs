using System.Text;
using System.Text.Json;
using JET.Application;
using JET.Domain;
using JET.Tests.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 科目配對範本與日誌檔寫進資料夾時，使用者看得到的結果：錯誤訊息、檔名、檔案格式、不留下半份檔案，
/// 以及支援日誌記下的失敗步驟。測試都經過正式的 action 分派流程，不依賴寫檔程式放在哪一層。
/// </summary>
public sealed class WorkFileAndLogFileOutputTests
{
    [Fact]
    public async Task AccountMappingTemplate_ReadOnlyFile_TellsToCheckTheFileAndLogsThePublishStep()
    {
        using var host = new HandlerTestHost(enableDevTools: false);
        var projectId = await ReportExportFixture.SetupProjectAsync(host);
        var exported = await host.DispatchAsync("export.accountMappingTemplate");
        var path = exported.GetProperty("filePath").GetString()!;
        var original = await File.ReadAllBytesAsync(path);
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            var error = await Assert.ThrowsAsync<JetActionException>(() => host.DispatchAsync(
                "export.accountMappingTemplate", correlationId: "template-read-only"));

            Assert.Equal(JetErrorCodes.FileReadError, error.Code);
            Assert.Equal(
                $"{Path.GetFileName(path)} 無法寫入，請關閉開啟這個檔案的程式，並確認檔案不是唯讀且有寫入權限。",
                error.Message);
            Assert.IsType<UnauthorizedAccessException>(error.InnerException);
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }

        Assert.Equal(original, await File.ReadAllBytesAsync(path));
        Assert.Empty(Directory.GetFiles(Path.Combine(host.ProjectsRoot, projectId), "*.tmp"));
        Assert.Equal(
            "work_file_publish",
            await FailureStageAsync(host, projectId, "action.error", "template-read-only"));
    }

    [Fact]
    public async Task AccountMappingTemplate_CancelledWhenAboutToPublish_LogsTheWriteStep()
    {
        using var cancellation = new CancellationTokenSource();
        using var host = new HandlerTestHost(
            enableDevTools: false, eventPublisher: new CancelWhenAboutToPublish(cancellation));
        var projectId = await ReportExportFixture.SetupProjectAsync(host);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.DispatchAsync(
            "export.accountMappingTemplate",
            cancellationToken: cancellation.Token,
            correlationId: "template-cancelled"));

        Assert.False(File.Exists(Path.Combine(
            host.ProjectsRoot, projectId, ProjectFileNames.AccountMappingTemplate(projectId))));
        Assert.Empty(Directory.GetFiles(Path.Combine(host.ProjectsRoot, projectId), "*.tmp"));
        Assert.Equal(
            "work_file_write",
            await FailureStageAsync(host, projectId, "action.cancelled", "template-cancelled"));
    }

    [Fact]
    public async Task SupportLogExport_LogFolderCannotBeCreated_TellsToCheckTheLogFolder()
    {
        using var host = new HandlerTestHost(enableDevTools: false);
        Directory.CreateDirectory(Path.GetDirectoryName(host.SupportLogDirectory)!);
        await File.WriteAllTextAsync(host.SupportLogDirectory, "synthetic");

        var error = await Assert.ThrowsAsync<JetActionException>(() => host.DispatchAsync("support.log.export"));

        Assert.Equal(JetErrorCodes.SupportLogExportFailed, error.Code);
        Assert.Equal("支援日誌無法寫入 JET 的日誌資料夾，請確認磁碟空間與資料夾權限。", error.Message);
        Assert.Equal("synthetic", await File.ReadAllTextAsync(host.SupportLogDirectory));
    }

    [Fact]
    public async Task SupportLogExport_WritesTimestampedUtf8FileWithoutBomForEveryExport()
    {
        using var host = new HandlerTestHost(enableDevTools: false);

        var first = (await host.DispatchAsync("support.log.export")).GetProperty("filePath").GetString()!;
        var second = (await host.DispatchAsync("support.log.export")).GetProperty("filePath").GetString()!;

        Assert.NotEqual(first, second);
        Assert.Matches(@"^JET-support-\d{8}-\d{9}-[0-9a-f]{8}\.txt$", Path.GetFileName(first));
        Assert.Matches(@"^JET-support-\d{8}-\d{9}-[0-9a-f]{8}\.txt$", Path.GetFileName(second));
        var bytes = await File.ReadAllBytesAsync(first);
        Assert.Equal((byte)'{', bytes[0]);
        var text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        Assert.EndsWith("}\r\n", text, StringComparison.Ordinal);
        Assert.Equal(text.Count(character => character == '\n'), text.Split("\r\n").Length - 1);
        Assert.Equal(
            new[] { first, second }.Order(StringComparer.Ordinal),
            Directory.GetFiles(host.SupportLogDirectory).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task DevLogExport_CaseFolderDeniesNewFiles_ReportsTheErrorInsteadOfUsingAnotherSource()
    {
        using var host = new HandlerTestHost(withDiagnosticLogFile: true);
        var projectId = await ReportExportFixture.SetupProjectAsync(host);
        var directory = Path.Combine(host.ProjectsRoot, projectId);
        var payload = JsonSerializer.Serialize(new { projectId });
        ExportFileWriteErrorTests.DenyCreatingFiles(directory);
        try
        {
            var error = await Assert.ThrowsAsync<JetActionException>(
                () => host.DispatchAsync("dev.log.exportFile", payload));

            Assert.Equal(JetErrorCodes.SupportLogExportFailed, error.Code);
            Assert.Equal("診斷日誌無法寫入案件資料夾，請確認磁碟空間與資料夾權限。", error.Message);
        }
        finally
        {
            ExportFileWriteErrorTests.AllowCreatingFiles(directory);
        }

        Assert.Empty(Directory.GetFiles(directory, "JET-dev-log-*"));
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        var exported = await host.DispatchAsync("dev.log.exportFile", payload);
        Assert.Equal("fileSink", exported.GetProperty("source").GetString());
    }

    private static async Task<string?> FailureStageAsync(
        HandlerTestHost host, string projectId, string eventName, string correlationId)
    {
        var exported = await host.DispatchAsync("support.log.export", JsonSerializer.Serialize(new { projectId }));
        var entries = (await File.ReadAllLinesAsync(exported.GetProperty("filePath").GetString()!))
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .Select(line => JsonSerializer.Deserialize<JsonElement>(line))
            .Where(entry => entry.TryGetProperty("eventName", out var name) && name.GetString() == eventName
                && entry.TryGetProperty("correlationId", out var correlation) && correlation.GetString() == correlationId);
        return Assert.Single(entries).GetProperty("fields").GetProperty("failure_stage").GetString();
    }

    private sealed class CancelWhenAboutToPublish(CancellationTokenSource cancellation) : IJetEventPublisher
    {
        public void Publish(string eventName, object payload)
        {
            if (eventName == "export.progress"
                && JsonSerializer.SerializeToElement(payload).GetProperty("phase").GetString() == "publishingReport")
            {
                cancellation.Cancel();
            }
        }
    }
}
