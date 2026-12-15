using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using JET.Application;
using JET.Domain;
using Xunit;

namespace JET.Tests.Architecture;

public sealed class FrontendConstantMirrorTests
{
    [Fact]
    public void PrescreenThresholds_HaveSeparateFixedDomainAndFrontendMirrors()
    {
        // 第四步照舊版沒有 11 筆以下的人員與科目兩條規則，後端沒有這兩個門檻。
        // 前端的 preparerMaxEntries 與 accountMaxEntries 只是第五步欄位條件兩項常用查法的預設，仍是 11。
        // 「分錄金額中有連續 0 的尾數」的 0 的個數照舊版由 GL 算出，前後端都沒有固定 6 個 0 的常數。
        // 前端讀已確認 GL 配對帶回的個數（trailingZeroDigits）。
        var core = Read("JET", "wwwroot", "js", "ui-core.js");
        var constants = Regex.Match(core, @"var\s+PRESCREEN_DEFAULTS\s*=\s*\{(?<body>.*?)\};", RegexOptions.Singleline);
        Assert.True(constants.Success, "ui-core.js須集中列出各自的既定預篩選門檻。");
        Assert.Equal(11, NumberProperty(constants.Groups["body"].Value, "preparerMaxEntries"));
        Assert.Equal(11, NumberProperty(constants.Groups["body"].Value, "accountMaxEntries"));
        Assert.DoesNotContain("trailingZeroDigits", constants.Groups["body"].Value, StringComparison.Ordinal);
        Assert.Contains("PRESCREEN_DEFAULTS: PRESCREEN_DEFAULTS", core, StringComparison.Ordinal);
        foreach (var key in new[] { "preparerMaxEntries", "accountMaxEntries" })
            Assert.Contains("PRESCREEN_DEFAULTS." + key, core, StringComparison.Ordinal);
        Assert.Contains("committed.zerosThreshold", core, StringComparison.Ordinal);
        Assert.Contains("trailingZeroDigits: trailingZeroDigits", core, StringComparison.Ordinal);
    }

    [Fact]
    public void PrescreenLabels_UseTheAuthorityConstantsAndRetainExactSentences()
    {
        // 0 的個數由 GL 算出：不知道個數時寫規則名稱，知道時寫「金額尾數連續 N 個 0」。
        Assert.Equal("分錄金額中有連續 0 的尾數", FilterConditionLabels.PrescreenKeys[PrescreenRuleKeys.TrailingZeros]);
        Assert.Equal("金額尾數連續 4 個 0", FilterConditionLabels.PrescreenLabel(PrescreenRuleKeys.TrailingZeros, 4));
        Assert.Equal("空白摘要", FilterConditionLabels.PrescreenLabel(PrescreenRuleKeys.BlankDescription, 4));
        // 編製分錄較少的人員與使用較少的科目兩條規則照舊版不設，標籤與門檻常數都不在登錄裡。
        Assert.DoesNotContain(FilterConditionLabels.PrescreenKeys.Values, label => label.Contains("11 筆以下", StringComparison.Ordinal));
        // 一條規則只有一個定義，所以標籤正本在 Domain PrescreenRuleDefinitions，FilterConditionLabels 由它衍生。
        var source = Read("JET", "Domain", "Rules", "PrescreenRuleDefinitions.cs");
        Assert.DoesNotContain("DefaultZerosThreshold", source, StringComparison.Ordinal);
        Assert.DoesNotContain("DefaultMaxEntries", source, StringComparison.Ordinal);
    }

    [Fact]
    public void PagingLimits_KeepSummaryLimitsSeparateFromTwoHundredRowTables()
    {
        var core = Read("JET", "wwwroot", "js", "ui-core.js");
        // 工作底稿版本紀錄用具名的 REPORT_HISTORY_PAGE_SIZE，固定 50 份。
        // 第六步實際一頁 50 份由前端的報告版本紀錄測試核對。
        foreach (var key in new[] { "RESULT_PREVIEW_PAGE_SIZE", "REPORT_HISTORY_PAGE_SIZE", "VALUE_PROFILE_LIMIT" })
        {
            Assert.Equal(50, NumericConstant(core, key));
            Assert.Contains(key + ": " + key, core, StringComparison.Ordinal);
        }
        // 下面直接讀各 endpoint 實際的預設值，前端字面值看起來相同，不代表後端也是這個數字。
        Assert.Equal(50, HandlerDefault(typeof(MappingValueProfileHandler)));
        // 明細與欄位配對每頁最多 200 筆，驗證摘要與欄位值取樣則是 50 筆。
        Assert.Equal(200, HandlerDefault(typeof(QueryDataPreviewHandler)));
        Assert.Equal(200, NumericConstant(core, "TABLE_PAGE_SIZE"));
        Assert.Contains("TABLE_PAGE_SIZE: TABLE_PAGE_SIZE", core, StringComparison.Ordinal);
        Assert.Equal(50, HandlerDefault(typeof(DevDbTableDataHandler)));
        Assert.Equal(200, PageRequest.DefaultPageSize);
        Assert.Equal(500, PageRequest.MaxPageSize);
        // 省略 limit 時後端預設 50 筆，所以開發者表格也明示每頁 200 筆。
        Assert.Contains("limit: Ui.TABLE_PAGE_SIZE", Read("JET", "wwwroot", "js", "dev-panel.js"), StringComparison.Ordinal);
    }

    [Fact]
    public void LegacyFixedCatalogue_RemainsJsonAndKeepsItsSixZeroExplanation()
    {
        // 目錄放在測試夾具，內容是 JSON 且原文不變。
        using var json = JsonDocument.Parse(Read("tests", "JET.Tests", "Fixtures", "legacy-form-2024-1210.json"));
        var condition = json.RootElement.GetProperty("conditions").EnumerateArray().Single(item => item.GetProperty("letter").GetString() == "D");
        Assert.Equal("金額整數部分以至少 6 個零結尾，整數為零不選取。可另用「金額尾數連續 0 的位數」調整位數。", condition.GetProperty("help").GetString());
        // 尾數條件是一條用「尾數連續多個 0」比較方式的條件，這裡核對這個比較方式。
        // 0 的個數照舊版由 GL 算出，加入時預設這個個數：常用查法不寫個數，
        // 加入時由 FilterValues.zeroRunDefault 帶入。這份舊目錄是夾具原文，仍寫 6 個零。
        var core = Read("JET", "wwwroot", "js", "ui-core.js");
        Assert.Contains("operator: 'endsWithZeros', value: '', amountBasis: fieldValueOptions().amountBases.absolute", core, StringComparison.Ordinal);
        Assert.Contains("Ui.FilterValues.zeroRunDefault()", Read("JET", "wwwroot", "js", "steps", "filter-step-sources.js"), StringComparison.Ordinal);
        Assert.Contains("rule.value = zeroRunDefault();", Read("JET", "wwwroot", "js", "filter-values.js"), StringComparison.Ordinal);
    }

    [Fact]
    public void ValidationSummaryPreviewRows_UseTheSameDisplayOnlyLimitForAllProviders()
    {
        // 用反射取得只供顯示的 ResultPreviewLimits，型別或常數不存在時測試以斷言失敗回報，不會讓整個測試專案編譯失敗。
        var type = typeof(PageRequest).Assembly.GetType("JET.Domain.ResultPreviewLimits");
        Assert.NotNull(type);
        Assert.Equal(50, type.GetField("SummaryRows", BindingFlags.Public | BindingFlags.Static)?.GetRawConstantValue());
        Assert.Equal(50, NumericConstant(Read("JET", "wwwroot", "js", "ui-core.js"), "RESULT_PREVIEW_PAGE_SIZE"));
        foreach (var provider in new[] { "Local" })
        {
            var source = Read("JET", "Infrastructure", "Persistence", provider, provider + "ValidationRunRepository.cs");
            Assert.Contains("new PageRequest(null, ResultPreviewLimits.SummaryRows)", source, StringComparison.Ordinal);
            // 總帳日期空白、GL 與 TB 逐科目比對的差異、借貸不平的傳票與資料缺漏輔助檢視這四種摘要，
            // 各自只讀第一頁，最多 ResultPreviewLimits.SummaryRows 筆。
            Assert.Equal(4, Regex.Matches(source, @"\bResultPreviewLimits\.SummaryRows\b").Count);
            Assert.DoesNotMatch(@"LIMIT\s+50\b|TOP\s*\(50\)", source);
        }
        Assert.Equal(200, PageRequest.DefaultPageSize);
    }

    // 「另一項作業還在進行」的正本是後端 OperationMessages.OtherOperationRunning，畫面程式的 OTHER_OPERATION_RUNNING 逐字照抄。
    [Fact]
    public void OtherOperationRunning_FrontendCopyMatchesBackendWordForWord()
    {
        var core = Read("JET", "wwwroot", "js", "ui-core.js");
        var copy = Regex.Match(core, @"\bvar\s+OTHER_OPERATION_RUNNING\s*=\s*'(?<text>[^']*)'\s*;");
        Assert.True(copy.Success, "ui-core.js 找不到 OTHER_OPERATION_RUNNING。");
        Assert.Equal(OperationMessages.OtherOperationRunning, copy.Groups["text"].Value);
    }

    private static int HandlerDefault(Type handler) => (int)(handler.GetField("DefaultLimit", BindingFlags.NonPublic | BindingFlags.Static)?.GetRawConstantValue()
        ?? throw new InvalidOperationException(handler.Name + "沒有DefaultLimit常數。"));

    private static int NumericConstant(string source, string name)
    {
        var match = Regex.Match(source, @"\bvar\s+" + Regex.Escape(name) + @"\s*=\s*(?<value>\d+)\s*;");
        Assert.True(match.Success, "找不到共用常數" + name);
        return int.Parse(match.Groups["value"].Value);
    }

    private static int NumberProperty(string source, string name)
    {
        var match = Regex.Match(source, @"\b" + Regex.Escape(name) + @"\s*:\s*(?<value>\d+)\b");
        Assert.True(match.Success, "找不到門檻" + name);
        return int.Parse(match.Groups["value"].Value);
    }

    private static string Read(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "JET.slnx"))) directory = directory.Parent;
        return File.ReadAllText(Path.Combine(new[] { directory?.FullName ?? throw new InvalidOperationException("找不到JET.slnx") }.Concat(parts).ToArray()));
    }
}
