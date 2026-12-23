using System.Globalization;
using System.Linq;
using System.Text.Json;
using JET.Domain;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// query.highRiskSummaryRowPage 分頁讀取測試。
/// 每個測試自建 host（filter.commit 會改變狀態，不可共用唯讀 fixture）。
///
/// 測試先提交多個情境，再逐頁讀取分錄列，並用獨立的 SQL 重算核對結果。預期值不用 C# 重寫一次規則，避免拿程式驗證自己：
///   - 預期的列：命中傳票的每一列分錄，包括本身沒有命中的列，依 entry_id 升冪排列，
///     也就是 SELECT entry_id FROM gl WHERE voucher_number IN (命中傳票集) 的結果。命中傳票是至少有一列在 filter_hit 的傳票。
///   - 預期的 matchedPositions：每列依 entry_id 查出不重複的 scenario_id 並升冪排列，提交時情境編號等於位置。未命中的列是空陣列。
///   - 重點：命中傳票裡沒有命中任何情境的分錄列仍要列出，matchedPositions 是空陣列，這一點也用獨立重算核對。
///   - 兩段查詢的分頁：用較小的 pageSize 跨頁讀取，確認讀到的結果和獨立重算完全一致，沒有遺漏，entry_id 也嚴格升冪、沒有重複。
///     每列的位置清單也要和獨立重算逐筆相等，表示第二段查詢的鍵範圍和第一段一致。
/// </summary>
public sealed class HighRiskSummaryRowPageTests
{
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

    /// <summary>
    /// 只命中借方列的單一情境（drCrOnly 為 debit）。每張平衡傳票都同時有借方與貸方，所以命中傳票裡的貸方列一定沒有命中，
    /// 可以穩定做出「命中傳票裡有未命中的列」的資料，未命中列的斷言就不必靠示範資料剛好符合。
    /// 金額大於等於 0 這類情境會命中全部的列，做不到這一點。
    /// </summary>
    private static string DebitOnlyPayload() =>
        JsonSerializer.Serialize(new
        {
            scenarios = new object[]
            {
                new {
                    name = "借方行", rationale = "行層子集命中情境",
                    groups = new[] { new { join = "and", conditions = new object[] {
                        new { join = "and", type = "drCrOnly", drCr = "debit" } } } } }
            }
        });

    private sealed record WalkedRow(long EntryId, decimal Amount, int[] MatchedPositions);

    /// <summary>逐頁帶 nextCursor 讀完 query.highRiskSummaryRowPage，回傳串起來的完整清單，每列附上反查得到的 entry_id。</summary>
    private static async Task<List<WalkedRow>> WalkAsync(
        HandlerTestHost host, string projectId, int pageSize)
    {
        // 回應不含 entry_id，但測試要用 entry_id 對照預期結果，所以用傳票號碼加項次這組唯一的值反查 entry_id。
        var all = new List<WalkedRow>();
        string? cursor = null;
        do
        {
            var page = await host.DispatchAsync("query.highRiskSummaryRowPage",
                JsonSerializer.Serialize(new { cursor, pageSize }));
            foreach (var r in page.GetProperty("rows").EnumerateArray())
            {
                var doc = r.GetProperty("voucherNumber").GetString();
                var lineItem = r.GetProperty("lineItem").GetString();
                var entryId = await ResolveEntryIdAsync(host, projectId, doc, lineItem);
                all.Add(new WalkedRow(
                    entryId,
                    r.GetProperty("amount").GetDecimal(),
                    r.GetProperty("matchedPositions").EnumerateArray().Select(p => p.GetInt32()).ToArray()));
            }

            var nextCursor = page.GetProperty("nextCursor");
            cursor = nextCursor.ValueKind == JsonValueKind.Null ? null : nextCursor.GetString();
        } while (cursor is not null);

        return all;
    }

    /// <summary>用傳票號碼與項次反查唯一的 entry_id，示範 GL 每張傳票裡的項次都不重複。</summary>
    private static async Task<long> ResolveEntryIdAsync(
        HandlerTestHost host, string projectId, string? doc, string? lineItem)
    {
        var ids = await DemoProjectPipeline.QueryStringListAsync(host, projectId,
            "SELECT entry_id FROM gl " +
            "WHERE voucher_number IS @doc AND line_item IS @line ORDER BY entry_id;",
            ("@doc", (object?)doc ?? DBNull.Value), ("@line", (object?)lineItem ?? DBNull.Value));
        Assert.Single(ids);
        return long.Parse(ids[0]!, CultureInfo.InvariantCulture);
    }

    private static async Task<List<long>> QueryLongListAsync(
        HandlerTestHost host, string projectId, string sql, params (string, object)[] parameters)
    {
        var raw = await DemoProjectPipeline.QueryStringListAsync(host, projectId, sql, parameters);
        return raw.Select(s => long.Parse(s!, CultureInfo.InvariantCulture)).ToList();
    }

    [Fact]
    public async Task Walk_HitVoucherAllRows_IncludingNonMatchedRows_EqualIndependentRecount()
    {
        using var host = new HandlerTestHost();
        var ctx = await DemoProjectPipeline.SetupAsync(host);
        await host.DispatchAsync("filter.commit", ThreeScenarioPayload());

        // 用較小的 pageSize 強制跨頁，讓第一段查詢走到 keyset 的續頁分支，第二段查詢走到 (@lo,@hi] 範圍。
        const int pageSize = 9;
        var walked = await WalkAsync(host, ctx.ProjectId, pageSize);

        // 預期的列：命中傳票的所有分錄列，包含沒有命中的列，依 entry_id 升冪排列。
        var expectedEntryIds = await QueryLongListAsync(host, ctx.ProjectId,
            "SELECT g.entry_id FROM gl g " +
            "WHERE g.voucher_number IN ( " +
            "    SELECT DISTINCT g2.voucher_number FROM filter_hit r " +
            "    JOIN gl g2 ON g2.entry_id = r.entry_id " +
            "    WHERE g2.voucher_number IS NOT NULL) " +
            "ORDER BY g.entry_id;");

        var walkedEntryIds = walked.Select(w => w.EntryId).ToList();

        // 結果要真的超過一頁，才證明得了兩段查詢的 keyset 分頁，否則只讀一頁也可能看似通過。
        Assert.True(walkedEntryIds.Count > pageSize,
            $"母體須跨頁(>{pageSize} 行)才能證明 keyset 分頁,實得 {walkedEntryIds.Count}。");

        // 沒有遺漏：逐頁讀到的結果和完整重算的值與順序完全一致。
        Assert.Equal(expectedEntryIds, walkedEntryIds);

        // 沒有重複：entry_id 嚴格升冪，每個只出現一次。
        Assert.Equal(walkedEntryIds.OrderBy(id => id).ToList(), walkedEntryIds);
        Assert.Equal(walkedEntryIds.Distinct().Count(), walkedEntryIds.Count);

        // 逐列核對：matchedPositions 等於獨立重算的不重複 scenario_id，提交時情境編號等於位置。金額等於 amount_scaled 換算後的值。
        foreach (var row in walked)
        {
            var expectedPositions = (await QueryLongListAsync(host, ctx.ProjectId,
                    "SELECT scenario_id FROM filter_hit " +
                    "WHERE entry_id = @id ORDER BY scenario_id;",
                    ("@id", row.EntryId)))
                .Select(p => (int)p).ToArray();
            Assert.Equal(expectedPositions, row.MatchedPositions);

            var amountScaled = await DemoProjectPipeline.QueryScalarAsync(host, ctx.ProjectId,
                "SELECT amount_scaled FROM gl WHERE entry_id = @id;",
                ("@id", row.EntryId));
            Assert.Equal((decimal)amountScaled / DemoMoneyScale, row.Amount);
        }

        // 0 命中情境（位置 3）不應出現在任何列的 matchedPositions 中。
        Assert.DoesNotContain(walked, w => w.MatchedPositions.Contains(3));
    }

    [Fact]
    public async Task Walk_NonMatchedRowsInHitVouchers_AreListed_WithEmptyPositions()
    {
        using var host = new HandlerTestHost();
        var ctx = await DemoProjectPipeline.SetupAsync(host);

        // 只提交命中借方列的情境，確保命中傳票裡一定有沒命中這個情境的貸方列。
        await host.DispatchAsync("filter.commit", DebitOnlyPayload());

        var walked = await WalkAsync(host, ctx.ProjectId, 200);
        Assert.NotEmpty(walked);

        // 獨立重算：在命中傳票的所有分錄列裡，找出不在 filter_hit 的未命中列 entry_id。
        var nonMatchedEntryIds = (await QueryLongListAsync(host, ctx.ProjectId,
            "SELECT g.entry_id FROM gl g " +
            "WHERE g.voucher_number IN ( " +
            "    SELECT DISTINCT g2.voucher_number FROM filter_hit r " +
            "    JOIN gl g2 ON g2.entry_id = r.entry_id " +
            "    WHERE g2.voucher_number IS NOT NULL) " +
            "  AND NOT EXISTS (SELECT 1 FROM filter_hit rr WHERE rr.entry_id = g.entry_id) " +
            "ORDER BY g.entry_id;")).ToHashSet();

        // 先確認前提成立：命中傳票裡確實有未命中的列，否則下面逐列的斷言等於沒有檢查。
        Assert.True(nonMatchedEntryIds.Count > 0,
            "demo 命中傳票內應存在未命中該情境的行,否則非命中行覆蓋無效。");

        var walkedByEntry = walked.ToDictionary(w => w.EntryId);

        // 每個未命中的列都要出現在分頁結果裡，而且 matchedPositions 是空陣列。
        foreach (var entryId in nonMatchedEntryIds)
        {
            Assert.True(walkedByEntry.ContainsKey(entryId),
                $"命中傳票內的非命中行 entry_id={entryId} 必須列出。");
            Assert.Empty(walkedByEntry[entryId].MatchedPositions);
        }

        // 反過來核對命中的列：它們的 matchedPositions 一定有值，證明空陣列只出現在未命中的列。
        var matchedEntryIds = (await QueryLongListAsync(host, ctx.ProjectId,
            "SELECT DISTINCT entry_id FROM filter_hit ORDER BY entry_id;")).ToHashSet();
        Assert.True(matchedEntryIds.Count > 0);
        foreach (var entryId in matchedEntryIds)
        {
            Assert.True(walkedByEntry.ContainsKey(entryId));
            Assert.NotEmpty(walkedByEntry[entryId].MatchedPositions);
        }
    }

    [Fact]
    public async Task NoHits_ReturnsEmptyPage_AndNullCursor()
    {
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host);

        // 還沒提交任何情境時 filter_hit 是空的，查詢要回傳空頁，nextCursor 是 null。
        var page = await host.DispatchAsync("query.highRiskSummaryRowPage");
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

        // 讀第一頁時要觸發惰性補算，並回傳命中傳票的所有分錄列。
        var walked = await WalkAsync(host, ctx.ProjectId, 200);
        Assert.True(walked.Count > 0, "惰性補算後應有命中傳票之行");

        var expectedCount = await DemoProjectPipeline.QueryScalarAsync(host, ctx.ProjectId,
            "SELECT COUNT(*) FROM gl g WHERE g.voucher_number IN ( " +
            "    SELECT DISTINCT g2.voucher_number FROM filter_hit r " +
            "    JOIN gl g2 ON g2.entry_id = r.entry_id " +
            "    WHERE g2.voucher_number IS NOT NULL);");
        Assert.Equal(expectedCount, walked.Count);
    }

    [Fact]
    public async Task MalformedCursor_ThrowsInvalidPayload()
    {
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host);

        var ex = await Assert.ThrowsAsync<JetActionException>(() =>
            host.DispatchAsync("query.highRiskSummaryRowPage",
                JsonSerializer.Serialize(new { cursor = "!!!not-base64!!!" })));
        Assert.Equal(JetErrorCodes.InvalidPayload, ex.Code);
    }
}
