using JET.Domain;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Infrastructure;

/// <summary>
/// 本地跨程序檔案鎖的 Infrastructure 測試。兩個 service 各持有獨立 FileStream，可在同一測試程序內驗證
/// FileShare.None 的程序間等價行為。
/// </summary>
public sealed class LocalFileLockServiceTests
{
    [Fact]
    public async Task Acquire_TwoServicesForSameProject_BlocksUntilOwnerReleases()
    {
        using var root = new TempProjectRoot();
        var folder = CreateProjectFolder(root, "案件A");
        using var owner = new LocalFileLockService(folder);
        using var contender = new LocalFileLockService(folder);

        Assert.IsType<LockOutcome.Acquired>(
            await owner.AcquireAsync("案件A", "user-a", CancellationToken.None));
        Assert.IsType<LockOutcome.Held>(
            await contender.AcquireAsync("案件A", "user-b", CancellationToken.None));

        await owner.ReleaseAsync("案件A", "user-a", CancellationToken.None);

        Assert.IsType<LockOutcome.Acquired>(
            await contender.AcquireAsync("案件A", "user-b", CancellationToken.None));
    }

    [Fact]
    public async Task Acquire_SameServiceAndPrincipal_IsIdempotentButOtherPrincipalIsHeld()
    {
        using var root = new TempProjectRoot();
        var folder = CreateProjectFolder(root, "案件B");
        using var service = new LocalFileLockService(folder);

        var first = Assert.IsType<LockOutcome.Acquired>(
            await service.AcquireAsync("案件B", "user-a", CancellationToken.None));
        var reentered = Assert.IsType<LockOutcome.Acquired>(
            await service.AcquireAsync("案件B", "user-a", CancellationToken.None));
        var held = Assert.IsType<LockOutcome.Held>(
            await service.AcquireAsync("案件B", "user-b", CancellationToken.None));

        Assert.True(first.NewlyAcquired);
        Assert.False(reentered.NewlyAcquired);
        Assert.Equal("user-a", held.LockedBy);
        await service.ReleaseAsync("案件B", "user-a", CancellationToken.None);
        Assert.IsType<LockOutcome.Acquired>(
            await service.AcquireAsync("案件B", "user-b", CancellationToken.None));
    }

    [Fact]
    public async Task Dispose_ReleasesRootLevelLockWithoutKeepingProjectFolderOpen()
    {
        using var root = new TempProjectRoot();
        var folder = CreateProjectFolder(root, "案件C");
        var projectDirectory = folder.GetProjectDirectory("案件C");
        var owner = new LocalFileLockService(folder);

        await owner.AcquireAsync("案件C", "user-a", CancellationToken.None);

        Assert.Single(Directory.EnumerateFiles(root.Path, "*.lock", SearchOption.TopDirectoryOnly));
        Assert.Empty(Directory.EnumerateFiles(projectDirectory, "*.lock", SearchOption.AllDirectories));
        Directory.Delete(projectDirectory, recursive: true);

        owner.Dispose();
    }

    [Fact]
    public async Task Dispose_WithProjectStillPresent_ReleasesOperatingSystemHandle()
    {
        using var root = new TempProjectRoot();
        var folder = CreateProjectFolder(root, "案件C2");
        var owner = new LocalFileLockService(folder);
        using var contender = new LocalFileLockService(folder);
        await owner.AcquireAsync("案件C2", "user-a", CancellationToken.None);

        owner.Dispose();

        Assert.IsType<LockOutcome.Acquired>(
            await contender.AcquireAsync("案件C2", "user-b", CancellationToken.None));
    }

    [Fact]
    public async Task DeletionLease_IncompleteForPreheldSession_PreservesOriginalLock()
    {
        using var root = new TempProjectRoot();
        var folder = CreateProjectFolder(root, "案件D");
        using var owner = new LocalFileLockService(folder);
        using var contender = new LocalFileLockService(folder);
        await owner.AcquireAsync("案件D", "user-a", CancellationToken.None);

        var outcome = await owner.TryAcquireAsync("案件D", "user-a", CancellationToken.None);
        var acquired = Assert.IsType<ProjectDeletionLockOutcome.Acquired>(outcome);
        await acquired.Lease.DisposeAsync();

        Assert.IsType<LockOutcome.Held>(
            await contender.AcquireAsync("案件D", "user-b", CancellationToken.None));
    }

    [Fact]
    public async Task DeletionLease_CompleteForPreheldSession_ReleasesOriginalLock()
    {
        using var root = new TempProjectRoot();
        var folder = CreateProjectFolder(root, "案件E");
        using var owner = new LocalFileLockService(folder);
        using var contender = new LocalFileLockService(folder);
        await owner.AcquireAsync("案件E", "user-a", CancellationToken.None);

        var outcome = await owner.TryAcquireAsync("案件E", "user-a", CancellationToken.None);
        var acquired = Assert.IsType<ProjectDeletionLockOutcome.Acquired>(outcome);
        acquired.Lease.Complete();
        await acquired.Lease.DisposeAsync();

        Assert.IsType<LockOutcome.Acquired>(
            await contender.AcquireAsync("案件E", "user-b", CancellationToken.None));
    }

    [Fact]
    public async Task DeletionLease_IncompleteForFreshDelete_ReleasesTemporaryLock()
    {
        using var root = new TempProjectRoot();
        var folder = CreateProjectFolder(root, "案件F");
        using var deletingHost = new LocalFileLockService(folder);
        using var contender = new LocalFileLockService(folder);

        var outcome = await deletingHost.TryAcquireAsync("案件F", "user-a", CancellationToken.None);
        var acquired = Assert.IsType<ProjectDeletionLockOutcome.Acquired>(outcome);
        await acquired.Lease.DisposeAsync();

        Assert.IsType<LockOutcome.Acquired>(
            await contender.AcquireAsync("案件F", "user-b", CancellationToken.None));
    }

    /// <summary>
    /// 鎖檔的位置被資料夾占住時，開啟案件會寫出無法開啟與下一步，這個案件不會被鎖定。資料夾移走後就照常鎖定。
    /// </summary>
    [Fact]
    public async Task Acquire_WhenTheLockLocationIsAFolder_SaysTheCaseCannotOpen_AndWorksOnceTheFolderIsGone()
    {
        using var root = new TempProjectRoot();
        var folder = CreateProjectFolder(root, "案件A");
        var blocker = Path.Combine(root.Path, ".project-session-案件A.lock");
        Directory.CreateDirectory(blocker);
        using var service = new LocalFileLockService(folder);

        var error = await Assert.ThrowsAsync<JetActionException>(
            () => service.AcquireAsync("案件A", "user-a", CancellationToken.None));
        Assert.Equal(JetErrorCodes.FileReadError, error.Code);
        Assert.Equal("無法開啟這個案件，請重新啟動 JET", error.Message);

        Directory.Delete(blocker);
        Assert.IsType<LockOutcome.Acquired>(
            await service.AcquireAsync("案件A", "user-a", CancellationToken.None));
    }

    /// <summary>
    /// 刪除案件時鎖不住案件，訊息寫無法刪除，不寫無法開啟。
    /// </summary>
    [Fact]
    public async Task DeletionLock_WhenTheLockLocationIsAFolder_SaysTheCaseCannotBeDeleted()
    {
        using var root = new TempProjectRoot();
        var folder = CreateProjectFolder(root, "案件A");
        Directory.CreateDirectory(Path.Combine(root.Path, ".project-session-案件A.lock"));
        using var service = new LocalFileLockService(folder);

        var error = await Assert.ThrowsAsync<JetActionException>(
            () => service.TryAcquireAsync("案件A", "user-a", CancellationToken.None));
        Assert.Equal(JetErrorCodes.FileReadError, error.Code);
        Assert.Equal("無法刪除這個案件，請重新啟動 JET", error.Message);
    }

    /// <summary>
    /// 案件清單列出之後，案件資料夾被移走或刪掉時，再鎖定這個案件會回報資料夾已經不在，也不會替它建出空的資料夾。
    /// </summary>
    [Fact]
    public async Task Acquire_WhenTheCaseFolderIsGone_ReportsThatTheCaseIsMissing_WithoutCreatingIt()
    {
        using var root = new TempProjectRoot();
        var folder = CreateProjectFolder(root, "案件A");
        Directory.Delete(folder.GetProjectDirectory("案件A"));
        using var service = new LocalFileLockService(folder);

        var error = await Assert.ThrowsAsync<JetActionException>(
            () => service.AcquireAsync("案件A", "user-a", CancellationToken.None));
        Assert.Equal(JetErrorCodes.ProjectNotFound, error.Code);
        Assert.Equal(ProjectFolderMessages.ActiveProjectMissing, error.Message);
        Assert.False(Directory.Exists(folder.GetProjectDirectory("案件A")));
    }

    private static JetProjectFolder CreateProjectFolder(TempProjectRoot root, string projectId)
    {
        var folder = new JetProjectFolder(root.Path);
        Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
        return folder;
    }
}
