namespace JET.Domain;

public sealed record GlMappingSpec(
    IReadOnlyDictionary<string, string> Mapping,
    GlAmountMode AmountMode)
{
    public GlMappingOptions Options { get; init; } = GlMappingOptions.NormalizeLegacy(Mapping);

    /// <summary>是否已把「傳票文件項次」（lineItem）對應到來源欄。沒有對應時，投影層會自動逐張傳票編號。</summary>
    public bool HasLineItem =>
        Mapping.TryGetValue(GlMappingKeys.LineItem, out var column) && !string.IsNullOrWhiteSpace(column);
}

public sealed record TbMappingSpec(
    IReadOnlyDictionary<string, string> Mapping,
    TbChangeMode ChangeMode);

/// <summary>
/// GL logical mapping keys，也是前端與 action payload 使用的名稱。
/// </summary>
public static class GlMappingKeys
{
    public const string VoucherNumber = JetFieldCatalog.GlVoucherNumber;
    public const string LineItem = JetFieldCatalog.GlLineItem;
    public const string GlDate = JetFieldCatalog.GlDate;
    public const string ApprovalDate = JetFieldCatalog.GlApprovalDate;
    public const string AccountNumber = JetFieldCatalog.GlAccountNumber;
    public const string AccountName = JetFieldCatalog.GlAccountName;
    public const string Description = JetFieldCatalog.GlDescription;
    public const string SourceModule = JetFieldCatalog.GlSourceModule;
    public const string CreatedBy = JetFieldCatalog.GlCreatedBy;
    public const string ApprovedBy = JetFieldCatalog.GlApprovedBy;
    public const string IsManual = JetFieldCatalog.GlManual;
    public const string PostingStatus = JetFieldCatalog.GlPostingStatus;
    public const string Amount = JetFieldCatalog.GlAmount;
    public const string DebitAmount = JetFieldCatalog.GlDebitAmount;
    public const string CreditAmount = JetFieldCatalog.GlCreditAmount;
    public const string DrCr = JetFieldCatalog.GlDrCr;
    public const string DrCrDebitCode = JetFieldCatalog.GlDrCrDebitCode;
    public const string DrCrCreditCode = JetFieldCatalog.GlDrCrCreditCode;

    public static readonly IReadOnlyList<string> All = JetFieldCatalog.GlMappingKeys;
}

public static class TbMappingKeys
{
    public const string AccountNumber = JetFieldCatalog.TbAccountNumber;
    public const string AccountName = JetFieldCatalog.TbAccountName;
    public const string ChangeAmount = JetFieldCatalog.TbChangeAmount;
    public const string DebitAmount = JetFieldCatalog.TbDebitAmount;
    public const string CreditAmount = JetFieldCatalog.TbCreditAmount;

    // OpenClose：期初與期末餘額兩欄。
    public const string OpeningBalance = JetFieldCatalog.TbOpeningBalance;
    public const string ClosingBalance = JetFieldCatalog.TbClosingBalance;

    // OpenCloseBySide：期初借貸與期末借貸四欄。
    public const string OpeningDebitBalance = JetFieldCatalog.TbOpeningDebitBalance;
    public const string OpeningCreditBalance = JetFieldCatalog.TbOpeningCreditBalance;
    public const string ClosingDebitBalance = JetFieldCatalog.TbClosingDebitBalance;
    public const string ClosingCreditBalance = JetFieldCatalog.TbClosingCreditBalance;

    public static readonly IReadOnlyList<string> All = JetFieldCatalog.TbMappingKeys;
}

public sealed record CommittedMapping(
    DatasetKind Kind,
    IReadOnlyDictionary<string, string> Mapping,
    string ModeName,
    string SourceBatchId,
    DateTimeOffset CommittedUtc,
    int FormatVersion = MappingMetadataFormat.CurrentVersion,
    GlMappingOptions? GlOptions = null)
{
    /// <summary>
    /// GL 投影時和配對在同一個交易寫下的控制總數（gl_control_total），讀目前已確認的 GL 配對時一起帶出。
    /// 預篩選「分錄金額中有連續 0 的尾數」的 0 的個數由這裡算（<see cref="TrailingZeroThreshold.FromCommittedGl"/>）。
    /// TB 配對與上次確認的配對沒有這份數字，是 null。
    /// </summary>
    public GlTotals? GlTotals { get; init; }

    /// <summary>
    /// 確認配對時寫入 GL 或 TB 的筆數，和那次確認配對回應的筆數相同，讀目前已確認的配對時一起帶出。
    /// 上次確認的配對沒有這個數字，是 null。
    /// </summary>
    public long? ProjectedRowCount { get; init; }
}

public interface IMappingStateStore
{
    Task SaveAsync(string projectId, CommittedMapping mapping, CancellationToken cancellationToken);

    Task<CommittedMapping?> FindAsync(string projectId, DatasetKind kind, CancellationToken cancellationToken);

    /// <summary>
    /// 重新匯入（取代或附加）會讓已確認的配對失效。失效前最後一次確認的配對留在這裡，重開案件時當草稿帶回，
    /// 使用者不必逐欄重選。它不是有效配對，任何計算都不能讀它。沒有儲存這份資料的實作回 null，
    /// 畫面就從空白草稿開始。
    /// </summary>
    Task<CommittedMapping?> FindPreviousAsync(string projectId, DatasetKind kind, CancellationToken cancellationToken) =>
        Task.FromResult<CommittedMapping?>(null);

    /// <summary>
    /// 目前已確認的 GL 配對在確認時存下的日期提醒，和那次確認配對回應的日期提醒相同，重開案件時讓第三步照樣列出。
    /// 這份提醒和已確認的配對一起寫下，也在重新匯入 GL 時一起清掉。沒有存過時回空清單，
    /// 存下的內容讀不出來時丟出 <see cref="System.Text.Json.JsonException"/>。沒有保存這份資料的實作回空清單。
    /// </summary>
    Task<IReadOnlyList<GlDateNotice>> FindGlDateNoticesAsync(string projectId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<GlDateNotice>>([]);
}
