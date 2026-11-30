namespace JET.Domain;

/// <summary>案件裡 append-only 的操作紀錄允許記錄的操作種類，只保留必要的幾種。</summary>
public static class ProjectOperations
{
    public const string DataReimport = "data.reimport";
    public const string MappingRecommit = "mapping.recommit";
    public const string ReportPublish = "report.publish";
}

/// <summary>操作紀錄的對象種類只有這幾種，紀錄裡不帶科目、金額、人名或來源檔名。</summary>
public static class ProjectOperationTargetTypes
{
    public const string Dataset = "dataset";
    public const string Mapping = "mapping";
    public const string ReportCatalog = "reportCatalog";
}

/// <summary>
/// 案件 operation_log 裡 append-only 的一筆事件。只保存 UTC 時間、操作、對象識別與計數摘要，
/// 不接受任意的 detail JSON，以免把審計明細或個資寫進操作紀錄。
/// </summary>
public sealed record ProjectOperationEvent(
    string EventId,
    DateTimeOffset OccurredUtc,
    string Operation,
    string TargetType,
    string TargetId,
    long SubjectCount,
    long ReplacedCount)
{
    public static ProjectOperationEvent Create(
        string operation,
        string targetType,
        string targetId,
        long subjectCount,
        long replacedCount = 0,
        DateTimeOffset? occurredUtc = null,
        string? eventId = null)
    {
        if (operation is not (ProjectOperations.DataReimport
            or ProjectOperations.MappingRecommit
            or ProjectOperations.ReportPublish))
        {
            throw new ArgumentException($"Unknown project audit operation '{operation}'.", nameof(operation));
        }

        if (targetType is not (ProjectOperationTargetTypes.Dataset
            or ProjectOperationTargetTypes.Mapping
            or ProjectOperationTargetTypes.ReportCatalog))
        {
            throw new ArgumentException($"Unknown project audit target type '{targetType}'.", nameof(targetType));
        }

        if (string.IsNullOrWhiteSpace(targetId))
        {
            throw new ArgumentException("Audit target identifier must be non-empty.", nameof(targetId));
        }

        if (subjectCount < 0 || replacedCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(subjectCount), "Audit counts cannot be negative.");
        }

        return new ProjectOperationEvent(
            eventId ?? Guid.NewGuid().ToString("N"),
            (occurredUtc ?? DateTimeOffset.UtcNow).ToUniversalTime(),
            operation,
            targetType,
            targetId,
            subjectCount,
            replacedCount);
    }
}

/// <summary>
/// 案件資料庫操作紀錄的 append-only 寫入埠。刻意不提供查詢、更新或刪除的 API，
/// 唯一會讀紀錄的是判斷要不要記重新配對的內部檢查。
/// </summary>
public interface IProjectOperationLog
{
    Task AppendAsync(
        string projectId,
        ProjectOperationEvent operationEvent,
        CancellationToken cancellationToken);

    /// <summary>
    /// 資料已提交之後寫操作紀錄，寫進去回 true。本機案件的包裝寫入失敗時不往外丟例外，而是記一筆支援日誌後回 false，
    /// 呼叫端據此回報成功並附上提醒。其他實作沿用 AppendAsync，失敗照常往外丟。
    /// </summary>
    async Task<bool> TryAppendAsync(
        string projectId,
        ProjectOperationEvent operationEvent,
        CancellationToken cancellationToken)
    {
        await AppendAsync(projectId, operationEvent, cancellationToken);
        return true;
    }

    /// <summary>
    /// Internal lifecycle check only: true when the latest data.reimport for this dataset is newer than
    /// its latest mapping.recommit. This is not a wire query or user-facing audit browser.
    /// </summary>
    Task<bool> RequiresMappingRecommitAuditAsync(
        string projectId,
        string dataset,
        CancellationToken cancellationToken);

    /// <summary>
    /// 確認配對前判斷要不要記重新配對。本機案件的包裝讀不到紀錄表時不往外丟例外，而是記一筆支援日誌後回 null。
    /// 呼叫端照常提交，但不寫可能不實的紀錄，並附上寫不進操作紀錄的提醒。
    /// 其他實作沿用 RequiresMappingRecommitAuditAsync，失敗照常往外丟。
    /// </summary>
    async Task<bool?> TryRequiresMappingRecommitAuditAsync(
        string projectId,
        string dataset,
        CancellationToken cancellationToken) =>
        await RequiresMappingRecommitAuditAsync(projectId, dataset, cancellationToken);
}
