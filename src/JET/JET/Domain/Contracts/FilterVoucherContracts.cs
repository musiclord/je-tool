namespace JET.Domain;

/// <summary>條件在情境裡的位置（第幾組、第幾條），供傳票明細說明「本列符合哪些條件」與錯誤定位。</summary>
public sealed record FilterConditionPosition(int Group, int Rule);

/// <summary>命中傳票的摘要。<paramref name="VoucherTotalScaled"/> 是這張傳票在期間內全部分錄的借方總額（scaled 整數），供「傳票總額」排序。</summary>
public sealed record FilterVoucherSummary(string VoucherNumber, string? GlDate, long HitRowCount, long TotalRowCount, long VoucherTotalScaled = 0);

/// <summary>
/// 命中傳票展開後的一列分錄。命中列以外的列是同一張傳票的參考列。PrimaryConditions 是決定命中的條件，
/// VoucherConditions 是整張傳票條件。
/// </summary>
public sealed record FilterVoucherDetail(long EntryId, string VoucherNumber, string? LineItem,
    string? GlDate, string? ApprovalDate, string? AccountNumber, string? AccountName,
    string? Description, long AmountScaled, string DrCr, bool IsHit)
{
    public IReadOnlyList<FilterConditionPosition> PrimaryConditions { get; init; } = [];
    public IReadOnlyList<FilterConditionPosition> VoucherConditions { get; init; } = [];
}
public sealed record FilterVoucherPage(IReadOnlyList<FilterVoucherSummary> Vouchers,
    IReadOnlyList<FilterVoucherDetail> Details, string? NextKey, long? TotalCount = null);

/// <summary>
/// 情境選出命中分錄時實際送進資料庫的條件：從 FROM 起的查詢文字，以及依序綁定的參數值。
/// </summary>
public sealed record FilterConditionSql(string Sql, IReadOnlyList<FilterConditionSqlParameter> Parameters);

/// <summary>條件裡的一個參數：查詢文字裡的名稱與綁定的值。</summary>
public sealed record FilterConditionSqlParameter(string Name, object Value);

public interface IFilterVoucherRepository
{
    /// <summary>
    /// 組出這個情境選出命中分錄的條件。這個方法只產生 SQL 文字與參數，不會讀取資料庫。
    /// 篩選範圍的條件與情境條件，都和儲存命中時用的是同一份。
    /// </summary>
    FilterConditionSql BuildConditionSql(FilterScenarioSpec scenario, FilterConditionContext context);

    Task<string> ReadRevisionAsync(string projectId, CancellationToken ct);

    /// <param name="countWholeVoucherRows">
    /// 為真時，傳票摘要的符合分錄數改用整張傳票的分錄數，排序與搜尋也用這個值，算法和 Criteria Selection 摘要相同。
    /// </param>
    Task<FilterVoucherPage> ReadAsync(string projectId, FilterScenarioSpec scenario, FilterConditionContext context,
        string? voucherNumber, PageRequest request, bool countWholeVoucherRows, CancellationToken ct);

    /// <summary>
    /// 讀取已儲存情境的同一份傳票頁。命中與符合第幾組第幾條直接讀儲存時存下的結果，不再重新判斷條件，
    /// 傳票的分錄數、總額與日期則仍從 GL 讀取。
    /// <paramref name="scenario"/> 只用來分辨每條是主要條件還是整張傳票條件。
    /// </summary>
    Task<FilterVoucherPage> ReadSavedAsync(string projectId, int scenarioId, FilterScenarioSpec scenario,
        FilterConditionContext context, string? voucherNumber, PageRequest request, bool countWholeVoucherRows, CancellationToken ct);
}
