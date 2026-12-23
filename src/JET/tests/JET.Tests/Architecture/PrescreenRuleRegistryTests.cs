using System.Text.RegularExpressions;
using JET.Domain;
using Xunit;

namespace JET.Tests.Architecture;

/// <summary>
/// 「一條規則一個定義」：規則的身分只登錄一份、述詞每條只有一個方法、
/// 第四步與第五步三個入口都從同一張對應表取述詞，前端只有一份鏡像。這裡讀原始碼確認各處不各自列規則。
/// 行為由 PrescreenRuleFixedAnswerTests 的固定答案鎖住。
/// </summary>
public sealed class PrescreenRuleRegistryTests
{
    // 第四步照舊版沒有編製分錄較少的人員與使用較少的科目兩條規則，兩份清單都不含這兩項。
    private static readonly string[] Slugs =
    [
        "prep_period_approval", "suspicious_keywords", "unexpected_account_pair", "trailing_zeros",
        "preparer_summary", "rare_accounts", "weekend_posting", "weekend_approval", "holiday_posting", "holiday_approval",
        "blank_description", "non_authorized_preparer"
    ];

    private static readonly string[] RowTagConstants =
    [
        "PrepPeriodApproval", "SuspiciousKeywords", "UnexpectedAccountPair", "TrailingZeros",
        "WeekendPosting", "WeekendApproval", "HolidayPosting", "HolidayApproval",
        "BlankDescription", "NonAuthorizedPreparer"
    ];

    private static readonly string[] RetiredTypes =
    [
        "customKeywords", "customTrailingZeros", "trailingDigits", "customPreparerEntryCount", "customAccountEntryCount"
    ];

    [Fact]
    public void RuleIdentity_IsRegisteredOnceInTheDomainDefinitions()
    {
        var definitions = ReadProduct("Domain", "Rules", "PrescreenRuleDefinitions.cs");
        foreach (var slug in Slugs)
        {
            Assert.Contains($"\"{slug}\"", definitions, StringComparison.Ordinal);
        }

        // 其他四處只引用定義，不各自列一份規則。
        var catalog = ReadProduct("AuditCore", "RuleCatalog.cs");
        var program = ReadProduct("AuditCore", "JetAuditProgram.cs");
        var labels = ReadProduct("Domain", "Rules", "FilterConditionLabels.cs");
        var requirements = ReadProduct("Domain", "Rules", "JetRuleRequirements.cs");
        var keys = ReadProduct("Domain", "Rules", "PrescreenRules.cs");
        foreach (var slug in Slugs)
        {
            Assert.DoesNotContain($"\"{slug}\"", catalog, StringComparison.Ordinal);
            Assert.DoesNotContain($"PrescreenDefinition(\"{slug}\")", program, StringComparison.Ordinal);
        }
        Assert.Contains("PrescreenRuleDefinitions", catalog, StringComparison.Ordinal);
        Assert.Contains("PrescreenRuleDefinitions", program, StringComparison.Ordinal);
        Assert.DoesNotContain("[PrescreenRuleKeys.", labels, StringComparison.Ordinal);
        Assert.Contains("PrescreenRuleDefinitions", labels, StringComparison.Ordinal);
        Assert.DoesNotContain("[PrescreenRuleKeys.", requirements, StringComparison.Ordinal);
        Assert.Contains("PrescreenRuleDefinitions", requirements, StringComparison.Ordinal);
        Assert.DoesNotContain("new HashSet<string>", keys, StringComparison.Ordinal);
        Assert.Contains("PrescreenRuleDefinitions", keys, StringComparison.Ordinal);
    }

    [Fact]
    public void Predicates_HaveOneMethodPerRule_AndTheFieldConditionsCallTheSameMethods()
    {
        var predicates = ReadProduct("AuditCore", "GlRulePredicates.cs");
        var values = ReadProduct("AuditCore", "GlRulePredicates.Values.cs");
        var frequency = ReadProduct("AuditCore", "GlRulePredicates.Frequency.cs");

        // 尾零屬於尾數樣態，沒有自己的方法。較少使用人員與較少使用科目由統計條件的同一個方法產生，自訂關鍵字與摘要特定描述共用同一個包含比對。
        Assert.DoesNotContain("string TrailingZeros(", predicates, StringComparison.Ordinal);
        Assert.DoesNotContain("string RarePreparer(", predicates, StringComparison.Ordinal);
        Assert.DoesNotContain("string RareAccount(", predicates, StringComparison.Ordinal);
        Assert.DoesNotContain("string CustomKeywords(", predicates, StringComparison.Ordinal);
        Assert.Contains("string ContainsAnyKeyword(", predicates, StringComparison.Ordinal);
        Assert.Contains("string BlankText(", predicates, StringComparison.Ordinal);
        Assert.Contains("string EntityFrequency(", frequency, StringComparison.Ordinal);

        // 欄位條件的摘要包含、空白、週末、假日、補班日都呼叫同一個方法，不自己拼 SQL。
        Assert.Contains("ContainsAnyKeyword(", values, StringComparison.Ordinal);
        Assert.Contains("BlankText(", values, StringComparison.Ordinal);
        Assert.Contains("Weekend(", values, StringComparison.Ordinal);
        Assert.Contains("Holiday(", values, StringComparison.Ordinal);
        Assert.Contains("MakeupDay(", values, StringComparison.Ordinal);
        Assert.DoesNotContain("calendar_day", values, StringComparison.Ordinal);
        Assert.DoesNotContain("WeekendPredicate(", values, StringComparison.Ordinal);
    }

    [Fact]
    public void Compilation_AndThePrescreenRepository_TakePredicatesFromTheRegisteredMap()
    {
        var map = ReadProduct("AuditCore", "PrescreenRulePredicates.cs");
        foreach (var constant in RowTagConstants)
        {
            Assert.Contains("PrescreenRuleKeys." + constant, map, StringComparison.Ordinal);
        }

        var compilation = ReadProduct("AuditCore", "FilterCompilation.cs");
        Assert.DoesNotContain("PrescreenRuleKeys.PrepPeriodApproval =>", compilation, StringComparison.Ordinal);
        Assert.Contains("PrescreenRulePredicates", compilation, StringComparison.Ordinal);

        var repository = ReadProduct("Infrastructure", "Persistence", "Local", "LocalPrescreenRunRepository.cs");
        Assert.Contains("PrescreenRulePredicates", repository, StringComparison.Ordinal);
        foreach (var call in new[]
        {
            "Predicates.PrepPeriodApproval(", "Predicates.SuspiciousKeywords(", "Predicates.UnexpectedAccountPair(",
            "Predicates.TrailingZeros(", "Predicates.Weekend(", "Predicates.Holiday(", "Predicates.BlankDescription(",
            "Predicates.NonAuthorizedPreparer(", "Predicates.RarePreparer(", "Predicates.RareAccount("
        })
        {
            Assert.DoesNotContain(call, repository, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Frontend_KeepsOneMirrorTable_AndTheTypeTableDropsRetiredTypes()
    {
        var core = ReadFrontend("js", "ui-core.js");
        Assert.Contains("var PRESCREEN_RULES = [", core, StringComparison.Ordinal);
        Assert.DoesNotContain("PRESCREEN_KEY_OPTIONS = [", core, StringComparison.Ordinal);
        Assert.DoesNotContain("PRESCREEN_RULE_PREREQUISITES = {", core, StringComparison.Ordinal);
        Assert.DoesNotContain("PRESCREEN_DESCRIPTIONS = {", core, StringComparison.Ordinal);

        var types = FrontendConstantTextReader.ValueLabels(core, "FILTER_RULE_TYPES");
        foreach (var type in RetiredTypes)
        {
            Assert.False(types.ContainsKey(type), $"型別表仍列出已停用的 {type}");
        }
        Assert.Equal(
            FilterConditionLabels.RuleTypes.Keys.Except(RetiredTypes, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal),
            types.Keys.OrderBy(k => k, StringComparer.Ordinal));
        foreach (var (key, label) in types)
        {
            Assert.Equal(FilterConditionLabels.RuleTypes[key], label);
        }

        // 前端沒有給舊情境讀回用的停用型別清單。
        Assert.DoesNotContain("RETIRED_RULE_TYPES", core, StringComparison.Ordinal);
    }

    /// <summary>
    /// 預篩選結果卡片中只對應一條規則的六張卡，標題就是規則定義的名稱。週末與假日兩張卡各合併兩條規則。
    /// 尾數 0 與非授權編製人員兩張卡的標題刻意和規則名稱不同，寫在 <see cref="PrescreenRuleDefinition"/> 的說明裡，所以這四張不比對。
    /// 卡片標題讀 validate-step.js 的 PRESCREEN_ITEMS：每張卡的 title 之後第一個 p.鍵，就是這張卡讀的預篩選結果。
    /// </summary>
    [Fact]
    public void PrescreenCards_ForSingleRules_UseTheRuleDefinitionTitles()
    {
        var validate = ReadFrontend("js", "steps", "validate-step.js");
        var items = Regex.Match(validate, @"var PRESCREEN_ITEMS = \[(?<body>.*?)\n  \];", RegexOptions.Singleline);
        Assert.True(items.Success, "validate-step.js 找不到 PRESCREEN_ITEMS。");
        var titles = Regex.Matches(items.Groups["body"].Value, @"title:\s*'(?<title>[^']+)'.*?\bp\.(?<key>\w+)", RegexOptions.Singleline)
            .ToDictionary(match => match.Groups["key"].Value, match => match.Groups["title"].Value, StringComparer.Ordinal);

        string[] singleRuleCards = ["prepPeriodApproval", "suspiciousKeywords", "unexpectedAccountPair", "preparerSummary", "rareAccounts", "blankDescription"];
        foreach (var key in singleRuleCards)
        {
            Assert.True(titles.TryGetValue(key, out var title), $"PRESCREEN_ITEMS 找不到 {key} 的卡片標題。");
            Assert.Equal(PrescreenRuleDefinitions.ByKey[key].Title, title);
        }

        // 沒有比對的只剩合併兩條規則與刻意改名的卡片。尾數 0 的標題由 0 的個數組成，沒有字面值可讀。
        Assert.Equal(
            new[] { "holidayActivity", "nonAuthorizedPreparer", "weekendActivity" },
            titles.Keys.Except(singleRuleCards, StringComparer.Ordinal).Order(StringComparer.Ordinal));
    }

    /// <summary>案件記錄只寫 PBC 轉換，不能引入預篩選規則與彙總名稱。</summary>
    [Fact]
    public void ProcessingLog_DoesNotTakeADependencyOnPrescreenRules()
    {
        var entries = ReadProduct("Infrastructure", "ProcessingLog", "ProcessingLogEntries.cs");
        foreach (var key in new[] { "preparerSummary", "rareAccounts" })
        {
            Assert.DoesNotContain(PrescreenRuleDefinitions.ByKey[key].Title, entries, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("PrescreenRuleDefinitions", entries, StringComparison.Ordinal);
        var recorder = ReadProduct("Infrastructure", "ProcessingLog", "ProcessingLogRecorder.cs");
        Assert.DoesNotContain("prescreen.run", recorder, StringComparison.Ordinal);
        Assert.DoesNotContain("query.filterVoucherPage", recorder, StringComparison.Ordinal);
    }

    private static string ReadProduct(params string[] segments) =>
        File.ReadAllText(Path.Combine([Root(), "JET", .. segments]));

    private static string ReadFrontend(params string[] segments) =>
        File.ReadAllText(Path.Combine([Root(), "JET", "wwwroot", .. segments]));

    /// <summary>由測試組件位置向上尋 JET.slnx（同 FilterConditionLabelMirrorTests 的慣例）。</summary>
    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "JET.slnx")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? throw new InvalidOperationException("向上尋不到 JET.slnx。");
    }
}
