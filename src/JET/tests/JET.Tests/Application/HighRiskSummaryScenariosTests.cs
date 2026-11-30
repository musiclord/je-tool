using System.Linq;
using System.Text.Json;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// query.highRiskSummaryScenarios 測試。
/// 每個測試自建 host（filter.commit 會改變狀態，不可共用唯讀 fixture）。
///
/// 測試先提交多個情境再查摘要，並用獨立重算核對結果：
///   - 每個位置的 voucherHitCount 要等於 filter_hit 連接 gl 後 COUNT(DISTINCT voucher_number) 的獨立重算結果，
///     rowHitCount 要等於 filter_hit 的 COUNT(*) 獨立重算結果。預期值不用 C# 重寫一次規則，避免拿程式驗證自己。
///   - 0 命中情境：提交一個刻意打不中的極高金額條件，確認它仍會列出，兩項計數都是 0。
///   - 惰性補算：清空 filter_hit 後不重新提交就直接查詢，仍要先補算，再回傳和獨立重算相等的結果。
/// </summary>
public sealed class HighRiskSummaryScenariosTests
{
    /// <summary>建立三個情境（位置 1 到 3）：會命中的 nonAuthorizedPreparer、會命中的廣域金額條件，以及 0 命中的極高金額條件。</summary>
    private static string ThreeScenarioPayload() =>
        JsonSerializer.Serialize(new
        {
            scenarios = new object[]
            {
                new {
                    name = "非授權編製人員", rationale = "命中情境",
                    groups = new[] { new { join = "and", conditions = new object[] {
                        // 用示範資料裡整張傳票兩列都命中的非授權編製人員。
                        new { join = "and", type = "prescreen", prescreenKey = "nonAuthorizedPreparer" } } } } },
                new {
                    name = "廣域金額", rationale = "命中情境",
                    groups = new[] { new { join = "and", conditions = new object[] {
                        new { join = "and", type = "fieldValue", field = "amount", @operator = "greaterThanOrEqual", value = "0", amountBasis = "absolute" } } } } },
                new {
                    name = "天價(打不中)", rationale = "0 命中情境",
                    groups = new[] { new { join = "and", conditions = new object[] {
                        new { join = "and", type = "fieldValue", field = "amount", @operator = "greaterThanOrEqual", value = "999999999999", amountBasis = "absolute" } } } } }
            }
        });

    private static long PositionOf(JsonElement scenarios, int position) =>
        scenarios.EnumerateArray().Single(s => s.GetProperty("position").GetInt32() == position).GetProperty("voucherHitCount").GetInt64();

    [Fact]
    public async Task Summary_CountsEqualIndependentRecount_AndZeroHitListed()
    {
        using var host = new HandlerTestHost();
        var ctx = await DemoProjectPipeline.SetupAsync(host);
        await host.DispatchAsync("filter.commit", ThreeScenarioPayload());

        var data = await host.DispatchAsync("query.highRiskSummaryScenarios");
        var scenarios = data.GetProperty("scenarios");

        // 三個情境都列出，依 position 升冪排列。
        var positions = scenarios.EnumerateArray().Select(s => s.GetProperty("position").GetInt32()).ToArray();
        Assert.Equal(new[] { 1, 2, 3 }, positions);
        Assert.Equal("非授權編製人員", scenarios[0].GetProperty("name").GetString());

        // 每個位置的兩項計數，都要等於直接從 filter_hit 重算的獨立 SQL 結果。
        foreach (var s in scenarios.EnumerateArray())
        {
            var pos = s.GetProperty("position").GetInt32();
            var voucherRecount = await DemoProjectPipeline.QueryScalarAsync(host, ctx.ProjectId,
                "SELECT COUNT(DISTINCT g.voucher_number) FROM filter_hit r " +
                "JOIN gl g ON g.entry_id = r.entry_id WHERE r.scenario_id = @pos;",
                ("@pos", pos));
            var rowRecount = await DemoProjectPipeline.QueryScalarAsync(host, ctx.ProjectId,
                "SELECT COUNT(*) FROM filter_hit WHERE scenario_id = @pos;",
                ("@pos", pos));

            Assert.Equal(voucherRecount, s.GetProperty("voucherHitCount").GetInt64());
            Assert.Equal(rowRecount, s.GetProperty("rowHitCount").GetInt64());
        }

        // 會命中的情境要確實有命中，避免什麼都沒算到也看似通過。
        Assert.True(PositionOf(scenarios, 1) > 0);
        Assert.True(PositionOf(scenarios, 2) > 0);

        // 0 命中情境（位置 3）仍會列出，兩項計數都是 0。
        var zeroHit = scenarios[2];
        Assert.Equal("天價(打不中)", zeroHit.GetProperty("name").GetString());
        Assert.Equal(0, zeroHit.GetProperty("voucherHitCount").GetInt64());
        Assert.Equal(0, zeroHit.GetProperty("rowHitCount").GetInt64());
    }

    [Fact]
    public async Task LazyMaterialize_WhenResultEmptyButScenariosExist_BackfillsThenCounts()
    {
        // 惰性補算：情境定義留在 filter_scenario，但 filter_hit 已清空（模擬重投影後尚未重跑 filter.commit），
        // 呼叫 highRiskSummaryScenarios 時，要先重用 materializer 補算，再回傳摘要。
        using var host = new HandlerTestHost();
        var ctx = await DemoProjectPipeline.SetupAsync(host);
        await host.DispatchAsync("filter.commit", ThreeScenarioPayload());

        // 透過正式流程讓結果失效，但保留情境定義，不用手動刪表代替產品的失效流程。
        // 上游修改會清除下游，行事曆修改會連情境一起清掉，所以這裡改用開案時規則升版的做法，整批取代情境。
        await SavedScenarioReplay.ReplaceLikeRuleUpgradeAsync(host, ctx.ProjectId);
        Assert.Equal(0, await DemoProjectPipeline.QueryScalarAsync(host, ctx.ProjectId,
            "SELECT COUNT(*) FROM filter_hit;"));

        var data = await host.DispatchAsync("query.highRiskSummaryScenarios");
        var scenarios = data.GetProperty("scenarios");

        // 補算後每個位置的 rowHitCount 都要等於從 filter_hit 重新算出的筆數，位置 1 的 nonAuthorizedPreparer 情境也仍要有命中。
        foreach (var s in scenarios.EnumerateArray())
        {
            var pos = s.GetProperty("position").GetInt32();
            var rowRecount = await DemoProjectPipeline.QueryScalarAsync(host, ctx.ProjectId,
                "SELECT COUNT(*) FROM filter_hit WHERE scenario_id = @pos;",
                ("@pos", pos));
            Assert.Equal(rowRecount, s.GetProperty("rowHitCount").GetInt64());
        }

        Assert.True(PositionOf(scenarios, 1) > 0, "惰性補算後 nonAuthorizedPreparer 應仍命中");
    }

    // 第五步的分錄筆數要和過往底稿相同。只用「未預期借貸組合」一個條件時，預覽、
    // 已存情境摘要與傳票清單都用整張命中傳票的分錄數（和 Criteria Selection 摘要同一個判斷）。其他情境維持直接符合的分錄數。
    // 獨立答案：傳票清單逐張列出的期間內全部分錄加總，走的是另一條 GROUP BY 查詢。
    [Fact]
    public async Task UnexpectedAccountPairAlone_ScreensCountWholeVoucherRows_OtherScenariosKeepDirectRows()
    {
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host);
        var pair = new
        {
            name = "未預期借貸組合", rationale = "整張傳票計數",
            groups = new[] { new { join = "and", conditions = new object[] {
                new { join = "and", type = "prescreen", prescreenKey = "unexpectedAccountPair" } } } }
        };
        var preparer = new
        {
            name = "非授權編製人員", rationale = "直接符合計數",
            groups = new[] { new { join = "and", conditions = new object[] {
                new { join = "and", type = "prescreen", prescreenKey = "nonAuthorizedPreparer" } } } }
        };

        var preview = (await host.DispatchAsync("filter.preview",
            JsonSerializer.Serialize(new { populationScope = "auditPeriod", scenario = pair }))).GetProperty("scenario");
        long wholeRows = 0, totalRows = 0;
        string? cursor = null;
        do
        {
            var page = await host.DispatchAsync("query.filterVoucherPage",
                JsonSerializer.Serialize(new { populationScope = "auditPeriod", scenario = pair, pageSize = 500, cursor }));
            foreach (var voucher in page.GetProperty("rows").EnumerateArray())
            {
                wholeRows += voucher.GetProperty("hitRowCount").GetInt64();
                totalRows += voucher.GetProperty("totalRowCount").GetInt64();
            }
            cursor = page.GetProperty("nextCursor").ValueKind == JsonValueKind.Null ? null : page.GetProperty("nextCursor").GetString();
        } while (cursor is not null);

        Assert.True(preview.GetProperty("countsWholeVoucherRows").GetBoolean());
        Assert.Equal(totalRows, wholeRows);
        Assert.Equal(totalRows, preview.GetProperty("summaryRowCount").GetInt64());
        Assert.True(totalRows > preview.GetProperty("count").GetInt64(), "示範資料每張傳票還有一列借方，整張傳票的分錄數應多於直接符合的列");

        await host.DispatchAsync("filter.commit", JsonSerializer.Serialize(new { scenarios = new object[] { pair, preparer } }));
        var scenarios = (await host.DispatchAsync("query.highRiskSummaryScenarios")).GetProperty("scenarios");
        Assert.True(scenarios[0].GetProperty("countsWholeVoucherRows").GetBoolean());
        Assert.Equal(totalRows, scenarios[0].GetProperty("summaryRowCount").GetInt64());
        Assert.Equal(preview.GetProperty("count").GetInt64(), scenarios[0].GetProperty("rowHitCount").GetInt64());
        Assert.False(scenarios[1].GetProperty("countsWholeVoucherRows").GetBoolean());
        Assert.Equal(scenarios[1].GetProperty("rowHitCount").GetInt64(), scenarios[1].GetProperty("summaryRowCount").GetInt64());
    }

    [Fact]
    public async Task NoScenarios_ReturnsEmptyList()
    {
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host);

        var data = await host.DispatchAsync("query.highRiskSummaryScenarios");
        Assert.Equal(0, data.GetProperty("scenarios").GetArrayLength());
    }
}
