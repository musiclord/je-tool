namespace JET.Domain;

/// <summary>
/// 非工作日設定，也就是每週的休息日。用 .NET DayOfWeek 編碼，週日是 0、週一是 1，依序到週六是 6，
/// 和 SQLite 的 strftime('%w') 編碼相同。每個案件可以在日期維度設定，沒有設定（null）時預設週六與週日。
/// 明確設成空集合 [] 時，代表整週都是工作日，週末規則不會命中，這和 null 採用預設值的意思不同。
/// </summary>
public static class NonWorkingDays
{
    /// <summary>週日。</summary>
    public const int MinDay = 0;

    /// <summary>週六。</summary>
    public const int MaxDay = 6;

    /// <summary>預設非工作日為週日（0）與週六（6）。</summary>
    public static IReadOnlyList<int> Default { get; } = [0, 6];

    /// <summary>
    /// 讀取時用的正規化。null（未設定）時回傳預設值，否則去掉重複、排序，只留下 0 到 6 的值。
    /// 寫入端已經用 <see cref="Validate"/> 檢查過，這裡仍再過濾一次以防萬一。
    /// </summary>
    public static IReadOnlyList<int> Resolve(IReadOnlyList<int>? raw) =>
        raw is null
            ? Default
            : raw.Where(d => d is >= MinDay and <= MaxDay).Distinct().OrderBy(d => d).ToArray();

    /// <summary>
    /// 寫入時用的驗證。任一值不在 0 到 6 之間時丟出 <see cref="JetActionException"/>，錯誤碼是 invalid_payload。
    /// 通過時回傳去掉重複並排序後的集合，可以是空集合，代表沒有非工作日。
    /// </summary>
    public static IReadOnlyList<int> Validate(IReadOnlyList<int> days)
    {
        foreach (var day in days)
        {
            if (day is < MinDay or > MaxDay)
            {
                throw new JetActionException(
                    JetErrorCodes.InvalidPayload,
                    $"非工作日週幾必須是 0–6(週日=0…週六=6),收到 '{day}'。");
            }
        }

        return days.Distinct().OrderBy(d => d).ToArray();
    }
}
