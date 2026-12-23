using System.Text.Json.Nodes;
using System.Text;
using JET.Domain;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Infrastructure;

public sealed class ProjectReportStoreCapacityTests
{
    private const string ProjectId = "report-capacity";
    private const int MiB = 1024 * 1024;

    // 每個「測」寫成 UTF-8 會占三個位元組。兩筆合成的案件編號就能讓清單超過 4 MiB。
    private static readonly string LargeProjectCode = new('測', MiB);

    [Fact]
    public async Task WriteAsync_ManifestExceedsByteLimit_KeepsOriginalManifestAndWorkingPaper()
    {
        using var root = new TempProjectRoot();
        var (store, directory) = Create(root);
        var prior = await store.WriteAsync(ProjectId, Request(ReportKind.WorkingPaper, 1, LargeProjectCode), default);
        var manifestPath = Path.Combine(directory, ProjectReportStore.ManifestFileName);
        var original = await File.ReadAllBytesAsync(manifestPath);
        Assert.InRange(original.Length, 3 * MiB, 4 * MiB);

        var error = await Assert.ThrowsAsync<JetActionException>(() =>
            store.WriteAsync(ProjectId, Request(ReportKind.WorkingPaper, 2, LargeProjectCode), default));

        Assert.Equal(JetErrorCodes.FileReadError, error.Code);
        AssertManifestFullMessage(error.Message);
        Assert.Equal(original, await File.ReadAllBytesAsync(manifestPath));
        Assert.Equal(prior.FullPath, Assert.Single(Directory.GetFiles(directory, "*.xlsx")));
        Assert.Equal(new byte[] { 1 }, await File.ReadAllBytesAsync(prior.FullPath!));
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        Assert.Equal(prior.ReportId, Assert.Single(await store.ListAsync(ProjectId, default)).ReportId);
    }

    [Fact]
    public async Task WriteAsync_ManifestExceedsByteLimit_PrunesOnlyMissingWorkingPapersAndRemainsReadable()
    {
        using var root = new TempProjectRoot();
        var (store, directory) = Create(root);
        var kept = await store.WriteAsync(ProjectId, Request(ReportKind.WorkingPaper, 1), default);
        var validation = await store.WriteAsync(ProjectId, Request(ReportKind.ValidationReport, 2), default);
        var removed = await store.WriteAsync(ProjectId, Request(ReportKind.WorkingPaper, 3, LargeProjectCode), default);
        File.Delete(validation.FullPath!);
        File.Delete(removed.FullPath!);

        var added = await store.WriteAsync(ProjectId, Request(ReportKind.WorkingPaper, 4, LargeProjectCode), default);

        var listed = await store.ListAsync(ProjectId, default);
        Assert.Equal(
            new[] { kept.ReportId, validation.ReportId, added.ReportId }.Order(StringComparer.Ordinal),
            listed.Select(report => report.ReportId).Order(StringComparer.Ordinal));
        var manifestPath = Path.Combine(directory, ProjectReportStore.ManifestFileName);
        Assert.InRange(new FileInfo(manifestPath).Length, 3L * MiB, 4L * MiB);
        Assert.Empty(Directory.GetFiles(directory, "reports.unreadable-*.json"));
        Assert.Equal(new byte[] { 1 }, await File.ReadAllBytesAsync(kept.FullPath!));
        Assert.Equal(new byte[] { 4 }, await File.ReadAllBytesAsync(added.FullPath!));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public async Task MarkStaleAsync_CompactManifest_ChecksByteLimitAfterFormatting(int bytesAboveLimit)
    {
        using var root = new TempProjectRoot();
        var (store, directory) = Create(root);
        const string code = "synthetic-project-code";
        await store.WriteAsync(ProjectId, Request(ReportKind.WorkingPaper, 1, code), default);
        var manifestPath = Path.Combine(directory, ProjectReportStore.ManifestFileName);
        var template = await File.ReadAllTextAsync(manifestPath);

        // stale 從 false 改成 true 會少一個位元組。先去掉縮排和換行，讓原清單能正常讀入。
        var expectedBytes = 4 * MiB + bytesAboveLimit;
        var padding = expectedBytes - Encoding.UTF8.GetByteCount(template) + 1;
        var compact = string.Concat(template.Split('\n').Select(line => line.Trim()));
        var original = Encoding.UTF8.GetBytes(
            compact.Replace(code, code + new string('x', padding), StringComparison.Ordinal));
        Assert.InRange(original.Length, 1, 4 * MiB - 1);
        await File.WriteAllBytesAsync(manifestPath, original);

        if (bytesAboveLimit > 0)
        {
            var error = await Assert.ThrowsAsync<JetActionException>(() =>
                store.MarkStaleAsync(ProjectId, ReportKind.WorkingPaper, default));
            Assert.Equal(JetErrorCodes.FileReadError, error.Code);
            AssertManifestFullMessage(error.Message);
            Assert.Equal(original, await File.ReadAllBytesAsync(manifestPath));
            Assert.False(Assert.Single(await store.ListAsync(ProjectId, default)).Stale);
        }
        else
        {
            Assert.Equal(1, await store.MarkStaleAsync(ProjectId, ReportKind.WorkingPaper, default));
            Assert.Equal((long)expectedBytes, new FileInfo(manifestPath).Length);
            Assert.True(Assert.Single(await store.ListAsync(ProjectId, default)).Stale);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CapacityCleanup_ArchivedPaperKeepsExportHistoryWhenTheRecordWasLocked(bool limitByCount)
    {
        using var root = new TempProjectRoot();
        var (store, directory) = Create(root);
        var recordPath = Path.Combine(directory, "案件記錄.txt");
        var manifestPath = Path.Combine(directory, ProjectReportStore.ManifestFileName);
        var code = limitByCount ? "ARCHIVED" : LargeProjectCode;
        await File.WriteAllTextAsync(recordPath, "");
        Report archived;
        using (File.Open(recordPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            archived = await store.WriteAsync(ProjectId, Request(ReportKind.WorkingPaper, 1, code), default);
        }
        var archivedName = archived.RelativeFileName;
        File.Move(archived.FullPath!, Path.Combine(root.Path, archivedName));
        if (limitByCount)
        {
            var list = JsonNode.Parse(await File.ReadAllTextAsync(manifestPath))!.AsArray();
            for (var i = 1; i < ProjectReportStore.MaxManifestEntries; i++)
            {
                list.Add(new JsonObject
                {
                    ["reportId"] = i.ToString("x32"), ["kind"] = "workingPaper",
                    ["relativeFileName"] = $"history-{i}.xlsx", ["generatedUtc"] = "2026-09-01T00:00:00Z",
                    ["bytes"] = 0, ["sourceRef"] = new JsonObject(), ["stale"] = true
                });
            }
            await File.WriteAllTextAsync(manifestPath, list.ToJsonString());
        }

        var next = await store.WriteAsync(ProjectId, Request(ReportKind.WorkingPaper, 2, code), default);

        Assert.Equal(next.ReportId, Assert.Single(await store.ListAsync(ProjectId, default)).ReportId);
        var history = await File.ReadAllTextAsync(recordPath);
        Assert.Contains(archivedName, history);
        Assert.Contains(archived.WorkingPaperExport!.AppVersion, history);
        Assert.Contains(code, history);
        Assert.Equal(new byte[] { 1 }, await File.ReadAllBytesAsync(Path.Combine(root.Path, archivedName)));
    }

    [Fact]
    public async Task CapacityCleanup_RecordStillLocked_PreservesManifestAndRollsBackUntilRetry()
    {
        using var root = new TempProjectRoot();
        var (store, directory) = Create(root);
        var path = Path.Combine(directory, "案件記錄.txt");
        var manifestPath = Path.Combine(directory, ProjectReportStore.ManifestFileName);
        var previous = await store.WriteAsync(ProjectId, Request(ReportKind.WorkingPaper, 1, LargeProjectCode), default);
        File.Move(previous.FullPath!, Path.Combine(root.Path, previous.RelativeFileName));
        var before = await File.ReadAllBytesAsync(manifestPath);
        var request = Request(ReportKind.WorkingPaper, 2, LargeProjectCode);
        using (File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            var error = await Assert.ThrowsAsync<JetActionException>(() => store.WriteAsync(ProjectId, request, default));
            Assert.Contains("案件記錄.txt", error.Message);
            Assert.Contains("關閉這個檔案後重新匯出", error.Message, StringComparison.Ordinal);
            Assert.Equal(before, await File.ReadAllBytesAsync(manifestPath));
            Assert.Empty(Directory.GetFiles(directory, "*.xlsx"));
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        }

        await store.WriteAsync(ProjectId, request, default);
        Assert.Contains(previous.RelativeFileName, await File.ReadAllTextAsync(path));
        Assert.Single(Directory.GetFiles(directory, "*.xlsx"));
    }

    // 有人用其他程式改過「案件記錄.txt」，段落順序顛倒，或存成別的編碼。關閉檔案沒有用，要把它移開才能重新匯出。
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CapacityCleanup_RecordContentUnreadable_TellsTheUserToMoveItAway(bool reorderedSections)
    {
        using var root = new TempProjectRoot();
        var (store, directory) = Create(root);
        var path = Path.Combine(directory, "案件記錄.txt");
        var manifestPath = Path.Combine(directory, ProjectReportStore.ManifestFileName);
        var previous = await store.WriteAsync(ProjectId, Request(ReportKind.WorkingPaper, 1, LargeProjectCode), default);
        File.Move(previous.FullPath!, Path.Combine(root.Path, previous.RelativeFileName));
        var rule = new string('=', 40);
        byte[] record = reorderedSections
            ? Encoding.UTF8.GetBytes(string.Join("\r\n", rule, "  TB 處理記錄", rule, "合成內容", "", "", rule, "  GL 處理記錄", rule, "合成內容", ""))
            : [0xAE, 0xD7, 0xA5, 0xF3];
        await File.WriteAllBytesAsync(path, record);
        var manifest = await File.ReadAllBytesAsync(manifestPath);
        var request = Request(ReportKind.WorkingPaper, 2, LargeProjectCode);

        var error = await Assert.ThrowsAsync<JetActionException>(() => store.WriteAsync(ProjectId, request, default));

        Assert.Equal(JetErrorCodes.FileReadError, error.Code);
        Assert.Contains("案件記錄.txt", error.Message, StringComparison.Ordinal);
        Assert.Contains("移出案件資料夾", error.Message, StringComparison.Ordinal);
        Assert.Contains("重新匯出", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("關閉", error.Message, StringComparison.Ordinal);
        Assert.Equal(record, await File.ReadAllBytesAsync(path));
        Assert.Equal(manifest, await File.ReadAllBytesAsync(manifestPath));
        Assert.Empty(Directory.GetFiles(directory, "*.xlsx"));
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));

        File.Move(path, Path.Combine(root.Path, "案件記錄.txt"));
        await store.WriteAsync(ProjectId, request, default);
        Assert.Contains(previous.RelativeFileName, await File.ReadAllTextAsync(path));
        Assert.Single(Directory.GetFiles(directory, "*.xlsx"));
    }

    // 使用者需要知道清單滿了、要移走哪一種檔案，以及接著重新匯出。底稿可能還要保留，所以不請使用者刪除。
    internal static void AssertManifestFullMessage(string message)
    {
        Assert.StartsWith("報告清單已滿，", message, StringComparison.Ordinal);
        Assert.Contains("舊底稿移出案件資料夾", message, StringComparison.Ordinal);
        Assert.Contains("重新匯出", message, StringComparison.Ordinal);
        Assert.DoesNotContain("刪除", message, StringComparison.Ordinal);
        Assert.InRange(message.Length, 1, 60);
    }

    private static (ProjectReportStore Store, string Directory) Create(TempProjectRoot root)
    {
        var folder = new JetProjectFolder(root.Path);
        var directory = Directory.CreateDirectory(folder.GetProjectDirectory(ProjectId));
        return (new ProjectReportStore(folder), directory.FullName);
    }

    private static ReportWriteRequest Request(ReportKind kind, byte content, string? projectCode = null) =>
        new(kind, new ReportSourceRefs(), (output, token) => output.WriteAsync(new byte[] { content }, token).AsTask())
        {
            WorkingPaperProjectCode = projectCode
        };
}
