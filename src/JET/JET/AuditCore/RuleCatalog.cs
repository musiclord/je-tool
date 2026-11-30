using JET.Domain;

namespace JET.AuditCore;

/// <summary>
/// 規則結果的種類。Validation 是資料驗證的摘要。RowTag 是逐筆標記分錄的預篩選規則，可以當成進階篩選的條件。
/// Aggregate 是彙總型的預篩選規則，結果只供判讀，不能當成條件。
/// </summary>
internal enum RuleShape
{
    Validation,
    RowTag,
    Aggregate
}

/// <summary>
/// 規則命名登錄表的一筆。<c>Slug</c> 用在資料表與追溯，<c>WireKey</c> 是 JSON 屬性名與 prescreenKey 的值，
/// <c>DisplayName</c> 是畫面與工作底稿分頁上的中文名稱。<c>LegacyCode</c> 是舊代號，只用來回查舊版文件，
/// 不可以出現在畫面、action 的 JSON 或資料表名稱裡。
/// </summary>
internal sealed record RuleDescriptor(
    string Slug,
    string WireKey,
    string DisplayName,
    string? LegacyCode,
    RuleShape Shape);

/// <summary>
/// 規則命名登錄表。資料驗證的四條規則直接寫在這裡，預篩選的十二條由 <see cref="PrescreenRuleDefinitions"/> 衍生，
/// 所以 <c>PrescreenRuleKeys.FilterableKeys</c> 和這張表的 RowTag 集合一定一致，RuleCatalogTests 會檢查這一點。
/// </summary>
internal static class RuleCatalog
{
    public static readonly IReadOnlyList<RuleDescriptor> All =
    [
        new("completeness_test", "completenessTest", "完整性測試", "V1", RuleShape.Validation),
        new("voucher_balance_test", "voucherBalanceTest", "借貸不平測試", "V2", RuleShape.Validation),
        new("inf_sampling_test", "infSamplingTest", "資料可靠性測試", "V3", RuleShape.Validation),
        new("blank_records_test", "blankRecordsTest", "資料缺漏輔助檢視", "V4", RuleShape.Validation),
        .. PrescreenRuleDefinitions.All.Select(rule => new RuleDescriptor(
            rule.Slug,
            rule.Key,
            rule.Title,
            rule.LegacyCode,
            rule.Shape == PrescreenRuleShape.RowTag ? RuleShape.RowTag : RuleShape.Aggregate))
    ];
}
