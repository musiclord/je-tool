using System.Text.RegularExpressions;
using JET.Domain;
using Xunit;

namespace JET.Tests.Architecture;

/// <summary>
/// 檢查條件中文標籤在前後端是否一致（比照 <see cref="SupportedActionsParityTests"/> 的做法）：Domain 的
/// <see cref="FilterConditionLabels"/> 為正本，前端 <c>ui-core.js</c> 的標籤常數必須與之逐鍵相等。
/// 標籤只改了一邊時，條件篩選報告與工作底稿裡的條件文字會和第五步畫面上的條件讀回不一致。
/// 這裡逐鍵比對兩邊，不一致時測試就會失敗。
/// <c>PRESCREEN_RULES</c> 採雙向比對，因此新增 row-tag 鍵卻漏掉前端（如 <c>nonAuthorizedPreparer</c>）時會立即失敗。
/// </summary>
public sealed class FilterConditionLabelMirrorTests
{
    [Fact]
    public void FilterConditionTypes_MirrorDomainLabels_Bidirectional()
    {
        // 前後端型別表逐鍵相等，Domain 標籤表涵蓋全部型別。
        var frontend = ExtractValueLabelMap("FILTER_RULE_TYPES");
        Assert.Equal(FilterConditionLabels.RuleTypes, frontend);
        Assert.Equal(Enum.GetValues<FilterConditionType>().Length, FilterConditionLabels.RuleTypes.Count);
        Assert.DoesNotContain("RETIRED_RULE_TYPES", ReadUiCore(), StringComparison.Ordinal);
    }

    [Fact]
    public void PrescreenKeyOptions_MirrorDomainLabels_Bidirectional()
    {
        // PRESCREEN_RULES 的標籤由 FrontendConstantTextReader 讀取，標籤串接 PRESCREEN_DEFAULTS 的整數常數時，也從 JS 自己的常數求出完整文字。
        // Domain 只作另一側比對，全部鍵逐一核對。
        // 一條規則只有一個定義，前端只有一份 PRESCREEN_RULES。
        var frontend = FrontendConstantTextReader.ValueLabels(ReadUiCore(), "PRESCREEN_RULES");
        Assert.Equal(FilterConditionLabels.PrescreenKeys, frontend);
        // 尾數規則的名稱是「分錄金額中有連續 0 的尾數」。0 的個數由 GL 算出，知道個數時才寫成「金額尾數連續 N 個 0」。
        Assert.Equal("分錄金額中有連續 0 的尾數", frontend["trailingZeros"]);
        Assert.Equal("金額尾數連續 4 個 0", FilterConditionLabels.PrescreenLabel(PrescreenRuleKeys.TrailingZeros, 4));
        // 第四步照舊版不含編製分錄較少的人員與使用較少的科目，這兩條規則沒有標籤。
        Assert.False(frontend.ContainsKey("rarePreparer"));
        Assert.False(frontend.ContainsKey("rareAccount"));
    }

    [Fact]
    public void DomainPrescreenLabelKeys_EqualFilterableRowTagKeys()
    {
        // 標籤表的鍵集合必須和可篩選的 row-tag 集合相同，每個 row-tag 都要有中文標籤，否則畫面會退回顯示原始鍵名。
        Assert.Equal(
            PrescreenRuleKeys.FilterableKeys.OrderBy(k => k, StringComparer.Ordinal),
            FilterConditionLabels.PrescreenKeys.Keys.OrderBy(k => k, StringComparer.Ordinal));
    }

    [Fact]
    public void AccountPairModeOptions_MirrorDomainLabels_Bidirectional()
    {
        var frontend = ExtractValueLabelMap("ACCOUNT_PAIR_MODE_OPTIONS");
        Assert.Equal(FilterConditionLabels.AccountPairModes, frontend);
    }

    [Fact]
    public void SpecialPairModeOptions_MirrorDomainLabels_Bidirectional()
    {
        var frontend = ExtractValueLabelMap("SPECIAL_PAIR_MODE_OPTIONS");
        Assert.Equal(FilterConditionLabels.SpecialPairModes, frontend);
    }

    [Fact]
    public void AccountSideModeOptions_MirrorDomainLabels_Bidirectional()
    {
        var frontend = ExtractValueLabelMap("ACCOUNT_SIDE_MODE_OPTIONS");
        Assert.Equal(FilterConditionLabels.AccountSideModes, frontend);
    }

    [Fact]
    public void AccountCombinationOptions_ReuseTheDomainPairLabels()
    {
        // 借貸科目組合卡的每個模式標籤必須與對應 wire 型別在 Domain 的標籤逐字相同（舊格式 exact 除外，它只給舊情境讀回）。
        var source = ReadUiCore();
        var arrayMatch = Regex.Match(source, @"ACCOUNT_COMBINATION_OPTIONS\s*=\s*\[(?<body>.*?)\];", RegexOptions.Singleline);
        Assert.True(arrayMatch.Success, "ui-core.js 找不到 ACCOUNT_COMBINATION_OPTIONS");
        var items = Regex.Matches(arrayMatch.Groups["body"].Value,
            @"\{\s*type:\s*'(?<type>[^']+)'\s*,\s*mode:\s*'(?<mode>[^']+)'\s*,\s*label:\s*'(?<label>[^']+)'");
        Assert.Equal(6, items.Count);
        foreach (Match item in items)
        {
            var labels = item.Groups["type"].Value == "accountPair"
                ? FilterConditionLabels.AccountPairModes
                : FilterConditionLabels.SpecialPairModes;
            var expected = labels[item.Groups["mode"].Value];
            Assert.StartsWith(expected, item.Groups["label"].Value, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void GlFieldLabels_MirrorDomainSubset()
    {
        // GL_FIELDS 是 mapping 步驟也用的超集，所以只要求 Domain 條件欄子集的每一鍵在 GL_FIELDS 內且 label 相符。
        var frontend = ExtractKeyLabelMap("GL_FIELDS");
        foreach (var (key, label) in FilterConditionLabels.GlFields)
        {
            Assert.True(frontend.TryGetValue(key, out var frontendLabel),
                $"GL_FIELDS 缺少條件欄鍵「{key}」");
            Assert.Equal(label, frontendLabel);
        }
    }

    [Fact]
    public void CategoryListSeparator_MirrorsDomainLabel()
    {
        // 借貸組合多選讀回的分隔字元：讀回文字以後端 renderer 的輸出為準，前端只能鏡射同一字元。
        var source = ReadUiCore();
        var match = Regex.Match(source, @"FILTER_CATEGORY_LIST_SEPARATOR\s*=\s*'(?<separator>[^']+)'");
        Assert.True(match.Success, "ui-core.js 找不到 FILTER_CATEGORY_LIST_SEPARATOR");
        Assert.Equal(FilterConditionLabels.CategoryListSeparator, match.Groups["separator"].Value);
    }

    [Fact]
    public void RuleFamilies_CoverEveryBackendRuleType()
    {
        // 家族只是畫面分類：四個家族合起來正好涵蓋後端認得的全部型別，wire 型別鍵不變。
        // 前端行為測試讀不到後端的 FilterConditionLabels.RuleTypes，後端新增型別而前端漏接時只有這裡看得出來。
        var filter = ProductSources.FilterStepFrontend();
        var families = Regex.Match(filter, @"var RULE_FAMILIES = \{(?<body>.*?)\n  \};", RegexOptions.Singleline).Groups["body"].Value;
        var covered = Regex.Matches(families, @"'(?<type>[A-Za-z]+)'").Select(m => m.Groups["type"].Value).ToHashSet(StringComparer.Ordinal);
        foreach (var type in JET.Domain.FilterConditionLabels.RuleTypes.Keys)
        {
            Assert.True(covered.Contains(type), $"型別 {type} 沒有歸到任何家族");
        }
    }

    /// <summary>擷取 <c>var NAME = [ { value: 'x', label: 'y' ... }, ... ]</c> 的 value 與 label 對應表。</summary>
    private static Dictionary<string, string> ExtractValueLabelMap(string arrayName) =>
        ExtractPairs(arrayName, @"\{\s*value:\s*'(?<key>[^']+)'\s*,\s*label:\s*'(?<label>[^']+)'");

    /// <summary>擷取 <c>var NAME = [ { key: 'x', label: 'y' ... }, ... ]</c> 的 key 與 label 對應表。</summary>
    private static Dictionary<string, string> ExtractKeyLabelMap(string arrayName) =>
        ExtractPairs(arrayName, @"\{\s*key:\s*'(?<key>[^']+)'\s*,\s*label:\s*'(?<label>[^']+)'");

    private static Dictionary<string, string> ExtractPairs(string arrayName, string itemPattern)
    {
        var source = ReadUiCore();
        // 非貪婪擷取到「]; 」為止，避免吃進後續陣列。
        var arrayMatch = Regex.Match(
            source, arrayName + @"\s*=\s*\[(?<body>.*?)\];", RegexOptions.Singleline);
        Assert.True(arrayMatch.Success, $"ui-core.js 內找不到 {arrayName} 陣列（宣告形狀改了就同步更新本守衛）。");

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(arrayMatch.Groups["body"].Value, itemPattern))
        {
            map[m.Groups["key"].Value] = m.Groups["label"].Value;
        }

        Assert.NotEmpty(map); // 確認解析結果不是空集合，避免解析失敗時測試誤判通過
        return map;
    }

    private static string ReadUiCore()
    {
        var path = Path.Combine(SolutionRoot(), "JET", "wwwroot", "js", "ui-core.js");
        Assert.True(File.Exists(path), $"找不到前端核心檔：{path}");
        return File.ReadAllText(path);
    }

    /// <summary>從測試程式所在的資料夾往上找 <c>JET.slnx</c>，回傳方案檔所在的資料夾（同 SupportedActionsParityTests 的慣例）。</summary>
    private static string SolutionRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "JET.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName
            ?? throw new InvalidOperationException("向上尋不到 JET.slnx。");
    }
}
