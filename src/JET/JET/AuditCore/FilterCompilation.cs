using JET.Domain;

namespace JET.AuditCore;

/// <summary>
/// 把情境的條件組成 SQL 的 WHERE 片段。每種條件的 SQL 由 <see cref="GlRulePredicates"/> 產生，
/// 參數依加入的順序記在 <see cref="FilterSqlParameterPlanBuilder"/>。
/// 多個條件由左到右依序結合並加上括號，例如 ((c1 OP c2) OP c3)。
/// 這個類別只負責 WHERE 片段，SELECT、COUNT、LIMIT 這些外層由各 repository 自己寫。
/// </summary>
internal sealed partial class GlFilterWhereBuilder(
    ISqlDialect dialect,
    GlRulePredicates predicates)
{
    public FilterSqlFragmentPlan BuildPlan(
        FilterScenarioSpec scenario,
        FilterConditionContext context,
        string schemaPrefix = "",
        bool includePopulationParameters = true,
        bool includeEvidence = false)
    {
        var parameters = new FilterSqlParameterPlanBuilder(
            dialect,
            FilterScenarioLimits.MaxCompiledParameters);
        if (includePopulationParameters)
        {
            GlPopulationScopeSql.AddParameters(parameters, context);
        }
        string? combined = null;
        for (var groupIndex = 0; groupIndex < scenario.Groups.Count; groupIndex++)
        {
            var group = scenario.Groups[groupIndex];
            var groupSql = BuildGroup(parameters, group, groupIndex + 1, context, schemaPrefix);
            combined = combined is null
                ? groupSql
                : $"({combined} {Op(group.Join)} {groupSql})";
        }

        combined ??= "1 = 0";

        // 傳票明細的「本列符合哪些條件」用每條規則各自的述詞判斷，每條的結果只有符合或不符合。
        // 整張傳票條件標成傳票層條件，其餘條件都是決定命中列的主要條件。
        var evidence = new List<FilterConditionEvidenceSql>();
        if (includeEvidence)
        {
            for (var gi = 0; gi < scenario.Groups.Count; gi++)
            {
                var group = scenario.Groups[gi];
                for (var ri = 0; ri < group.Conditions.Count; ri++)
                {
                    var rule = group.Conditions[ri];
                    var sql = BuildRule(parameters, rule, context, schemaPrefix);
                    var voucher = rule.IsVoucherCondition;
                    evidence.Add(new(new(gi + 1, ri + 1), voucher, $"({sql})"));
                }
            }
        }
        return parameters.Build(combined) with { EvidencePredicates = evidence };
    }

    private string BuildGroup(
        FilterSqlParameterPlanBuilder parameters,
        FilterGroupSpec group,
        int groupNo,
        FilterConditionContext context,
        string schemaPrefix)
    {
        string? combined = null;
        for (var ruleIndex = 0; ruleIndex < group.Conditions.Count; ruleIndex++)
        {
            var rule = group.Conditions[ruleIndex];
            var ruleSql = BuildLocatedRule(parameters, rule, groupNo, ruleIndex + 1, context, schemaPrefix);
            combined = combined is null
                ? ruleSql
                : $"({combined} {Op(rule.Join)} {ruleSql})";
        }

        return $"({combined ?? "1 = 0"})";
    }

    /// <summary>
    /// 編譯第 N 組第 M 條條件。編譯時的檢查沒有通過時，把組號與條號記在例外上，讓支援日誌查得到是哪一條。
    /// 例外過濾器只負責記下位置，例外仍照常往外拋。
    /// </summary>
    private string BuildLocatedRule(
        FilterSqlParameterPlanBuilder parameters,
        FilterConditionSpec rule,
        int groupNo,
        int ruleNo,
        FilterConditionContext context,
        string schemaPrefix)
    {
        try
        {
            return BuildRule(parameters, rule, context, schemaPrefix);
        }
        catch (JetActionException exception) when (FilterCompileCheck.Locate(exception, groupNo, ruleNo))
        {
            throw;
        }
    }

    private string BuildRule(
        FilterSqlParameterPlanBuilder parameters,
        FilterConditionSpec rule,
        FilterConditionContext context,
        string schemaPrefix) => parameters.GetOrAddFragment("rule", rule,
            () => BuildRuleCore(parameters, rule, context, schemaPrefix));

    private string BuildRuleCore(
        FilterSqlParameterPlanBuilder parameters,
        FilterConditionSpec rule,
        FilterConditionContext context,
        string schemaPrefix)
    {
        switch (rule.Type)
        {
            case FilterConditionType.Group:
                return BuildChildren(parameters, rule.Conditions, context, schemaPrefix);
            case FilterConditionType.Voucher:
                var body = BuildChildren(parameters, rule.Conditions, context, schemaPrefix);
                // 傳票條件不接受借貸範圍，驗證時已經當成無法讀取的內容處理，所以走到這裡只會是程式送錯資料。
                if (rule.Side is not null) throw new InvalidOperationException("傳票判斷範圍無效。");
                var population = GlPopulationScopeSql.Predicate(context, "g");
                string Set(string predicate) => $"SELECT g.voucher_number FROM {schemaPrefix}gl g WHERE g.voucher_number IS NOT NULL AND {population} AND ({predicate})";
                // 條件算出 NULL 時 CASE 回 0，視為不符合，所以「全部」不會把 NULL 的分錄算成符合。
                var matches = $"CASE WHEN {body} THEN 1 ELSE 0 END = 1";
                var quantified = rule.Quantifier switch
                {
                    "any" => $"(g.voucher_number IN ({Set(matches)}))",
                    "none" => $"(g.voucher_number NOT IN ({Set(matches)}))",
                    "all" => $"(g.voucher_number IN ({Set("1 = 1")}) AND g.voucher_number NOT IN ({Set($"CASE WHEN {body} THEN 1 ELSE 0 END = 0")}))",
                    _ => throw new InvalidOperationException("整張傳票條件無效。")
                };
                // 傳票號碼空白的分錄不屬於任何傳票，要先排除，否則 NOT IN 的集合是空的時候會把它算成命中。
                return $"(g.voucher_number IS NOT NULL AND {quantified})";
            case FilterConditionType.FieldValue:
                // 欄位值條件不接受分錄方向，驗證時已經當成無法讀取的內容處理，所以走到這裡只會是程式送錯資料。
                if (rule.DrCr is not null) throw new InvalidOperationException("欄位值條件不帶借貸方向。");
                return predicates.FieldValue(parameters, rule, context, schemaPrefix);
            case FilterConditionType.AccountSide:
                return predicates.AccountSide(parameters, rule, context, schemaPrefix);
            case FilterConditionType.Prescreen:
                // 十二條預篩選規則的述詞只在 PrescreenRulePredicates 對應一次，第四步的計數和這裡呼叫同一個方法。
                return PrescreenRulePredicates.Build(predicates, rule.PrescreenKey!, parameters, context, schemaPrefix);

            case FilterConditionType.DrCrOnly:
                return predicates.DrCrOnly(parameters, rule.DrCr!);

            case FilterConditionType.ManualAuto:
                return predicates.ManualAuto(parameters, rule.IsManual!.Value);

            case FilterConditionType.AccountPair:
                // 雙側都是分類身分的多選集合，已由 Domain 去除重複並排序。
                return predicates.AccountPair(
                    parameters,
                    rule.PairMode!,
                    rule.EffectiveDebitCategoryIds,
                    rule.EffectiveCreditCategoryIds,
                    context,
                    schemaPrefix, rule.CategorySelection);

            case FilterConditionType.SpecialAccountCategoryPair:
                // 考量特殊科目類別配對的借方與貸方各帶一組分類，模式有 drAndCr、drNotCr、notDrCr 三種。
                // 「另一側沒有」由 SpecialAccountCategoryPair 在同一張傳票的判斷前面加 NOT 處理。
                return predicates.SpecialAccountCategoryPair(
                    parameters,
                    rule.PairMode!,
                    rule.EffectiveDebitCategoryIds,
                    rule.EffectiveCreditCategoryIds,
                    context,
                    schemaPrefix, rule.CategorySelection);

            case FilterConditionType.EntityFrequency:
                return predicates.EntityFrequency(parameters, rule, context, schemaPrefix);

            case FilterConditionType.RevenueDebitNearQuarterEnd:
                // 季末前借記收入用到的季底前日期區間，由 Domain 的 QuarterEndWindows 依查核期間與 windowDays 算出。
                // SQL 裡的識別字都不是來自使用者輸入。
                return predicates.RevenueDebitNearQuarterEnd(
                    parameters,
                    QuarterEndWindows.Compute(context.PeriodStart, context.PeriodEnd, rule.WindowDays!.Value),
                    schemaPrefix);

            case FilterConditionType.RevenueWithoutNormalCounterpart:
                // 收入無一般對方科目找的是收入貸方，條件是同一張傳票沒有應收款項或預收款的借方分錄。現金不算一般對方科目。
                return predicates.RevenueWithoutNormalCounterpart(parameters, context, schemaPrefix);

            case FilterConditionType.ManualRevenueEntry:
                // 收入之人工分錄找的是科目屬於收入類，而且 is_manual = 1 的分錄。
                return predicates.ManualRevenueEntry(parameters, schemaPrefix);

            case FilterConditionType.PreparerEqualsApprover:
                // 編製人員與核准人員相同要求 created_by 與 approved_by 都不是空白，而且兩者相等。
                return predicates.PreparerEqualsApprover();

            default:
                throw new InvalidOperationException($"未處理的規則型別 {rule.Type}。");
        }
    }

    private string BuildChildren(FilterSqlParameterPlanBuilder parameters, IReadOnlyList<FilterConditionSpec> rules,
        FilterConditionContext context, string schemaPrefix)
    {
        string? combined = null;
        foreach (var child in rules)
        {
            var sql = BuildRule(parameters, child, context, schemaPrefix);
            combined = combined is null ? sql : $"({combined} {Op(child.Join)} {sql})";
        }
        return $"({combined ?? "1 = 0"})";
    }

    private static string Op(FilterJoin join) => join == FilterJoin.Or ? "OR" : "AND";
}

/// <summary>
/// 篩選、預篩選與高風險條件彙總共用的條件，限定只看納入測試的分錄。篩選範圍由 Domain 的 <see cref="GlPopulationScope"/> 表示，
/// 資料表別名只由 Infrastructure 以常數傳入。查核期間與過帳狀態在整理分錄時已經算成 <c>is_excluded</c>，
/// 這裡與之後的查詢都不會重算。
/// </summary>
internal static class GlPopulationScopeSql
{
    public static FilterSqlFragmentPlan Plan(
        ISqlDialect dialect,
        FilterConditionContext context,
        string tableAlias) =>
        Plan(
            dialect,
            new GlPopulationContext(
                context.PopulationScope,
                context.PeriodStart,
                context.PeriodEnd),
            tableAlias);

    public static FilterSqlFragmentPlan Plan(
        ISqlDialect dialect,
        GlPopulationContext context,
        string tableAlias)
    {
        var parameters = new FilterSqlParameterPlanBuilder(dialect);
        AddParameters(parameters, context);
        return parameters.Build(Predicate(context, tableAlias));
    }

    public static string Predicate(FilterConditionContext context, string tableAlias) =>
        Predicate(new GlPopulationContext(
            context.PopulationScope,
            context.PeriodStart,
            context.PeriodEnd), tableAlias);

    public static string Predicate(GlPopulationContext context, string tableAlias)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableAlias);
        ValidateScope(context);
        return GlExcludedPopulation.SqlPredicate(tableAlias);
    }

    public static void AddParameters(
        FilterSqlParameterPlanBuilder parameters,
        FilterConditionContext context) =>
        AddParameters(parameters, new GlPopulationContext(
            context.PopulationScope,
            context.PeriodStart,
            context.PeriodEnd));

    public static void AddParameters(
        FilterSqlParameterPlanBuilder parameters,
        GlPopulationContext context)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ValidateScope(context);
    }

    private static void ValidateScope(GlPopulationContext context)
    {
        if (context.PopulationScope != GlPopulationScope.AuditPeriod)
        {
            throw new ArgumentOutOfRangeException(
                nameof(context), context.PopulationScope, "未知的 GL 母體範圍。");
        }
    }
}

/// <summary>
/// 資料缺漏輔助檢視四個類別各自的 WHERE 條件。類別是固定的列舉，SQL 不會混入呼叫端傳來的字串。
/// 空白的判定用 <see cref="ISqlDialect"/> 的去空白寫法，去掉的字元集合和 .NET 相同。
/// approvalDateNotInPeriod 用 @periodStart 與 @periodEnd 兩個參數。
/// 「核准日不在期間」以核准日 approval_date 判定，不看總帳日期，和舊版 JET 的「Approval date out of period」相同。
/// 照舊版的做法，核准日空白的分錄也算不在期間。傳票核准日沒有配對時，這一項不執行。
/// </summary>
internal static class BlankRecordsCategoryPredicate
{
    /// <summary>四類述詞的固定順序。每一類都只看納入測試的分錄。</summary>
    public static readonly IReadOnlyList<BlankRecordCategory> All =
    [
        BlankRecordCategory.BlankAccountNumber,
        BlankRecordCategory.BlankVoucherNumber,
        BlankRecordCategory.BlankDescription,
        BlankRecordCategory.ApprovalDateNotInPeriod
    ];

    /// <summary>空白判定去掉的字元集合由方言決定（和 .NET Trim 相同）。</summary>
    public static string For(BlankRecordCategory category, ISqlDialect dialect) => Build(category, dialect);

    public static string Scoped(BlankRecordCategory category, ISqlDialect dialect) =>
        Scope(category, For(category, dialect));

    /// <summary>
    /// 這次驗證有檢查的類別才套原本的條件。傳票核准日不可用時「核准日不在期間」不執行，
    /// 這時核准日全是空白，原本的條件會把每一筆都算成不在期間，所以這次驗證的計數與明細樣本都改用永遠不成立的條件。
    /// 明細頁 <c>query.blankRecordsPage</c> 照目前的總帳判斷，畫面只在筆數大於零時才讀它。
    /// </summary>
    public static string ScopedWhenChecked(
        BlankRecordCategory category,
        ISqlDialect dialect,
        bool approvalDateAvailable) =>
        category == BlankRecordCategory.ApprovalDateNotInPeriod && !approvalDateAvailable
            ? "(1 = 0)"
            : Scoped(category, dialect);

    private static string Build(BlankRecordCategory category, ISqlDialect dialect) => category switch
    {
        BlankRecordCategory.BlankAccountNumber => SqlBlankText.IsBlank(dialect, "account_number"),
        BlankRecordCategory.BlankVoucherNumber => SqlBlankText.IsBlank(dialect, "voucher_number"),
        BlankRecordCategory.BlankDescription => SqlBlankText.IsBlank(dialect, "description"),
        BlankRecordCategory.ApprovalDateNotInPeriod =>
            "(approval_date IS NULL OR approval_date < @periodStart OR approval_date > @periodEnd)",
        _ => throw new ArgumentOutOfRangeException(nameof(category), category, "未知的 null 紀錄 category。")
    };

    private static string Scope(BlankRecordCategory category, string predicate) =>
        $"({GlExcludedPopulation.SqlPredicate()}) AND ({predicate})";
}
