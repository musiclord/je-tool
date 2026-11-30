using System.Globalization;

namespace JET.Domain;

/// <summary>
/// 計算常用篩選條件「季底或查核期末前 X 天借記收入」（filter type revenueDebitNearQuarterEnd）的日期視窗，這是純函式。
/// 給定查核期間與天數 X，列出各曆年季底（3/31、6/30、9/30、12/31）前 X 天的日期視窗，
/// 視窗包含季底當天，也就是從季底往回推 X−1 天，另外再加上查核期末前 X 天。
/// 只保留和查核期間有交集的視窗，重疊或相連的視窗會合併。
/// 回傳 ISO yyyy-MM-dd 的邊界字串，由 Infrastructure 用參數綁定組成 OR 述詞。
/// SQL 識別字不從這裡來，使用者輸入的值只放進參數。日期邏輯全用 C# 寫，和 provider 無關。
/// 解析與輸出都指定 InvariantCulture。Windows 日曆設成中華民國曆時，如果沒有指定，西元年會被當成民國年，
/// 2 月 29 日就會解析失敗，視窗也跟著變成空的。
/// </summary>
public static class QuarterEndWindows
{
    public const int MinWindowDays = 1;

    /// <summary>一季約 92 天，超過就會和其他季的視窗重疊，所以用它當輸入的上限。</summary>
    public const int MaxWindowDays = 92;

    private static readonly (int Month, int Day)[] CalendarQuarterEnds =
        [(3, 31), (6, 30), (9, 30), (12, 31)];

    public sealed record Window(string FromIso, string ToIso);

    public static IReadOnlyList<Window> Compute(string periodStart, string periodEnd, int windowDays)
    {
        if (windowDays < MinWindowDays || windowDays > MaxWindowDays
            || !DateOnly.TryParseExact(periodStart, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
            || !DateOnly.TryParseExact(periodEnd, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end)
            || start > end)
        {
            return [];
        }

        var windows = new List<Window>();
        for (var year = start.Year; year <= end.Year; year++)
        {
            foreach (var (month, day) in CalendarQuarterEnds)
            {
                var quarterEnd = new DateOnly(year, month, day);
                var quarterWindowStart = quarterEnd.AddDays(-(windowDays - 1));

                // 只保留和查核期間 [start, end] 有交集的視窗，其他視窗只會變成永遠不會命中的多餘子句。
                if (quarterEnd < start || quarterWindowStart > end)
                {
                    continue;
                }

                windows.Add(new Window(Iso(quarterWindowStart), Iso(quarterEnd)));
            }
        }

        var endStart = DateOnly.FromDayNumber(Math.Max(0, end.DayNumber - (windowDays - 1)));
        windows.Add(new Window(Iso(endStart), Iso(end)));
        var merged = new List<Window>();
        foreach (var window in windows.OrderBy(w => w.FromIso, StringComparer.Ordinal))
        {
            if (merged.Count > 0 && ParseIso(window.FromIso).DayNumber <= ParseIso(merged[^1].ToIso).DayNumber + 1)
            {
                if (string.CompareOrdinal(window.ToIso, merged[^1].ToIso) > 0)
                    merged[^1] = merged[^1] with { ToIso = window.ToIso };
            }
            else merged.Add(window);
        }
        return merged;
    }

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateOnly ParseIso(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);
}
