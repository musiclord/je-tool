namespace JET.Domain;

/// <summary>
/// query.sourceQualityPage 的一筆結果，來自目前這一版成功建立的 GL 資料。
/// EntryId 只用來組分頁游標，不放進回應。SourceRowNumber 是來源檔實際的列號。
/// </summary>
public sealed record SourceQualityFindingRow(
    string Category,
    int SourceRowNumber,
    string SourceLabel,
    string? VoucherNumber,
    string? AccountNumber,
    string? GlDate,
    string? Description,
    long EntryId);

/// <summary>
/// query.filterHitsPage 的一列命中明細。
/// 這是位置式記錄，欄序對應回應的 wire row。金額是 scaled 整數，顯示換算由 handler 負責。
/// EntryId 是這筆分錄的 entry_id，不放進 wire row，只用來編分頁游標與讀取這一列的 RDE 值。
/// </summary>
public sealed record FilterHitRow(
    string? VoucherNumber,
    string? LineItem,
    string? GlDate,
    string? AccountNumber,
    string? AccountName,
    long AmountScaled,
    string DrCr,
    string? Description,
    long EntryId = 0);

/// <summary>query.prescreenPage 的一列命中分錄。entry_id 既是穩定的列識別，也是 keyset 游標的來源。</summary>
public sealed record PrescreenHitRow(
    long EntryId,
    string? VoucherNumber,
    string? LineItem,
    string? GlDate,
    string? AccountNumber,
    string? AccountName,
    long AmountScaled,
    string DrCr,
    string? Description);

/// <summary>
/// query.infSamplePage 的一列 INF 抽樣明細。
/// 借方與貸方金額分成 debit_amount_scaled 與 credit_amount_scaled 兩欄，都是 scaled 整數，顯示換算由 handler 負責。
/// EntryId 是這筆分錄的 entry_id，不放進 wire row。分頁時用它編游標，也用它讀這一列的 RDE 值，
/// 以及 INF 報告與底稿要用的來源原始列。
/// SourceModule 與 DrCr 是 GL 整理後的分錄來源與借貸方向，只給 INF 報告主表與底稿 step2 可靠性測試用，也不放進 wire row。
/// </summary>
public sealed record InfSampleRow(
    string? VoucherNumber,
    string? AccountNumber,
    string? AccountName,
    long DebitScaled,
    long CreditScaled,
    string? GlDate,
    string? ApprovalDate,
    string? CreatedBy,
    string? ApprovedBy,
    string? Description,
    long EntryId = 0,
    string? SourceModule = null,
    string? DrCr = null);

/// <summary>
/// query.highRiskSummaryVoucherPage 的高風險條件彙總傳票列。matchedPositions 由 handler 另外附上，
/// 分頁游標的穩定鍵直接用這筆記錄的 VoucherNumber。voucherTotal 是傳票借方總額的 scaled 整數。
/// </summary>
public sealed record VoucherTagRow(
    string? VoucherNumber,
    string? GlDate,
    string? CreatedBy,
    long VoucherTotalScaled);

/// <summary>
/// query.highRiskSummaryRowPage 的高風險條件彙總分錄列，包含命中傳票的所有分錄。matchedPositions 由 handler 另外附上，
/// 游標鍵 entry_id 不在這筆記錄裡，由倉儲另外讀出並分開回傳，用來編游標與對上命中位置。amount 是帶正負號的 scaled 整數。
/// </summary>
public sealed record RowTagRow(
    string? VoucherNumber,
    string? LineItem,
    string? GlDate,
    string? ApprovalDate,
    string? CreatedBy,
    string? ApprovedBy,
    string? AccountNumber,
    string? AccountName,
    long AmountScaled,
    string? Description);
