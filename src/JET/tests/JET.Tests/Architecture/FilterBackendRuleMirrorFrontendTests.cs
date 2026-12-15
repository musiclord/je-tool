using System.Text.Json;
using System.Text.RegularExpressions;
using JET.Application;
using JET.AuditCore;
using JET.Domain;
using Xunit;

namespace JET.Tests.Architecture;

/// <summary>
/// 前端為了就近提示，持有幾份後端規則的副本。這裡逐份比對副本與後端的值，任何一邊改了另一邊沒跟上就失敗。
/// 規則以後端為準。本檔用正規表示式讀前端原始碼與前端測試夾具，不執行 JavaScript。所有資料都是合成值。
/// </summary>
public sealed class FilterBackendRuleMirrorFrontendTests
{
    // 刻意保留、和預設清單無關的單一字詞：卡片名稱舉的例子，以及訊息紀錄等級的名稱。
    // 每一項必須在該檔剛好出現一次，掃描前先拿掉。其他地方再出現預設字詞，就表示畫面自己留了一份清單。
    private static readonly (string File, string Text)[] KeywordExampleAllowList =
    [
        ("js/ui-core.js", "label: '特定摘要(如迴轉、調整等)'"),
        ("js/app.js", "error: '錯誤'")
    ];

    // 摘要的預設關鍵字只有後端一份，畫面照 project.load 的 suspiciousKeywordDefaults 預填，不在畫面程式另寫字詞。
    [Fact]
    public void SuspiciousKeywordDefaults_AreReadFromProjectLoad_NotListedInFrontend()
    {
        var core = ReadFrontend("js", "ui-core.js");
        Assert.DoesNotContain("SUSPICIOUS_KEYWORD_DEFAULTS", core, StringComparison.Ordinal);
        Assert.Contains("data.suspiciousKeywordDefaults", core, StringComparison.Ordinal);

        // 英文字詞前後不能接英數字，免得 PREV 這類名稱被當成 REV。中文字詞直接比對。
        var keyword = "(?:" + string.Join("|", SuspiciousKeywordDefaults.Defaults
            .OrderByDescending(static word => word.Length)
            .Select(static word => Regex.IsMatch(word, "^[A-Za-z]+$")
                ? @"(?<![A-Za-z0-9_])" + Regex.Escape(word) + @"(?![A-Za-z0-9_])"
                : Regex.Escape(word))) + ")";
        var adjacent = new Regex(
            "[\"'`]?" + keyword + "[\"'`]?" + @"\s*[,、，;；|/]\s*" + "[\"'`]?" + keyword,
            RegexOptions.CultureInvariant);

        foreach (var (file, original) in FrontendSources())
        {
            var source = original;
            foreach (var (_, text) in KeywordExampleAllowList.Where(entry => entry.File == file))
            {
                Assert.True(
                    CountOccurrences(source, text) == 1,
                    $"{file} 的允許清單項目「{text}」應剛好出現一次。");
                source = source.Replace(text, string.Empty, StringComparison.Ordinal);
            }

            foreach (var word in SuspiciousKeywordDefaults.Defaults)
            {
                foreach (var quote in new[] { "'", "\"", "`" })
                {
                    Assert.False(
                        source.Contains(quote + word + quote, StringComparison.Ordinal),
                        $"{file} 自己寫了預設關鍵字 {quote}{word}{quote}。");
                }
            }

            var listed = adjacent.Match(source);
            Assert.False(listed.Success, $"{file} 把預設關鍵字寫成清單：{listed.Value}");
        }

        foreach (var (file, _) in KeywordExampleAllowList)
        {
            Assert.Contains(file, FrontendSources().Select(static entry => entry.File));
        }
    }

    // 第四步的抽樣預設筆數與上限只有後端一份，畫面照 project.load 的 infSampling 顯示。
    [Fact]
    public void InfSampleSizeDefaults_AreReadFromProjectLoad_NotWrittenInFrontend()
    {
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        var defaultSize = InfSampling.DefaultSampleSize.ToString(invariant);
        var validate = ReadFrontend("js", "steps", "validate-step.js");
        Assert.DoesNotMatch(new Regex(@"(?<![\d.,])" + defaultSize + @"(?![\d.])", RegexOptions.CultureInvariant), validate);

        // 「預設 59 筆」「59 筆」這類句子裡，數字和「筆」之間、「預設」和數字之間可以有空白，但數字前後不能接數字、小數點、逗號或底線。
        var defaultSentence = new Regex(
            @"(?<![\d.,_])" + defaultSize + @"\s*筆|預設\s*" + defaultSize + @"(?![\d.,_])",
            RegexOptions.CultureInvariant);
        var maximumForms = new[]
        {
            InfSampling.MaximumSampleSize.ToString(invariant),
            InfSampling.MaximumSampleSize.ToString("N0", invariant),
            InfSampling.MaximumSampleSize.ToString("N0", invariant).Replace(",", "_", StringComparison.Ordinal)
        };
        foreach (var (file, source) in FrontendSources())
        {
            var sentence = defaultSentence.Match(source);
            Assert.False(sentence.Success, $"{file} 自己寫了抽樣預設筆數：{sentence.Value}");
            foreach (var maximum in maximumForms)
            {
                Assert.False(
                    source.Contains(maximum, StringComparison.Ordinal),
                    $"{file} 自己寫了抽樣筆數上限 {maximum}。");
            }
        }

        Assert.Contains("data.infSampling", ReadFrontend("js", "ui-core.js"), StringComparison.Ordinal);
    }

    // 前端測試夾具 LOADED_RULE_DEFAULTS 代替 project.load 把預設值放進畫面。第五步比較規則另由開案契約測試逐項核對。
    [Fact]
    public void LoadedRuleDefaultsFixture_MatchesBackendDefaults()
    {
        var path = Path.Combine(SolutionRoot(), "tests", "frontend", "support", "frontend-fixtures.cjs");
        Assert.True(File.Exists(path), $"找不到前端測試夾具：{path}");
        var block = Regex.Match(
            File.ReadAllText(path),
            @"^const LOADED_RULE_DEFAULTS = \{(?<body>.*?)\n\};",
            RegexOptions.Singleline | RegexOptions.Multiline | RegexOptions.CultureInvariant);
        Assert.True(block.Success, "frontend-fixtures.cjs 內找不到 LOADED_RULE_DEFAULTS。");
        var body = block.Groups["body"].Value;

        Assert.Equal(
            ["infSampling", "suspiciousKeywordDefaults", "fieldValueOptions"],
            Regex.Matches(body, @"^  (?<key>\w+):", RegexOptions.Multiline | RegexOptions.CultureInvariant)
                .Select(static match => match.Groups["key"].Value));

        Assert.Contains("fieldValueOptions: require('../../JET.Tests/Fixtures/field-value-options.json')", body, StringComparison.Ordinal);

        var sampling = Regex.Match(
            body,
            @"infSampling:\s*\{\s*defaultSampleSize:\s*(?<default>\d+),\s*maximumSampleSize:\s*(?<maximum>\d+)\s*\}",
            RegexOptions.CultureInvariant);
        Assert.True(sampling.Success, "LOADED_RULE_DEFAULTS 的 infSampling 不是預期的寫法。");
        Assert.Equal(InfSampling.DefaultSampleSize, int.Parse(sampling.Groups["default"].Value, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(InfSampling.MaximumSampleSize, int.Parse(sampling.Groups["maximum"].Value, System.Globalization.CultureInfo.InvariantCulture));

        var keywords = Regex.Match(body, @"suspiciousKeywordDefaults:\s*\[(?<items>[^\]]*)\]", RegexOptions.CultureInvariant);
        Assert.True(keywords.Success, "LOADED_RULE_DEFAULTS 的 suspiciousKeywordDefaults 不是預期的寫法。");
        var items = keywords.Groups["items"].Value;
        Assert.Matches(new Regex(@"^(\s*'[^']*'\s*,)*\s*'[^']*'\s*$", RegexOptions.CultureInvariant), items);
        Assert.Equal(
            SuspiciousKeywordDefaults.Defaults,
            Regex.Matches(items, @"'(?<value>[^']*)'").Select(static match => match.Groups["value"].Value));
    }

    private static int CountOccurrences(string source, string text)
    {
        var count = 0;
        for (var index = source.IndexOf(text, StringComparison.Ordinal); index >= 0;
             index = source.IndexOf(text, index + text.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    [Fact]
    public void TypedSetMaxValues_MatchesBackendTypedInLimit()
    {
        var core = ReadFrontend("js", "ui-core.js");

        Assert.Equal(FilterScenarioLimits.MaxTypedInValuesPerRule, ReadIntVar(core, "TYPED_SET_MAX_VALUES"));
        Assert.Contains("TYPED_SET_MAX_VALUES: TYPED_SET_MAX_VALUES", core, StringComparison.Ordinal);
    }

    // 尾數比對每組的位數與尾數連續 0 的位數，上限都是後端同一個常數，
    // 前端兩處都引用 Ui.TAIL_DIGITS_MAX，不直接寫數字。
    [Fact]
    public void TailDigitsMax_MatchesBackendTrailingZeroLimit()
    {
        var core = ReadFrontend("js", "ui-core.js");
        var values = ReadFrontend("js", "filter-values.js");
        var filter = ProductSources.FilterStepFrontend();

        Assert.Equal(TrailingZeroThreshold.MaxCustomDigits, ReadIntVar(core, "TAIL_DIGITS_MAX"));
        Assert.Contains("TAIL_DIGITS_MAX: TAIL_DIGITS_MAX", core, StringComparison.Ordinal);
        Assert.Contains("item.length > Ui.TAIL_DIGITS_MAX", values, StringComparison.Ordinal);
        Assert.Contains("' 組純數字，每組 1 到 ' + Ui.TAIL_DIGITS_MAX + ' 位'", values, StringComparison.Ordinal);
        Assert.DoesNotContain("{1," + TrailingZeroThreshold.MaxCustomDigits + "}", values, StringComparison.Ordinal);
        Assert.DoesNotContain("max=\"" + TrailingZeroThreshold.MaxCustomDigits + "\"", filter, StringComparison.Ordinal);
    }

    // 第五步的檢查句寫出欄位目前的設定，不用「型別」這個詞。後端的名稱要和第三步下拉選單的選項文字相同。
    [Theory]
    [InlineData(RdeFieldValueTypeNames.Text)]
    [InlineData(RdeFieldValueTypeNames.Date)]
    [InlineData(RdeFieldValueTypeNames.Amount)]
    public void RdeValueTypeDisplayName_MatchesTheMappingDropdown(string valueType)
    {
        var core = ReadFrontend("js", "ui-core.js");

        Assert.Contains(
            "{ value: '" + valueType + "', label: '" + RdeFieldValueTypeNames.DisplayName(valueType) + "' }",
            core,
            StringComparison.Ordinal);
    }

    [Fact]
    public void FilterValues_UsesSharedListLimitInsteadOfHardcodedNumbers()
    {
        var values = ReadFrontend("js", "filter-values.js");

        // fieldValue 的 in、notIn 與文字包含比對，後端都以 MaxTypedInValuesPerRule 驗證，
        // 所以本檔的值清單上限必須引用 Ui.TYPED_SET_MAX_VALUES，不能寫死數字。
        Assert.DoesNotMatch(
            new Regex(@"\b" + FilterScenarioLimits.MaxTypedInValuesPerRule + @"\b", RegexOptions.CultureInvariant),
            values);
        Assert.DoesNotContain("TEXT_SET_MAX_VALUES", values, StringComparison.Ordinal);

        Assert.Contains("'最多 ' + Ui.TYPED_SET_MAX_VALUES + ' 個不同值'", values, StringComparison.Ordinal);
        // 加入日期前先擋下已滿的清單，引用同一個上限。
        // 100 筆與重複日期由 frontend-shared-controls.test.cjs 操作驗證。
        Assert.Contains("!duplicate && selected.length >= Ui.TYPED_SET_MAX_VALUES", values, StringComparison.Ordinal);
        Assert.Contains("'最多選取 ' + Ui.TYPED_SET_MAX_VALUES + ' 個不同日期，請先移除不需要的日期。'", values, StringComparison.Ordinal);
        // 計算 wire() 實際送出的相異字串，不另外用轉成大寫的集合計算。
        // Node 的行為測試也固定了 100 與 101 個大小寫混合值送出的筆數，這裡則把原始碼和上限綁在一起。
        var problem = ExtractFunctionBody(values, "problem(rule, state)");
        Assert.Contains("var value = wire(rule, state), mode = carrier(rule.operator, selected.type);", problem, StringComparison.Ordinal);
        Assert.Contains("var inputs = mode === 'set' ? value.values", problem, StringComparison.Ordinal);
        // 尾數與一般清單共用超限的提示，計數仍用 wire 送出的值。
        Assert.Contains("count > Ui.TYPED_SET_MAX_VALUES", problem, StringComparison.Ordinal);
        Assert.DoesNotContain("toUpperCase", problem, StringComparison.Ordinal);
        Assert.Contains("'請填 1 到 ' + Ui.TYPED_SET_MAX_VALUES + ' 個值'", values, StringComparison.Ordinal);
    }

    [Fact]
    public void SavedScenarioLimit_IsOneBackendConstantMirroredByTheFrontend()
    {
        var core = ReadFrontend("js", "ui-core.js");
        var filter = ProductSources.FilterStepFrontend();

        Assert.Equal(FilterScenarioLimits.MaxSavedScenarios, ReadIntVar(core, "FILTER_MAX_SAVED_SCENARIOS"));
        Assert.Contains("FILTER_MAX_SAVED_SCENARIOS: FILTER_MAX_SAVED_SCENARIOS", core, StringComparison.Ordinal);
        Assert.Contains("scenarios.length > Ui.FILTER_MAX_SAVED_SCENARIOS", filter, StringComparison.Ordinal);
        // 前端輸入框的情境名稱上限和後端相同，都是 400 字。
        Assert.Equal(FilterScenarioLimits.MaxNameLength, ReadIntVar(core, "FILTER_MAX_SCENARIO_NAME_LENGTH"));
        Assert.Contains("FILTER_MAX_SCENARIO_NAME_LENGTH: FILTER_MAX_SCENARIO_NAME_LENGTH", core, StringComparison.Ordinal);
        Assert.Contains("data-bind=\"scenario-name\" maxlength=\"' + Ui.FILTER_MAX_SCENARIO_NAME_LENGTH + '\"", filter, StringComparison.Ordinal);
        // 用語以「已儲存」為準，前後端訊息都寫「儲存」。
        Assert.Contains(
            "'最多可儲存 ' + Ui.FILTER_MAX_SAVED_SCENARIOS + ' 個篩選情境，請先移除不需要的情境。'",
            filter,
            StringComparison.Ordinal);
        Assert.DoesNotMatch(new Regex(@"scenarios\.length\s*>\s*\d", RegexOptions.CultureInvariant), filter);

        // 後端 filter.commit 的 handler 與 AuditCore 的規劃都引用同一個常數，沒有各自寫數字。
        var handler = ReadSource("Application", "Handlers", "FilterHandlers.cs");
        var program = ReadSource("AuditCore", "JetAuditProgram.Filter.cs");
        Assert.Contains("MaxScenarios = FilterScenarioLimits.MaxSavedScenarios;", handler, StringComparison.Ordinal);
        Assert.Contains("MaxFilterScenarios = FilterScenarioLimits.MaxSavedScenarios;", program, StringComparison.Ordinal);
    }

    /// <summary>
    /// 第五步各入口的停用原因讀 ui-core.js 的規則需求表，這張表逐項鏡像後端
    /// <see cref="JetRuleRequirements"/>，順序也相同，因為原因依表列的順序寫。預篩選比對每一個可篩選的鍵。條件型別比對每一種型別，
    /// 需要條件自己所選 GL 欄位的型別另列一份清單。GL 語意欄位的清單比對欄位目錄。
    /// </summary>
    [Fact]
    public void RulePrerequisiteTables_MirrorTheBackendRequirementTable()
    {
        var core = ReadFrontend("js", "ui-core.js");

        var prescreen = ReadPrescreenRuleTable(core);
        Assert.Equal(
            PrescreenRuleKeys.FilterableKeys.Order(StringComparer.Ordinal),
            prescreen.Keys.Order(StringComparer.Ordinal));
        foreach (var key in PrescreenRuleKeys.FilterableKeys)
        {
            Assert.Equal(Wire(JetRuleRequirements.PrescreenRules[key]), prescreen[key]);
        }

        var types = ReadPrerequisiteTable(core, "FILTER_RULE_PREREQUISITES");
        var fieldTypes = ReadStringArray(core, "FILTER_FIELD_RULE_TYPES");
        Assert.Empty(types.Keys.Concat(fieldTypes).Except(FilterConditionLabels.RuleTypes.Keys, StringComparer.Ordinal));
        foreach (var type in FilterConditionLabels.RuleTypes.Keys.Where(type => type != "prescreen"))
        {
            var withoutField = Wire(BackendPrerequisites(new() { ["type"] = type }));
            var withField = Wire(BackendPrerequisites(new() { ["type"] = type, ["field"] = JetFieldCatalog.GlCreatedBy }));
            if (fieldTypes.Contains(type, StringComparer.Ordinal))
            {
                Assert.False(types.ContainsKey(type), type + " 由條件自己選的欄位決定，不另列需求");
                Assert.Empty(withoutField);
                Assert.Equal(["gl:" + JetFieldCatalog.GlCreatedBy], withField);
            }
            else
            {
                Assert.True(withoutField.SequenceEqual(withField), type + " 的需求和條件選的欄位無關");
                Assert.Equal(withoutField, types.TryGetValue(type, out var frontend) ? frontend : []);
            }
        }

        // 欄位值比較用攸關資料元素欄位時不要求 GL 欄位，前端同樣跳過帶 fieldId 的條件。
        Assert.Empty(BackendPrerequisites(new() { ["type"] = "fieldValue", ["fieldId"] = "rde.synthetic", ["operator"] = "isBlank" }));
        Assert.Equal(
            JetFieldCatalog.GlFields.Select(field => field.SemanticIdentity),
            ReadStringArray(core, "GL_SEMANTIC_FIELDS"));
    }

    /// <summary>
    /// 停用時的文字由後端第五步畫面用的原因句 <see cref="JetRuleRequirements.ScreenReason"/> 決定，前端不另造句。
    /// 不帶分類名稱的句子逐項逐字出現在前端。帶分類名稱的句子用合成名稱算出後端的句子，名稱前後的文字也逐字出現在前端。
    /// GL 欄位的句子只寫缺什麼，前端接上的下一步逐字照後端 <see cref="JetRuleRequirements.ScreenGlFieldNextStep"/>。
    /// 欄位名稱和欄位配對的名稱相同。
    /// </summary>
    [Fact]
    public void RulePrerequisiteReasons_AreTheBackendSentences()
    {
        var core = ReadFrontend("js", "ui-core.js");
        var reasons = ExtractFunctionBody(core, "rulePrerequisiteReason(state, prerequisite)");
        var labelled = new[] { JetRulePrerequisiteKind.RevenueCategory, JetRulePrerequisiteKind.CounterpartCategory };
        foreach (var kind in Enum.GetValues<JetRulePrerequisiteKind>()
                     .Where(kind => kind != JetRulePrerequisiteKind.GlField && !labelled.Contains(kind)))
        {
            Assert.Contains(
                "'" + JetRuleRequirements.ScreenReason(new JetRulePrerequisite(kind), AccountCategoryLabels.BuiltIn) + "'",
                reasons,
                StringComparison.Ordinal);
        }

        // 前端和後端同一句，分類名稱取第四步分類設定裡目前的名稱。
        Assert.Contains("function label(role) { return accountCategoryLabel(state, 'builtin.' + role); }", reasons, StringComparison.Ordinal);

        char[] sentinels = ['\u0001', '\u0002', '\u0003', '\u0004'];
        var labels = new AccountCategoryLabels("\u0001", "\u0002", "\u0003", "\u0004");
        foreach (var kind in labelled)
        {
            foreach (var piece in JetRuleRequirements.ScreenReason(new JetRulePrerequisite(kind), labels)
                         .Split(sentinels, StringSplitOptions.RemoveEmptyEntries))
            {
                Assert.Contains("'" + piece + "'", reasons, StringComparison.Ordinal);
            }
        }

        var unmapped = ReadStringVar(core, "GL_FIELD_UNMAPPED");
        Assert.Equal(JetRuleRequirements.ScreenGlFieldNextStep, ReadStringVar(core, "GL_FIELD_NEXT_STEP"));
        foreach (var field in JetFieldCatalog.GlFields)
        {
            var label = JetFieldCatalog.GlSemanticFieldMappingLabel(field.SemanticIdentity);
            Assert.Contains("{ key: '" + field.SemanticIdentity + "', label: '" + label + "'", core, StringComparison.Ordinal);
            var prerequisite = new JetRulePrerequisite(JetRulePrerequisiteKind.GlField, field.SemanticIdentity);
            Assert.Equal("「" + label + "」" + unmapped, JetRuleRequirements.ScreenReason(prerequisite, AccountCategoryLabels.BuiltIn));
            // 第四步存下的句子寫進報告，照舊用步驟編號指出到哪裡補，和畫面的下一步不同。
            var reason = JetRuleRequirements.Reason(prerequisite, AccountCategoryLabels.BuiltIn);
            Assert.Equal("「" + label + "」" + unmapped, reason);
            Assert.Equal(reason + "，請回第三步欄位配對補上。", JetRuleRequirements.PrescreenSentence(prerequisite, AccountCategoryLabels.BuiltIn));
        }
    }

    /// <summary>
    /// 第五步依 ui-core.js 的規則需求表與 rulePrerequisiteMet 停用條件，結果以後端驗證器為準。逐一把每個條件型別交給
    /// 後端驗證器，在每一種科目配對狀態下比對「前端可用」與「後端不因科目配對擋下」是否一致。
    /// 前端可用由需求表算。
    /// </summary>
    [Fact]
    public void AccountMappingRequirements_AgreeWithBackendValidatorForEveryRuleType()
    {
        var core = ReadFrontend("js", "ui-core.js");
        AssertFrontendPrerequisiteExpression(core);
        var types = ReadPrerequisiteTable(core, "FILTER_RULE_PREREQUISITES");

        var mismatches = new List<string>();
        foreach (var type in FilterConditionLabels.RuleTypes.Keys)
        {
            var prerequisites = types.TryGetValue(type, out var listed) ? listed : [];
            var rule = new Dictionary<string, object?> { ["type"] = type };
            foreach (var facts in MappingFactStates)
            {
                var frontendAvailable = FrontendMet(prerequisites, facts);
                var backendBlocks = BackendBlocksBecauseOfMapping(rule, facts);
                if (frontendAvailable == backendBlocks)
                {
                    mismatches.Add($"{type}（前端需求：{(prerequisites.Length == 0 ? "無" : string.Join("、", prerequisites))}；"
                        + $"科目配對狀態：{facts}；前端{(frontendAvailable ? "可用" : "停用")}，後端{(backendBlocks ? "擋下" : "放行")}）");
                }
            }
        }

        Assert.True(mismatches.Count == 0, "前後端科目配對需求不一致：\n" + string.Join("\n", mismatches));
    }

    /// <summary>
    /// 需求表上要科目分類的型別，在表上列的分類剛好都有時，一條完整合成規則要能通過後端驗證。
    /// 最低需求由需求表上的分類算。
    /// </summary>
    [Theory]
    [InlineData("accountSide")]
    [InlineData("accountPair")]
    [InlineData("specialAccountCategoryPair")]
    [InlineData("revenueDebitNearQuarterEnd")]
    [InlineData("revenueWithoutNormalCounterpart")]
    [InlineData("manualRevenueEntry")]
    public void RequiredAccountMappingFacts_AreSufficientForTheBackend(string type)
    {
        var table = ReadPrerequisiteTable(ReadFrontend("js", "ui-core.js"), "FILTER_RULE_PREREQUISITES");
        var prerequisites = table.TryGetValue(type, out var listed) ? listed : [];
        var revenue = prerequisites.Contains("revenueCategory");
        var counterpart = prerequisites.Contains("counterpartCategory");
        Assert.True(revenue || counterpart || prerequisites.Contains("anyAccountCategory"), type + " 在需求表上要科目分類");

        // 有收入或對方分類時，一定也有任一分類。
        var minimal = new MappingFacts(true, true, revenue, counterpart);
        Assert.True(FrontendMet(prerequisites, minimal));
        Assert.Empty(Validate(ValidSample(type), minimal));
    }

    /// <summary>
    /// 預篩選鍵的科目配對需求：前端依同一張需求表停用，每個鍵在每一種科目配對狀態下和後端驗證器比對。
    /// </summary>
    [Fact]
    public void PrescreenKeyAccountMappingRequirements_AgreeWithBackendValidator()
    {
        var core = ReadFrontend("js", "ui-core.js");
        AssertFrontendPrerequisiteExpression(core);
        AssertFrontendPrescreenEligibilityExpression(ProductSources.FilterStepFrontend());
        var table = ReadPrescreenRuleTable(core);

        var mismatches = new List<string>();
        foreach (var key in PrescreenRuleKeys.FilterableKeys)
        {
            var prerequisites = table.TryGetValue(key, out var listed) ? listed : [];
            var rule = new Dictionary<string, object?> { ["type"] = "prescreen", ["prescreenKey"] = key };
            foreach (var facts in MappingFactStates)
            {
                // 這裡比對實際的前端函式，不只比對 metadata 旗標：只比對旗標會漏掉需要兩個摘要旗標的條件。
                // 每個 snapshot 與每個鍵都核對。
                if (FrontendMet(prerequisites, facts) == BackendBlocksBecauseOfMapping(rule, facts))
                {
                    mismatches.Add($"{key}（科目配對狀態：{facts}）");
                }
            }
        }

        Assert.True(mismatches.Count == 0, "預篩選鍵的科目配對需求不一致：\n" + string.Join("\n", mismatches));
    }

    /// <summary>
    /// 預篩選鍵與條件型別需要的 GL 欄位：前端需求表和後端驗證器一致。每個鍵、每個型別都逐一拿掉一個 GL 欄位，
    /// 看後端是否因此擋下。條件自己選欄位的型別，每個 GL 欄位各比對一次。
    /// 第五步不能用任何 GL 沒有配對的欄位，否則按下後一預覽就被後端擋下，
    /// 所以這裡核對每個 GL 欄位，條件型別也一起核對。
    /// </summary>
    [Fact]
    public void GlFieldRequirements_AgreeWithBackendValidator()
    {
        var core = ReadFrontend("js", "ui-core.js");
        AssertFrontendPrerequisiteExpression(core);
        AssertFrontendPrescreenEligibilityExpression(ProductSources.FilterStepFrontend());
        var prescreen = ReadPrescreenRuleTable(core);
        var types = ReadPrerequisiteTable(core, "FILTER_RULE_PREREQUISITES");
        var fieldTypes = ReadStringArray(core, "FILTER_FIELD_RULE_TYPES");
        var allFields = JetFieldCatalog.GlFields.Select(field => field.SemanticIdentity).ToArray();

        var samples = new List<(string Name, Dictionary<string, object?> Rule, string[] Frontend)>();
        foreach (var key in PrescreenRuleKeys.FilterableKeys)
        {
            samples.Add((key, new Dictionary<string, object?> { ["type"] = "prescreen", ["prescreenKey"] = key },
                prescreen.TryGetValue(key, out var listed) ? listed : []));
        }

        foreach (var type in FilterConditionLabels.RuleTypes.Keys.Where(type => type != "prescreen"))
        {
            if (!fieldTypes.Contains(type, StringComparer.Ordinal))
            {
                samples.Add((type, new Dictionary<string, object?> { ["type"] = type }, types.TryGetValue(type, out var listed) ? listed : []));
                continue;
            }

            // 前端 filterConditionPrerequisites：這幾種型別需要的是條件自己選的 GL 欄位。
            foreach (var field in allFields)
            {
                samples.Add((type + "（" + field + "）", new Dictionary<string, object?> { ["type"] = type, ["field"] = field }, ["gl:" + field]));
            }
        }

        var mismatches = new List<string>();
        foreach (var (name, rule, frontend) in samples)
        {
            var withEveryField = Validate(rule, FullFacts, allFields);
            var backend = allFields
                .Where(field => Validate(rule, FullFacts, allFields.Where(other => other != field).ToArray())
                    .Except(withEveryField, StringComparer.Ordinal).Any())
                .Select(field => "gl:" + field)
                .ToArray();
            var frontendFields = frontend.Where(prerequisite => prerequisite.StartsWith("gl:", StringComparison.Ordinal)).ToArray();
            if (!backend.Order(StringComparer.Ordinal).SequenceEqual(frontendFields.Order(StringComparer.Ordinal), StringComparer.Ordinal))
            {
                mismatches.Add($"{name}（前端：{string.Join("、", frontendFields)}；後端：{string.Join("、", backend)}）");
            }
        }

        Assert.True(mismatches.Count == 0, "前後端 GL 欄位需求不一致：\n" + string.Join("\n", mismatches));
    }

    // 核對 ui-core.js 裡 rulePrerequisiteMet 的原文，FrontendMet 是它對科目配對的 C# 對應。第五步各入口都經過 ruleRequirementNote，
    // 它依需求表與這個判斷查每條條件。
    private static void AssertFrontendPrerequisiteExpression(string core)
    {
        var met = ExtractFunctionBody(core, "rulePrerequisiteMet(state, prerequisite)");
        Assert.Contains("var imp = (state && state.importState) || {}, mapping = imp.accountMapping;", met, StringComparison.Ordinal);
        Assert.Contains("if (prerequisite.indexOf('gl:') === 0) { return glFieldAvailable(state, prerequisite.slice(3)); }", met, StringComparison.Ordinal);
        Assert.Contains("case 'accountMapping': return !!mapping;", met, StringComparison.Ordinal);
        Assert.Contains("case 'anyAccountCategory': return !!(mapping && mapping.hasAnyCategory);", met, StringComparison.Ordinal);
        Assert.Contains("case 'revenueCategory': return !!(mapping && mapping.hasRevenue);", met, StringComparison.Ordinal);
        Assert.Contains("case 'counterpartCategory': return !!(mapping && mapping.hasCounterpart);", met, StringComparison.Ordinal);
        // 每一種前置條件都有自己的判斷：後端新增種類時這裡失敗，前端不會把它當成已成立。
        Assert.Equal(
            Enum.GetValues<JetRulePrerequisiteKind>()
                .Where(kind => kind != JetRulePrerequisiteKind.GlField)
                .SelectMany(kind => Wire([new JetRulePrerequisite(kind)]))
                .Order(StringComparer.Ordinal),
            Regex.Matches(met, @"case '(?<kind>\w+)':").Select(match => match.Groups["kind"].Value).Order(StringComparer.Ordinal));

        var note = ExtractFunctionBody(core, "ruleRequirementNote(state, rules, ownOnly)");
        Assert.Contains("filterConditionPrerequisites(rule).forEach(function (prerequisite) {", note, StringComparison.Ordinal);
        Assert.Contains("rulePrerequisiteMet(state, prerequisite)", note, StringComparison.Ordinal);
    }

    // 預篩選分頁與預篩選條件卡都依 prescreenRequirementNote 停用。它把認得的鍵都交給同一張需求表，沒有替個別的鍵寫特例。
    // 句子和分類名稱的來源由 RulePrerequisiteReasons_AreTheBackendSentences 核對，認不得的鍵由 RetiredPrescreenNotes_AreTheBackendSentences 核對。
    private static void AssertFrontendPrescreenEligibilityExpression(string filter)
    {
        var available = ExtractFunctionBody(filter, "availablePrescreenKeys()");
        Assert.Contains("return !prescreenRequirementNote(o.value);", available, StringComparison.Ordinal);
        var note = ExtractFunctionBody(filter, "prescreenRequirementNote(key)");
        Assert.Contains("if (known) { return requirementNote([{ type: 'prescreen', prescreenKey: key }]); }", note, StringComparison.Ordinal);
        Assert.Contains(
            "return Ui.ruleRequirementNote(Store.getState(), rules);",
            ExtractFunctionBody(filter, "requirementNote(rules)"),
            StringComparison.Ordinal);
        // A newly introduced special-case key cannot silently evade the complete matrix above.
        Assert.DoesNotContain("key === '", note, StringComparison.Ordinal);
    }

    /// <summary>
    /// 第五步條件列就近寫出的三句原因，照抄後端的句子：金額欄選「空白」、內容損毀的條件，以及已停用的條件類型。
    /// 已停用類型那一句在後端寫在解析程式裡，所以讀那個檔的原始碼比對。
    /// </summary>
    [Fact]
    public void ConditionProblemSentences_AreTheBackendSentences()
    {
        var values = ReadFrontend("js", "filter-values.js");
        var problem = ExtractFunctionBody(values, "problem(rule, state)");
        Assert.Contains("rule.field === 'amount' ? '" + FieldValueConditions.NeverBlankReason(JetFieldCatalog.GlAmount) + "'", problem, StringComparison.Ordinal);
        // 內容損毀的那一句前端只在 ui-core.js 寫一份，欄位值條件與預篩選條件都引用它。
        Assert.Equal(FilterScenarioCorruption.RuleMessage, ReadStringVar(ReadFrontend("js", "ui-core.js"), "CORRUPT_CONDITION_NOTE"));
        Assert.Contains("return Ui.CORRUPT_CONDITION_NOTE;", problem, StringComparison.Ordinal);

        var retired = ReadStringVar(ReadFrontend("js", "steps", "filter-step-sources.js"), "RETIRED_TYPE_NOTE");
        var parser = ReadSource("Application", "Support", "FilterScenarioPayloadParser.cs");
        Assert.Contains("_ => throw Positioned(label, \"" + retired + "\")", parser, StringComparison.Ordinal);
    }

    /// <summary>
    /// 預篩選條件用到認不得的鍵時，前端照後端分兩種：已停用的鍵寫後端那一句停用說明，其他鍵寫內容有誤的那一句。
    /// 已停用的鍵與句子只在後端 <see cref="FilterScenarioValidator.RetiredPrescreenNotes"/> 定義，前端的副本逐項對照。
    /// </summary>
    [Fact]
    public void RetiredPrescreenNotes_AreTheBackendSentences()
    {
        var sources = ReadFrontend("js", "steps", "filter-step-sources.js");
        var block = Regex.Match(
            sources,
            @"var\s+RETIRED_PRESCREEN_NOTES\s*=\s*\{(?<body>[^}]*)\};",
            RegexOptions.CultureInvariant);
        Assert.True(block.Success, "filter-step-sources.js 內找不到 RETIRED_PRESCREEN_NOTES。");
        var frontend = Regex.Matches(block.Groups["body"].Value, @"(?<key>\w+):\s*'(?<note>[^']*)'", RegexOptions.CultureInvariant)
            .Select(match => (match.Groups["key"].Value, match.Groups["note"].Value))
            .OrderBy(pair => pair.Item1, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            FilterScenarioValidator.RetiredPrescreenNotes
                .Select(pair => (pair.Key, pair.Value))
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .ToArray(),
            frontend);
        Assert.NotEmpty(frontend);
        // 已停用的鍵不能同時是第五步可以用的鍵。
        Assert.Empty(FilterScenarioValidator.RetiredPrescreenNotes.Keys.Intersect(PrescreenRuleKeys.FilterableKeys, StringComparer.Ordinal));

        // 其他認不得的鍵寫內容有誤，用 ui-core.js 的同一個常數，由 ConditionProblemSentences_AreTheBackendSentences 核對句子。
        var note = ExtractFunctionBody(sources, "prescreenRequirementNote(key)");
        Assert.Contains(
            "return Object.prototype.hasOwnProperty.call(RETIRED_PRESCREEN_NOTES, key) ? RETIRED_PRESCREEN_NOTES[key] : Ui.CORRUPT_CONDITION_NOTE;",
            note,
            StringComparison.Ordinal);
    }

    // 這幾種金額比較方式選絕對值或含正負號，篩出的分錄相同，所以查詢不套用金額比較基準，讀回也不寫。
    // 後端定義、第五步畫面的副本、條件讀回與查詢四處都要是同一組。固定答案是手寫的八種。
    [Fact]
    public void SignIgnoringOperators_FrontendCopyReadbackAndQuery_MatchTheBackendDefinition()
    {
        string[] expected =
        [
            "containsDigits", "endsWithDigits", "endsWithZeros", "isBlank",
            "isNotBlank", "notContainsDigits", "notEndsWithDigits", "notEndsWithZeros"
        ];
        var amountOperators = FieldValueConditions.Operators("amount");
        Assert.All(expected, op => Assert.Contains(op, amountOperators));
        Assert.Equal(expected,
            FieldValueConditions.Labels.Keys.Where(FieldValueConditions.IgnoresSign).Order(StringComparer.Ordinal).ToArray());

        var values = ReadFrontend("js", "filter-values.js");
        Assert.Contains("SIGN_IGNORING_OPERATORS.indexOf(op) >= 0",
            ExtractFunctionBody(values, "ignoresSign(op)"), StringComparison.Ordinal);
        Assert.Equal(expected, ReadStringArray(values, "SIGN_IGNORING_OPERATORS").Order(StringComparer.Ordinal).ToArray());

        const string fieldId = "rde.b7000000000000000000000000000003";
        var rdeLabels = new Dictionary<string, string> { [fieldId] = "合成金額" };
        var dialect = global::JET.Infrastructure.SqliteDialect.Instance;
        var predicates = new GlRulePredicates(dialect, GlPopulationScopeSql.Predicate);
        var context = new FilterConditionContext(100, null, "2025-01-01", "2025-12-31")
        {
            RdeFields = [new GlRdeFieldMetadata(fieldId, "Synthetic", "合成金額", "amount")]
        };
        foreach (var op in amountOperators)
        {
            var ignores = FieldValueConditions.IgnoresSign(op);
            var operand = SignTestOperand(op);
            Assert.True(!ignores == Readback("signed").Contains("含正負號", StringComparison.Ordinal), op + " 含正負號的讀回");
            Assert.True(!ignores == Readback("absolute").Contains("絕對值", StringComparison.Ordinal), op + " 絕對值的讀回");
            Assert.True(ignores == (Query("signed") == Query("absolute")), op + " 的查詢");

            string Readback(string basis)
            {
                var condition = new Dictionary<string, object?>
                {
                    ["type"] = "fieldValue", ["fieldId"] = fieldId, ["operator"] = op, ["amountBasis"] = basis
                };
                if (operand.Value is not null) condition["value"] = operand.Value;
                if (operand.From is not null) condition["from"] = operand.From;
                if (operand.To is not null) condition["to"] = operand.To;
                if (operand.Values is not null) condition["values"] = operand.Values;
                using var scenario = JsonDocument.Parse(JsonSerializer.Serialize(
                    new { groups = new[] { new { conditions = new[] { condition } } } }));
                return FilterConditionRenderer.Render(scenario.RootElement, null, rdeLabels);
            }

            string Query(string basis)
            {
                var rule = new FilterConditionSpec(FilterJoin.And, FilterConditionType.FieldValue, null, null, [], null, null)
                {
                    FieldId = fieldId, TypedOperator = op, AmountBasis = basis,
                    TypedValue = operand.Value, TypedFrom = operand.From, TypedTo = operand.To, TypedValues = operand.Values
                };
                return predicates.FieldValue(new FilterSqlParameterPlanBuilder(dialect), rule, context, "");
            }
        }
    }

    // 每一種金額比較方式各給一個合法的值。尾數連續多個 0 的值是 0 的個數，空白與非空白不帶值。
    private static (string? Value, string? From, string? To, string[]? Values) SignTestOperand(string op) => op switch
    {
        "between" or "notBetween" => (null, "1", "10", null),
        "in" or "notIn" => (null, null, null, ["10"]),
        "endsWithZeros" or "notEndsWithZeros" => ("1", null, null, null),
        "isBlank" or "isNotBlank" => (null, null, null, null),
        _ => ("10", null, null, null)
    };

    private static string ExtractFunctionBody(string source, string signature)
    {
        var start = source.IndexOf("function " + signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"前端找不到 function {signature}。");
        var end = source.IndexOf("\n  function ", start + 1, StringComparison.Ordinal);
        Assert.True(end > start, $"前端找不到 function {signature} 的結尾。");
        return source[start..end];
    }

    private sealed record MappingFacts(bool Imported, bool HasAnyCategory, bool HasRevenue, bool HasCounterpart)
    {
        public override string ToString() => Imported
            ? $"已匯入，任一分類={HasAnyCategory}，Revenue={HasRevenue}，一般對方分類={HasCounterpart}"
            : "未匯入";
    }

    // 可能出現的科目配對狀態：未匯入，或已匯入且各分類有無的組合（有 Revenue 或對方分類必然有任一分類）。
    private static readonly MappingFacts[] MappingFactStates =
    [
        new(false, false, false, false),
        new(true, false, false, false),
        new(true, true, false, false),
        new(true, true, true, false),
        new(true, true, false, true),
        new(true, true, true, true)
    ];

    private static readonly MappingFacts FullFacts = new(true, true, true, true);

    // rulePrerequisiteMet 對科目配對的判斷在 C# 端的對應，原文由 AssertFrontendPrerequisiteExpression 鎖住。其他前置條件在
    // Validate 裡都成立：有準備日、有授權編製人員清單、不帶可用欄位清單，第五步也不檢查假日檔。
    private static bool FrontendMet(IEnumerable<string> prerequisites, MappingFacts facts) => prerequisites.All(prerequisite => prerequisite switch
    {
        "accountMapping" => facts.Imported,
        "anyAccountCategory" => facts.Imported && facts.HasAnyCategory,
        "revenueCategory" => facts.Imported && facts.HasRevenue,
        "counterpartCategory" => facts.Imported && facts.HasCounterpart,
        _ => true
    });

    // 後端是否「因為科目配對」擋下：同一條規則在完整資格下沒有、在此狀態下才出現的錯誤。
    private static bool BackendBlocksBecauseOfMapping(Dictionary<string, object?> rule, MappingFacts facts)
    {
        var withFacts = Validate(rule, facts);
        var withFullFacts = Validate(rule, FullFacts);
        return withFacts.Except(withFullFacts, StringComparer.Ordinal).Any();
    }

    private static IReadOnlyList<string> Validate(Dictionary<string, object?> rule, MappingFacts facts,
        IReadOnlyList<string>? availableGlFields = null)
    {
        var scenario = new
        {
            name = "synthetic scenario",
            rationale = "synthetic rationale",
            groups = new[] { new { join = "AND", matchScope = "row", conditions = new object[] { rule } } }
        };
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(scenario));
        var spec = FilterScenarioPayloadParser.Parse(document.RootElement, moneyScale: 100);
        var context = new FilterValidationContext(
            HasPrepStartDate: true,
            HasAccountMapping: facts.Imported,
            HasAuthorizedPreparers: true,
            HasAnyAccountCategory: facts.HasAnyCategory,
            HasRevenueCategory: facts.HasRevenue,
            HasCounterpartCategory: facts.HasCounterpart)
        {
            // 由規則需求表讀可用欄位清單。
            AvailableGlFields = availableGlFields
        };
        return FilterScenarioValidator.Validate(spec, context);
    }

    private static Dictionary<string, object?> ValidSample(string type) => type switch
    {
        "accountSide" => new()
        {
            ["type"] = type,
            // 科目分類條件只判斷分類。
            ["categoryMode"] = "is",
            ["categorySelection"] = "node",
            ["categoryIds"] = new[] { AccountCategoryBuiltIns.CashId }
        },
        "accountPair" => new()
        {
            ["type"] = type,
            ["pairMode"] = AccountPairModes.Exact,
            ["debitCategoryIds"] = new[] { AccountCategoryBuiltIns.CashId },
            ["creditCategoryIds"] = new[] { AccountCategoryBuiltIns.RevenueId }
        },
        "specialAccountCategoryPair" => new()
        {
            ["type"] = type,
            ["pairMode"] = SpecialAccountCategoryPairModes.DrAndCr,
            ["debitCategoryIds"] = new[] { AccountCategoryBuiltIns.CashId },
            ["creditCategoryIds"] = new[] { AccountCategoryBuiltIns.RevenueId }
        },
        "revenueDebitNearQuarterEnd" => new() { ["type"] = type, ["windowDays"] = QuarterEndWindows.MinWindowDays },
        _ => new() { ["type"] = type }
    };

    // 後端規則需求表對一條合成條件的答案：條件先經過正式的 payload 解析，再交給 JetRuleRequirements.ForFilterCondition。
    private static IReadOnlyList<JetRulePrerequisite> BackendPrerequisites(Dictionary<string, object?> rule)
    {
        var scenario = new
        {
            name = "synthetic scenario",
            rationale = "synthetic rationale",
            groups = new[] { new { join = "AND", matchScope = "row", conditions = new object[] { rule } } }
        };
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(scenario));
        var spec = FilterScenarioPayloadParser.Parse(document.RootElement, moneyScale: 100);
        return JetRuleRequirements.ForFilterCondition(spec.Groups[0].Conditions[0]);
    }

    // 前端表的寫法：GL 欄位寫成「gl:語意欄位」，其他前置條件寫種類名稱，首字母小寫。
    private static string[] Wire(IEnumerable<JetRulePrerequisite> prerequisites) => prerequisites
        .Select(prerequisite => prerequisite.Kind == JetRulePrerequisiteKind.GlField
            ? "gl:" + prerequisite.GlField
            : char.ToLowerInvariant(prerequisite.Kind.ToString()[0]) + prerequisite.Kind.ToString()[1..])
        .ToArray();

    // 一條規則只有一個定義，前端只有一份 PRESCREEN_RULES，每條規則的 prerequisites 寫在同一筆。
    private static Dictionary<string, string[]> ReadPrescreenRuleTable(string source)
    {
        var match = Regex.Match(
            source,
            @"var\s+PRESCREEN_RULES\s*=\s*\[(?<body>.*?)\n  \];",
            RegexOptions.Singleline | RegexOptions.CultureInvariant);
        Assert.True(match.Success, "ui-core.js 內找不到 PRESCREEN_RULES。");
        return Regex.Matches(
                match.Groups["body"].Value,
                @"value:\s*'(?<key>\w+)'[^{}]*?prerequisites:\s*\[(?<items>[^\]]*)\]",
                RegexOptions.Singleline | RegexOptions.CultureInvariant)
            .ToDictionary(
                item => item.Groups["key"].Value,
                item => Regex.Matches(item.Groups["items"].Value, @"'(?<value>[^']+)'")
                    .Select(value => value.Groups["value"].Value)
                    .ToArray(),
                StringComparer.Ordinal);
    }

    private static Dictionary<string, string[]> ReadPrerequisiteTable(string source, string name)
    {
        var match = Regex.Match(
            source,
            @"var\s+" + name + @"\s*=\s*\{(?<body>.*?)\n  \};",
            RegexOptions.Singleline | RegexOptions.CultureInvariant);
        Assert.True(match.Success, $"ui-core.js 內找不到 {name}。");
        return Regex.Matches(match.Groups["body"].Value, @"(?<key>\w+):\s*\[(?<items>[^\]]*)\]")
            .ToDictionary(
                item => item.Groups["key"].Value,
                item => Regex.Matches(item.Groups["items"].Value, @"'(?<value>[^']+)'")
                    .Select(value => value.Groups["value"].Value)
                    .ToArray(),
                StringComparer.Ordinal);
    }

    private static string[] ReadStringArray(string source, string name)
    {
        var match = Regex.Match(source, @"var\s+" + name + @"\s*=\s*\[(?<body>[^\]]*)\];", RegexOptions.CultureInvariant);
        Assert.True(match.Success, $"ui-core.js 內找不到 {name}。");
        return Regex.Matches(match.Groups["body"].Value, @"'(?<value>[^']+)'").Select(value => value.Groups["value"].Value).ToArray();
    }

    private static string ReadStringVar(string source, string name)
    {
        var match = Regex.Match(source, @"var\s+" + name + @"\s*=\s*'(?<value>[^']*)';", RegexOptions.CultureInvariant);
        Assert.True(match.Success, $"前端原始碼內找不到 {name}。");
        return match.Groups["value"].Value;
    }

    private static int ReadIntVar(string source, string name)
    {
        var match = Regex.Match(
            source,
            @"var\s+" + name + @"\s*=\s*(?<value>\d+)\s*;",
            RegexOptions.CultureInvariant);
        Assert.True(match.Success, $"ui-core.js 內找不到 {name}。");
        return int.Parse(match.Groups["value"].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string ReadFrontend(params string[] segments) => ReadSource(["wwwroot", .. segments]);

    // 全部前端 js 與 index.html，檔名是 wwwroot 底下用斜線分隔的相對路徑。
    private static IEnumerable<(string File, string Source)> FrontendSources()
    {
        var root = Path.Combine(SolutionRoot(), "JET", "wwwroot");
        return Directory.EnumerateFiles(Path.Combine(root, "js"), "*.js", SearchOption.AllDirectories)
            .Append(Path.Combine(root, "index.html"))
            .Select(path => (Path.GetRelativePath(root, path).Replace('\\', '/'), File.ReadAllText(path)));
    }

    private static string ReadSource(params string[] segments)
    {
        var path = Path.Combine(new[] { SolutionRoot(), "JET" }.Concat(segments).ToArray());
        Assert.True(File.Exists(path), $"找不到原始檔：{path}");
        return File.ReadAllText(path);
    }

    private static string SolutionRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "JET.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("向上尋不到 JET.slnx。");
    }
}
