namespace JET.Domain;

public enum CalendarDayType
{
    Holiday,
    Makeup
}

public static class CalendarDayTypeNames
{
    public static string ToStorageName(this CalendarDayType type) => type switch
    {
        CalendarDayType.Holiday => "holiday",
        CalendarDayType.Makeup => "makeup",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null)
    };
}

/// <summary>一筆行事曆日資料，包含日期（yyyy-MM-dd）與可選的名稱（假日名稱或補班說明）。</summary>
public sealed record CalendarDayEntry(string Date, string? Name);

/// <summary>
/// 假日與補班日的儲存介面，對應資料表 calendar_day。
/// 寫入時整份取代，先清空同一個 day_type 的資料再寫入，假日與補班日兩種類型互不影響。
/// </summary>
public interface ICalendarStore
{
    Task ReplaceDaysAsync(
        string projectId,
        CalendarDayType type,
        IReadOnlyList<CalendarDayEntry> days,
        CancellationToken cancellationToken);

    /// <summary>
    /// 修改每週休息日。在同一個交易裡清除依休息日算出的結果，並把 <paramref name="nonWorkingDays"/> 記進案件資料庫。
    /// 提交前先執行 <paramref name="saveSettings"/> 寫入設定檔，它失敗時交易會回復，資料庫維持原樣。
    /// </summary>
    Task InvalidateDependentResultsAsync(
        string projectId,
        IReadOnlyList<int> nonWorkingDays,
        Func<CancellationToken, Task> saveSettings,
        CancellationToken cancellationToken);

    Task<int> CountAsync(string projectId, CalendarDayType type, CancellationToken cancellationToken);
}

/// <summary>國定假日清單與補班日清單的標準欄名。檔案的欄名只要包含標準欄名就認得，比對時不分大小寫，也忽略空白、底線與連字號。</summary>
public static class CalendarImportColumns
{
    public const string HolidayDate = "Date_of_Holiday";
    public const string HolidayName = "Holiday_Name";
    public const string HolidayFlag = "IS_Holiday";
    public const string MakeupDate = "Date_of_MakeUpday";
    public const string MakeupDesc = "MakeUpDay_Desc";
}
