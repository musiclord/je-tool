namespace JET.Domain;

/// <summary>
/// 來源標頭的正規化：去掉頭尾空白，空白標頭改名為 COL_{columnNumber}，重複的標頭依序加上 _2、_3 字尾。
/// Open XML 活頁簿與 CSV 讀取器共用同一套規則，欄位配對時的欄名才會一字不差，
/// staging 的 row_json 鍵名也用同一組名稱。
/// </summary>
public static class TabularHeaderNormalizer
{
    /// <summary>
    /// headers 是每個來源欄位的欄位編號與原始標頭，xlsx 用實際的 ColumnNumber，csv 用從 1 起算的序號。
    /// 回傳的名稱和輸入順序一一對應。
    /// </summary>
    public static IReadOnlyList<string> Normalize(IReadOnlyList<(int ColumnNumber, string? RawName)> headers)
    {
        var allocatedNames = new HashSet<string>(StringComparer.Ordinal);
        var nextSuffixByBaseName = new Dictionary<string, int>(StringComparer.Ordinal);
        var normalized = new List<string>(headers.Count);

        foreach (var (columnNumber, rawName) in headers)
        {
            var name = (rawName ?? string.Empty).Trim();

            if (name.Length == 0)
            {
                name = $"COL_{columnNumber}";
            }

            if (!allocatedNames.Add(name))
            {
                var baseName = name;
                var suffix = nextSuffixByBaseName.GetValueOrDefault(baseName, 2);

                do
                {
                    name = $"{baseName}_{suffix}";
                    suffix++;
                }
                while (!allocatedNames.Add(name));

                nextSuffixByBaseName[baseName] = suffix;
            }

            normalized.Add(name);
        }

        return normalized;
    }

    /// <summary>
    /// 判斷欄名是不是預留欄名，也就是剛好符合 Normalize 替空白標頭產生的固定格式 COL_{數字}。
    /// 為了避免重複而加上字尾的欄名（例如 COL_3_2）與一般欄名都不算。
    /// </summary>
    public static bool IsPlaceholder(string name)
    {
        const string prefix = "COL_";

        if (name.Length <= prefix.Length || !name.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        for (var i = prefix.Length; i < name.Length; i++)
        {
            if (!char.IsAsciiDigit(name[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 決定一批匯入最後保留哪些欄位。具名標頭一律保留，因為具名的空欄也是來源結構的一部分。
    /// COL_{n} 預留欄位只有在資料串流裡真的出現資料時才保留，也就是 observedKeys 裡有這個名稱。
    /// 標頭以外觀察到的欄位，也就是讀取器延遲產生、位在標頭範圍外的預留欄位，接在後面。
    /// 這些欄位裡，預留欄位依欄號升冪排在前面，其餘依 ordinal 排序。這個方法和資料庫種類無關，各倉儲實作共用。
    /// </summary>
    public static IReadOnlyList<string> FinalizeBatchColumns(
        IReadOnlyList<string> headerColumns,
        IReadOnlyCollection<string> observedKeys)
    {
        var result = new List<string>(headerColumns.Count);

        foreach (var column in headerColumns)
        {
            if (!IsPlaceholder(column) || observedKeys.Contains(column))
            {
                result.Add(column);
            }
        }

        var headerSet = new HashSet<string>(headerColumns, StringComparer.Ordinal);
        var extras = observedKeys.Where(key => !headerSet.Contains(key)).ToList();

        result.AddRange(extras
            .Where(IsPlaceholder)
            .OrderBy(key => int.Parse(key["COL_".Length..], System.Globalization.CultureInfo.InvariantCulture)));
        result.AddRange(extras
            .Where(key => !IsPlaceholder(key))
            .Order(StringComparer.Ordinal));

        return result;
    }
}
