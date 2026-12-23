using System.Linq;
using System.Text.Json;
using JET.Domain;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// query.highRiskSummaryVoucherPage 分頁讀取測試。
/// 每個測試自建 host（filter.commit 會改變狀態，不可共用唯讀 fixture）。
///
/// 測試先提交多個情境，再逐頁讀取傳票矩陣，並用獨立的 SQL 彙總重算核對結果。預期值不用 C# 重寫一次規則，避免拿程式驗證自己：
///   - 預期的命中傳票：排除 NULL 後不重複的 voucher_number 升冪清單與總數。
///   - 預期的 matchedPositions：每張傳票對應的不重複 scenario_id 升冪清單，提交時情境編號等於位置。
///   - 預期的 voucherTotal：每張傳票的 SUM(debit_amount_scaled)，示範資料的 moneyScale 是 10000，和 ValidateRun 測試的慣例相同。
///   - 兩段查詢的分頁：用較小的 pageSize 跨頁讀取，確認讀到的結果和獨立重算一致，沒有遺漏，傳票號碼也嚴格升冪、沒有重複。
///     每張傳票的位置清單也要和獨立重算逐筆相等，表示第二段查詢的鍵範圍和第一段一致。
/// </summary>
public sealed class HighRiskSummaryVoucherPageTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(2, 1)]
    [InlineData(1, 0)]
    [InlineData(1, 2)]
    public async Task SavedConditionPositionOutsideDefinition_ReturnsStaleResult(int group, int condition)
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);
        await host.DispatchAsync("filter.commit", ThreeScenarioPayload());
        var loaded = await host.DispatchAsync("project.load", JsonSerializer.Serialize(new { projectId = context.ProjectId }));
        var scenarioRevision = loaded.GetProperty("filterResultRef").GetProperty("revision").GetString();
        var page = await host.DispatchAsync("query.filterVoucherPage", JsonSerializer.Serialize(new { scenarioPosition = 1, scenarioRevision }));
        var voucherNumber = page.GetProperty("rows")[0].GetProperty("voucherNumber").GetString();
        var database = new SqliteProjectDatabase(new JetProjectFolder(host.ProjectsRoot));
        await using (var connection = database.CreateConnection(context.ProjectId))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE filter_hit_condition SET group_no = @group, condition_no = @condition WHERE scenario_id = 1;";
            command.AddWithValue("@group", group);
            command.AddWithValue("@condition", condition);
            Assert.True(await command.ExecuteNonQueryAsync() > 0);
        }

        var exception = await Assert.ThrowsAsync<JetActionException>(() => host.DispatchAsync("query.filterVoucherRowsPage", JsonSerializer.Serialize(new
        {
            scenarioPosition = 1, scenarioRevision, voucherNumber,
            queryRevision = page.GetProperty("queryRevision").GetString()
        })));

        Assert.Equal(JetErrorCodes.StaleResult, exception.Code);
    }

    private const int DemoMoneyScale = 10_000;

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

    private sealed record WalkedRow(string VoucherNumber, decimal VoucherTotal, int[] MatchedPositions);

    /// <summary>逐頁帶 nextCursor 讀完 query.highRiskSummaryVoucherPage，回傳串起來的完整清單。</summary>
    private static async Task<List<WalkedRow>> WalkAsync(HandlerTestHost host, int pageSize)
    {
        var all = new List<WalkedRow>();
        string? cursor = null;
        do
        {
            var page = await host.DispatchAsync("query.highRiskSummaryVoucherPage",
                JsonSerializer.Serialize(new { cursor, pageSize }));
            foreach (var r in page.GetProperty("rows").EnumerateArray())
            {
                all.Add(new WalkedRow(
                    r.GetProperty("voucherNumber").GetString()!,
                    r.GetProperty("voucherTotal").GetDecimal(),
                    r.GetProperty("matchedPositions").EnumerateArray().Select(p => p.GetInt32()).ToArray()));
            }

            var nextCursor = page.GetProperty("nextCursor");
            cursor = nextCursor.ValueKind == JsonValueKind.Null ? null : nextCursor.GetString();
        } while (cursor is not null);

        return all;
    }

    [Fact]
    public async Task Walk_HitVoucherSet_PositionsAndTotal_EqualIndependentRecount()
    {
        using var host = new HandlerTestHost();
        var ctx = await DemoProjectPipeline.SetupAsync(host);
        await host.DispatchAsync("filter.commit", ThreeScenarioPayload());

        // 用較小的 pageSize 強制跨頁，讓第一段查詢走到 keyset 的續頁分支，第二段查詢走到 (@lo,@hi] 範圍。
        const int pageSize = 7;
        var walked = await WalkAsync(host, pageSize);

        // 預期的命中傳票：排除 NULL 後不重複的 voucher_number 升冪清單。
        var expectedDocs = (await DemoProjectPipeline.QueryStringListAsync(host, ctx.ProjectId,
            "SELECT DISTINCT g.voucher_number FROM filter_hit r " +
            "JOIN gl g ON g.entry_id = r.entry_id " +
            "WHERE g.voucher_number IS NOT NULL ORDER BY g.voucher_number;"))
            .Select(d => d!).ToList();

        var walkedDocs = walked.Select(w => w.VoucherNumber).ToList();

        // 結果要真的超過一頁，才證明得了兩段查詢的 keyset 分頁，否則只讀一頁也可能看似通過。
        Assert.True(walkedDocs.Count > pageSize,
            $"母體須跨頁(>{pageSize} 傳票)才能證明 keyset 分頁,實得 {walkedDocs.Count}。");

        // 沒有遺漏：逐頁讀到的結果和完整重算的值與順序完全一致。
        Assert.Equal(expectedDocs, walkedDocs);

        // 沒有重複：傳票號碼嚴格升冪，每張只出現一次。
        Assert.Equal(walkedDocs.OrderBy(d => d, StringComparer.Ordinal).ToList(), walkedDocs);
        Assert.Equal(walkedDocs.Distinct().Count(), walkedDocs.Count);

        // 逐張核對：matchedPositions 等於獨立重算的不重複 scenario_id，提交時情境編號等於位置。voucherTotal 等於重算的借方合計。
        foreach (var row in walked)
        {
            var expectedPositions = (await DemoProjectPipeline.QueryStringListAsync(host, ctx.ProjectId,
                    "SELECT DISTINCT r.scenario_id FROM filter_hit r " +
                    "JOIN gl g ON g.entry_id = r.entry_id " +
                    "WHERE g.voucher_number = @doc ORDER BY r.scenario_id;",
                    ("@doc", row.VoucherNumber)))
                .Select(s => int.Parse(s!)).ToArray();
            Assert.Equal(expectedPositions, row.MatchedPositions);

            var totalScaled = await DemoProjectPipeline.QueryScalarAsync(host, ctx.ProjectId,
                "SELECT COALESCE(SUM(g.debit_amount_scaled), 0) FROM gl g " +
                "WHERE g.voucher_number = @doc;",
                ("@doc", row.VoucherNumber));
            Assert.Equal((decimal)totalScaled / DemoMoneyScale, row.VoucherTotal);
        }

        // 至少有一張傳票同時命中位置 1 與 2。廣域金額涵蓋全部分錄，所以一定和 nonAuthorizedPreparer 有交集，
        // 這可以證明一張傳票的 matchedPositions 能同時記錄多個情境。
        Assert.Contains(walked, w => w.MatchedPositions.Length >= 2);
        // 0 命中情境（位置 3）不應出現在任何傳票的 matchedPositions 中。
        Assert.DoesNotContain(walked, w => w.MatchedPositions.Contains(3));
    }

    [Fact]
    public async Task NoHits_ReturnsEmptyPage_AndNullCursor()
    {
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host);

        // 還沒提交任何情境時 filter_hit 是空的，傳票矩陣要回傳空頁，nextCursor 是 null。
        var page = await host.DispatchAsync("query.highRiskSummaryVoucherPage");
        Assert.Equal(0, page.GetProperty("rows").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("nextCursor").ValueKind);
    }

    [Fact]
    public async Task LazyMaterialize_WhenResultEmptyButScenariosExist_BackfillsThenPages()
    {
        using var host = new HandlerTestHost();
        var ctx = await DemoProjectPipeline.SetupAsync(host);
        await host.DispatchAsync("filter.commit", ThreeScenarioPayload());

        // 透過正式流程讓結果失效，但保留情境定義。
        // 上游修改會清除下游，行事曆修改會連情境一起清掉，所以這裡改用開啟案件時規則升版的做法，整批取代情境。
        await SavedScenarioReplay.ReplaceLikeRuleUpgradeAsync(host, ctx.ProjectId);
        Assert.Equal(0, await DemoProjectPipeline.QueryScalarAsync(host, ctx.ProjectId,
            "SELECT COUNT(*) FROM filter_hit;"));

        // 讀第一頁時要觸發惰性補算，並回傳有命中的傳票。
        var walked = await WalkAsync(host, 200);
        Assert.True(walked.Count > 0, "惰性補算後應有命中傳票");

        var expectedCount = await DemoProjectPipeline.QueryScalarAsync(host, ctx.ProjectId,
            "SELECT COUNT(DISTINCT g.voucher_number) FROM filter_hit r " +
            "JOIN gl g ON g.entry_id = r.entry_id WHERE g.voucher_number IS NOT NULL;");
        Assert.Equal(expectedCount, walked.Count);
    }

    [Fact]
    public async Task MalformedCursor_ThrowsInvalidPayload()
    {
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host);

        var ex = await Assert.ThrowsAsync<JetActionException>(() =>
            host.DispatchAsync("query.highRiskSummaryVoucherPage",
                JsonSerializer.Serialize(new { cursor = "!!!not-base64!!!" })));
        Assert.Equal(JetErrorCodes.InvalidPayload, ex.Code);
    }
}
