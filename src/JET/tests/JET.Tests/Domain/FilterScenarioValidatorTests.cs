using JET.Domain;
using Xunit;

namespace JET.Tests.Domain;

public sealed class FilterScenarioValidatorTests
{
    /// <summary>一般前置：有期末財報準備日、未匯入科目配對、未匯入授權編製人員清單。</summary>
    // 可用欄位清單由規則需求表讀取，不帶清單就不檢查欄位。
    private static readonly FilterValidationContext Ready =
        new(HasPrepStartDate: true, HasAccountMapping: false, HasAuthorizedPreparers: false);

    /// <summary>全部 GL 欄位都能用，只扣掉指定的欄位。</summary>
    private static string[] GlFieldsWithout(params string[] missing) => JetFieldCatalog.GlFields
        .Select(static field => field.SemanticIdentity)
        .Where(field => !missing.Contains(field, StringComparer.Ordinal))
        .ToArray();

    // 文字欄位「包含」一個關鍵字的欄位值條件。
    private static FilterConditionSpec TextRule(string field = "description", string keyword = "調整") =>
        new(FilterJoin.And, FilterConditionType.FieldValue, null, field, [], null, null)
        {
            TypedOperator = "contains",
            TypedValues = [keyword]
        };

    private static FilterConditionSpec PrescreenRule(string key) =>
        new(FilterJoin.And, FilterConditionType.Prescreen, key, null, [], null, null);

    private static FilterScenarioSpec Scenario(
        string name = "高風險摘要",
        string rationale = "鎖定異常摘要的分錄",
        params FilterConditionSpec[] rules)
    {
        var effective = rules.Length > 0 ? rules : [TextRule()];
        return new FilterScenarioSpec(name, rationale, [new FilterGroupSpec(FilterJoin.And, effective)]);
    }

    [Fact]
    public void Validate_WellFormedScenario_ReturnsNoErrors()
    {
        var scenario = new FilterScenarioSpec(
            "示範情境",
            "涵蓋所有規則型別的合法組合",
            [
                new FilterGroupSpec(FilterJoin.And,
                [
                    PrescreenRule(PrescreenRuleKeys.SuspiciousKeywords),
                    PrescreenRule(PrescreenRuleKeys.HolidayPosting) with { Join = FilterJoin.Or }
                ]),
                new FilterGroupSpec(FilterJoin.And,
                [
                    new FilterConditionSpec(FilterJoin.And, FilterConditionType.FieldValue, null, "amount", [], null, null)
                    {
                        TypedOperator = "greaterThanOrEqual", TypedValue = "1000000", AmountBasis = TypedAmountBasisNames.Absolute
                    },
                    new FilterConditionSpec(FilterJoin.And, FilterConditionType.FieldValue, null, "glDate", [], null, null)
                    {
                        TypedOperator = "between", TypedFrom = "2025-01-01", TypedTo = "2025-12-31"
                    },
                    new FilterConditionSpec(FilterJoin.And, FilterConditionType.DrCrOnly, null, null, [],
                        "debit", null),
                    new FilterConditionSpec(FilterJoin.And, FilterConditionType.ManualAuto, null, null, [],
                        null, true)
                ])
            ]);

        Assert.Empty(FilterScenarioValidator.Validate(scenario, Ready));
    }

    // 情境名稱與篩選動機不是必填，留白時儲存前由系統補上，驗證不回報錯誤。
    [Fact]
    public void Validate_EmptyName_IsAllowed()
    {
        Assert.Empty(FilterScenarioValidator.Validate(Scenario(name: "  "), Ready));
    }

    [Fact]
    public void Validate_EmptyRationale_IsAllowed()
    {
        Assert.Empty(FilterScenarioValidator.Validate(Scenario(rationale: ""), Ready));
    }

    [Fact]
    public void Validate_NoGroups_ReturnsError()
    {
        var scenario = new FilterScenarioSpec("情境", "動機", []);

        Assert.NotEmpty(FilterScenarioValidator.Validate(scenario, Ready));
    }

    [Fact]
    public void Validate_GroupWithoutRules_ReturnsError()
    {
        var scenario = new FilterScenarioSpec("情境", "動機", [new FilterGroupSpec(FilterJoin.And, [])]);

        Assert.NotEmpty(FilterScenarioValidator.Validate(scenario, Ready));
    }

    // 錯誤訊息把每則錯誤用「、」接成一句。名稱太長和其他錯誤同時出現時，兩則都要列出，中間不能出現「。、」。
    [Fact]
    public void InvalidScenario_NameTooLongAndAnEmptyGroup_ListsBothErrorsWithoutAPeriodBeforeTheSeparator()
    {
        var scenario = new FilterScenarioSpec(new string('名', 401), "動機", [new FilterGroupSpec(FilterJoin.And, [])]);

        var exception = FilterScenarioErrorDetails.InvalidScenario(FilterScenarioValidator.Validate(scenario, Ready));

        Assert.Equal(JetErrorCodes.InvalidScenario, exception.Code);
        Assert.DoesNotContain("。、", exception.Message, StringComparison.Ordinal);
        Assert.Contains("情境名稱不可超過 400 字", exception.Message, StringComparison.Ordinal);
        Assert.Contains("此條件組尚未設定條件", exception.Message, StringComparison.Ordinal);
    }

    /* ---- join 結合方式遇到未知值時明確回報錯誤 ---------------------------- */

    [Fact]
    public void Validate_GroupUnknownJoin_ReturnsError()
    {
        // 解析層遇到未知的 join 只做標記、不拋出例外，因為 materialize 重新解析已儲存的情境時必須容忍這種值。回報錯誤由驗證層負責。
        var scenario = new FilterScenarioSpec(
            "情境", "動機", [new FilterGroupSpec(FilterJoin.And, [TextRule()], UnknownJoin: "XOR")]);

        var errors = FilterScenarioValidator.Validate(scenario, Ready);

        // 只有存檔損毀或程式送錯才會出現這種錯誤。畫面只寫通用句，原句與英文代碼記在支援日誌，
        // 所以這裡鎖定通用句與程式寫死的原因代號，每一項仍分開檢查。
        Assert.Contains("第 1 組：此條件內容有誤，請刪除後重新設定", errors);
        Assert.Contains(new FilterScenarioCorruptReason(1, null, "group_join_invalid"), FilterScenarioCorruption.ReasonsOf(errors));
        Assert.DoesNotContain(errors, e => e.Contains("XOR", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_RuleUnknownJoin_ReturnsError()
    {
        var rule = TextRule() with { UnknownJoin = "ANDD" };

        var errors = FilterScenarioValidator.Validate(Scenario(rules: rule), Ready);

        // 只有存檔損毀或程式送錯才會出現這種錯誤。畫面只寫通用句並指出第幾組第幾條，原句與英文代碼記在支援日誌，
        // 所以這裡鎖定通用句與程式寫死的原因代號，每一項仍分開檢查。
        Assert.Contains("第 1 組第 1 條：此條件內容有誤，請刪除後重新設定", errors);
        Assert.Contains(new FilterScenarioCorruptReason(1, 1, "condition_join_invalid"), FilterScenarioCorruption.ReasonsOf(errors));
        Assert.DoesNotContain(errors, e => e.Contains("ANDD", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_UnknownJoin_MergesWithOtherErrors()
    {
        // 合併列出：group 層與 rule 層的未知 join 各自成錯。
        // 名稱不是必填，所以名稱必填的錯誤不出現。
        var scenario = new FilterScenarioSpec(
            "", "動機",
            [new FilterGroupSpec(FilterJoin.And, [TextRule() with { UnknownJoin = "聯集" }], UnknownJoin: "XOR")]);

        var errors = FilterScenarioValidator.Validate(scenario, Ready);

        Assert.DoesNotContain(NameRequiredError, errors);
        // 只有存檔損毀或程式送錯才會出現這種錯誤。畫面只寫通用句，原句與英文代碼記在支援日誌，
        // 所以這裡鎖定通用句與程式寫死的原因代號，每一項仍分開檢查。
        Assert.Contains("第 1 組：此條件內容有誤，請刪除後重新設定", errors);
        Assert.Contains("第 1 組第 1 條：此條件內容有誤，請刪除後重新設定", errors);
        Assert.Contains(new FilterScenarioCorruptReason(1, null, "group_join_invalid"), FilterScenarioCorruption.ReasonsOf(errors));
        Assert.Contains(new FilterScenarioCorruptReason(1, 1, "condition_join_invalid"), FilterScenarioCorruption.ReasonsOf(errors));
    }

    [Fact]
    public void Validate_MixedKnownJoins_RemainValid()
    {
        // 合法的混合結合範例：組內先 AND 後 OR，組間先 OR 後 AND。這裡只記下目前的行為，不另外限制或改寫成固定形式。
        var scenario = new FilterScenarioSpec(
            "混合 join",
            "保留逐邊左折疊相容性",
            [
                new FilterGroupSpec(FilterJoin.And,
                [
                    TextRule("description", "甲"),
                    TextRule("description", "乙") with { Join = FilterJoin.Or }
                ]),
                new FilterGroupSpec(FilterJoin.Or, [TextRule("description", "丙")]),
                new FilterGroupSpec(FilterJoin.And, [TextRule("description", "丁")])
            ]);

        Assert.Empty(FilterScenarioValidator.Validate(scenario, Ready));
    }

    [Fact]
    public void Validate_UnknownTextField_ReturnsError()
    {
        // 注入形字串必須被白名單擋下，不能流到 SQL 識別字位置。
        var scenario = Scenario(rules: TextRule(field: "voucher_number; DROP TABLE gl"));

        Assert.NotEmpty(FilterScenarioValidator.Validate(scenario, Ready));
    }

    [Fact]
    public void Validate_TextRuleWithoutKeywords_ReturnsError()
    {
        var rule = TextRule() with { TypedValues = [] };

        Assert.NotEmpty(FilterScenarioValidator.Validate(Scenario(rules: rule), Ready));
    }

    [Fact]
    public void Validate_SummaryPrescreenKey_ReturnsError()
    {
        // preparerSummary 是彙總規則而不屬於 row tag，所以不能拿來當逐列篩選的條件。
        Assert.NotEmpty(FilterScenarioValidator.Validate(Scenario(rules: PrescreenRule("preparerSummary")), Ready));
    }

    [Theory]
    [InlineData("r1")]
    [InlineData("r2")]
    [InlineData("r4")]
    [InlineData("r7post")]
    [InlineData("r7doc")]
    [InlineData("r8post")]
    [InlineData("r8doc")]
    [InlineData("descNull")]
    public void Validate_RetiredCodeKey_ReturnsError(string retiredKey)
    {
        // r1、r8doc、descNull 這類代號不是合法的 prescreenKey。
        Assert.NotEmpty(FilterScenarioValidator.Validate(Scenario(rules: PrescreenRule(retiredKey)), Ready));
    }

    [Fact]
    public void Validate_PrepPeriodApprovalWithoutPrepStartDate_ReturnsError()
    {
        var scenario = Scenario(rules: PrescreenRule(PrescreenRuleKeys.PrepPeriodApproval));

        Assert.NotEmpty(FilterScenarioValidator.Validate(
            scenario, Ready with { HasPrepStartDate = false }));
    }

    [Fact]
    public void Validate_PrepPeriodApprovalWithPrepStartDate_IsValid()
    {
        var scenario = Scenario(rules: PrescreenRule(PrescreenRuleKeys.PrepPeriodApproval));

        Assert.Empty(FilterScenarioValidator.Validate(scenario, Ready));
    }

    [Fact]
    public void Validate_UnexpectedAccountPairWithoutAccountMapping_ReturnsError()
    {
        var scenario = Scenario(rules: PrescreenRule(PrescreenRuleKeys.UnexpectedAccountPair));

        Assert.NotEmpty(FilterScenarioValidator.Validate(scenario, Ready));
    }

    [Fact]
    public void Validate_UnexpectedAccountPairWithAccountMapping_IsValid()
    {
        var scenario = Scenario(rules: PrescreenRule(PrescreenRuleKeys.UnexpectedAccountPair));

        // 有效 fixture 須有收入及至少一種對方分類，沿第四步定義。
        Assert.Empty(FilterScenarioValidator.Validate(
            scenario, Ready with { HasAccountMapping = true, HasRevenueCategory = true, HasCounterpartCategory = true }));
    }

    [Fact]
    public void Validate_NonAuthorizedPreparerWithoutAuthorizedList_ReturnsError()
    {
        // 非授權編製人員的前置檢查（比照 unexpectedAccountPair）：尚未匯入授權清單時必須擋下，避免空名單把 NOT IN 條件反轉成全部命中。
        var scenario = Scenario(rules: PrescreenRule(PrescreenRuleKeys.NonAuthorizedPreparer));

        Assert.NotEmpty(FilterScenarioValidator.Validate(scenario, Ready));
    }

    [Fact]
    public void Validate_NonAuthorizedPreparerWithAuthorizedList_IsValid()
    {
        var scenario = Scenario(rules: PrescreenRule(PrescreenRuleKeys.NonAuthorizedPreparer));

        Assert.Empty(FilterScenarioValidator.Validate(
            scenario, Ready with { HasAuthorizedPreparers = true }));
    }

    [Fact]
    public void Validate_DrCrOnlyWithUnknownSide_ReturnsError()
    {
        var rule = new FilterConditionSpec(FilterJoin.And, FilterConditionType.DrCrOnly, null, null, [],
            "both", null);

        Assert.NotEmpty(FilterScenarioValidator.Validate(Scenario(rules: rule), Ready));
    }

    // 規則只認分類身分陣列，所以下面組合表裡的分類名稱在這裡
    // 換成內建分類身分的單元素陣列，不認得的名稱原樣當作分類身分。
    private static IReadOnlyList<string> CategoryIdsFor(string? category) => category switch
    {
        null => [],
        "Revenue" => [AccountCategoryBuiltIns.RevenueId],
        "Receivables" => [AccountCategoryBuiltIns.ReceivablesId],
        "Cash" => [AccountCategoryBuiltIns.CashId],
        _ => [category]
    };

    private static FilterConditionSpec AccountPairRule(
        string? pairMode, string? debitCategory, string? creditCategory) =>
        new(FilterJoin.And, FilterConditionType.AccountPair, null, null, [], null, null,
            PairMode: pairMode)
        {
            DebitCategoryIds = CategoryIdsFor(debitCategory),
            CreditCategoryIds = CategoryIdsFor(creditCategory)
        };

    // 組合表：配對模式、必填分類與科目配對狀態。「缺」表示沒有選這一側的分類。
    //  mode         | debit       | credit    | hasMapping | 預期
    //  exact        | Receivables | Revenue   | true       | 合法
    //  debitAnchor  | Cash        | 缺        | true       | 合法（錨定只需單側）
    //  creditAnchor | 缺          | Revenue   | true       | 合法
    //  exact        | Receivables | 缺        | true       | 錯誤（exact 需雙分類）
    //  exact        | 非白名單     | Revenue   | true       | 錯誤
    //  其他模式      | —           | —         | true       | 錯誤
    //  exact        | Receivables | Revenue   | false      | 錯誤（未匯入科目配對）
    [Theory]
    [InlineData("exact", "Receivables", "Revenue", true, true)]
    [InlineData("debitAnchor", "Cash", null, true, true)]
    [InlineData("creditAnchor", null, "Revenue", true, true)]
    [InlineData("exact", "Receivables", null, true, false)]
    [InlineData("exact", "NotACategory", "Revenue", true, false)]
    [InlineData("bothAnchor", "Receivables", "Revenue", true, false)]
    [InlineData("exact", "Receivables", "Revenue", false, false)]
    public void Validate_AccountPairDecisionTable(
        string? pairMode, string? debit, string? credit, bool hasMapping, bool expectValid)
    {
        var errors = FilterScenarioValidator.Validate(
            Scenario(rules: AccountPairRule(pairMode, debit, credit)),
            Ready with { HasAccountMapping = hasMapping, HasAnyAccountCategory = hasMapping });

        Assert.Equal(expectValid, errors.Count == 0);
    }

    /* ---- 考量特殊科目類別配對（specialAccountCategoryPair）---------------- */

    // 四種科目配對條件缺分類時用同一句。
    private const string SpecialPairMappingError = "科目配對中尚無任何科目設定分類，請先到「資料驗證與測試」設定";

    private static FilterConditionSpec SpecialPairRule(
        string? pairMode, string? debitCategory, string? creditCategory) =>
        new(FilterJoin.And, FilterConditionType.SpecialAccountCategoryPair, null, null, [], null, null,
            PairMode: pairMode)
        {
            DebitCategoryIds = CategoryIdsFor(debitCategory),
            CreditCategoryIds = CategoryIdsFor(creditCategory)
        };

    private static IReadOnlyList<string> ValidateSpecialPair(
        string? pairMode, string? debit, string? credit, bool hasMapping) =>
        FilterScenarioValidator.Validate(
            Scenario(rules: SpecialPairRule(pairMode, debit, credit)),
            Ready with { HasAccountMapping = hasMapping, HasAnyAccountCategory = hasMapping });

    private static bool HasError(IReadOnlyList<string> errors, string fragment) =>
        errors.Any(e => e.Contains(fragment, StringComparison.Ordinal));

    // 組合表：科目配對有無、借方分類、貸方分類與配對模式。「缺」表示沒有這個值，「無」表示沒有錯誤。
    // 這裡逐項核對每一種錯誤有沒有出現，不只看錯誤筆數。模式非法時驗證器會提前返回，
    // 不再檢查分類，所以模式非法的列都預期沒有分類錯誤，用來鎖住這個行為。
    //  mode    | debit       | credit      | map | 期望錯誤集合
    //  drAndCr | Revenue     | Cash        | T   | 無
    //  drNotCr | Revenue     | Cash        | T   | 無
    //  notDrCr | Revenue     | Cash        | T   | 無
    //  drAndCr | Revenue     | Cash        | F   | mapping
    //  drAndCr | BAD         | Cash        | T   | debit
    //  drAndCr | Revenue     | BAD         | T   | credit
    //  drAndCr | BAD         | BAD         | T   | debit + credit
    //  drAndCr | 缺          | Cash        | T   | debit（正向與否定模式都需要雙側類別）
    //  drAndCr | Revenue     | 缺          | T   | credit
    //  BADMODE | Revenue     | Cash        | T   | mode（提前返回，不得出現分類錯誤）
    //  BADMODE | BAD         | BAD         | F   | mapping + mode（先檢查科目配對再檢查模式，分類不檢查）
    //  缺      | Revenue     | Cash        | T   | mode（null 視為非法模式）
    [Theory]
    [InlineData("drAndCr", "Revenue", "Cash", true, false, false, false, false)]
    [InlineData("drNotCr", "Revenue", "Cash", true, false, false, false, false)]
    [InlineData("notDrCr", "Revenue", "Cash", true, false, false, false, false)]
    [InlineData("drAndCr", "Revenue", "Cash", false, true, false, false, false)]
    [InlineData("drAndCr", "NotACategory", "Cash", true, false, false, true, false)]
    [InlineData("drAndCr", "Revenue", "NotACategory", true, false, false, false, true)]
    [InlineData("drAndCr", "NotACategory", "NotACategory", true, false, false, true, true)]
    [InlineData("drAndCr", null, "Cash", true, false, false, true, false)]
    [InlineData("drAndCr", "Revenue", null, true, false, false, false, true)]
    [InlineData("badMode", "Revenue", "Cash", true, false, true, false, false)]
    [InlineData("badMode", "NotACategory", "NotACategory", false, true, true, false, false)]
    [InlineData(null, "Revenue", "Cash", true, false, true, false, false)]
    public void Validate_SpecialAccountCategoryPairDecisionTable(
        string? pairMode, string? debit, string? credit, bool hasMapping,
        bool expectMappingError, bool expectModeError, bool expectDebitError, bool expectCreditError)
    {
        var errors = ValidateSpecialPair(pairMode, debit, credit, hasMapping);

        Assert.Equal(expectMappingError, HasError(errors, SpecialPairMappingError));
        // 配對模式無效只會是內容損毀，所以鎖定原因代號。
        Assert.Equal(expectModeError, FilterScenarioCorruption.ReasonsOf(errors).Any(r => r.Code == "special_pair_mode_invalid"));
        // 分類錯誤有未選（空集合）與不存在於目前案件的科目分類兩種形態，兩者都以側別前綴鎖定。
        Assert.Equal(expectDebitError, HasError(errors, "借方分類"));
        Assert.Equal(expectCreditError, HasError(errors, "貸方分類"));

        // 整體合法性 = 無任何上述錯誤。
        var expectValid = !expectMappingError && !expectModeError && !expectDebitError && !expectCreditError;
        Assert.Equal(expectValid, errors.Count == 0);
    }

    [Fact]
    public void Validate_SpecialAccountCategoryPair_IllegalMode_SuppressesCategoryChecks()
    {
        // 確認提前返回行為：配對模式無效時，即使雙側分類都不在白名單內，也只回報模式錯誤。
        var errors = ValidateSpecialPair("notAMode", "NotACategory", "AlsoBad", hasMapping: true);

        // 只有存檔損毀或程式送錯才會出現這種錯誤。畫面只寫通用句，原句與英文代碼記在支援日誌，
        // 所以這裡鎖定通用句與程式寫死的原因代號，每一項仍分開檢查。
        Assert.Contains(new FilterScenarioCorruptReason(1, 1, "special_pair_mode_invalid"), FilterScenarioCorruption.ReasonsOf(errors));
        Assert.Contains("第 1 組第 1 條：此條件內容有誤，請刪除後重新設定", errors);
        Assert.DoesNotContain(errors, e => e.Contains("借方分類", StringComparison.Ordinal));
        Assert.DoesNotContain(errors, e => e.Contains("貸方分類", StringComparison.Ordinal));
    }

    /* ---- 借貸組合雙側多選（debitCategoryIds 與 creditCategoryIds）--------- */

    private const string CustomPettyCashId = "custom.0123456789abcdef0123456789abcdef";

    private static FilterValidationContext ReadyWithMapping(params string[] extraCategoryIds) =>
        Ready with
        {
            HasAccountMapping = true,
            HasAnyAccountCategory = true,
            CategoryIds =
            [
                .. AccountCategoryBuiltIns.All.Select(static category => category.CategoryId),
                .. extraCategoryIds
            ]
        };

    private static FilterConditionSpec PairIdsRule(
        FilterConditionType type,
        string pairMode,
        IReadOnlyList<string> debitCategoryIds,
        IReadOnlyList<string> creditCategoryIds) =>
        new FilterConditionSpec(
            FilterJoin.And, type, null, null, [], null, null,
            PairMode: pairMode)
        {
            DebitCategoryIds = debitCategoryIds,
            CreditCategoryIds = creditCategoryIds
        };

    [Fact]
    public void Validate_PairMultiSelect_AcceptsSeveralCategoriesPerSide()
    {
        var rule = PairIdsRule(
            FilterConditionType.AccountPair,
            AccountPairModes.Exact,
            [AccountCategoryBuiltIns.CashId, AccountCategoryBuiltIns.ReceivablesId],
            [AccountCategoryBuiltIns.RevenueId]);

        Assert.Empty(FilterScenarioValidator.Validate(Scenario(rules: rule), ReadyWithMapping()));
    }

    [Fact]
    public void Validate_PairMultiSelect_AcceptsDuplicatesAndAnyOrder()
    {
        var rule = PairIdsRule(
            FilterConditionType.SpecialAccountCategoryPair,
            SpecialAccountCategoryPairModes.DrNotCr,
            [AccountCategoryBuiltIns.ReceivablesId, AccountCategoryBuiltIns.CashId, AccountCategoryBuiltIns.ReceivablesId],
            [AccountCategoryBuiltIns.RevenueId]);

        Assert.Empty(FilterScenarioValidator.Validate(Scenario(rules: rule), ReadyWithMapping()));
        // 移除重複後才是判定用的集合，重複選取不會增加 SQL 參數數量。
        Assert.Equal(
            [AccountCategoryBuiltIns.CashId, AccountCategoryBuiltIns.ReceivablesId],
            AccountPairCategorySelection.Canonicalize(rule.DebitCategoryIds));
    }

    [Fact]
    public void Validate_PairMultiSelect_EmptyArrayIsRejectedInsteadOfMatchingEverything()
    {
        var rule = PairIdsRule(
            FilterConditionType.SpecialAccountCategoryPair,
            SpecialAccountCategoryPairModes.NotDrCr,
            [],
            [AccountCategoryBuiltIns.RevenueId]);

        var errors = FilterScenarioValidator.Validate(Scenario(rules: rule), ReadyWithMapping());

        Assert.Contains("第 1 組第 1 條：尚未選擇借方分類", errors);
    }

    [Fact]
    public void Validate_PairMultiSelect_UnknownCategoryIdIsRejected()
    {
        var rule = PairIdsRule(
            FilterConditionType.AccountPair,
            AccountPairModes.DebitAnchor,
            [CustomPettyCashId],
            []);

        var errors = FilterScenarioValidator.Validate(Scenario(rules: rule), ReadyWithMapping());

        // 分類身分是內部代號，已刪除的分類又拿不到顯示名稱，所以訊息用不含代號的白話。
        // 同一側缺幾項都只報一則，所以訊息不寫數量。
        // 訊息只寫原因。
        Assert.Contains("第 1 組第 1 條：所選借方分類中含有已刪除的分類", errors);
        Assert.DoesNotContain(errors, e => e.Contains(CustomPettyCashId, StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_PairMultiSelect_CustomCategoryInProjectCategoryIsAccepted()
    {
        var rule = PairIdsRule(
            FilterConditionType.AccountPair,
            AccountPairModes.DebitAnchor,
            [CustomPettyCashId],
            []);

        Assert.Empty(FilterScenarioValidator.Validate(
            Scenario(rules: rule),
            ReadyWithMapping(CustomPettyCashId)));
    }

    [Fact]
    public void Validate_PairMultiSelect_ExceedingPerSideLimitIsRejected()
    {
        var tooMany = Enumerable
            .Range(0, FilterScenarioLimits.MaxCategoryIdsPerSide + 1)
            .Select(static index => $"custom.{index:x32}")
            .ToArray();
        var rule = PairIdsRule(
            FilterConditionType.AccountPair,
            AccountPairModes.DebitAnchor,
            tooMany,
            []);

        var errors = FilterScenarioValidator.Validate(
            Scenario(rules: rule),
            ReadyWithMapping(tooMany));

        // 只有存檔損毀或程式送錯才會出現這種錯誤。畫面只寫通用句，原句與英文代碼記在支援日誌，
        // 所以這裡鎖定通用句與程式寫死的原因代號，每一項仍分開檢查。
        Assert.Contains("第 1 組第 1 條：此條件內容有誤，請刪除後重新設定", errors);
        Assert.Contains(new FilterScenarioCorruptReason(1, 1, "category_selection_too_many"), FilterScenarioCorruption.ReasonsOf(errors));
    }

    [Fact]
    public void Validate_PairAnchorMode_IgnoresUnusedSide()
    {
        // 錨定模式只指定借方或貸方其中一側，驗證也只檢查指定的那一側。另一側留空不是錯誤，條件讀回時也不會寫出另一側的分類。
        var rule = PairIdsRule(
            FilterConditionType.AccountPair,
            AccountPairModes.CreditAnchor,
            [],
            [AccountCategoryBuiltIns.RevenueId]);

        Assert.Empty(FilterScenarioValidator.Validate(Scenario(rules: rule), ReadyWithMapping()));
    }

    // 邊界檢查：自訂尾數位數須介於 1 到 12（0 與 13 拒絕、1 與 12 接受、缺漏拒絕）。
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(12, true)]
    [InlineData(13, false)]
    [InlineData(null, false)]
    public void Validate_EndsWithZeroDigitsBoundaries(int? digits, bool expectValid)
    {
        // endsWithDigits 條件接受 1 到 12 位數。
        var scenario = JET.Application.FilterScenarioPayloadParser.Parse(System.Text.Json.JsonSerializer.SerializeToElement(new
        {
            name = "Synthetic zeros", rationale = "Fixed boundary table", groups = new[] { new { conditions = new object[] {
                new { type = "fieldValue", field = "amount", @operator = "endsWithDigits", value = new string('0', Math.Max(0, digits ?? 0)), amountBasis = "absolute" },
                new { type = "fieldValue", field = "amount", @operator = "greaterThanOrEqual", value = "1", amountBasis = "absolute" }
            } } }
        }), 100);
        var errors = FilterScenarioValidator.Validate(scenario, Ready);

        Assert.Equal(expectValid, errors.Count == 0);
    }

    // 第五步日期清單貼上沒有年份或沒有日的寫法時，視為無法辨識的日期：
    // 前端保留原文送出，這裡逐值寫出無法辨識，不會自行補成今年或 1 日。
    [Fact]
    public void Validate_DateListWithIncompleteDates_NamesEachValue()
    {
        var scenario = JET.Application.FilterScenarioPayloadParser.Parse(System.Text.Json.JsonSerializer.SerializeToElement(new
        {
            name = "Synthetic dates", rationale = "Fixed date list", groups = new[] { new { conditions = new object[] {
                new { type = "fieldValue", field = "glDate", @operator = "in", values = new[] { "2025-06-11", "12/31", "Dec 2025" } }
            } } }
        }), 100);
        var errors = FilterScenarioValidator.Validate(scenario, Ready);

        Assert.Equal(
            [
                "第 1 組第 1 條：清單第 2 個值：日期「12/31」無法辨識，請以 2026-12-31 的格式輸入",
                "第 1 組第 1 條：清單第 3 個值：日期「Dec 2025」無法辨識，請以 2026-12-31 的格式輸入"
            ],
            errors);
    }

    [Fact]
    public void Validate_ManualAutoWithoutValue_ReturnsError()
    {
        var rule = new FilterConditionSpec(FilterJoin.And, FilterConditionType.ManualAuto, null, null, [],
            null, null);

        Assert.NotEmpty(FilterScenarioValidator.Validate(Scenario(rules: rule), Ready));
    }

    /* ---- 常用篩選條件的卡片與專用型別 ------------------------------------------- */

    // 從常用篩選條件加入的情境，來源代碼是 common。下面的輔助方法與測試案例用卡片代號指定要測哪一張卡片。

    private static FilterConditionSpec CommonRule(FilterConditionType type, int? windowDays = null, params string[] keywords) =>
        new(FilterJoin.And, type, null, null, keywords, null, null, WindowDays: windowDays);

    private static FilterConditionSpec CommonMappingRule(string card) => card switch
    {
        "manualRevenueEntry" => CommonRule(FilterConditionType.ManualRevenueEntry),
        "specificPreparer" => TextRule(GlMappingKeys.CreatedBy, "特定人員") with { TypedOperator = "in" },
        "blankDescription" => PrescreenRule(PrescreenRuleKeys.BlankDescription),
        "preparerEqualsApprover" => CommonRule(FilterConditionType.PreparerEqualsApprover),
        _ => throw new ArgumentOutOfRangeException(nameof(card), card, "未知的卡片欄位前置案例。")
    };

    private static FilterScenarioSpec CommonMappingScenario(string card)
    {
        var scenario = Scenario(rules: CommonMappingRule(card));

        // 特定人員與空白摘要重用欄位值比較與預篩選型別，只有 source:common 能看出來自卡片。
        // 收入之人工分錄與編製核准同一人是卡片專用型別，即使呼叫端沒送 source，也不能略過欄位的前置檢查。
        return card is "specificPreparer" or "blankDescription"
            ? scenario with { Source = FilterScenarioSources.Common }
            : scenario;
    }

    private static FilterValidationContext CommonMappingReady => Ready with
    {
        HasAccountMapping = true,
        HasAnyAccountCategory = true,
        HasRevenueCategory = true,
        HasCounterpartCategory = true,
        AvailableGlFields = GlFieldsWithout()
    };

    // 逐項檢查常用篩選條件的卡片缺少欄位配對時的錯誤：收入之人工分錄、特定人員、空白摘要各缺自己需要的欄位，
    // 編製核准同一人則分別缺建立人、缺核准人與兩欄都缺。其他前置條件都齊備，所以錯誤只會指出缺少的欄位名稱。
    [Theory]
    [InlineData("manualRevenueEntry", false, true, true, true, "人工/自動分錄", null)]
    [InlineData("specificPreparer", true, false, true, true, "傳票建立人員", null)]
    [InlineData("blankDescription", true, true, true, false, "傳票摘要", null)]
    [InlineData("preparerEqualsApprover", true, false, true, true, "傳票建立人員", null)]
    [InlineData("preparerEqualsApprover", true, true, false, true, "傳票核准人員", null)]
    [InlineData("preparerEqualsApprover", true, false, false, true, "傳票建立人員", "傳票核准人員")]
    public void Validate_CommonCardMappingPrerequisite_MissingFieldNamesEveryGap(
        string card,
        bool hasManualFlag,
        bool hasCreatedBy,
        bool hasApprovedBy,
        bool hasDescription,
        string expectedField,
        string? secondExpectedField)
    {
        // 缺哪一欄就從可用欄位清單扣掉哪一欄。
        var missing = new List<string>();
        if (!hasManualFlag) missing.Add(JetFieldCatalog.GlManual);
        if (!hasCreatedBy) missing.Add(JetFieldCatalog.GlCreatedBy);
        if (!hasApprovedBy) missing.Add(JetFieldCatalog.GlApprovedBy);
        if (!hasDescription) missing.Add(JetFieldCatalog.GlDescription);
        var context = CommonMappingReady with { AvailableGlFields = GlFieldsWithout([.. missing]) };

        var errors = FilterScenarioValidator.Validate(CommonMappingScenario(card), context);
        var combined = string.Join("；", errors);

        // 缺欄位時寫「「欄位」尚未選擇來源欄」。
        Assert.Contains($"「{expectedField}」尚未選擇來源欄", combined, StringComparison.Ordinal);
        Assert.Contains(expectedField, combined, StringComparison.Ordinal);
        if (secondExpectedField is not null)
        {
            Assert.Contains(secondExpectedField, combined, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("manualRevenueEntry")]
    [InlineData("specificPreparer")]
    [InlineData("blankDescription")]
    [InlineData("preparerEqualsApprover")]
    public void Validate_CommonCardMappingPrerequisite_AllRequiredFieldsMapped_IsValid(string card)
    {
        Assert.Empty(FilterScenarioValidator.Validate(
            CommonMappingScenario(card),
            CommonMappingReady));
    }

    // 第五步遇到 GL 沒有配對的欄位時停用並寫原因，所以不論來源都要擋下並寫出欄位名稱。
    [Theory]
    [InlineData("specificPreparer", "「傳票建立人員」尚未選擇來源欄")]
    [InlineData("blankDescription", "「傳票摘要」尚未選擇來源欄")]
    public void Validate_ReusedRuleWithoutCommonSource_StillRequiresTheMappedField(string card, string expectedReason)
    {
        // 缺欄位時從可用欄位清單扣掉。
        var context = card == "specificPreparer"
            ? CommonMappingReady with { AvailableGlFields = GlFieldsWithout(JetFieldCatalog.GlCreatedBy) }
            : CommonMappingReady with { AvailableGlFields = GlFieldsWithout(JetFieldCatalog.GlDescription) };

        Assert.Equal(
            [$"第 1 組第 1 條：{expectedReason}"],
            FilterScenarioValidator.Validate(Scenario(rules: CommonMappingRule(card)), context));
    }

    public static TheoryData<FilterValidationContext, bool, bool, bool, bool, bool> AccountMappingEligibilityCases =>
        new()
        {
            { Ready, false, false, false, false, false },
            { Ready with { HasAccountMapping = true }, false, false, false, false, false },
            { Ready with { HasAccountMapping = true, HasAnyAccountCategory = true }, true, true, false, false, false },
            { Ready with { HasAccountMapping = true, HasAnyAccountCategory = true, HasRevenueCategory = true }, true, true, true, false, true },
            { Ready with { HasAccountMapping = true, HasAnyAccountCategory = true, HasCounterpartCategory = true }, true, true, false, false, false },
            { Ready with { HasAccountMapping = true, HasAnyAccountCategory = true, HasRevenueCategory = true, HasCounterpartCategory = true }, true, true, true, true, true }
        };

    [Theory]
    [MemberData(nameof(AccountMappingEligibilityCases))]
    public void Validate_AccountMappingRules_UsePerRuleContentEligibility(
        FilterValidationContext context,
        bool accountPairValid,
        bool specialPairValid,
        bool quarterEndRevenueValid,
        bool revenueWithoutCounterpartValid,
        bool manualRevenueValid)
    {
        var accountPair = new FilterConditionSpec(
            FilterJoin.And, FilterConditionType.AccountPair, null, null, [], null, null,
            PairMode: AccountPairModes.Exact)
        {
            // 用分類身分陣列表達這一組借貸分類。
            DebitCategoryIds = [AccountCategoryBuiltIns.CashId],
            CreditCategoryIds = [AccountCategoryBuiltIns.RevenueId]
        };
        var specialPair = accountPair with
        {
            Type = FilterConditionType.SpecialAccountCategoryPair,
            PairMode = SpecialAccountCategoryPairModes.DrAndCr
        };

        Assert.Equal(accountPairValid,
            FilterScenarioValidator.Validate(Scenario(rules: accountPair), context).Count == 0);
        Assert.Equal(specialPairValid,
            FilterScenarioValidator.Validate(Scenario(rules: specialPair), context).Count == 0);
        Assert.Equal(quarterEndRevenueValid,
            FilterScenarioValidator.Validate(
                Scenario(rules: CommonRule(FilterConditionType.RevenueDebitNearQuarterEnd, windowDays: 5)), context).Count == 0);
        Assert.Equal(revenueWithoutCounterpartValid,
            FilterScenarioValidator.Validate(
                Scenario(rules: CommonRule(FilterConditionType.RevenueWithoutNormalCounterpart)), context).Count == 0);
        Assert.Equal(manualRevenueValid,
            FilterScenarioValidator.Validate(
                Scenario(rules: CommonRule(FilterConditionType.ManualRevenueEntry)), context).Count == 0);
    }

    [Fact]
    public void Validate_RevenueDebitNearQuarterEnd_WithoutAccountMapping_ReturnsError()
    {
        // 季末前借記收入需要先匯入科目配對，和 accountPair 的前置檢查相同。
        var rule = CommonRule(FilterConditionType.RevenueDebitNearQuarterEnd, windowDays: 5);

        Assert.NotEmpty(FilterScenarioValidator.Validate(Scenario(rules: rule), Ready));
    }

    // 邊界檢查：季末視窗天數須介於 1 到 92（0 與 93 拒絕、1 與 92 接受、缺漏拒絕），這些案例都已匯入科目配對。
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(92, true)]
    [InlineData(93, false)]
    [InlineData(null, false)]
    public void Validate_RevenueDebitNearQuarterEnd_WindowDaysBoundaries(int? windowDays, bool expectValid)
    {
        var rule = CommonRule(FilterConditionType.RevenueDebitNearQuarterEnd, windowDays: windowDays);

        var errors = FilterScenarioValidator.Validate(
            Scenario(rules: rule), Ready with
            {
                HasAccountMapping = true,
                HasAnyAccountCategory = true,
                HasRevenueCategory = true
            });

        Assert.Equal(expectValid, errors.Count == 0);
    }

    // 收入無一般對方科目與收入之人工分錄都需要已匯入科目配對（未匯入回報錯誤，已匯入則通過）。
    [Theory]
    [InlineData("revenueWithoutNormalCounterpart", false, false)]
    [InlineData("revenueWithoutNormalCounterpart", true, true)]
    [InlineData("manualRevenueEntry", false, false)]
    [InlineData("manualRevenueEntry", true, true)]
    public void Validate_CommonRevenueConditions_RequireAccountMapping(
        string typeName, bool hasMapping, bool expectValid)
    {
        var type = typeName == "revenueWithoutNormalCounterpart"
            ? FilterConditionType.RevenueWithoutNormalCounterpart
            : FilterConditionType.ManualRevenueEntry;

        var errors = FilterScenarioValidator.Validate(
            Scenario(rules: CommonRule(type)), Ready with
            {
                HasAccountMapping = hasMapping,
                HasAnyAccountCategory = hasMapping,
                HasRevenueCategory = hasMapping,
                HasCounterpartCategory = hasMapping
            });

        Assert.Equal(expectValid, errors.Count == 0);
    }

    // 特定金額尾數樣態：涵蓋合法的多組、1 位下限、12 位上限，以及 13 位、含非數字與空清單三種拒絕的情形。
    [Theory]
    [InlineData(true, "999999", "000000")]
    [InlineData(true, "0")]
    [InlineData(true, "123456789012")]
    [InlineData(false, "1234567890123")]
    [InlineData(false, "99x")]
    [InlineData(false)]
    public void Validate_TrailingDigits_PatternRules(bool expectValid, params string[] patterns)
    {
        // 尾數樣態的邊界表用 endsWithDigits 欄位條件執行。
        var rule = JET.Application.FilterScenarioPayloadParser.Parse(System.Text.Json.JsonSerializer.SerializeToElement(new
        {
            name = "Synthetic tail", rationale = "Fixed boundary table", groups = new[] { new { conditions = new[] {
                new { type = "fieldValue", field = "amount", @operator = "endsWithDigits", value = string.Join(",", patterns), amountBasis = "absolute" }
            } } }
        }), 100);
        var errors = FilterScenarioValidator.Validate(rule, Ready);

        Assert.Equal(expectValid, errors.Count == 0);
    }

    [Fact]
    public void Validate_PreparerEqualsApprover_WithPreparerAndApproverMappings_IsValid()
    {
        // 編製與核准同一人不需要額外規則參數，但 createdBy 與 approvedBy 兩個欄位配對前置都必須齊備。
        Assert.Empty(FilterScenarioValidator.Validate(
            Scenario(rules: CommonRule(FilterConditionType.PreparerEqualsApprover)), CommonMappingReady));
    }

    /* ---- 不論 scenario.source 是什麼，名稱與動機都不強制必填 ------------- */

    private const string NameRequiredError = "情境名稱必填。";
    private const string RationaleRequiredError = "篩選動機說明必填。";

    // 組合測試來源（null 或 "common"）、名稱（空或有值）與動機（空或有值）：
    // 不論來源，名稱與動機留白都不會產生必填錯誤，儲存前會由系統依條件自動補上。
    //  source | name | rationale | 期望含名稱必填 | 期望含動機必填
    [Theory]
    [InlineData(null, "", "", false, false)]
    [InlineData(null, "情境", "", false, false)]
    [InlineData(null, "", "動機", false, false)]
    [InlineData(null, "情境", "動機", false, false)]
    [InlineData("common", "", "", false, false)]
    [InlineData("common", "情境", "", false, false)]
    [InlineData("common", "", "動機", false, false)]
    [InlineData("common", "情境", "動機", false, false)]
    [InlineData(" common ", "", "", false, false)]
    public void Validate_SourceExemptsNameAndRationale(
        string? source, string name, string rationale, bool expectNameError, bool expectRationaleError)
    {
        // 規則本身固定合法（TextRule），因此只可能出現名稱或動機錯誤，可直接核對錯誤訊息。
        var scenario = new FilterScenarioSpec(name, rationale, [new FilterGroupSpec(FilterJoin.And, [TextRule()])], source);

        var errors = FilterScenarioValidator.Validate(scenario, Ready);

        Assert.Equal(expectNameError, errors.Contains(NameRequiredError));
        Assert.Equal(expectRationaleError, errors.Contains(RationaleRequiredError));
    }

    [Fact]
    public void Validate_UnknownSource_TreatedAsAuthored_DoesNotRequireNameAndRationale()
    {
        // 「非 common 即使用者自擬」：較早的案件記的是另一個來源代碼，這一版不認得，也走這條路。
        // 自擬情境留白也不回報必填。
        var scenario = new FilterScenarioSpec(
            "  ", "  ", [new FilterGroupSpec(FilterJoin.And, [TextRule()])], Source: "adhoc");

        var errors = FilterScenarioValidator.Validate(scenario, Ready);

        Assert.DoesNotContain(NameRequiredError, errors);
        Assert.DoesNotContain(RationaleRequiredError, errors);
    }

    [Fact]
    public void Validate_CommonSource_DoesNotSuppressOtherErrors()
    {
        // 留白不回報錯誤只限名稱與動機兩項，常用篩選條件來源仍須通過其他所有驗證，這裡用未知的 field 觸發錯誤。
        var scenario = new FilterScenarioSpec(
            "", "", [new FilterGroupSpec(FilterJoin.And, [TextRule(field: "no_such_field")])], Source: "common");

        var errors = FilterScenarioValidator.Validate(scenario, Ready);

        Assert.DoesNotContain(NameRequiredError, errors);
        Assert.DoesNotContain(RationaleRequiredError, errors);
        Assert.NotEmpty(errors); // 未知 field 仍被擋下
    }
}
