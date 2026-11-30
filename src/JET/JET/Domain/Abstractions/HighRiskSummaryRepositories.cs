namespace JET.Domain;

/// <summary>
/// 高風險條件彙總行層的 keyset 分頁，每次都即時查詢資料庫，每頁分兩段查詢。
/// 第一段取本頁「命中傳票的所有分錄」，也就是 voucher_number 屬於任一命中分錄所在傳票的全部 GL 分錄，
/// 包含這些傳票裡沒有命中任何情境的分錄，但排除 voucher_number 為 NULL 的分錄。沒有指定排序時依 entry_id 升冪排列，
/// 也可以依使用者選的欄位排序。游標條件寫成展開的布林運算式，再加上 LimitClause。
/// 第二段用本頁的 entry_id 查出各分錄命中的情境位置（filter_scenario.position）。
/// <c>scenarioPositions</c> 是查詢範圍。null 表示全部情境，畫面查詢用的就是這種。非 null 時最多只能包含
/// <see cref="FilterScenarioLimits.MaxSavedScenarios"/> 個已驗證的位置，而且只用這些位置判斷哪些傳票命中，回傳的 PositionsByEntry 也只包含這些位置。
///
/// 回傳三樣東西。Page 是 <see cref="RowTagRow"/> 的分頁，裡面沒有 entry_id。EntryIds 和 Page.Rows 的順序與長度相同，游標鍵由 reader 另外取得。
/// PositionsByEntry 是每筆分錄依序排列、不重複的命中位置，沒有命中的分錄不在 dict 裡。
/// Application handler 依索引把 rows[i] 對到 EntryIds[i]，再附上對應的 matchedPositions，沒有命中的分錄補空陣列。
/// 資料庫裡的篩選結果已失效時，由 handler 先用 materializer 重新寫入，再呼叫這個介面。結果仍然有效但沒有任何命中時，照樣沿用這份零筆結果。
/// 重新寫入交給 handler 處理，Infrastructure 就不必反向依賴 Application。
/// </summary>
public interface IHighRiskSummaryRowPageRepository
{
    Task<(PageResult<RowTagRow> Page, IReadOnlyList<long> EntryIds, IReadOnlyDictionary<long, IReadOnlyList<int>> PositionsByEntry)> GetPageAsync(
        string projectId, GlPopulationContext context, PageRequest request,
        IReadOnlyList<int>? scenarioPositions, CancellationToken cancellationToken);
}

/// <summary>
/// 高風險條件彙總傳票層的 keyset 分頁，每次都即時查詢資料庫，每頁分兩段查詢。
/// 第一段取本頁命中的傳票：依 voucher_number 分組，彙總 MIN(gl_date)、MIN(created_by)，以及這張傳票全部 GL 分錄的
/// SUM(debit_amount_scaled)，再用 EXISTS(filter_hit) 篩出命中的傳票。沒有指定排序時依 voucher_number 升冪排列，
/// 也可以依使用者選的欄位排序。游標條件寫成展開的布林運算式，再加上 LimitClause。
/// 第二段用本頁的傳票號碼查出各傳票命中的情境位置（DISTINCT filter_scenario.position）。
/// <c>scenarioPositions</c> 是查詢範圍。null 表示全部情境，畫面查詢用的就是這種。非 null 時最多只能包含
/// <see cref="FilterScenarioLimits.MaxSavedScenarios"/> 個已驗證的位置，而且只用這些位置判斷哪些傳票命中，回傳的 PositionsByDoc 也只包含這些位置。
/// 兩段查詢都排除 voucher_number 為 NULL 的分錄，第二段又只查本頁的傳票，所以每張傳票的命中位置不會缺漏，也不會多算。
///
/// 回傳 Page 與 PositionsByDoc。Page 是 VoucherTagRow 的分頁，游標鍵由 reader 另外取得。
/// PositionsByDoc 是每張傳票依序排列、不重複的命中位置，空頁時是空的 dict。Application handler 依傳票號碼對齊，附上 matchedPositions。
/// 資料庫裡的篩選結果已失效時，由 handler 先用 materializer 重新寫入，再呼叫這個介面。結果仍然有效但沒有任何命中時，照樣沿用這份零筆結果。
/// 重新寫入交給 handler 處理，Infrastructure 就不必反向依賴 Application。
/// </summary>
public interface IHighRiskSummaryVoucherPageRepository
{
    Task<(PageResult<VoucherTagRow> Page, IReadOnlyDictionary<string, IReadOnlyList<int>> PositionsByDoc)> GetPageAsync(
        string projectId, GlPopulationContext context, PageRequest request,
        IReadOnlyList<int>? scenarioPositions, CancellationToken cancellationToken);
}

/// <summary>
/// 查詢高風險條件彙總情境摘要的命中數。每次都即時從 filter_hit 用 GROUP BY 算出每個情境位置的
/// 傳票層命中數（JOIN gl 後算 COUNT(DISTINCT voucher_number)）與行層命中數（COUNT(*)）。
/// 回傳的 dict 只有有命中的位置，沒有命中的位置由 Application handler 補 0。
/// 資料庫裡的篩選結果已失效時，由 handler 先用 materializer 重新寫入，再呼叫這個方法。結果仍然有效但沒有任何命中時，照樣沿用這份零筆結果。
/// 重新寫入交給 handler 處理，Infrastructure 就不必反向依賴 Application。
/// </summary>
public interface IHighRiskSummaryScenariosRepository
{
    Task<IReadOnlyDictionary<int, (long VoucherHitCount, long RowHitCount)>> GetCountsAsync(
        string projectId, CancellationToken cancellationToken);

    /// <summary>
    /// 指定情境的整張命中傳票分錄數，也就是命中列所屬、有傳票號碼的傳票在 GL 中的全部分錄，範圍和 Criteria Selection
    /// 工作表寫出的列相同。呼叫端只傳以整張傳票計數的情境位置，沒有命中的位置不會出現在回傳的 dict。
    /// </summary>
    Task<IReadOnlyDictionary<int, long>> GetWholeVoucherRowCountsAsync(
        string projectId, IReadOnlyList<int> scenarioPositions, CancellationToken cancellationToken);

    /// <summary>
    /// 各情境命中列中傳票號碼空白的分錄數。傳票號碼空白的分錄不屬於任何一張傳票，所以會算進行層命中數，卻不會寫進
    /// Criteria Selection 工作表，報告摘要頁依這個數字加一列說明。沒有這種命中的位置不會出現在回傳的 dict。
    /// 正式實作會覆寫這個方法，預設實作只給不匯出報告的測試替身用。
    /// </summary>
    Task<IReadOnlyDictionary<int, long>> GetBlankVoucherNumberHitRowCountsAsync(
        string projectId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<int, long>>(new Dictionary<int, long>());
}
