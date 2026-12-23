using System.Text.Json;
using JET.Application;
using JET.Domain;
using JET.Infrastructure;
using JET.Tests.Architecture;
using JET.Tests.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 測試 prescreen.run 回傳的全期規則命中分布（rulePeriod）欄位。
/// 預期值是用四列 GL 資料手算出來的，不從既有的 count DTO 反推。
/// 前置條件不足與「已執行但零命中」這兩種情形刻意分開核對。
/// </summary>
public sealed class PrescreenRulePeriodTests
{
    private static readonly string[] ExpectedRuleKeys =
    [
        "prepPeriodApproval",
        "suspiciousKeywords",
        "unexpectedAccountPair",
        "trailingZeros",
        "weekendPosting",
        "weekendApproval",
        "holidayPosting",
        "holidayApproval",
        "blankDescription",
        // 規則清單沒有 backdatedPosting。第四步照舊版也沒有 rarePreparer 與 rareAccount。
        "nonAuthorizedPreparer"
    ];

    private static readonly IReadOnlyDictionary<string, RuleOracle> FourRowOracle =
        new Dictionary<string, RuleOracle>(StringComparer.Ordinal)
        {
            ["prepPeriodApproval"] = new(2, 1, 50.0m),
            ["suspiciousKeywords"] = new(2, 1, 50.0m),
            ["trailingZeros"] = new(2, 1, 50.0m),
            ["weekendPosting"] = new(2, 1, 50.0m),
            ["weekendApproval"] = new(2, 1, 50.0m),
            ["holidayPosting"] = new(2, 1, 50.0m),
            ["holidayApproval"] = new(4, 2, 100.0m),
            ["blankDescription"] = new(1, 1, 25.0m)
        };

    [Fact]
    public async Task PrescreenRun_RulePeriod_Sqlite_MatchesFourRowHandComputedOracle()
    {
        using var host = new HandlerTestHost();
        await SetupFourRowProjectAsync(host, "sqlite");

        var data = await host.DispatchAsync("prescreen.run");

        AssertFourRowOracle(data);
    }

    [Fact]
    public async Task MappingCommit_EmptyEffectivePeriod_RejectsBeforePrescreen()
    {
        using var host = new HandlerTestHost();
        var exception = await Assert.ThrowsAsync<JetActionException>(() =>
            InlineWorkbookProject.SetupAsync(
                host,
                BuildFourRowGl,
                prepStartDate: "2026-12-31",
                holidays: ["2026-03-08"],
                periodStart: "2026-01-01",
                periodEnd: "2026-12-31",
                validateForDownstream: true));

        Assert.Equal(JetErrorCodes.EmptyGl, exception.Code);
        // 使用者看到的錯誤訊息寫出 GL 沒有可測試的分錄，而且不寫「保存」。
        Assert.Contains("GL 沒有可測試的分錄", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("保存", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PrescreenRun_RulePeriod_CrossYearPeriod_IncludesBothBoundariesAndExcludesOutsideRows()
    {
        using var host = new HandlerTestHost();
        await InlineWorkbookProject.SetupAsync(
            host,
            BuildCrossYearGl,
            prepStartDate: "2025-01-01",
            holidays: ["2024-12-31"],
            periodStart: "2024-12-31",
            periodEnd: "2025-01-01",
            validateForDownstream: true);

        var data = await host.DispatchAsync("prescreen.run");
        var rulePeriod = data.GetProperty("rulePeriod");
        var rules = ReadRules(rulePeriod);

        // 四列來源中，只有落在期間兩端邊界上的兩列屬於納入測試的分錄。
        // 另外兩列在期間外，刻意設計成一旦被納入，就會改變下列預期值。
        Assert.Equal(2, rulePeriod.GetProperty("population").GetInt64());
        AssertApplicable(rules["prepPeriodApproval"], new RuleOracle(1, 1, 50.0m));
        AssertApplicable(rules["blankDescription"], new RuleOracle(1, 1, 50.0m));
        // 第四步照舊版沒有編製分錄較少的人員與使用較少的科目，所以期間邊界改用上面兩條規則，
        // 以及下面兩條零命中的規則核對。
        AssertApplicable(rules["suspiciousKeywords"], new RuleOracle(0, 0, 0.0m));
        AssertApplicable(rules["weekendPosting"], new RuleOracle(0, 0, 0.0m));
    }

    [Fact]
    public async Task ProjectLoad_SummaryWithoutRulePeriod_ReplaysWithoutFabricatingIt()
    {
        using var host = new HandlerTestHost();
        var projectId = await InlineWorkbookProject.SetupAsync(host, BuildFourRowGl);
        await SavePrescreenSummaryWithoutRulePeriodAsync(host, projectId);

        var loaded = await host.DispatchAsync(
            "project.load",
            JsonSerializer.Serialize(new { projectId }));

        var resumed = loaded.GetProperty("prescreenResult");
        Assert.Equal(7, resumed.GetProperty("suspiciousKeywords").GetProperty("count").GetInt64());
        Assert.False(resumed.TryGetProperty("rulePeriod", out _));
    }

    [Fact]
    public async Task PrescreenRun_RulePeriod_EmitsExactlyTheArchitectureWireKeys()
    {
        using var host = new HandlerTestHost();
        await SetupFourRowProjectAsync(host, "sqlite");

        var data = await host.DispatchAsync("prescreen.run");
        var rulePeriod = data.GetProperty("rulePeriod");
        var rules = rulePeriod.GetProperty("rules").EnumerateArray().ToArray();

        AssertPropertyNames(RulePeriodWireKeys.Block, rulePeriod);
        Assert.All(rules, rule => AssertPropertyNames(RulePeriodWireKeys.RuleRow, rule));
    }

    private static Task<string> SetupFourRowProjectAsync(
        HandlerTestHost host,
        string databaseProvider) =>
        InlineWorkbookProject.SetupAsync(
            host,
            BuildFourRowGl,
            prepStartDate: "2025-12-31",
            holidays: ["2025-03-08", "2025-03-09", "2025-12-31"],
            databaseProvider: databaseProvider,
            validateForDownstream: true);

    /// <summary>
    /// 建立手算用的 GL 資料，共四列、兩張傳票。
    /// A 的兩列同時命中期末後核准、關鍵字、六位連續零，以及週末與假日過帳。
    /// B 的兩列命中週末核准，只有第一列的摘要是空白。兩張傳票的核准日都是假日。
    /// 所有建立人員與科目的使用次數都不超過 11。第四步的規則清單沒有兩條較少使用規則，所以這裡不核對它們。
    /// </summary>
    private static void BuildFourRowGl(InlineGlWorkbookBuilder builder)
    {
        builder
            .WithColumns(
                "傳票號碼",
                "傳票項次",
                "傳票日期",
                "核准日期",
                "科目代號",
                "科目名稱",
                "摘要",
                "建立人員",
                "金額",
                "借方旗標")
            .AddRow(
                "JV-A", "1", "2025-03-08", "2025-12-31",
                "A100", "科目 A100", "調整分錄", "C01", "1000000.00", 1)
            .AddRow(
                "JV-A", "2", "2025-03-08", "2025-12-31",
                "A200", "科目 A200", "調整分錄", "C01", "1000000.00", 0)
            .AddRow(
                "JV-B", "1", "2025-03-10", "2025-03-09",
                "A300", "科目 A300", null, "C02", "12.34", 1)
            .AddRow(
                "JV-B", "2", "2025-03-10", "2025-03-09",
                "A400", "科目 A400", "一般分錄", "C02", "12.34", 0);
    }

    private static void BuildCrossYearGl(InlineGlWorkbookBuilder builder)
    {
        builder
            .WithColumns(
                "傳票號碼",
                "傳票項次",
                "傳票日期",
                "核准日期",
                "科目代號",
                "科目名稱",
                "摘要",
                "建立人員",
                "金額",
                "借方旗標")
            .AddRow(
                "JV-BEFORE", "1", "2024-12-30", "2025-01-02",
                "X100", "界外前", null, "X01", "12.34", 1)
            .AddRow(
                "JV-START", "1", "2024-12-31", "2024-12-31",
                "X200", "期初邊界", null, "X02", "12.34", 1)
            .AddRow(
                "JV-END", "1", "2025-01-01", "2025-01-01",
                "X300", "期末邊界", "一般分錄", "X03", "12.34", 1)
            .AddRow(
                "JV-AFTER", "1", "2025-01-02", "2025-01-02",
                "X400", "界外後", null, "X04", "12.34", 1);
    }

    private static void AssertFourRowOracle(JsonElement data)
    {
        var rulePeriod = data.GetProperty("rulePeriod");
        Assert.Equal(4, rulePeriod.GetProperty("population").GetInt64());

        var orderedRules = rulePeriod.GetProperty("rules").EnumerateArray().ToArray();
        Assert.Equal(
            ExpectedRuleKeys,
            orderedRules.Select(rule => rule.GetProperty("key").GetString()).ToArray());

        var rules = ReadRules(rulePeriod);
        foreach (var (key, expected) in FourRowOracle)
        {
            AssertApplicable(rules[key], expected);
        }

        // 第四步與第五步對同一條規則要給同一個不適用原因，句子要寫出缺什麼、到哪裡補。
        // 預期值寫的是規則需求表裡的句子。
        AssertNotApplicable(
            rules["unexpectedAccountPair"],
            "科目配對中尚無任何科目設定分類，請先到「資料驗證與測試」設定。");
        AssertNotApplicable(
            rules["nonAuthorizedPreparer"],
            "尚未匯入授權編製人員清單，請先到「匯入資料」匯入。");
    }

    private static IReadOnlyDictionary<string, JsonElement> ReadRules(JsonElement rulePeriod) =>
        rulePeriod.GetProperty("rules")
            .EnumerateArray()
            .ToDictionary(
                rule => rule.GetProperty("key").GetString()!,
                rule => rule,
                StringComparer.Ordinal);

    private static void AssertApplicable(JsonElement rule, RuleOracle expected)
    {
        Assert.Equal(JsonValueKind.Null, rule.GetProperty("naReason").ValueKind);
        Assert.Equal(expected.HitLines, rule.GetProperty("hitLines").GetInt64());
        Assert.Equal(expected.HitVouchers, rule.GetProperty("hitVouchers").GetInt64());
        Assert.Equal(expected.RatePct, rule.GetProperty("ratePct").GetDecimal());
    }

    private static void AssertNotApplicable(JsonElement rule, string expectedReason)
    {
        Assert.Equal(expectedReason, rule.GetProperty("naReason").GetString());
        Assert.Equal(JsonValueKind.Null, rule.GetProperty("hitLines").ValueKind);
        Assert.Equal(JsonValueKind.Null, rule.GetProperty("hitVouchers").ValueKind);
        Assert.Equal(JsonValueKind.Null, rule.GetProperty("ratePct").ValueKind);
    }

    private static void AssertPropertyNames(
        IReadOnlyList<string> expected,
        JsonElement element)
    {
        Assert.Equal(
            expected.OrderBy(name => name, StringComparer.Ordinal).ToArray(),
            element.EnumerateObject()
                .Select(property => property.Name)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray());
    }

    private static async Task SavePrescreenSummaryWithoutRulePeriodAsync(
        HandlerTestHost host,
        string projectId)
    {
        var resultId = Guid.NewGuid().ToString("N");
        var generatedUtc = DateTimeOffset.UtcNow;
        var summaryJson = JsonSerializer.Serialize(new
        {
            suspiciousKeywords = new { status = "V", count = 7 },
            resultRef = new
            {
                resultId,
                generatedUtc,
                logicVersion = RuleLogicVersions.Prescreen
            }
        });

        var resultStore = new LocalResultStore(
            new SqliteProjectDatabase(new JetProjectFolder(host.ProjectsRoot)));
        await resultStore.SaveAsync(
            projectId,
            new ResultRecord(resultId, ResultKind.Prescreen, generatedUtc, summaryJson),
            CancellationToken.None);
    }

    private sealed record RuleOracle(
        long HitLines,
        long HitVouchers,
        decimal RatePct);
}
