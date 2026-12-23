using JET.Domain;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

public sealed class ProjectLogFileWriterTests
{
    [Theory]
    [InlineData("io")]
    [InlineData("action")]
    [InlineData("cancel")]
    public async Task WriteAsync_SourceFailsAfterFirstLine_RethrowsOriginalAndRemovesTemporaryFile(string failure)
    {
        using var fixture = new ProjectDirectory();
        Exception expected = failure switch
        {
            "io" => new IOException("synthetic source failure"),
            "action" => new JetActionException("synthetic_failure", "synthetic source failure"),
            "cancel" => new OperationCanceledException(),
            _ => throw new ArgumentOutOfRangeException(nameof(failure)),
        };

        async IAsyncEnumerable<string> Lines()
        {
            yield return "{\"message\":\"first\"}";
            await Task.Yield();
            throw expected;
        }

        var actual = await Record.ExceptionAsync(() => WriteLogAsync(fixture, Lines()));

        Assert.Same(expected, actual);
        Assert.Empty(Directory.GetFileSystemEntries(fixture.Path));
    }

    [Fact]
    public async Task WriteAsync_InvalidLine_ReportsWriteErrorAndRemovesTemporaryFile()
    {
        using var fixture = new ProjectDirectory();

        async IAsyncEnumerable<string> Lines()
        {
            yield return "{\"message\":\"first\"}";
            await Task.Yield();
            yield return "{\n\"message\":\"invalid multiline input\"}";
        }

        var exception = await Assert.ThrowsAsync<JetActionException>(() => WriteLogAsync(fixture, Lines()));

        Assert.Equal(JetErrorCodes.SupportLogExportFailed, exception.Code);
        Assert.Equal("診斷日誌無法寫入案件資料夾，請確認磁碟空間與資料夾權限。", exception.Message);
        Assert.Empty(Directory.GetFiles(fixture.Path));
    }

    private static Task<string> WriteLogAsync(ProjectDirectory project, IAsyncEnumerable<string> lines) =>
        new ProjectLogFileWriter(project, System.IO.Path.Combine(project.Path, "logs")).WriteAsync(
            "synthetic-project", new ProjectLogFile("JET-log-test", "診斷日誌"), lines, CancellationToken.None);

    private sealed class ProjectDirectory : IProjectExportLocator, IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "JET-log-writer-tests", Guid.NewGuid().ToString("N"));

        public ProjectDirectory() => Directory.CreateDirectory(Path);

        public string GetProjectDirectory(string projectId) => Path;

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
