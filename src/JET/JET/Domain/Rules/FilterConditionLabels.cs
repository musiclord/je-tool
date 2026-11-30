namespace JET.Domain;

/// <summary>
/// 進階條件篩選的「條件中文標籤」只定義在這裡。前端 <c>ui-core.js</c> 的標籤常數照這張表寫，
/// <c>FilterConditionLabelMirrorTests</c> 用正規表示式讀 JS 檔，核對兩邊一致。
///
/// CriteriaSelection summary 的「條件內容」由
/// <see cref="JET.Application.FilterConditionRenderer"/> 寫成中文布林式，結構和前端藍色的讀回文字相同。
/// 兩邊如果各有一份標籤就會不一致，所以標籤只放在 Domain 這一份，前端由測試核對。這裡只放
/// 每個鍵的中文標籤與兩端共用的固定片語。括號、AND 與 OR 的組合，以及各型別的動態句型，都由 renderer 處理。
///
/// 這個類別涵蓋條件型別的顯示名稱，以及產生條件文字時會用到的對照表：預篩選鍵、科目配對模式、
/// 特殊科目配對模式、可篩選的 GL 邏輯欄與非營業日子條件組的名稱。
/// <see cref="PrescreenKeys"/> 與 <see cref="PrescreenRuleKeys.FilterableKeys"/> 都由
/// <see cref="PrescreenRuleDefinitions"/> 衍生，所以鍵的集合一定相同。新增逐筆規則時，只要在登錄裡給中文標籤即可。
/// </summary>
public static class FilterConditionLabels
{
    /// <summary>
    /// 進階條件篩選 AST 型別鍵與中文顯示名稱的對照表（對應前端 <c>FILTER_RULE_TYPES[].label</c>）。
    /// 前端的分組與可用性 metadata 不屬於這張表。
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> RuleTypes =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["prescreen"] = "預篩選",
            ["drCrOnly"] = "借貸限定",
            ["manualAuto"] = "人工/自動分錄",
            ["accountPair"] = "借貸科目組合（看對方科目）",
            ["specialAccountCategoryPair"] = "借貸科目組合",
            ["entityFrequency"] = "科目與人員統計",
            ["group"] = "子條件組",
            ["voucher"] = "整張傳票條件",
            ["fieldValue"] = "欄位值比較",
            // 型別標籤和卡片名稱統一。
            ["accountSide"] = "科目分類",
            ["revenueDebitNearQuarterEnd"] = "在該季度前 X 天借記收入",
            ["revenueWithoutNormalCounterpart"] = "貸方為收入但借方非一般對方科目",
            ["manualRevenueEntry"] = "收入之人工分錄",
            ["preparerEqualsApprover"] = "編製人員與核准人員相同",
        };

    /// <summary>預篩選 row-tag 鍵與中文標籤的對照表，由規則登錄衍生（對應前端 <c>PRESCREEN_RULES</c> 的 label）。</summary>
    public static readonly IReadOnlyDictionary<string, string> PrescreenKeys =
        PrescreenRuleDefinitions.RowTags.ToDictionary(rule => rule.Key, rule => rule.ConditionLabel!, StringComparer.Ordinal);

    /// <summary>科目配對分析模式與中文名稱的對照表（對應前端 <c>ACCOUNT_PAIR_MODE_OPTIONS</c>）。</summary>
    public static readonly IReadOnlyDictionary<string, string> AccountPairModes =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [JET.Domain.AccountPairModes.Exact] = "借方是 A 且貸方是 B",
            [JET.Domain.AccountPairModes.DebitAnchor] = "借方是 A，看它的對方科目",
            [JET.Domain.AccountPairModes.CreditAnchor] = "貸方是 B，看它的對方科目",
        };

    /// <summary>借貸科目分類（accountSide）模式與中文名稱的對照表（對應前端 <c>ACCOUNT_SIDE_MODE_OPTIONS</c>）。</summary>
    public static readonly IReadOnlyDictionary<string, string> AccountSideModes =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["is"] = "科目屬於指定分類",
            ["isNot"] = "科目不屬於指定分類",
        };

    /// <summary>
    /// 科目配對單側多選分類的讀回分隔字元（對應前端 <c>FILTER_CATEGORY_LIST_SEPARATOR</c>）。
    /// 讀回文字以後端 renderer 的輸出為準，前端讀回只能用同一個分隔字元。
    /// </summary>
    public const string CategoryListSeparator = "、";

    /// <summary>特殊科目類別配對模式與中文名稱的對照表（對應前端 <c>SPECIAL_PAIR_MODE_OPTIONS</c>）。</summary>
    public static readonly IReadOnlyDictionary<string, string> SpecialPairModes =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [SpecialAccountCategoryPairModes.DrAndCr] = "借方是 A 且貸方是 B",
            [SpecialAccountCategoryPairModes.DrNotCr] = "借方是 A 且整張傳票沒有 B 貸方",
            [SpecialAccountCategoryPairModes.NotDrCr] = "貸方是 B 且整張傳票沒有 A 借方",
        };

    /// <summary>借貸科目組合讀回的前綴。兩個 wire 型別在畫面上是同一張卡，所以共用這個前綴。</summary>
    public const string AccountCombinationPrefix = "借貸科目組合：";

    /// <summary>
    /// 可作為篩選條件的 GL 邏輯欄（文字與日期欄）的中文名稱，對應前端 <c>GL_FIELDS</c> label 的子集。
    /// 這張表只包含 <c>FILTER_TEXT_FIELDS</c> 與 <c>FILTER_DATE_FIELDS</c> 的聯集。GL_FIELDS 另外還有配對步驟用的金額與借貸機制欄，
    /// 產生條件文字用不到，所以不放進這張表。核對測試只確認這張表的鍵都在 GL_FIELDS 裡，而且 label 相同。
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> GlFields =
        JetFieldCatalog.GlFields
            .Where(static field =>
                field.IsGenericFilterField
                && field.Kind is JetFieldValueKind.Text or JetFieldValueKind.Date)
            .OrderBy(static field => field.Order)
            .ToDictionary(
                static field => field.MappingSlots.Single(static slot => slot.IncludeInFieldInfo).Key,
                static field => field.MappingSlots.Single(static slot => slot.IncludeInFieldInfo).Label,
                StringComparer.Ordinal);

    /// <summary>已儲存情境裡，非營業日卡片加入的子條件組讀回這個名稱（對應前端 <c>FILTER_COMMON_ATOM_LABELS.nonBusinessDay</c>）。</summary>
    public const string NonBusinessDayAtom = "非營業日";

    /// <summary>
    /// 認不得的預篩選條件、比對方式、借貸組合方式或條件型別，讀回時用這句話代替程式代號。
    /// 前端 <c>RETIRED_CONDITION_LABEL</c> 用同一句。
    /// </summary>
    public const string RetiredCondition = "已停用的條件";

    /// <summary>攸關資料元素欄位已不在欄位配對中時，讀回與標題寫的名稱。</summary>
    public const string MissingRdeField = "已不在欄位配對中的攸關資料元素欄位";

    /// <summary>認不得的 GL 欄位在讀回裡的名稱。</summary>
    public const string MissingGlField = "已不存在的欄位";

    /// <summary>依預篩選鍵取得中文標籤，未登錄時回傳 <see cref="RetiredCondition"/>（與前端 <c>ruleSummaryLabel</c> 邏輯一致）。</summary>
    public static string PrescreenLabel(string? key) =>
        key is not null && PrescreenKeys.TryGetValue(key, out var label) ? label : RetiredCondition;

    /// <summary>
    /// 知道 0 的個數時，「分錄金額中有連續 0 的尾數」寫成「金額尾數連續 N 個 0」。其他規則，以及不知道個數時，和上一個多載相同。
    /// 前端 <c>prescreenConditionLabel</c> 也是同樣寫法。
    /// </summary>
    public static string PrescreenLabel(string? key, int? zerosThreshold) =>
        key == PrescreenRuleKeys.TrailingZeros && zerosThreshold is { } zeros
            ? $"金額尾數連續 {zeros} 個 0"
            : PrescreenLabel(key);

    /// <summary>依科目配對模式取得中文標籤，未登錄時回傳 <see cref="RetiredCondition"/>。</summary>
    public static string AccountPairModeLabel(string? mode) =>
        mode is not null && AccountPairModes.TryGetValue(mode, out var label) ? label : RetiredCondition;

    /// <summary>依特殊科目配對模式取得中文標籤，未登錄時回傳 <see cref="RetiredCondition"/>。</summary>
    public static string SpecialPairModeLabel(string? mode) =>
        mode is not null && SpecialPairModes.TryGetValue(mode, out var label) ? label : RetiredCondition;

    /// <summary>依 GL 欄鍵取得中文標籤，未登錄時回傳原本的鍵，和前端 <c>glFieldLabel</c> 相同。條件讀回要改用 <see cref="GlFieldReadback"/>。</summary>
    public static string GlFieldLabel(string? key) =>
        key is not null && GlFields.TryGetValue(key, out var label) ? label : key ?? string.Empty;

    /// <summary>
    /// 讀回裡的 GL 欄位名稱，邏輯和前端 <c>glFieldReadback</c> 一致。認不得的欄位寫成 <see cref="MissingGlField"/>，讀回裡不會出現程式代號。
    /// </summary>
    public static string GlFieldReadback(string? key) =>
        key is not null && GlFields.TryGetValue(key, out var label) ? label : MissingGlField;
}
