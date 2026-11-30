namespace JET.Domain;

/// <summary>
/// 案件內報告檔的儲存介面，只提供必要的幾個操作。實作只做三件事：把內容寫成同一個資料夾裡的暫存檔、寫完後改名，以及在 manifest
/// 記下 JET 寫了什麼。實作不核對檔案內容，檔案在 JET 之外被修改過，也不會因此拒絕任何操作。
/// Application 只提供報告內容，不能指定任意的檔案系統路徑。
/// </summary>
public interface IReportStore
{
    Task<Report> WriteAsync(
        string projectId,
        ReportWriteRequest request,
        CancellationToken cancellationToken);

    /// <summary>
    /// 批次內所有內容都完成暫存後才逐一改名發布。任何一份寫入失敗時，已有的正式檔不會變成半成品，
    /// 尚未成功的那幾份也不會出現在清單中。
    /// </summary>
    Task<IReadOnlyList<Report>> WriteBatchAsync(
        string projectId,
        IReadOnlyList<ReportWriteRequest> requests,
        CancellationToken cancellationToken);

    /// <summary>列出 manifest 記錄的報告，並依磁碟現況填入 <see cref="Report.FileState"/>。</summary>
    Task<IReadOnlyList<Report>> ListAsync(
        string projectId,
        CancellationToken cancellationToken);

    /// <summary>
    /// 只供本機 host 使用。回傳值是位於指定案件資料夾內的絕對路徑，不能寫進 manifest，也不能放進送回前端的回應。
    /// 檔案已不在時回傳 <see cref="JetErrorCodes.FileNotFound"/>，訊息告訴使用者重新匯出即可。
    /// </summary>
    Task<string> ResolvePathAsync(
        string projectId,
        string reportId,
        CancellationToken cancellationToken);

    Task<int> MarkStaleAsync(
        string projectId,
        ReportKind kind,
        CancellationToken cancellationToken);

    Task<int> MarkStaleAsync(
        string projectId,
        Func<Report, bool> predicate,
        CancellationToken cancellationToken);

    /// <summary>
    /// project.delete 在授權通過後取得這個 lease。lease 放在案件資料夾外，只用來擋下其他報告寫入，
    /// 並一直保持到 provider 資料與案件資料夾都刪除完畢。
    /// </summary>
    Task<IAsyncDisposable> AcquireProjectDeletionLeaseAsync(
        string projectId,
        CancellationToken cancellationToken);
}

/// <summary>
/// 正式 store 另外實作的內部功能，讓匯出在檔案改名前收到「即將發布哪一種報告」的回呼，用來發出進度事件。
/// 這個介面和公開契約分開，是因為回呼只能在暫存檔完整寫出之後才發出。
/// </summary>
internal interface IReportPublishingStore
{
    Task<Report> WriteWithPublishingAsync(
        string projectId,
        ReportWriteRequest request,
        Action<ReportKind> publishingReport,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<Report>> WriteBatchWithPublishingAsync(
        string projectId,
        IReadOnlyList<ReportWriteRequest> requests,
        Action<ReportKind> publishingReport,
        CancellationToken cancellationToken);
}
