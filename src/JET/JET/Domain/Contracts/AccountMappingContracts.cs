namespace JET.Domain;

/// <summary>
/// 科目配對表的五個舊版分類名稱，也是五個內建分類的顯示名稱。科目配對寫入 standardized_category 欄時仍用這些名稱，
/// 規則以案件分類樹的分類身分或語意角色判定。
/// </summary>
public static class AccountMappingCategories
{
    public const string Revenue = "Revenue";
    public const string Receivables = "Receivables";
    public const string Cash = "Cash";
    public const string ReceiptInAdvance = "Receipt in advance";
    public const string Others = "Others";

    public static readonly IReadOnlyList<string> All =
        [Revenue, Receivables, Cash, ReceiptInAdvance, Others];

    /// <summary>未預期借貸組合的「對方分類」，指貸方是 Revenue 時，借方那一側對應的科目分類。</summary>
    public static readonly IReadOnlyList<string> CounterpartCategories =
        [Receivables, Cash, ReceiptInAdvance];

    public static bool TryNormalize(string? raw, out string canonical)
    {
        var trimmed = raw?.Trim();
        if (!string.IsNullOrEmpty(trimmed))
        {
            foreach (var category in All)
            {
                if (string.Equals(trimmed, category, StringComparison.OrdinalIgnoreCase))
                {
                    canonical = category;
                    return true;
                }
            }
        }

        canonical = string.Empty;
        return false;
    }
}

/// <summary>
/// 科目配對檔的欄位辨識（import.accountMapping.fromFile）：
/// 確切欄名優先，再比對未認領欄的關鍵字，最後用剩餘欄位的順序。
/// </summary>
public static class AccountMappingColumnResolver
{
    public sealed record Resolution(string CodeColumn, string NameColumn, string CategoryColumn);

    public enum MatchMethod { ExactName, Keyword, Position }
    public sealed record ColumnMatch(string Column, MatchMethod Method);
    public sealed record DetailedResolution(ColumnMatch Code, ColumnMatch Name, ColumnMatch Category)
    {
        public Resolution Columns => new(Code.Column, Name.Column, Category.Column);
    }

    public static Resolution Resolve(IReadOnlyList<string> columns) => AccountMappingColumnMatcher.Resolve(columns);

    public static DetailedResolution ResolveDetailed(IReadOnlyList<string> columns) => AccountMappingColumnMatcher.ResolveDetailed(columns);

}

/// <summary>投影成功的一列科目配對。</summary>
public sealed record AccountMappingRow(
    int SourceRowNumber,
    string AccountNumber,
    string? AccountName,
    string Category,
    string CategoryId,
    string LegacyCategory)
{
    public bool HasExplicitCategory { get; init; } = true;
}

/// <summary>
/// 科目配對的目前狀態。重開案件時用它顯示配對情形，也用它判斷未預期借貸組合的前置條件：
/// HasRevenue 與 HasCounterpart 都成立時才能執行。
/// </summary>
public sealed record AccountMappingState(
    string BatchId,
    int RowCount,
    string FileName,
    DateTimeOffset ImportedUtc,
    bool HasAnyCategory,
    bool HasRevenue,
    bool HasCounterpart,
    int BlankCategoryCount = 0);

/// <summary>配對檔分類欄留白的科目，投影時已歸到 Others。第四步會列出這些科目，讓使用者決定要不要補填。</summary>
public sealed record AccountMappingBlankAccount(string AccountNumber, string? AccountName);

/// <summary>
/// 匯入結果，import.accountMapping.fromFile 的回應依這個型別組成。
/// <paramref name="Categories"/> 是匯入後案件的科目分類。匯入檔帶來新的分類名稱時，這裡已經包含這次新增的自訂分類。
/// </summary>
public sealed record AccountMappingImportResult(
    string BatchId,
    int RowCount,
    IReadOnlyList<string> Columns,
    string FileName,
    DateTimeOffset ImportedUtc,
    AccountCategorySnapshot Categories);

public interface IAccountMappingStore
{
    /// <summary>
    /// 匯入會整份取代原有的科目配對。寫入 staging、投影到 target、寫批次紀錄與新增自訂分類都在同一個交易裡完成。
    /// 分類空白的列保留在 staging，投影成 builtin.others；分類欄裡出現案件還沒有的名稱時，新增為自訂分類。
    /// 任一列無法讀取時整批 rollback，回報 projection_failed 並在訊息裡列出前 10 筆，分類也不會新增。
    /// 同一個科目代號重複出現時，後面的列覆蓋前面的列。
    /// </summary>
    Task<AccountMappingImportResult> ImportAsync(
        string projectId,
        ImportSourceDescriptor source,
        IReadOnlyList<string> columns,
        IAsyncEnumerable<StagingRow> rows,
        CancellationToken cancellationToken);

    Task<AccountMappingState?> FindStateAsync(string projectId, CancellationToken cancellationToken);
}
