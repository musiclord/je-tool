using System.Text.Json;
using JET.Domain;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

public sealed class PrescreenPageTests
{

    [Fact]
    public async Task WalkAllPages_MatchesPrescreenRunCount_AndEntryIdsAreStrictlyIncreasing()
    {
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host);
        var run = await host.DispatchAsync("prescreen.run");
        var expected = run.GetProperty("suspiciousKeywords").GetProperty("count").GetInt64();

        string? cursor = null;
        var ids = new List<long>();
        do
        {
            var page = await host.DispatchAsync(
                "query.prescreenPage",
                JsonSerializer.Serialize(new { ruleKey = PrescreenRuleKeys.SuspiciousKeywords, cursor, pageSize = 2 }));
            ids.AddRange(page.GetProperty("rows").EnumerateArray().Select(row => row.GetProperty("entryId").GetInt64()));
            cursor = page.GetProperty("nextCursor").ValueKind == JsonValueKind.Null
                ? null
                : page.GetProperty("nextCursor").GetString();
        }
        while (cursor is not null);

        Assert.Equal(expected, (long)ids.Count);
        Assert.Equal(ids.OrderBy(id => id).ToArray(), ids);
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    // 明細是照目前的總帳重新查出來的。預篩選結果被上游修改清掉之後，列出的分錄就和存下的筆數對不上，所以不列明細，重新執行預篩選後才再列出。
    [Fact]
    public async Task Page_AfterUpstreamMutationClearsPrescreenResult_ListsNoEntriesUntilPrescreenRunsAgain()
    {
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host);
        await host.DispatchAsync("prescreen.run");
        var before = await host.DispatchAsync(
            "query.prescreenPage", JsonSerializer.Serialize(new { ruleKey = PrescreenRuleKeys.SuspiciousKeywords }));
        Assert.NotEmpty(before.GetProperty("rows").EnumerateArray());

        var mutation = await host.DispatchAsync("calendar.setNonWorkingDays", """{ "days": [5, 6] }""");
        Assert.True(mutation.GetProperty("invalidatedResults").GetProperty("prescreen").GetBoolean());

        var error = await Assert.ThrowsAsync<JetActionException>(() => host.DispatchAsync(
            "query.prescreenPage", JsonSerializer.Serialize(new { ruleKey = PrescreenRuleKeys.SuspiciousKeywords })));
        Assert.Equal(JetErrorCodes.StaleResult, error.Code);
        Assert.Contains("預篩選", error.Message, StringComparison.Ordinal);

        var rerun = await host.DispatchAsync("prescreen.run");
        var after = await host.DispatchAsync(
            "query.prescreenPage", JsonSerializer.Serialize(new { ruleKey = PrescreenRuleKeys.SuspiciousKeywords }));
        Assert.Equal(
            rerun.GetProperty("suspiciousKeywords").GetProperty("count").GetInt64(),
            after.GetProperty("totalCount").GetInt64());
    }

    // 最新一筆預篩選結果是舊版規則算的，開啟案件時不會交給畫面，明細也不列。
    [Fact]
    public async Task Page_LatestPrescreenResultFromOldRuleLogic_ListsNoEntries()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);
        await host.DispatchAsync("prescreen.run");
        var database = new SqliteProjectDatabase(new JetProjectFolder(host.ProjectsRoot));
        await new LocalResultStore(database).SaveAsync(
            context.ProjectId,
            new ResultRecord(
                "stale-prescreen-run",
                ResultKind.Prescreen,
                DateTimeOffset.UtcNow.AddMinutes(1),
                """{"resultRef":{"logicVersion":"prescreen-stale"}}"""),
            CancellationToken.None);

        var error = await Assert.ThrowsAsync<JetActionException>(() => host.DispatchAsync(
            "query.prescreenPage", JsonSerializer.Serialize(new { ruleKey = PrescreenRuleKeys.SuspiciousKeywords })));

        Assert.Equal(JetErrorCodes.StaleResult, error.Code);
    }

    [Fact]
    public async Task UnknownRuleKey_IsRejectedBeforeRepositoryExecution()
    {
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host);

        using var payload = JsonDocument.Parse("{\"ruleKey\":\"preparerSummary\"}");
        var error = await Assert.ThrowsAsync<JetActionException>(() =>
            host.Dispatcher.DispatchAsync(
                "query.prescreenPage",
                payload.RootElement,
                CancellationToken.None));

        Assert.Equal(JetErrorCodes.InvalidPayload, error.Code);
    }

    [Fact]
    public async Task MalformedCursor_IsRejected()
    {
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host);
        // 用現有的規則鍵。
        using var payload = JsonDocument.Parse("{\"ruleKey\":\"nonAuthorizedPreparer\",\"cursor\":\"not-base64\"}");

        var error = await Assert.ThrowsAsync<JetActionException>(() =>
            host.Dispatcher.DispatchAsync(
                "query.prescreenPage", payload.RootElement, CancellationToken.None));

        Assert.Equal(JetErrorCodes.InvalidPayload, error.Code);
    }
}
