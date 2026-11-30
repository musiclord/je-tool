namespace JET.Domain;

/// <summary>來源欄位裡一個非空值與它出現的次數。整份摘要只會列出有限筆數的值。</summary>
public sealed record MappingValueProfileValue(string Value, long Count);

/// <summary>
/// GL 匯入暫存表裡一個來源欄的值統計，只帶有限筆數的值。BlankCount 包含缺欄、null，以及去掉頭尾空白後是空字串的值。
/// DistinctCount 依去掉頭尾空白後不分大小寫的值分組，比較方式用 <see cref="MappingCodeIdentity"/>，也就是 .NET 的 OrdinalIgnoreCase。
/// </summary>
public sealed record MappingValueProfile(
    string SourceColumn,
    long BlankCount,
    long DistinctCount,
    IReadOnlyList<MappingValueProfileValue> Values,
    bool Truncated);

/// <summary>
/// 唯讀查詢匯入暫存表裡來源欄的值統計，用集合式 SQL 計算。實作只能回傳 <c>limit</c> 筆彙總後的值，
/// 不能把暫存表的全部資料列載入 Application。
/// </summary>
public interface IMappingValueProfileRepository
{
    /// <param name="fillDown">
    /// 這個來源欄勾了往下填補時為 true。計數前先在每份來源內依列序把空白補成上一列的值，規則和確認配對時的填補相同，
    /// 每份來源開頭的空白仍算空白。
    /// </param>
    Task<MappingValueProfile> GetAsync(
        string projectId,
        string batchId,
        string sourceColumn,
        int limit,
        bool fillDown,
        CancellationToken cancellationToken);

    /// <summary>
    /// 明確要求時才核對完整的來源，回傳請求的值裡在來源查不到的那些。往下填補只會複製來源裡已有的值，
    /// 不影響非空白的值存不存在，所以這裡照原樣核對。
    /// </summary>
    Task<IReadOnlyList<string>> FindMissingValuesAsync(
        string projectId,
        string batchId,
        string sourceColumn,
        IReadOnlyList<string> comparisonValues,
        CancellationToken cancellationToken);

    /// <summary>
    /// 同時算出值概況與來源值核對，結果分別和 <see cref="GetAsync"/>、<see cref="FindMissingValuesAsync"/> 相同。
    /// </summary>
    Task<CheckedMappingValueProfile> GetWithSourceValueCheckAsync(
        string projectId,
        string batchId,
        string sourceColumn,
        int limit,
        bool fillDown,
        IReadOnlyList<string> comparisonValues,
        CancellationToken cancellationToken);
}

/// <summary>
/// 值概況與來源值核對一起算出的結果。<c>MissingValues</c> 是要核對的值裡在來源找不到的那些，順序和請求相同。
/// </summary>
public sealed record CheckedMappingValueProfile(MappingValueProfile Profile, IReadOnlyList<string> MissingValues);
