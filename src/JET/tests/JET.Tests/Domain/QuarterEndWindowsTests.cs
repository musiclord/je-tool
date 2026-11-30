using JET.Domain;
using Xunit;

namespace JET.Tests.Domain;

/// <summary>
/// 季末視窗計算（QuarterEndWindows，供季末前借記收入使用）的純函式測試。
/// 預期結果以曆年四季底（3/31、6/30、9/30、12/31）前 X 天（含季底當日）手算，
/// 只保留與查核期間有交集的視窗，並逐一核對完整的視窗起迄日期字串集合。
/// </summary>
public sealed class QuarterEndWindowsTests
{
    [Theory]
    [InlineData("2025-11-01", "2025-11-30", "2025-11-26..2025-11-30")]
    [InlineData("2025-12-01", "2025-12-31", "2025-12-27..2025-12-31")]
    [InlineData("2025-09-01", "2025-10-03", "2025-09-26..2025-10-03")]
    [InlineData("2025-09-01", "2025-10-05", "2025-09-26..2025-10-05")]
    public void PeriodEndWindow_IsIncludedWithoutDuplicatesAndMerged(string start, string end, string expected)
    {
        Assert.Equal([expected], WindowStrings(start, end, 5));
    }

    private static IReadOnlyList<string> WindowStrings(string start, string end, int days) =>
        QuarterEndWindows.Compute(start, end, days)
            .Select(w => $"{w.FromIso}..{w.ToIso}")
            .ToList();

    [Fact]
    public void Compute_FullYear_ThreeDayWindow_EnumeratesFourCalendarQuarterEnds()
    {
        // X = 3 時，每個視窗為含季底當日的最後 3 天 [qEnd - 2, qEnd]。
        Assert.Equal(
            ["2025-03-29..2025-03-31", "2025-06-28..2025-06-30",
             "2025-09-28..2025-09-30", "2025-12-29..2025-12-31"],
            WindowStrings("2025-01-01", "2025-12-31", 3));
    }

    [Fact]
    public void Compute_OneDayWindow_IsQuarterEndDayOnly()
    {
        // 下界 X = 1（含季底當日），每個視窗只有季底當天。
        Assert.Equal(
            ["2025-03-31..2025-03-31", "2025-06-30..2025-06-30",
             "2025-09-30..2025-09-30", "2025-12-31..2025-12-31"],
            WindowStrings("2025-01-01", "2025-12-31", 1));
    }

    [Theory]
    [InlineData(0)]   // 低於下界（X < 1）時回傳空集合，驗證層另以 invalid_scenario 擋下
    [InlineData(93)]  // 超過上界（X > 92）時回傳空集合
    public void Compute_WindowDaysOutOfRange_ReturnsEmpty(int days)
    {
        Assert.Empty(QuarterEndWindows.Compute("2025-01-01", "2025-12-31", days));
    }

    [Fact]
    public void Compute_MaxWindowDays_IsAccepted()
    {
        // 上界 X = 92 時，相連或重疊的四季視窗會合併成同一段。
        Assert.Equal(["2024-12-30..2025-12-31"], WindowStrings("2025-01-01", "2025-12-31", 92));
    }

    [Fact]
    public void Compute_PeriodSpanningYearEnd_KeepsOnlyIntersectingQuarterEnds()
    {
        // 期間 2025-12-01 至 2026-02-28、X = 2：只保留 2025-12-31 的視窗與查核期末視窗，
        // 2026-03-31 視窗起點 03-30 已超出期末，2025 前三季底也在期初之前，所以都不列入。
        Assert.Equal(
            ["2025-12-30..2025-12-31", "2026-02-27..2026-02-28"],
            WindowStrings("2025-12-01", "2026-02-28", 2));
    }

    [Fact]
    public void Compute_PeriodBetweenQuarterEnds_ReturnsPeriodEnd()
    {
        // 期間 2025-04-01 至 2025-05-31 不含任何季底視窗（03-31 在期初前、06-30 視窗在期末後）。
        Assert.Equal(["2025-05-29..2025-05-31"], WindowStrings("2025-04-01", "2025-05-31", 3));
    }

    [Fact]
    public void Compute_InvalidPeriod_ReturnsEmpty()
    {
        // 起日晚於迄日或日期格式錯誤時回傳空集合，這是防呆，不會丟出例外。
        Assert.Empty(QuarterEndWindows.Compute("2025-12-31", "2025-01-01", 3));
        Assert.Empty(QuarterEndWindows.Compute("2025/01/01", "2025-12-31", 3));
    }
}
