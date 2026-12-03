namespace JET.Domain;

/// <summary>規則執行前需要的案件資料種類。</summary>
public enum JetRulePrerequisiteKind
{
    GlField,
    PrepStartDate,
    AccountMapping,
    AnyAccountCategory,
    RevenueCategory,
    CounterpartCategory,
    AuthorizedPreparer,
    HolidayCalendar,
    MakeupCalendar
}

/// <summary>一項前置條件。<see cref="GlField"/> 只在種類是 GL 欄位時有值，是欄位目錄的語意欄位。</summary>
public sealed record JetRulePrerequisite(JetRulePrerequisiteKind Kind, string? GlField = null);

/// <summary>
/// 第四步分類設定裡內建分類目前的名稱，依用途對應。案件裡的內建分類存著改過的名稱時，原因裡寫那個名稱。
/// 內建分類不能刪除，沒有帶分類設定時用內建名稱。
/// </summary>
public sealed record AccountCategoryLabels(string Revenue, string Receivables, string Cash, string ReceiptInAdvance)
{
    public static AccountCategoryLabels BuiltIn { get; } = From(null);

    public static AccountCategoryLabels From(AccountCategorySnapshot? categorySnapshot) => new(
        Label(categorySnapshot, AccountCategoryBuiltIns.RevenueRole),
        Label(categorySnapshot, AccountCategoryBuiltIns.ReceivablesRole),
        Label(categorySnapshot, AccountCategoryBuiltIns.CashRole),
        Label(categorySnapshot, AccountCategoryBuiltIns.ReceiptInAdvanceRole));

    private static string Label(AccountCategorySnapshot? categorySnapshot, string semanticRole) =>
        categorySnapshot?.Categories.FirstOrDefault(category =>
                category.IsBuiltIn && string.Equals(category.SemanticRole, semanticRole, StringComparison.Ordinal))?.Label
        ?? AccountCategoryBuiltIns.All.Single(category =>
            string.Equals(category.SemanticRole, semanticRole, StringComparison.Ordinal)).Label;
}

/// <summary>
/// 判斷前置條件用的案件狀態。第四步與第五步各自從案件資料組出這一份，再交給同一張表判斷。
/// <see cref="AvailableGlFields"/> 為 null 時不檢查 GL 欄位，只用在沒有配對資料的獨立測試。
/// <see cref="HasHolidayCalendar"/> 為 null 時不檢查假日檔，只用在沒有案件資料的獨立測試。第四步與第五步都會帶入實際狀態，
/// 沒有假日清單時，第五步的假日條件會停用並寫出原因。<see cref="HasMakeupCalendar"/> 表示有沒有補班日清單，只有第五步的
/// 補班日條件需要。第四步沒有規則用到補班日清單，所以不帶這一項。
/// </summary>
internal sealed record JetRuleFacts(
    IReadOnlyCollection<string>? AvailableGlFields,
    bool HasPrepStartDate,
    bool HasAccountMapping,
    bool HasAnyAccountCategory,
    bool HasRevenueCategory,
    bool HasCounterpartCategory,
    bool HasAuthorizedPreparers,
    bool? HasHolidayCalendar,
    AccountCategoryLabels CategoryLabels,
    bool? HasMakeupCalendar = null);

/// <summary>
/// 每條規則需要什麼：預篩選規則、第四步兩項彙總、資料驗證的「核准日不在期間」與第五步條件，各自需要的 GL 語意欄位與案件資料。
/// 第四步的不適用原因、第五步的驗證器與前端的停用說明都讀這一張表，所以同一條規則會說缺同一件事，
/// 例如第五步不能用 GL 沒有配對的欄位。只顯示在第五步畫面的停用說明，到哪裡補改寫步驟名稱。前端 ui-core.js 的 PRESCREEN_RULES 與
/// FILTER_RULE_PREREQUISITES 逐項對應預篩選規則與第五步條件。資料驗證的原因由後端寫好，前端只負責顯示。
/// </summary>
internal static class JetRuleRequirements
{
    /// <summary>第四步「依分錄編製者彙總」與「較少使用之科目」的回應鍵。這兩項不能當成第五步的預篩選條件。</summary>
    internal const string PreparerSummary = "preparerSummary";

    internal const string RareAccounts = "rareAccounts";

    private static readonly JetRulePrerequisite AnyAccountCategory = new(JetRulePrerequisiteKind.AnyAccountCategory);
    private static readonly JetRulePrerequisite RevenueCategory = new(JetRulePrerequisiteKind.RevenueCategory);
    private static readonly JetRulePrerequisite CounterpartCategory = new(JetRulePrerequisiteKind.CounterpartCategory);
    private static readonly JetRulePrerequisite HolidayCalendar = new(JetRulePrerequisiteKind.HolidayCalendar);
    private static readonly JetRulePrerequisite MakeupCalendar = new(JetRulePrerequisiteKind.MakeupCalendar);

    private static JetRulePrerequisite Field(string semanticIdentity) =>
        new(JetRulePrerequisiteKind.GlField, semanticIdentity);

    /// <summary>
    /// 預篩選規則與第四步兩項彙總需要的前置條件，由規則登錄 <see cref="PrescreenRuleDefinitions"/> 衍生，順序就是原因列出的順序。
    /// </summary>
    internal static IReadOnlyDictionary<string, IReadOnlyList<JetRulePrerequisite>> PrescreenRules { get; } =
        PrescreenRuleDefinitions.All.ToDictionary(rule => rule.Key, rule => rule.Requirements, StringComparer.Ordinal);

    /// <summary>
    /// 第四步資料驗證「核准日不在期間」需要的前置條件。這一項以傳票核准日判斷，傳票核准日不可用時無法執行，
    /// 驗證報告依同一個結果寫 N/A。
    /// </summary>
    internal static IReadOnlyList<JetRulePrerequisite> OutOfPeriodApproval { get; } = [Field(JetFieldCatalog.GlApprovalDate)];

    /// <summary>
    /// 第五步一條條件需要的前置條件。子條件組與整張傳票條件由裡面的子條件各自檢查。條件只要引用核心 GL 欄位，不論比較方式為何都要求欄位可用。
    /// 欄位不在欄位目錄裡（例如傳票日期），或是攸關資料元素欄位時，由各型別自己的檢查說明原因。
    /// </summary>
    internal static IReadOnlyList<JetRulePrerequisite> ForFilterCondition(FilterConditionSpec rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return rule.Type switch
        {
            FilterConditionType.Prescreen => rule.PrescreenKey is { } key && PrescreenRuleKeys.FilterableKeys.Contains(key)
                ? PrescreenRules[key]
                : [],
            // 國定假日與補班日的比較方式另外需要各自的清單，排在欄位之後。
            FilterConditionType.FieldValue => [
                .. rule.FieldId is null ? CatalogField(rule.Field) : [],
                .. FieldValueConditions.IsHoliday(rule.TypedOperator) ? [HolidayCalendar] : Array.Empty<JetRulePrerequisite>(),
                .. FieldValueConditions.IsMakeupDay(rule.TypedOperator) ? [MakeupCalendar] : Array.Empty<JetRulePrerequisite>()
            ],
            FilterConditionType.EntityFrequency => CatalogField(rule.Field),
            FilterConditionType.DrCrOnly => [Field(JetFieldCatalog.GlAmount)],
            FilterConditionType.ManualAuto => [Field(JetFieldCatalog.GlManual)],
            FilterConditionType.AccountSide or FilterConditionType.AccountPair or FilterConditionType.SpecialAccountCategoryPair =>
                [AnyAccountCategory],
            FilterConditionType.RevenueDebitNearQuarterEnd => [RevenueCategory],
            FilterConditionType.RevenueWithoutNormalCounterpart => [RevenueCategory, CounterpartCategory],
            FilterConditionType.ManualRevenueEntry => [RevenueCategory, Field(JetFieldCatalog.GlManual)],
            FilterConditionType.PreparerEqualsApprover => [Field(JetFieldCatalog.GlCreatedBy), Field(JetFieldCatalog.GlApprovedBy)],
            _ => []
        };
    }

    /// <summary>
    /// 列出沒有滿足的前置條件，依表列順序排列。科目配對還沒匯入時只列這一項，分類相關的原因不再列出。
    /// 案件狀態裡是 null 的項目不檢查，見 <see cref="JetRuleFacts"/>。
    /// </summary>
    internal static IReadOnlyList<JetRulePrerequisite> Unmet(
        IReadOnlyList<JetRulePrerequisite> prerequisites,
        JetRuleFacts facts)
    {
        ArgumentNullException.ThrowIfNull(prerequisites);
        ArgumentNullException.ThrowIfNull(facts);
        var unmet = new List<JetRulePrerequisite>();
        var accountMappingMissing = false;
        foreach (var prerequisite in prerequisites)
        {
            if ((accountMappingMissing && IsCategory(prerequisite.Kind)) || IsSatisfied(prerequisite, facts))
            {
                continue;
            }

            unmet.Add(prerequisite);
            accountMappingMissing |= prerequisite.Kind == JetRulePrerequisiteKind.AccountMapping;
        }

        return unmet;
    }

    /// <summary>
    /// 第五步畫面在 GL 欄位沒有配對的原因後面接的下一步。前端 ui-core.js 的 GL_FIELD_NEXT_STEP 逐字照抄這一句。
    /// </summary>
    internal const string ScreenGlFieldNextStep = "，請回「欄位配對」補上";

    /// <summary>
    /// 第五步儲存與預覽時檢查條件用的原因，結尾不加句號。已儲存情境的檢查結果會照這一句寫進處理紀錄，
    /// 所以句子用步驟編號指出要去哪裡補。第四步的原因句也由這一句接成，見 <see cref="PrescreenSentence"/>。
    /// 第五步的下一步由畫面在清單最後寫一次，所以 GL 欄位的句子只寫原因。其他句子的下一步和通用說法不同，所以句子裡自己帶下一步。
    /// </summary>
    internal static string Reason(JetRulePrerequisite prerequisite, AccountCategoryLabels labels)
    {
        ArgumentNullException.ThrowIfNull(prerequisite);
        ArgumentNullException.ThrowIfNull(labels);
        return WithDirection(Missing(prerequisite, labels), StepNumberDirection(prerequisite.Kind));
    }

    /// <summary>
    /// 第五步畫面停用說明用的原因，結尾不加句號。和 <see cref="Reason"/> 只差在到哪裡補寫步驟名稱，
    /// 因為這一句只顯示在畫面上，不寫進報告與處理紀錄。前端 ui-core.js 的 rulePrerequisiteReason 逐字照抄這一句。
    /// GL 欄位的句子同樣只寫原因，畫面再接上 <see cref="ScreenGlFieldNextStep"/>。
    /// </summary>
    internal static string ScreenReason(JetRulePrerequisite prerequisite, AccountCategoryLabels labels)
    {
        ArgumentNullException.ThrowIfNull(prerequisite);
        ArgumentNullException.ThrowIfNull(labels);
        return WithDirection(Missing(prerequisite, labels), StepNameDirection(prerequisite.Kind));
    }

    // 缺什麼。兩種寫法的原因共用這一段，只有到哪裡補不同。
    private static string Missing(JetRulePrerequisite prerequisite, AccountCategoryLabels labels) => prerequisite.Kind switch
    {
        JetRulePrerequisiteKind.GlField =>
            $"「{JetFieldCatalog.GlSemanticFieldMappingLabel(prerequisite.GlField!)}」尚未選擇來源欄",
        JetRulePrerequisiteKind.PrepStartDate => "尚未填寫期末財報準備日",
        JetRulePrerequisiteKind.AccountMapping or JetRulePrerequisiteKind.AnyAccountCategory => "科目配對中尚無任何科目設定分類",
        JetRulePrerequisiteKind.RevenueCategory => $"科目配對中尚無歸類為「{labels.Revenue}」的科目",
        JetRulePrerequisiteKind.CounterpartCategory =>
            $"科目配對中尚無歸類為「{labels.Receivables}」「{labels.Cash}」或「{labels.ReceiptInAdvance}」的科目",
        JetRulePrerequisiteKind.AuthorizedPreparer => "尚未匯入授權編製人員清單",
        JetRulePrerequisiteKind.HolidayCalendar => "尚未上傳國定假日清單",
        JetRulePrerequisiteKind.MakeupCalendar => "尚未上傳補班日清單",
        _ => throw new ArgumentOutOfRangeException(nameof(prerequisite), prerequisite.Kind, null)
    };

    // 到哪裡補，寫步驟編號。GL 欄位的下一步由各用處自己接，所以是 null。
    private static string? StepNumberDirection(JetRulePrerequisiteKind kind) => kind switch
    {
        JetRulePrerequisiteKind.GlField => null,
        JetRulePrerequisiteKind.PrepStartDate => "請先在第一步按「修改案件資料」填寫",
        JetRulePrerequisiteKind.AccountMapping or JetRulePrerequisiteKind.AnyAccountCategory
            or JetRulePrerequisiteKind.RevenueCategory or JetRulePrerequisiteKind.CounterpartCategory => "請先在第四步設定",
        JetRulePrerequisiteKind.AuthorizedPreparer => "請先在第二步匯入",
        JetRulePrerequisiteKind.HolidayCalendar or JetRulePrerequisiteKind.MakeupCalendar => "請先在第二步「國定假日與補班日」上傳",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    // 到哪裡補，寫步驟名稱。GL 欄位的下一步由畫面接上 ScreenGlFieldNextStep，所以是 null。
    private static string? StepNameDirection(JetRulePrerequisiteKind kind) => kind switch
    {
        JetRulePrerequisiteKind.GlField => null,
        JetRulePrerequisiteKind.PrepStartDate => "請先到「建立案件」按「修改案件資料」填寫",
        JetRulePrerequisiteKind.AccountMapping or JetRulePrerequisiteKind.AnyAccountCategory
            or JetRulePrerequisiteKind.RevenueCategory or JetRulePrerequisiteKind.CounterpartCategory => "請先到「資料驗證與測試」設定",
        JetRulePrerequisiteKind.AuthorizedPreparer => "請先到「匯入資料」匯入",
        JetRulePrerequisiteKind.HolidayCalendar or JetRulePrerequisiteKind.MakeupCalendar => "請先到「匯入資料」的「國定假日與補班日」上傳",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    private static string WithDirection(string missing, string? direction) =>
        direction is null ? missing : missing + "，" + direction;

    /// <summary>
    /// 第四步的原因句，一個原因一句，寫出缺什麼、到哪裡補。第四步沒有第五步清單最後那句下一步，所以 GL 欄位的句子另外接上到哪裡補。
    /// </summary>
    internal static string PrescreenSentence(JetRulePrerequisite prerequisite, AccountCategoryLabels labels) =>
        prerequisite.Kind == JetRulePrerequisiteKind.GlField
            ? Reason(prerequisite, labels) + "，請回第三步欄位配對補上。"
            : Reason(prerequisite, labels) + "。";

    /// <summary>第四步一項檢查的原因：沒有滿足的前置條件依序各寫一句，接成一段。</summary>
    internal static string PrescreenSentences(IReadOnlyList<JetRulePrerequisite> unmet, AccountCategoryLabels labels)
    {
        ArgumentNullException.ThrowIfNull(unmet);
        return string.Concat(unmet.Select(prerequisite => PrescreenSentence(prerequisite, labels)));
    }

    private static IReadOnlyList<JetRulePrerequisite> CatalogField(string? field) =>
        field is not null && JetFieldCatalog.GlFields.Any(candidate =>
            string.Equals(candidate.SemanticIdentity, field, StringComparison.Ordinal))
            ? [Field(field)]
            : [];

    private static bool IsCategory(JetRulePrerequisiteKind kind) =>
        kind is JetRulePrerequisiteKind.AnyAccountCategory
            or JetRulePrerequisiteKind.RevenueCategory
            or JetRulePrerequisiteKind.CounterpartCategory;

    private static bool IsSatisfied(JetRulePrerequisite prerequisite, JetRuleFacts facts) => prerequisite.Kind switch
    {
        JetRulePrerequisiteKind.GlField => facts.AvailableGlFields is not { } available
            || available.Contains(prerequisite.GlField!, StringComparer.Ordinal),
        JetRulePrerequisiteKind.PrepStartDate => facts.HasPrepStartDate,
        JetRulePrerequisiteKind.AccountMapping => facts.HasAccountMapping,
        JetRulePrerequisiteKind.AnyAccountCategory => facts.HasAnyAccountCategory,
        JetRulePrerequisiteKind.RevenueCategory => facts.HasRevenueCategory,
        JetRulePrerequisiteKind.CounterpartCategory => facts.HasCounterpartCategory,
        JetRulePrerequisiteKind.AuthorizedPreparer => facts.HasAuthorizedPreparers,
        JetRulePrerequisiteKind.HolidayCalendar => facts.HasHolidayCalendar ?? true,
        JetRulePrerequisiteKind.MakeupCalendar => facts.HasMakeupCalendar ?? true,
        _ => throw new ArgumentOutOfRangeException(nameof(prerequisite), prerequisite.Kind, null)
    };
}
