namespace JET.Domain;

/// <summary>
/// 目前這一版成功建立的 GL 資料裡，總帳日期空白的分錄。類別是固定的清單，目前只有 blankGlDate。
/// 這個查詢刻意讀整張 <c>gl</c>，連因為期間而未納入測試的分錄也會列出。沒有指定排序時依 entry_id 由小到大排列。
/// </summary>
public interface ISourceQualityPageRepository
{
    Task<PageResult<SourceQualityFindingRow>> GetPageAsync(
        string projectId,
        PageRequest request,
        CancellationToken cancellationToken);
}

/// <summary>
/// 資料缺漏輔助檢視的 keyset 分頁，列出欄位空白或核准日不在期間的分錄。沒有指定排序時依主鍵 entry_id 升冪排列，
/// 也可以依使用者選的欄位排序。<c>category</c> 只能是白名單裡的列舉值，用來決定 WHERE 條件。approvalDateNotInPeriod 需要期間才能查。
/// </summary>
public interface IBlankRecordsPageRepository
{
    Task<PageResult<BlankRecordRow>> GetPageAsync(
        string projectId,
        BlankRecordCategory category,
        string periodStart,
        string periodEnd,
        PageRequest request,
        CancellationToken cancellationToken);
}

/// <summary>
/// 資料缺漏輔助檢視分頁的 category 白名單，對應前端可以送的四個值。把字串解析成列舉並驗證是 handler 的工作。
/// repository 只接受合法的列舉值，所以 SQL 條件只會從固定的幾種裡選，沒有任意字串注入的機會。
/// </summary>
public enum BlankRecordCategory
{
    BlankAccountNumber,
    BlankVoucherNumber,
    BlankDescription,
    ApprovalDateNotInPeriod
}

/// <summary>
/// 完整性全科目的 keyset 分頁，差異為 0 的科目也包含在內。資料驗證報告與底稿 step1 要讀完整份清單時，改用一個查詢一次讀完。
/// 這個介面與 <see cref="ICompletenessDiffPageRepository"/> 共用逐科目比對的 SQL 定義、排序與游標，
/// 差別是不過濾差異。科目名稱的取法和差異頁相同：先取 TB 的名稱，TB 沒有名稱，或科目只在 GL 出現時，改取 GL 的名稱。
/// 每頁筆數有上限。
/// 回傳型別共用 <see cref="CompletenessDiffAccount"/>，欄位包含科目編號、名稱、TB 與 GL 金額、差異，以及是否 GL 有而 TB 無。
/// </summary>
public interface ICompletenessAccountPageRepository
{
    /// <summary>periodStart 與 periodEnd 是查核期間，SQL 不用這兩個值重新判斷期間。GL 彙總只取納入測試的分錄，依據是整理分錄時存好的 <c>is_excluded</c>。</summary>
    Task<PageResult<CompletenessDiffAccount>> GetPageAsync(
        string projectId, int moneyScale, string periodStart, string periodEnd, PageRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// 科目配對檔分類欄留白的科目 keyset 分頁，依 account_number 升冪排列。留白的分類已照舊版做法轉成 Others，
/// 這個分頁只讓使用者看到哪些科目沒填，篩選結果不受影響。
/// </summary>
public interface IAccountMappingBlankPageRepository
{
    Task<PageResult<AccountMappingBlankAccount>> GetPageAsync(
        string projectId, PageRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// 完整性全科目差異的 keyset 分頁，只列差異不等於 0 的科目。科目編號可能空白，所以穩定鍵是依固定順序編的序號 page_row。
/// 這個順序把科目編號空白的列排在最前，試算表那一列在總帳那一列之前，其餘依科目編號升冪。
/// 游標條件寫成展開的布林運算式，沒有使用元組比較。
/// </summary>
public interface ICompletenessDiffPageRepository
{
    /// <summary>periodStart 與 periodEnd 是查核期間，SQL 不用這兩個值重新判斷期間。GL 彙總只取納入測試的分錄，依據是整理分錄時存好的 <c>is_excluded</c>。</summary>
    Task<PageResult<CompletenessDiffAccount>> GetPageAsync(
        string projectId, int moneyScale, string periodStart, string periodEnd, PageRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// 借貸不平傳票的 keyset 分頁，也就是依 voucher_number 分組後 SUM(amount_scaled) 不等於 0 的傳票。
/// 排序鍵是有索引的 voucher_number，升冪排列。游標條件寫成展開的布林運算式，沒有使用元組比較。
/// </summary>
public interface IVoucherBalancePageRepository
{
    /// <summary>periodStart 與 periodEnd 是查核期間，SQL 不用這兩個值重新判斷期間。借貸不平測試只看納入測試的分錄，依據是整理分錄時存好的 <c>is_excluded</c>。範圍和 validate.run 計數時相同。</summary>
    Task<PageResult<UnbalancedVoucher>> GetPageAsync(
        string projectId, int moneyScale, string periodStart, string periodEnd, PageRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// 已儲存情境的命中（filter_hit）行層明細的 keyset 分頁。排序鍵是 entry_id，升冪排列。
/// 游標條件寫成展開的布林運算式 <c>AND g.entry_id &gt; @cursor</c>，@cursor 綁成 long，第一頁省略這個條件。
/// filter_hit 依 scenario_id 接上 filter_scenario 取得位置，主鍵 (scenario_id, entry_id) 涵蓋這個查詢的索引搜尋。
/// 某個位置在 filter_scenario 有定義、但 filter_hit 還沒有任何列時，由 Application handler 先用
/// <see cref="JET.Domain.IFilterHitMaterializer"/> 補算並寫入，再呼叫這個方法。補算交給 handler，Infrastructure 就不必反向依賴 Application。
/// </summary>
public interface IFilterHitsPageRepository
{
    Task<PageResult<FilterHitRow>> GetPageAsync(
        string projectId, int scenarioPosition, int moneyScale, PageRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// 單一 row-tag 預篩選規則的完整命中明細。規則鍵由 Application 依
/// <see cref="PrescreenRuleKeys.FilterableKeys"/> 白名單驗證。repository 用的條件與預篩選、篩選來自同一份定義，
/// 範圍是本期納入測試的分錄，依 entry_id 升冪做 keyset 分頁。
/// </summary>
public interface IPrescreenPageRepository
{
    Task<PageResult<PrescreenHitRow>> GetPageAsync(
        string projectId,
        string ruleKey,
        FilterConditionContext context,
        PageRequest request,
        CancellationToken cancellationToken);

    /// <summary>
    /// 用同一份 row-tag 條件做的集合式統計：傳票層是不重複的 voucher_number 數，
    /// 行層是命中的 GL 分錄數。Pre-screening_Report 的 E 欄與 F 欄分別使用這兩個值。
    /// </summary>
    Task<PrescreenHitCounts> GetCountsAsync(
        string projectId,
        string ruleKey,
        FilterConditionContext context,
        CancellationToken cancellationToken);
}

public sealed record PrescreenHitCounts(long VoucherHitCount, long RowHitCount);

/// <summary>
/// 資料可靠性測試樣本（inf_sample）行層明細的 keyset 分頁。排序鍵是主鍵 entry_id，升冪排列。
/// 游標條件寫成展開的布林運算式 <c>AND g.entry_id &gt; @cursor</c>，@cursor 綁成 long，第一頁省略這個條件。
/// 樣本表以 (result_id, entry_id) 累積每一次資料驗證的樣本，所以呼叫端必須明確提供 <c>resultId</c>。
/// 這樣正式報告才能確定資料屬於指定的那一次資料驗證，repository 也不會自行挑選「最新一次」。
/// </summary>
public interface IInfSamplePageRepository
{
    Task<PageResult<InfSampleRow>> GetPageAsync(
        string projectId, string resultId, int moneyScale, PageRequest request, CancellationToken cancellationToken);
}
