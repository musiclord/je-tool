namespace JET.Domain;

/// <summary>
/// 授權編製人員清單的欄位辨識（import.authorizedPreparer.fromFile）：
/// 來源欄位必須由呼叫端明確指定，程式不會自己猜姓名欄，也不會改用第一欄。
/// </summary>
public static class AuthorizedPreparerColumnResolver
{
    public static string Resolve(IReadOnlyList<string> columns, string? sourceColumn = null)
    {
        if (columns.Count < 1)
        {
            throw new JetActionException(
                JetErrorCodes.ProjectionFailed, "授權編製人員清單需至少一個人員識別欄位。");
        }

        if (string.IsNullOrWhiteSpace(sourceColumn))
            throw new JetActionException(JetErrorCodes.InvalidPayload,
                "請選擇與 GL 傳票建立人員一致的人員識別欄位，再重新匯入。", field: "sourceColumn");
        if (!columns.Contains(sourceColumn, StringComparer.Ordinal))
            throw new JetActionException(JetErrorCodes.InvalidPayload,
                "選取的人員識別欄位已不存在，請重新選擇來源欄位。", field: "sourceColumn");
        return sourceColumn;
    }
}
/// <summary>匯入結果，import.authorizedPreparer.fromFile 的回應依這個型別組成。</summary>
public sealed record AuthorizedPreparerImportResult(
    string BatchId, int RowCount, string FileName, DateTimeOffset ImportedUtc)
{
    public string? SourceColumn { get; init; }
    public int SourceRowCount { get; init; }
    public int BlankRowCount { get; init; }
    public int DuplicateRowCount { get; init; }
    public long? MatchedPreparerCount { get; init; }
}

/// <summary>
/// 授權編製人員清單的目前狀態，供 project.load 重開案件時顯示已匯入的筆數。
/// 清單另外保存匯入統計，沒有匯入統計時這些欄位是 null。還沒確認 GL 建立人員配對時，比對數是 null。
/// 名單為空時整個狀態是 null，所以有這個物件時 RowCount 一定大於 0。
/// </summary>
public sealed record AuthorizedPreparerState(long RowCount)
{
    public string? SourceColumn { get; init; }
    public int? SourceRowCount { get; init; }
    public int? BlankRowCount { get; init; }
    public int? DuplicateRowCount { get; init; }
    public long? MatchedPreparerCount { get; init; }
}

/// <summary>
/// 授權編製人員清單的匯入與計數。授權清單就是一組名稱，存在以 name 為主鍵的 authorized_preparer 資料表。
/// 它不屬於 import_batch 的 dataset_kind，所以這個 store 只寫 staging 與 target。
/// </summary>
public interface IAuthorizedPreparerStore
{
    /// <summary>移除授權清單與相依結果；保留 GL、TB、驗證及情境定義。</summary>
    Task ClearAsync(string projectId, CancellationToken cancellationToken);

    /// <summary>
    /// 匯入會整份取代原有的清單。清掉舊的 staging 與 target、清掉依賴它的規則結果、串流寫入 staging 再投影到 target，
    /// 全部在同一個交易裡完成。姓名先去掉頭尾空白，空白列略過，重複的姓名依主鍵 name 只留一筆。
    /// </summary>
    Task<AuthorizedPreparerImportResult> ImportAsync(
        string projectId,
        ImportSourceDescriptor source,
        IReadOnlyList<string> columns,
        IAsyncEnumerable<StagingRow> rows,
        CancellationToken cancellationToken);

    /// <summary>授權清單的筆數。清單為空時，非授權編製人員的預篩選規則不會執行。</summary>
    Task<long> CountAsync(string projectId, CancellationToken cancellationToken);

    /// <summary>
    /// 供 project.load 重開案件時使用。名單已匯入時回傳 <see cref="AuthorizedPreparerState"/>，RowCount 是名單筆數；
    /// 還沒匯入、也就是 0 筆時回傳 null。筆數直接取 authorized_preparer 的 COUNT，fileName 與 importedUtc 不會存進資料庫。
    /// </summary>
    Task<AuthorizedPreparerState?> FindStateAsync(string projectId, CancellationToken cancellationToken);
}
