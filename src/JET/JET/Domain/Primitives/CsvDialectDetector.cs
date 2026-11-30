namespace JET.Domain;

/// <summary>
/// 偵測 CSV 的分隔符。這是純函式，輸入檔案開頭的取樣文字，回傳分隔符。
/// 候選分隔符是逗號、Tab、分號與直線符號 |。統計時會辨識引號，計算每個候選分隔符在每個邏輯列的引號外出現幾次，
/// 選出在標頭列至少出現一次、而且每一列次數都相同的分隔符。同時有幾個符合時，依逗號、Tab、分號、直線符號的順序優先。
/// 都不符合時，改取標頭列出現次數最多的分隔符。標頭列裡一個候選分隔符都沒有時回傳 null，表示這是合法的單欄檔。
/// </summary>
public static class CsvDialectDetector
{
    public static readonly IReadOnlyList<char> CandidateDelimiters = [',', '\t', ';', '|'];

    private const int MaxSampledLines = 20;

    public static char? DetectDelimiter(string sampleText)
    {
        var counts = CountOutsideQuotesPerLine(sampleText);
        if (counts.Count == 0)
        {
            return null;
        }

        // 先找次數一致的分隔符：標頭列有出現，而且取樣的每一列次數都相同，這是欄數固定的檔案會有的特徵。
        foreach (var candidate in CandidateDelimiters)
        {
            var headerCount = counts[0][candidate];
            if (headerCount == 0)
            {
                continue;
            }

            var consistent = counts.All(line => line[candidate] == headerCount);
            if (consistent)
            {
                return candidate;
            }
        }

        // 各列次數不一致時改用備援做法，取標頭列出現次數最多的分隔符，次數相同時依候選順序優先。
        char? best = null;
        var bestCount = 0;
        foreach (var candidate in CandidateDelimiters)
        {
            if (counts[0][candidate] > bestCount)
            {
                best = candidate;
                bestCount = counts[0][candidate];
            }
        }

        return best;
    }

    /// <summary>
    /// 取樣前 MaxSampledLines 個非空邏輯列，統計各候選在引號外的出現次數。
    /// 只有空白字元與候選分隔符的列和文字檔讀取器一樣算空白列，不當成標頭，裡面的分隔符也不算進下一列。
    /// 引號規則和文字檔讀取器相同：只有欄位開頭的引號會進入引號模式，欄位中間的引號（例如英吋符號）是一般字元。
    /// 引號模式裡連續兩個引號代表跳脫。因為分隔符還沒決定，所以前一個字元是任一候選分隔符或位在行首時，都當成欄位開頭。
    /// </summary>
    private static List<Dictionary<char, int>> CountOutsideQuotesPerLine(string sampleText)
    {
        var lines = new List<Dictionary<char, int>>();
        var current = NewCounter();
        var lineHasContent = false;
        var inQuotes = false;
        var atFieldStart = true;

        for (var index = 0; index < sampleText.Length; index++)
        {
            var ch = sampleText[index];

            if (inQuotes)
            {
                // 引號內的分隔符與換行都屬於目前邏輯列的內容。
                lineHasContent = true;
                if (ch == '"')
                {
                    if (index + 1 < sampleText.Length && sampleText[index + 1] == '"')
                    {
                        index++;
                        continue;
                    }

                    inQuotes = false;
                }

                continue;
            }

            if (ch == '"' && atFieldStart)
            {
                inQuotes = true;
                lineHasContent = true;
                atFieldStart = false;
                continue;
            }

            if (ch == '\n' || ch == '\r')
            {
                if (lineHasContent)
                {
                    lines.Add(current);
                    if (lines.Count >= MaxSampledLines)
                    {
                        return lines;
                    }

                    lineHasContent = false;
                }

                current = NewCounter();
                atFieldStart = true;
                continue;
            }

            if (current.ContainsKey(ch))
            {
                current[ch]++;
                atFieldStart = true;
                continue;
            }

            if (!char.IsWhiteSpace(ch))
            {
                lineHasContent = true;
            }

            atFieldStart = false;
        }

        if (lineHasContent)
        {
            lines.Add(current);
        }

        return lines;
    }

    private static Dictionary<char, int> NewCounter()
    {
        return CandidateDelimiters.ToDictionary(c => c, _ => 0);
    }
}
