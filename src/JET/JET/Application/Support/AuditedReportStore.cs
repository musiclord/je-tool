using JET.Domain;
using Microsoft.Extensions.Logging;

namespace JET.Application;

/// <summary>正式報告發布的結果：發布的報告，以及寫不進操作紀錄時給使用者的提醒（寫進去時是 null）。</summary>
internal sealed record AuditedReportPublication(IReadOnlyList<Report> Reports, string? OperationLogWarning);

/// <summary>
/// 產生報告的動作用這個介面發布，才拿得到寫不進操作紀錄時的提醒，放進回應的 warnings。
/// </summary>
internal interface IAuditedReportPublishingStore
{
    Task<AuditedReportPublication> WriteAuditedAsync(
        string projectId,
        ReportWriteRequest request,
        Action<ReportKind> publishingReport,
        CancellationToken cancellationToken);

    Task<AuditedReportPublication> WriteBatchAuditedAsync(
        string projectId,
        IReadOnlyList<ReportWriteRequest> requests,
        Action<ReportKind> publishingReport,
        CancellationToken cancellationToken);
}

/// <summary>
/// 包住報告清單的 store。每次成功發布正式報告後，由這裡在案件的操作紀錄加一筆，記下發布了幾份、取代了幾份同種類的舊報告，
/// 這種紀錄只有這裡會寫。操作紀錄寫不進去時，報告檔已經發布，所以這次發布仍算成功。這個失敗會記進支援日誌，
/// 經 <see cref="IAuditedReportPublishingStore"/> 發布時另外回傳提醒。
/// 被包住的檔案 store 只負責把暫存檔改名成正式檔，以及讀寫報告清單檔，沒有清理功能。
/// </summary>
internal sealed class AuditedReportStore(
    IReportStore inner,
    IProjectOperationLog operationLog,
    ILogger? logger = null) : IReportStore, IReportPublishingStore, IAuditedReportPublishingStore
{
    public async Task<Report> WriteAsync(
        string projectId,
        ReportWriteRequest request,
        CancellationToken cancellationToken)
    {
        var publication = await PublishAsync(
            projectId,
            [request.Kind],
            async () => [await inner.WriteAsync(projectId, request, cancellationToken)],
            cancellationToken);
        return publication.Reports[0];
    }

    public async Task<IReadOnlyList<Report>> WriteBatchAsync(
        string projectId,
        IReadOnlyList<ReportWriteRequest> requests,
        CancellationToken cancellationToken)
    {
        var publication = await PublishAsync(
            projectId,
            requests.Select(static request => request.Kind),
            () => inner.WriteBatchAsync(projectId, requests, cancellationToken),
            cancellationToken);
        return publication.Reports;
    }

    public async Task<Report> WriteWithPublishingAsync(
        string projectId,
        ReportWriteRequest request,
        Action<ReportKind> publishingReport,
        CancellationToken cancellationToken) =>
        (await WriteAuditedAsync(projectId, request, publishingReport, cancellationToken)).Reports[0];

    public async Task<IReadOnlyList<Report>> WriteBatchWithPublishingAsync(
        string projectId,
        IReadOnlyList<ReportWriteRequest> requests,
        Action<ReportKind> publishingReport,
        CancellationToken cancellationToken) =>
        (await WriteBatchAuditedAsync(projectId, requests, publishingReport, cancellationToken)).Reports;

    public Task<AuditedReportPublication> WriteAuditedAsync(
        string projectId,
        ReportWriteRequest request,
        Action<ReportKind> publishingReport,
        CancellationToken cancellationToken)
    {
        var publishingStore = PublishingStore();
        return PublishAsync(
            projectId,
            [request.Kind],
            async () => [await publishingStore.WriteWithPublishingAsync(
                projectId,
                request,
                publishingReport,
                cancellationToken)],
            cancellationToken);
    }

    public Task<AuditedReportPublication> WriteBatchAuditedAsync(
        string projectId,
        IReadOnlyList<ReportWriteRequest> requests,
        Action<ReportKind> publishingReport,
        CancellationToken cancellationToken)
    {
        var publishingStore = PublishingStore();
        return PublishAsync(
            projectId,
            requests.Select(static request => request.Kind),
            () => publishingStore.WriteBatchWithPublishingAsync(
                projectId,
                requests,
                publishingReport,
                cancellationToken),
            cancellationToken);
    }

    public Task<IReadOnlyList<Report>> ListAsync(
        string projectId,
        CancellationToken cancellationToken) => inner.ListAsync(projectId, cancellationToken);

    public Task<string> ResolvePathAsync(
        string projectId,
        string reportId,
        CancellationToken cancellationToken) => inner.ResolvePathAsync(projectId, reportId, cancellationToken);

    public Task<int> MarkStaleAsync(
        string projectId,
        ReportKind kind,
        CancellationToken cancellationToken) => inner.MarkStaleAsync(projectId, kind, cancellationToken);

    public Task<int> MarkStaleAsync(
        string projectId,
        Func<Report, bool> predicate,
        CancellationToken cancellationToken) => inner.MarkStaleAsync(projectId, predicate, cancellationToken);

    public Task<IAsyncDisposable> AcquireProjectDeletionLeaseAsync(
        string projectId,
        CancellationToken cancellationToken) =>
        inner.AcquireProjectDeletionLeaseAsync(projectId, cancellationToken);

    private IReportPublishingStore PublishingStore() =>
        inner as IReportPublishingStore
        ?? throw new InvalidOperationException("Production report store lacks publishing-boundary support.");

    private async Task<AuditedReportPublication> PublishAsync(
        string projectId,
        IEnumerable<ReportKind> kinds,
        Func<Task<IReadOnlyList<Report>>> write,
        CancellationToken cancellationToken)
    {
        var replacedCount = await ExistingCountAsync(projectId, kinds, cancellationToken);
        var reports = await write();
        var warning = await RecordPublishedAsync(projectId, reports, replacedCount);
        return new AuditedReportPublication(reports, warning);
    }

    private async Task<long> ExistingCountAsync(
        string projectId,
        IEnumerable<ReportKind> kinds,
        CancellationToken cancellationToken)
    {
        // 工作底稿每次匯出都新增一個版本，舊檔仍然保留，所以不算進被取代的舊報告數量。
        var selected = kinds.Where(static kind => kind != ReportKind.WorkingPaper).ToHashSet();
        var reports = await inner.ListAsync(projectId, cancellationToken);
        return reports.LongCount(report => selected.Contains(report.Kind));
    }

    private Task<string?> RecordPublishedAsync(
        string projectId,
        IReadOnlyList<Report> reports,
        long replacedCount)
    {
        var targetId = string.Join(
            "+",
            reports.Select(static report => ReportKindValues.ToValue(report.Kind))
                .Order(StringComparer.Ordinal));
        return CommittedOperationLog.AppendAsync(
            operationLog,
            projectId,
            ProjectOperationEvent.Create(
                ProjectOperations.ReportPublish,
                ProjectOperationTargetTypes.ReportCatalog,
                targetId,
                reports.Count,
                replacedCount),
            logger,
            CommittedOperationLog.ReportAppendFailedWarning);
    }
}
