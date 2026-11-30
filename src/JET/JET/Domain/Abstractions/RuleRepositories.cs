namespace JET.Domain;

/// <summary>
/// 投影結果。Errors 非空時代表 repository 已 rollback、target 未寫入任何資料。
/// </summary>
public sealed record ProjectionResult(
    int ProjectedRowCount,
    IReadOnlyList<RowProjectionError> Errors)
{
    /// <summary>
    /// 掃描全部來源列後得到的錯誤總數。Errors 只保存數量有上限的樣本，所以總數要看這個值，不能用樣本數代替。
    /// </summary>
    public int TotalErrorCount { get; init; } = Errors.Count;

    /// <summary>依完整來源算出的分組計數與數量有上限的樣本。沒有提供時改用 Errors 呈現。</summary>
    internal IReadOnlyList<ProjectionErrorGroupSummary>? ErrorGroups { get; init; }

    /// <summary>GL 投影時記下的控制總數，只算納入測試的分錄；TB 投影及失敗結果維持 null。</summary>
    public GlTotals? GlTotals { get; init; }

    /// <summary>
    /// 投影成功後給使用者的提醒，流程照常繼續。目前用來提示「必填文字欄整欄空白，疑似配錯欄」，例如重複標頭中的空白欄。
    /// 預設是空清單，前端會在配對提交成功後一併顯示給使用者。
    /// </summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>
    /// GL 投影成功後的日期提醒：哪個欄位有讀不成日期的值、年份不在 1900 到 2100 年之間的日期，
    /// 或早於 1900-03-01、底稿寫成文字的日期，各有幾筆、是哪些值。
    /// 這些提醒不會擋下確認配對。沒有提醒時是空清單，TB 投影及失敗結果也是空清單。
    /// </summary>
    public IReadOnlyList<GlDateNotice> DateNotices { get; init; } = [];

    /// <summary>
    /// GL 投影時依 <see cref="GlMappingOptions.FillDownFields"/> 把空白補成上一列值的格數；
    /// 沒有勾選欄位、TB 投影及失敗結果都是 0。這個數字寫進配對確認的回應。
    /// </summary>
    public long FillDownCellCount { get; init; }
}

/// <summary>
/// GL 投影在同一個交易裡算出的控制總數。PbcRowCount 是讀進來的 PBC-GL 列數，
/// 等於 GlRowCount 加上兩種未納入原因的列數。借貸合計只算 GL，不含 GL(未納入測試)。
/// </summary>
public sealed record GlTotals(
    long PbcRowCount,
    long GlRowCount,
    long ExcludedByPeriodCount,
    long ExcludedByPostingStatusCount,
    long GlDebitScaled,
    long GlCreditScaled);

/// <summary>把 staging 投影到 target 時只供顯示的進度快照。</summary>
public sealed record ProjectionProgress(long RowsProcessed);

/// <summary>
/// 管案件資料庫裡的 GL 分錄。確認 GL 欄位配對時，把匯入暫存表 <c>pbc_gl</c> 的列轉成 <c>gl</c> 的分錄，
/// 並一併重寫攸關資料元素（<c>gl_rde_field</c>、<c>gl_rde_value</c>）與控制總數（<c>gl_control_total</c>）。
/// 這個介面只提供這一個寫入動作，沒有查詢方法。
/// </summary>
public interface IGlRepository
{
    Task<ProjectionResult> ProjectStagingToTargetAsync(
        string projectId,
        string batchId,
        GlMappingSpec spec,
        int moneyScale,
        DateParseOptions dateOptions,
        DateOnly periodStart,
        DateOnly periodEnd,
        bool postingStatusMapped,
        GlPostingStatusPolicy? postingStatusPolicy,
        DateTimeOffset committedUtc,
        CancellationToken cancellationToken,
        Action<ProjectionProgress>? progress = null);
}

public interface ITbRepository
{
    Task<ProjectionResult> ProjectStagingToTargetAsync(
        string projectId,
        string batchId,
        TbMappingSpec spec,
        int moneyScale,
        DateTimeOffset committedUtc,
        CancellationToken cancellationToken,
        Action<ProjectionProgress>? progress = null);
}
