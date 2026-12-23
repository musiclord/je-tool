using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// query.filterHitsPage 分頁讀取測試。
/// 每個測試自建 host（filter.commit 會改變狀態，不可共用唯讀 fixture）。
///
/// 測試方式結合狀態轉換（先提交情境再逐頁讀取）與獨立重算核對：
///   - 完整逐頁讀完的分錄筆數，應等於 filter_hit 中 scenario_id 為 1 的列數，
///     也等於對示範資料 gl 的獨立 SQL 重算結果（nonAuthorizedPreparer 對應「未授權者」分錄）。
///     重算不是用 C# 重寫規則，所以可以當作獨立的預期答案。
///   - 選用示範資料確實有命中的 nonAuthorizedPreparer 情境，避免命中數是 0 時測試也照樣通過。
/// </summary>
public sealed class FilterHitsPageTests
{
    // 獨立重算：數示範資料中建立人員為「未授權者」的分錄。
    private const string NonAuthorizedRecount =
        "SELECT COUNT(*) FROM gl g " +
        "WHERE g.created_by = '未授權者';";

    private static string ScenarioPayload(string name) =>
        JsonSerializer.Serialize(new
        {
            scenarios = new[] { new {
                name, rationale = "test",
                groups = new[] { new { join = "and", conditions = new[] {
                    // 用示範資料中整張傳票兩列皆命中的非授權編製人員。
                    new { join = "and", type = "prescreen", prescreenKey = "nonAuthorizedPreparer" } } } } } }
        });

    [Fact]
    public async Task WalkAllPages_EqualsHitSet_NoGapNoDup()
    {
        using var host = new HandlerTestHost();
        var ctx = await DemoProjectPipeline.SetupAsync(host);
        await host.DispatchAsync("filter.commit", ScenarioPayload("非授權編製人員"));

        // 使用較小的 pageSize（命中數大於 7 會跨多頁）強制走到續頁邏輯，完整讀完後以傳票號碼與項次確認沒有重複。
        var keys = new List<string>();
        string? cursor = null;
        do
        {
            var page = await host.DispatchAsync("query.filterHitsPage",
                JsonSerializer.Serialize(new { scenarioPosition = 1, cursor, pageSize = 7 }));
            foreach (var r in page.GetProperty("rows").EnumerateArray())
            {
                keys.Add($"{r.GetProperty("voucherNumber").GetString()}|{r.GetProperty("lineItem").GetString()}");
            }

            var nc = page.GetProperty("nextCursor");
            cursor = nc.ValueKind == JsonValueKind.Null ? null : nc.GetString();
        } while (cursor is not null);

        var hits = await DemoProjectPipeline.QueryScalarAsync(host, ctx.ProjectId,
            "SELECT COUNT(*) FROM filter_hit WHERE scenario_id = 1;");
        var recount = await DemoProjectPipeline.QueryScalarAsync(host, ctx.ProjectId, NonAuthorizedRecount);

        Assert.True(hits > 0); // 確認示範資料真的有命中，避免 0 筆時測試也照樣通過
        Assert.Equal(recount, hits);
        Assert.Equal(hits, keys.Count);                       // 逐頁讀取不漏也不多
        Assert.Equal(keys.Count, keys.Distinct().Count());    // 每列唯一（由 entry_id 游標維持穩定順序）
    }

    [Fact]
    public async Task LazyMaterialize_WhenResultEmptyButScenarioExists_BackfillsThenReturns()
    {
        // 惰性補算：情境定義留在 filter_scenario，但 filter_hit 已清空（模擬開啟案件時規則升版、結果還沒重算的狀態），
        // 呼叫 filterHitsPage 取頁前應重用 materializer 補算後再回傳，且筆數仍等於獨立重算結果。
        using var host = new HandlerTestHost();
        var ctx = await DemoProjectPipeline.SetupAsync(host);
        await host.DispatchAsync("filter.commit", ScenarioPayload("非授權編製人員"));

        // 結果要用產品本身的流程讓它失效，同時保留情境定義，所以這裡不直接手動刪表。
        // 上游修改會清除下游，改行事曆會連情境一起清掉，所以這裡改用開啟案件時規則升版的方式整批取代情境。
        await SavedScenarioReplay.ReplaceLikeRuleUpgradeAsync(host, ctx.ProjectId);
        Assert.Equal(0, await DemoProjectPipeline.QueryScalarAsync(host, ctx.ProjectId,
            "SELECT COUNT(*) FROM filter_hit;"));

        var page = await host.DispatchAsync("query.filterHitsPage",
            JsonSerializer.Serialize(new { scenarioPosition = 1, pageSize = 500 }));
        var rowCount = page.GetProperty("rows").EnumerateArray().Count();

        var recount = await DemoProjectPipeline.QueryScalarAsync(host, ctx.ProjectId, NonAuthorizedRecount);
        Assert.True(recount > 0);
        Assert.Equal(recount, rowCount);
    }

    [Fact]
    public async Task MissingScenarioPosition_ThrowsActionError()
    {
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host);

        await Assert.ThrowsAnyAsync<System.Exception>(() => host.DispatchAsync(
            "query.filterHitsPage", JsonSerializer.Serialize(new { pageSize = 200 })));
    }
}
