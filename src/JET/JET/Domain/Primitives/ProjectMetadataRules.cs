using System.Globalization;

namespace JET.Domain;

/// <summary>檢查案件的查核期間，並提醒財報準備日可能有誤。提醒不會改變審計條件裡日期的語意。</summary>
public static class ProjectMetadataRules
{
    /// <summary>準備日偏離查核期間時的提醒。建立案件的畫面在輸入當下顯示的提醒照抄這一句。</summary>
    public const string PreparationDateWarning = "期末財報準備日與查核期間不相符，請確認年份。";

    /// <summary>查核起始日的年份不在 1900 到 2100 時的訊息。建立案件的畫面送出前的檢查照抄這一句。</summary>
    public const string PeriodStartYearOutOfRange = "查核起始日的年份須在 1900 到 2100 之間";

    /// <summary>查核截止日的年份不在 1900 到 2100 時的訊息。建立案件的畫面送出前的檢查照抄這一句。</summary>
    public const string PeriodEndYearOutOfRange = "查核截止日的年份須在 1900 到 2100 之間";

    /// <summary>查核起始日晚於查核截止日時的訊息。建立案件的畫面送出前的檢查照抄這一句。</summary>
    public const string PeriodStartAfterEnd = "查核起始日不可晚於查核截止日";

    /// <summary>
    /// 建立案件前檢查查核期間：兩個日期的年份都要在 1900 到 2100，起始日不晚於截止日。
    /// 傳入的日期已經是 yyyy-MM-dd 格式。先檢查年份，所以年份打錯時會指出是哪一欄，不會被當成起訖順序的問題。
    /// </summary>
    public static void RequireValidPeriod(string periodStart, string periodEnd)
    {
        if (!IsSupportedPeriodYear(periodStart))
            throw new JetActionException(JetErrorCodes.InvalidPayload, PeriodStartYearOutOfRange, "periodStart");
        if (!IsSupportedPeriodYear(periodEnd))
            throw new JetActionException(JetErrorCodes.InvalidPayload, PeriodEndYearOutOfRange, "periodEnd");
        if (string.CompareOrdinal(periodStart, periodEnd) > 0)
            throw new JetActionException(JetErrorCodes.InvalidPayload, PeriodStartAfterEnd, "periodStart");
    }

    // 查核期間在建立案件後不能修改，所以年份明顯打錯時在建立案件的當下就擋下來。這個範圍和來源資料寬鬆解析日期時接受的年份相同，
    // 確認配對後提醒年份異常的日期也用同一個範圍。
    private static bool IsSupportedPeriodYear(string date)
        => DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture).Year is >= 1900 and <= 2100;

    public static IReadOnlyList<string> GetWarnings(string periodStart, string periodEnd, string? prepStartDate)
    {
        if (prepStartDate is null) return [];
        var start = DateOnly.ParseExact(periodStart, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var end = DateOnly.ParseExact(periodEnd, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var preparation = DateOnly.ParseExact(prepStartDate, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        // DateOnly.AddYears 會保留月日，閏日落在非閏年時改用二月最後一天。年份已經是最大值時不再加一年。
        if (preparation < start || (end.Year < 9999 && preparation > end.AddYears(1)))
            return [PreparationDateWarning];
        return [];
    }
}
