namespace JET.Domain;

public sealed record GlPopulationStats(
    long GlRowCount,
    long VoucherCount,
    long TotalDebitScaled,
    long TotalCreditScaled,
    long NetScaled);

/// <summary>gl 表的全部分錄，包含因期間或過帳狀態未納入測試的列。</summary>
public sealed record GlRawPopulationTotals(
    long RowCount,
    long TotalDebitScaled,
    long TotalCreditScaled);

/// <summary>納入測試、供審計程序使用的 GL 分錄。</summary>
public sealed record ValidationGlTotals(
    long RowCount,
    long VoucherCount,
    long TotalDebitScaled,
    long TotalCreditScaled,
    long NetScaled);

/// <summary>raw 裡未納入 GL 的列數，以及各個互斥原因的計數。</summary>
public sealed record GlExcludedPopulationTotals(
    long RowCount,
    long ByPeriodCount,
    long ByPostingStatusCount);

/// <summary>validate.run 對三組分錄算出的固定摘要：raw 是 gl 表的全部分錄，gl 是納入測試的分錄，excluded 是未納入測試的分錄。</summary>
public sealed record GlPopulationSummary(
    GlRawPopulationTotals Raw,
    ValidationGlTotals Gl,
    GlExcludedPopulationTotals Excluded);

/// <summary>完整性測試逐科目比對的一列，同時供全科目報表與差異頁使用。
/// AccountName 先取 TB 的名稱。TB 沒有名稱或科目只在 GL 出現時改取 GL 的名稱，TB 與 GL 都沒有名稱時是 null。
/// NotInTb 為 true 表示這個科目 GL 有、TB 沒有，為 false 表示 TB 裡有這個科目。</summary>
public sealed record CompletenessDiffAccount(
    string AccountNumber,
    string? AccountName,
    long TbAmountScaled,
    long GlAmountScaled,
    long DiffScaled,
    bool NotInTb);

/// <summary>存入筆數與合計核對中，單側的筆數與借貸合計。</summary>
public sealed record CompletenessPopulationTotals(
    long RowCount,
    long TotalDebitScaled,
    long TotalCreditScaled);

/// <summary>完整性測試的存入筆數與合計核對：確認配對時算出的筆數與合計，對上驗證時從存下的分錄重新計算的數字。</summary>
public sealed record CompletenessStoredTotals(
    CompletenessPopulationTotals EligibleSource,
    CompletenessPopulationTotals Gl,
    bool RowCountMatch,
    bool AmountMatch);

/// <summary>借貸不平測試（voucher_balance_test）找出的一張不平傳票，借貸合計與差額都是 scaled 值。</summary>
public sealed record UnbalancedVoucher(
    string? VoucherNumber,
    long DebitScaled,
    long CreditScaled,
    long DiffScaled);

/// <summary>
/// 不平傳票依傳票號碼與總帳日期彙總的一列，供底稿 Step 1-1 明細表使用，舊版 JET 也是依這兩欄彙總。
/// 借方與貸方合計都是非負的 scaled 值，正負號由寫出端照舊版的顯示方式處理。
/// </summary>
public sealed record UnbalancedVoucherDateRow(
    string? VoucherNumber,
    string? GlDate,
    long DebitScaled,
    long CreditScaled);

/// <summary>
/// 資料缺漏輔助檢視（blank_records_test）的一筆異常列。四個旗標標明命中了哪些檢查，可以同時命中多項。
/// <see cref="ApprovalDate"/> 是傳票核准日，「核准日不在期間」的明細會顯示它，使用者才看得出落在哪一天。
/// <see cref="ApprovalDateRawValue"/> 只在「核准日不在期間」的明細頁有值：傳票核准日配對了來源欄，這一列卻沒有核准日，
/// 而來源那一格又不是空白，也就是讀不成日期時，這裡放來源的原文，太長時只留開頭。畫面靠它分開「讀不成」與「空白」。
/// 筆數、異常類別、報告與底稿都不讀它。
/// </summary>
public sealed record BlankRecordRow(
    string? VoucherNumber,
    string? AccountNumber,
    string? GlDate,
    string? Description,
    bool BlankAccountNumber,
    bool BlankVoucherNumber,
    bool BlankDescription,
    bool ApprovalDateNotInPeriod,
    long EntryId = 0,
    string? ApprovalDate = null,
    string? ApprovalDateRawValue = null);

/// <summary>在納入測試的分錄裡，同一個非空白傳票號碼出現在多個總帳日期時給使用者的提醒，流程照常繼續。</summary>
public sealed record VoucherNumberAcrossGlDatesCounts(long VoucherNumberCount, long EntryCount);

/// <summary>資料驗證的結果，裡面帶的明細列數量有上限。<see cref="ApprovalDateNotInPeriodCount"/> 為 null 表示傳票核准日不可用，所以沒有檢查「核准日不在期間」。</summary>
public sealed record ValidationRunResult(
    GlPopulationStats Stats,
    GlPopulationSummary PopulationSummary,
    long CompletenessDiffAccountCount,
    IReadOnlyList<CompletenessDiffAccount> CompletenessDiffAccounts,
    long UnbalancedVoucherCount,
    int InfSampleCount,
    long BlankAccountNumberCount,
    long BlankVoucherNumberCount,
    long BlankDescriptionCount,
    long? ApprovalDateNotInPeriodCount,
    long SourceQualityFindingCount,
    IReadOnlyList<UnbalancedVoucher> UnbalancedVouchers,
    IReadOnlyList<BlankRecordRow> BlankRecordRows,
    CompletenessStoredTotals? StoredTotals,
    VoucherNumberAcrossGlDatesCounts? VoucherNumberAcrossGlDates = null);
