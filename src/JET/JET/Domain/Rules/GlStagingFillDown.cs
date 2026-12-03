namespace JET.Domain;

/// <summary>
/// 確認配對時「往下填補空白」的串流狀態，填補發生在第三步確認配對時。
/// 記住每個勾選欄位的來源欄最後一個非空白值，遇到空白就補上，並計算填了幾格。投影器是純函式，所以狀態放在這一層。
/// 投影與攸關資料元素的第二遍，都把同一批列依同一順序交給一個新的物件，就會得到同一份結果。
/// 多來源追加時不跨來源延續，換到另一個來源就忘掉之前的值，所以每個來源第一列的空白仍是空白。
/// 填補以列序為準，前提是來源檔的列序正確。只填勾選欄位的來源欄，其他欄不動。PBC-GL 暫存表不會被修改，這裡只改交給投影器的那一列。
/// </summary>
public sealed class GlStagingFillDown
{
    private readonly string[] _columns;
    private readonly Dictionary<string, string> _lastValues = new(StringComparer.Ordinal);
    private int? _currentSourceNo;

    private GlStagingFillDown(string[] columns)
    {
        this._columns = columns;
    }

    /// <summary>勾選欄位對應的來源欄，去掉重複並照勾選欄位的順序排列。兩個欄位配到同一個來源欄時只填一次。</summary>
    public static IReadOnlyList<string> SourceColumns(GlMappingSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return SourceColumns(spec.Mapping, spec.Options);
    }

    /// <summary>用已確認的配對與選項找出勾選欄位對應的來源欄，規則和上一個多載相同。</summary>
    public static IReadOnlyList<string> SourceColumns(IReadOnlyDictionary<string, string> mapping, GlMappingOptions options)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(options);
        var columns = new List<string>();
        foreach (var key in options.FillDownFields)
        {
            if (mapping.TryGetValue(key, out var column)
                && !string.IsNullOrWhiteSpace(column)
                && !columns.Contains(column, StringComparer.Ordinal))
            {
                columns.Add(column);
            }
        }

        return columns;
    }

    /// <summary>沒有勾選任何欄位時回 null，呼叫端照原樣投影。</summary>
    public static GlStagingFillDown? Create(GlMappingSpec spec)
    {
        var columns = SourceColumns(spec);
        return columns.Count == 0 ? null : new GlStagingFillDown([.. columns]);
    }

    /// <summary>到目前為止補成上一列值的格數。</summary>
    public long FilledCellCount { get; private set; }

    /// <summary>
    /// 傳入一列的來源值，回傳填補後的值。沒有填到任何格時回傳原本那一份。
    /// 來源值只含非空白的格（讀取器已去掉頭尾空白），所以缺鍵就代表空白，只含空白字元的值也當成空白。
    /// </summary>
    public IReadOnlyDictionary<string, string> Apply(int sourceNo, IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (_currentSourceNo != sourceNo)
        {
            _lastValues.Clear();
            _currentSourceNo = sourceNo;
        }

        Dictionary<string, string>? filled = null;
        foreach (var column in _columns)
        {
            if (values.TryGetValue(column, out var value) && !string.IsNullOrWhiteSpace(value))
            {
                _lastValues[column] = value;
                continue;
            }

            if (!_lastValues.TryGetValue(column, out var previous))
            {
                continue;
            }

            filled ??= new Dictionary<string, string>(values, StringComparer.Ordinal);
            filled[column] = previous;
            FilledCellCount++;
        }

        return filled ?? values;
    }
}
