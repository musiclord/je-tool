namespace JET.Domain;

/// <summary>驗證結果或預篩選結果。兩種結果分開存放，只在程式裡用這個值分辨。</summary>
public enum ResultKind
{
    Validation,
    Prescreen
}

/// <summary>
/// 一次資料驗證或預篩選的結果：結果編號、產生時間與完整回應 JSON。
/// 驗證結果存在 validation_result，預篩選結果存在 prescreen_result。<see cref="Kind"/> 不寫進資料庫，
/// 由讀出的那張表決定。project.load 用存下的摘要接續畫面，必要時由後端 renderer 補上衍生欄位。
/// </summary>
public sealed record ResultRecord(
    string ResultId,
    ResultKind Kind,
    DateTimeOffset GeneratedUtc,
    string SummaryJson);

public interface IResultStore
{
    Task SaveAsync(string projectId, ResultRecord record, CancellationToken cancellationToken);

    Task<ResultRecord?> FindLatestAsync(string projectId, ResultKind kind, CancellationToken cancellationToken);
}

/// <summary>
/// 衍生結果是否已失效。true 表示這類結果曾經存在，但上游資料改動後已經失效。
/// 從未執行過時仍是 false，所以不能用最新結果是不是 null 來反推。
/// </summary>
public sealed record AuditResultStaleState(
    bool Validation,
    bool Prescreen,
    bool Filter);

public interface IResultStaleStateStore
{
    /// <summary>
    /// 期末財報準備日變更時清除預篩選、篩選命中與已儲存情境，保留驗證與抽樣。清除結果與把 <paramref name="preparationDate"/>
    /// 記進案件資料庫放在同一筆交易裡。提交前先執行 <paramref name="saveSettings"/> 寫入設定檔，
    /// 它失敗時交易 rollback，資料庫維持原狀。
    /// </summary>
    Task InvalidateForPreparationDateChangeAsync(
        string projectId,
        string? preparationDate,
        Func<CancellationToken, Task> saveSettings,
        CancellationToken cancellationToken);

    Task<AuditResultStaleState> ReadAsync(
        string projectId,
        CancellationToken cancellationToken);

    /// <summary>影響篩選的來源資料變更版本。這個版本只看來源資料，不受其他情境是否已重算影響。</summary>
    Task<string> ReadFilterDataRevisionAsync(string projectId, CancellationToken cancellationToken);
}

/// <summary>
/// 已儲存的篩選情境定義，存在 filter_scenario，最多 10 個。
/// DefinitionJson 是情境的 JSON，包含 name、rationale 與 groups，重開案件時原樣送回畫面。
/// 儲存情境時，這個情境的每條條件只留下這種類型用得到的欄位，這份欄位清單寫在 FilterConditionWireFields。
/// 情境層與條件組層照原內容保留，其他情境存下的內容不動。
/// Position 是畫面上的順序，從 1 起算。<see cref="ScenarioId"/> 是這個情境固定不變的編號，結果依它存放，
/// 移除別的情境時也不會改變。沒有指定時等於 Position，所以一次寫入整批的新清單就是 1 到 n。
/// </summary>
public sealed record SavedFilterScenario(
    int Position,
    string Name,
    string Rationale,
    string DefinitionJson,
    DateTimeOffset SavedUtc)
{
    public int ScenarioId { get; init; } = Position;
}

public interface IFilterScenarioStore
{
    /// <summary>整批取代情境定義並清掉全部結果，篩選結果標成過期。只在情境有問題、結果不能發布時使用。</summary>
    Task ReplaceAllAsync(
        string projectId,
        IReadOnlyList<SavedFilterScenario> scenarios,
        CancellationToken cancellationToken);

    /// <summary>
    /// 移除一個情境。同一個交易裡刪掉它的定義與結果，後面的情境在畫面上的順序往前補。
    /// 其他情境的定義、儲存時間與結果都保持原樣，也不重新計算，結果過期旗標同樣不變。
    /// </summary>
    Task RemoveAsync(
        string projectId,
        SavedFilterScenario scenario,
        CancellationToken cancellationToken);

    /// <summary>
    /// 只改一個情境的名稱、動機、定義與儲存時間，依 <see cref="SavedFilterScenario.ScenarioId"/> 找到那一筆。
    /// 條件沒有改變，所以存好的結果、其他情境與結果過期旗標都不動。
    /// </summary>
    Task RenameAsync(
        string projectId,
        SavedFilterScenario scenario,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<SavedFilterScenario>> ListAsync(
        string projectId,
        CancellationToken cancellationToken);
}
