namespace JET.Domain;

/// <summary>
/// 預篩選逐筆規則的回應鍵。十二條規則的完整定義在
/// <see cref="PrescreenRuleDefinitions"/>，這裡只放常數讓程式引用。preparerSummary 與 rareAccounts 是彙總規則，不能當成進階條件篩選的逐筆條件。
/// </summary>
public static class PrescreenRuleKeys
{
    public const string PrepPeriodApproval = "prepPeriodApproval";
    public const string SuspiciousKeywords = "suspiciousKeywords";
    public const string UnexpectedAccountPair = "unexpectedAccountPair";
    public const string TrailingZeros = "trailingZeros";
    public const string WeekendPosting = "weekendPosting";
    public const string WeekendApproval = "weekendApproval";
    public const string HolidayPosting = "holidayPosting";
    public const string HolidayApproval = "holidayApproval";
    public const string BlankDescription = "blankDescription";
    public const string NonAuthorizedPreparer = "nonAuthorizedPreparer";

    /// <summary>進階條件篩選的 prescreen 條件可以引用的逐筆規則鍵，由規則登錄裡的逐筆規則衍生。</summary>
    public static readonly IReadOnlySet<string> FilterableKeys =
        PrescreenRuleDefinitions.RowTags.Select(rule => rule.Key).ToHashSet(StringComparer.Ordinal);
}

/// <summary>
/// 分錄摘要特定描述（suspicious_keywords）的預設關鍵字，照舊版 R2 的 24 個繁簡體詞，順序也相同。
/// 摘要包含其中任一個詞就算命中。
/// 需要其他關鍵字時，使用者在第五步自己加。
/// </summary>
public static class SuspiciousKeywordDefaults
{
    public static readonly IReadOnlyList<string> Defaults =
    [
        "ADJ", "REV", "RECLASS", "SUSPENSE", "ERROR", "WRONG",
        "調整", "迴轉", "沖銷", "重分類", "避險", "重編", "錯誤", "計畫外", "預算外",
        "调整", "回转", "冲销", "重分类", "避险", "重编", "错误", "计画外", "预算外"
    ];
}

/// <summary>
/// 預篩選「分錄金額中有連續 0 的尾數」（trailing_zeros）的 0 的個數，照舊版 R4 由 GL 決定：
/// 列入 GL 的分錄，借方金額加總（貸方那一側算 0）除以筆數得到借方平均，平均的整數部分有幾位，0 的個數就是位數減一，
/// 例如平均是 2,391,281 時是 6 個 0。算出來至少 <see cref="MinCustomDigits"/> 個、最多 <see cref="MaxCustomDigits"/> 個。
/// 比對和第五步金額的「尾數連續多個 0」共用同一個 SQL 條件 <c>GlRulePredicates.ZeroRun</c>，小數位不算在內，整數部分是 0 時不命中。
/// 第五步加入「尾數連續多個 0」時預設用同一個個數，使用者可以改成 1 到 <see cref="MaxCustomDigits"/>。
/// </summary>
public static class TrailingZeroThreshold
{
    /// <summary>尾數樣態的位數上限，也是「尾數連續多個 0」的 0 的個數上限。10^12 放得進 long，不會溢位。</summary>
    public const int MaxCustomDigits = 12;

    public const int MinCustomDigits = 1;

    /// <summary>
    /// 由 GL 控制總數算出 0 的個數，計算範圍照舊版：借方合計與筆數只算列入 GL 的分錄，
    /// 借方金額是帶號金額大於或等於 0 的那一側，見 <see cref="GlRowProjector"/>。
    /// 平均用整數除法取整數部分。先除以金額倍率再除以筆數，結果和一次除以兩者的乘積相同。沒有分錄，或借方合計不大於 0 時，平均是 0。
    /// </summary>
    public static int FromGlTotals(GlTotals totals, int moneyScale)
    {
        ArgumentNullException.ThrowIfNull(totals);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(moneyScale);
        var average = totals.GlRowCount <= 0 || totals.GlDebitScaled <= 0
            ? 0L
            : totals.GlDebitScaled / moneyScale / totals.GlRowCount;
        var digits = average.ToString(System.Globalization.CultureInfo.InvariantCulture).Length;
        return Math.Clamp(digits - 1, MinCustomDigits, MaxCustomDigits);
    }

    /// <summary>已確認的 GL 配對會帶著投影時寫下的控制總數。沒有 GL 配對，或讀不到控制總數時，回傳 null。</summary>
    public static int? FromCommittedGl(CommittedMapping? glMapping, int moneyScale) =>
        glMapping?.GlTotals is { } totals ? FromGlTotals(totals, moneyScale) : null;

    /// <summary>產生指定位數、全部是 0 的尾數樣態，交給尾數的 SQL 條件比對。</summary>
    public static string ZeroPattern(int digits)
    {
        if (digits is < MinCustomDigits or > MaxCustomDigits)
        {
            throw new ArgumentOutOfRangeException(nameof(digits));
        }

        return new string('0', digits);
    }
}
