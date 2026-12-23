namespace JET.Domain;

/// <summary>
/// <see cref="ILockService.AcquireAsync"/> 回傳的取鎖結果，只有兩種：<see cref="Acquired"/> 表示已取得案件鎖，
/// <see cref="Held"/> 表示另一個 JET 正持有這把鎖，並附上持鎖者資訊。
/// 建構子設成 private，外部無法再繼承，所以模式比對只要處理這兩種就涵蓋了所有情況。
/// </summary>
public abstract record LockOutcome
{
    private LockOutcome() { }

    /// <summary>
    /// 取得案件鎖。<paramref name="NewlyAcquired"/> 為 true 表示這次新取得或接管了鎖，false 表示呼叫者原本就持有。
    /// 上層在失敗後復原時靠這個值判斷，才不會誤放掉既有 session 的鎖。
    /// </summary>
    public sealed record Acquired(bool NewlyAcquired = true) : LockOutcome;

    /// <summary>另一個 JET 正持有這把鎖。附上的持鎖者資訊用來組出 <c>project_locked</c> 訊息。</summary>
    public sealed record Held(string LockedBy, string MachineName, DateTimeOffset LockedUtc) : LockOutcome;
}

/// <summary>
/// 案件鎖的介面。開啟案件時取得，離開時釋放，避免另一個 JET 同時修改同一個案件。
/// SQLite 案件用跨程序的檔案鎖。介面放在 Domain，Application 就不必依賴 Infrastructure。
/// </summary>
public interface ILockService
{
    /// <summary>
    /// 取得案件鎖。沒有人持有或自己已經持有時回傳 <see cref="LockOutcome.Acquired"/>，
    /// 另一個 JET 正持有時回傳 <see cref="LockOutcome.Held"/>，並附上持鎖者資訊。
    /// </summary>
    Task<LockOutcome> AcquireAsync(string projectId, string principal, CancellationToken cancellationToken);

    /// <summary>釋放案件鎖。只放開自己持有的鎖，鎖不是自己的就什麼都不做。</summary>
    Task ReleaseAsync(string projectId, string principal, CancellationToken cancellationToken);
}

/// <summary>
/// 刪除案件前取得互斥鎖的結果，取不到時立即回傳而不等待。刪除案件用的 lease 需要標記完成：
/// 資料庫還沒成功刪除就離開 lease 時，不能誤放掉目前 session 原本持有的案件鎖。刪除 commit 之後，由 handler 明確標記完成。
/// </summary>
public abstract record ProjectDeletionLockOutcome
{
    private ProjectDeletionLockOutcome() { }

    public sealed record Acquired(IProjectDeletionLockLease Lease) : ProjectDeletionLockOutcome;

    public sealed record Held(string LockedBy, string MachineName, DateTimeOffset LockedUtc)
        : ProjectDeletionLockOutcome;
}

/// <summary>刪除案件用的互斥 lease。只有資料庫刪除已經 commit 時才呼叫 <see cref="Complete"/>。</summary>
public interface IProjectDeletionLockLease : IAsyncDisposable
{
    void Complete();
}

/// <summary>
/// project.delete 專用的互斥介面。它和一般的案件鎖分開，因為刪除案件的 lease 要等資料庫刪除成功才算完成，
/// 詳見 <see cref="IProjectDeletionLockLease"/>。SQLite 案件用和案件鎖同一把檔案鎖，保護閒置中的案件。
/// </summary>
public interface IProjectDeletionLockService
{
    Task<ProjectDeletionLockOutcome> TryAcquireAsync(
        string projectId,
        string principal,
        CancellationToken cancellationToken);
}
