namespace JET.Domain;

/// <summary>同一版篩選結果使用的篩選範圍。</summary>
public enum GlPopulationScope
{
    AuditPeriod
}

/// <summary>前後端傳遞與寫入資料庫時用的 populationScope 值，以及寫進工作底稿的顯示名稱。</summary>
public static class GlPopulationScopeValues
{
    public const string AuditPeriod = "auditPeriod";

    public static string ToValue(GlPopulationScope scope) => scope switch
    {
        GlPopulationScope.AuditPeriod => AuditPeriod,
        _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, "未知的 GL 母體範圍。")
    };

    public static string DisplayName(GlPopulationScope scope) => scope switch
    {
        GlPopulationScope.AuditPeriod => "查核期間",
        _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, "未知的 GL 母體範圍。")
    };

    public static bool TryParse(string? value, out GlPopulationScope scope)
    {
        scope = value switch
        {
            AuditPeriod => GlPopulationScope.AuditPeriod,
            _ => default
        };

        return value is AuditPeriod;
    }
}

/// <summary>
/// 只描述篩選範圍所需的精簡上下文。高風險條件彙總，以及其他只需要依篩選範圍取出分錄的查詢，
/// 不需要知道金額倍率、假日或篩選條件，所以不傳整個 <see cref="FilterConditionContext"/>。
/// </summary>
public sealed record GlPopulationContext(
    GlPopulationScope PopulationScope,
    string PeriodStart,
    string PeriodEnd);

/// <summary>
/// filter.preview 的執行上下文與結果。filter.preview 是不留狀態的查詢，只算命中筆數與不重複的傳票數，
/// 再取最多 50 筆預覽，結果不會寫進資料庫。命中由 filter.commit 與 filter.scenario.save 這類儲存情境的 action 寫進 filter_hit。
/// PeriodStart 與 PeriodEnd 固定界定查核期間內要納入的分錄，兩者都是案件的必填欄位。
/// </summary>
public sealed record FilterConditionContext(
    int MoneyScale,
    string? PrepStartDate,
    string PeriodStart,
    string PeriodEnd,
    IReadOnlyList<int>? NonWorkingDays = null,
    GlPopulationScope PopulationScope = GlPopulationScope.AuditPeriod)
{
    public DateParseOptions DateParseOptions { get; init; } = DateParseOptions.Default;

    /// <summary>
    /// 攸關資料元素條件（type:"typed"）與其他用到攸關資料元素欄位的條件，編譯時需要的欄位清單，記錄每個 fieldId 的值是哪一種。
    /// 預設是空集合，這時用到這類欄位的條件會在編譯前就失敗，以免默默編出錯誤的 SQL。
    /// 清單唯一的來源是目前案件已確認 GL 配對裡的攸關資料元素欄位定義，沒有另外維護的欄位目錄。
    /// </summary>
    public IReadOnlyList<GlRdeFieldMetadata> RdeFields { get; init; } = [];

    /// <summary>
    /// 預篩選「分錄金額中有連續 0 的尾數」要求的 0 的個數，由已確認 GL 配對的控制總數算出。
    /// 預篩選報告則用那次預篩選記下的個數。值是 null 時，用到這條規則的條件在編譯時就會丟出例外，以免默默換成別的個數。
    /// </summary>
    public int? ZerosThreshold { get; init; }
}

public sealed record FilterPreviewRow(
    string? VoucherNumber,
    string? LineItem,
    string? GlDate,
    string? AccountNumber,
    string? AccountName,
    string? Description,
    long AmountScaled,
    string DrCr);

public sealed record FilterPreviewResult(
    long Count,
    long VoucherCount,
    IReadOnlyList<FilterPreviewRow> PreviewRows)
{
    /// <summary>命中列所屬、有傳票號碼的傳票在 GL 中的全部分錄數。只有用整張傳票計數的情境才有值。</summary>
    public long? WholeVoucherRowCount { get; init; }
}

public interface IFilterHitRepository
{
    Task<FilterPreviewResult> PreviewAsync(
        string projectId,
        FilterScenarioSpec scenario,
        FilterConditionContext context,
        CancellationToken cancellationToken);

    /// <summary>
    /// 命中列所屬、有傳票號碼的傳票在 GL 中的全部分錄數，範圍和 Criteria Selection 工作表寫出的列相同。
    /// 傳票號碼空白的命中列不屬於任何傳票，所以不算在內。
    /// </summary>
    Task<long> CountWholeVoucherRowsAsync(
        string projectId,
        FilterScenarioSpec scenario,
        FilterConditionContext context,
        CancellationToken cancellationToken);
}

/// <summary>
/// filter.commit 寫入命中結果時的一個輸入，內容是已解析的情境 spec 與它在情境清單裡的位置。
/// 把 definition JSON 解析成 spec 是 Application 層的工作（FilterScenarioPayloadParser）。
/// Infrastructure 的 materializer 只接收 Domain 型別，不反向依賴 Application，因為分層規則是 Infrastructure 只引用 Domain。
/// </summary>
public sealed record MaterializableScenario(int Position, FilterScenarioSpec Spec)
{
    /// <summary>結果表存放這個情境結果時用的編號。沒有指定時等於位置，和一次寫入整批的新清單相同。</summary>
    public int ScenarioId { get; init; } = Position;
}

/// <summary>
/// filter.commit 整批發布的一個項目。整批發布時，情境定義與命中的 entry_id 必須由同一個 provider
/// 在同一個交易裡替換，失敗或取消時保留前一個完整的版本。
/// </summary>
public sealed record FilterCommitItem(
    SavedFilterScenario Definition,
    FilterScenarioSpec Spec);

public interface IFilterCommitRepository
{
    Task CommitAsync(
        string projectId,
        IReadOnlyList<FilterCommitItem> items,
        FilterConditionContext context,
        CancellationToken cancellationToken);

    /// <summary>
    /// 儲存或修改一個情境。在同一個交易裡換掉這個情境的定義、命中，以及每筆分錄符合第幾組第幾條的紀錄。
    /// 其他情境的定義與結果都不動，也不重新計算，結果過期旗標維持原值。
    /// </summary>
    Task SaveOneAsync(
        string projectId,
        FilterCommitItem item,
        FilterConditionContext context,
        CancellationToken cancellationToken);
}

/// <summary>
/// filter.commit 寫入命中結果的介面：把每個已儲存情境命中的 entry_id 寫進
/// filter_hit，供 query.filterHitsPage 做 keyset 分頁查詢。這個介面和 IFilterHitRepository 一樣放在 Domain，
/// 讓 Application handler 可以注入，provider 的實作與路由放在 Infrastructure。
/// </summary>
public interface IFilterHitMaterializer
{
    /// <summary>
    /// replaceAll 為 true 時替換整個案件的命中，並清除篩選失效旗標。為 false 時只替換 scenarios 裡的情境位置，
    /// 這樣只重算選到的情境，不修改其他情境的命中，也不把整個案件的旗標改成已更新。刪除、寫入與旗標更新必須在同一個交易裡完成。
    /// </summary>
    Task MaterializeAsync(
        string projectId,
        IReadOnlyList<MaterializableScenario> scenarios,
        FilterConditionContext context,
        CancellationToken cancellationToken,
        bool replaceAll = true);
}
