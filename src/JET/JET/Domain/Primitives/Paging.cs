using System.Text;

namespace JET.Domain;

/// <summary>
/// keyset 分頁用的游標，記錄上一頁最後一列的排序鍵，呼叫端只要原樣傳回，不必解讀內容。
/// 鍵值先轉成 UTF-8 再做 Base64，避免科目代號裡的 *、傳票號碼裡的符號等字元弄亂回應裡的字串。
/// 這裡只有純函式，和使用哪種資料庫無關。
///
/// 沒有排序時游標只裝穩定鍵（傳票號碼、科目編號或 entry_id）。有排序時用複合游標：排序鍵名、方向、
/// 排序值是否空、排序值、穩定鍵，用不可見的分隔字元接起來再 Base64。解碼時核對鍵名與方向，
/// 換了排序就不能沿用舊游標。
/// </summary>
public static class PageCursor
{
    private const char Separator = '\u001f';
    private const string CompositeTag = "c";

    public static string Encode(string key) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(key));

    /// <summary>
    /// cursor 是 null 或空字串時回傳 false，表示這是首頁，沒有游標條件。格式不符時也回傳 false，
    /// handler 再用 <see cref="IsMalformed"/> 分辨出這種情況並回報參數錯誤，所以壞游標不會被當成首頁。
    /// </summary>
    public static bool TryDecode(string? cursor, out string key)
    {
        key = string.Empty;
        if (string.IsNullOrEmpty(cursor))
        {
            return false;
        }

        try
        {
            key = Encoding.UTF8.GetString(Convert.FromBase64String(cursor));
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// 判斷游標是否損壞：有傳入 cursor、內容不是空的卻無法解碼時回傳 true。首頁的 cursor 是 null 或空字串，不算損壞。
    /// handler 依這個結果明確回報 invalid_payload 參數錯誤，不會默默改回首頁。
    /// </summary>
    public static bool IsMalformed(string? cursor) =>
        !string.IsNullOrEmpty(cursor) && !TryDecode(cursor, out _);

    public static string EncodeComposite(PageCursorKey key) =>
        Encode(string.Join(
            Separator,
            CompositeTag,
            key.SortKey,
            key.Direction == PageSortDirection.Descending ? "desc" : "asc",
            key.SortIsNull ? "1" : "0",
            key.SortValue,
            key.StableKey));

    /// <summary>解碼後的字串是不是複合游標（帶排序）。</summary>
    public static bool IsComposite(string decoded) =>
        decoded.StartsWith(CompositeTag + Separator, StringComparison.Ordinal);

    public static bool TryDecodeComposite(string? cursor, out PageCursorKey key)
    {
        key = null!;
        if (!TryDecode(cursor, out var decoded) || !IsComposite(decoded))
        {
            return false;
        }

        var parts = decoded.Split(Separator, 6);
        if (parts.Length != 6)
        {
            return false;
        }

        PageSortDirection direction;
        switch (parts[2])
        {
            case "asc": direction = PageSortDirection.Ascending; break;
            case "desc": direction = PageSortDirection.Descending; break;
            default: return false;
        }

        key = new PageCursorKey(parts[1], direction, parts[3] == "1", parts[4], parts[5]);
        return true;
    }
}

/// <summary>複合游標的內容：排序鍵名、方向、上一頁末列的排序值（是否空、值）與穩定鍵。</summary>
public sealed record PageCursorKey(
    string SortKey,
    PageSortDirection Direction,
    bool SortIsNull,
    string SortValue,
    string StableKey);

public enum PageSortDirection
{
    Ascending,
    Descending
}

/// <summary>排序要求：<paramref name="Key"/> 是各查詢白名單裡的鍵名，只用來查表，永遠不會拼進 SQL。</summary>
public sealed record PageSort(string Key, PageSortDirection Direction);

/// <summary>
/// 分頁請求，包含游標與頁大小。讀 <see cref="ClampedPageSize"/> 時，0 或負數當成 DefaultPageSize，
/// 超過 MaxPageSize 的當成 MaxPageSize。畫面送來的頁大小在 Application 讀取請求時已先限制在 1 到 200，
/// 所以畫面的查詢一頁最多 200 筆。MaxPageSize 是這個型別本身的上限。
/// <paramref name="Sort"/> 省略時依這個查詢的穩定鍵升冪排序。<paramref name="Search"/> 是「依傳票號碼查看」或
/// 「依科目編號查看」的文字，由各查詢決定比對哪一欄，省略或空白表示不過濾。
/// </summary>
public sealed record PageRequest(string? Cursor, int PageSize, PageSort? Sort = null, string? Search = null, bool IncludeTotalCount = false)
{
    public const int DefaultPageSize = 200;
    public const int MaxPageSize = 500;
    public const int MaxSearchLength = 200;

    public int ClampedPageSize =>
        PageSize <= 0 ? DefaultPageSize : Math.Min(PageSize, MaxPageSize);
}

/// <summary>
/// 一頁的結果與下一頁的游標，游標是 null 表示已經到最後一頁。<paramref name="TotalCount"/> 只在請求要求時計算，
/// 也就是第一頁。其他頁是 null，由畫面沿用第一頁的總數，換頁時不必重新掃描整個查詢範圍。
/// </summary>
public sealed record PageResult<T>(IReadOnlyList<T> Rows, string? NextCursor, long? TotalCount = null);
