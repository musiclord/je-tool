using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using JET.Application;
using JET.Domain;
using JET.Infrastructure;
using JET.Tests.Infrastructure;
using Xunit;
using static JET.Tests.Application.ResultInvalidationTestSupport;

namespace JET.Tests.Application;

/// <summary>非工作日設定真的改變時，相關結果會失效，只換成等價的寫法時則保留結果。</summary>
public sealed class ResultInvalidationNonWorkingDaysTests
{
    /// <summary>
    /// 非工作日設定真的改變時，能觀察到的狀態必須和重新匯入行事曆時一致。
    /// 預期驗證結果保留、預篩選結果失效、已儲存情境被清掉，重新儲存情境後惰性補算出的命中是空的。
    /// </summary>
    [Theory]
    [InlineData("sqlite")]
    public async Task ChangeNonWorkingDays_AfterRunsAndFilterCommit_InvalidatesDependentResultsAfterReopen(
        string databaseProvider)
    {
        using var root = new TempProjectRoot();
        string projectId;

        using (var host = new HandlerTestHost(projectsRootPath: root.Path))
        {
            var context = await DemoProjectPipeline.SetupAsync(host, databaseProvider: databaseProvider);
            projectId = context.ProjectId;

            await host.DispatchAsync("calendar.setNonWorkingDays", """{ "days": [0, 1, 2, 3, 4, 5, 6] }""");
            await host.DispatchAsync("validate.run");
            await host.DispatchAsync("prescreen.run");
            await CommitWeekendScenarioAsync(host);

            var before = await host.DispatchAsync(
                "query.filterHitsPage", """{ "scenarioPosition": 1, "pageSize": 500 }""");
            Assert.NotEmpty(before.GetProperty("rows").EnumerateArray());

            await host.DispatchAsync("calendar.setNonWorkingDays", """{ "days": [] }""");
        }

        using var reopened = new HandlerTestHost(projectsRootPath: root.Path);
        var loaded = await LoadAsync(reopened, projectId);

        Assert.NotEqual(JsonValueKind.Null, LatestResultKind(loaded, "validate"));
        Assert.Equal(JsonValueKind.Null, LatestResultKind(loaded, "prescreen"));
        // 上游修改會清除下游：改非工作日會清掉已儲存情境，重新儲存後命中才依新設定計算。
        Assert.Empty(loaded.GetProperty("filterScenarios").EnumerateArray());
        await CommitWeekendScenarioAsync(reopened);

        var after = await reopened.DispatchAsync(
            "query.filterHitsPage", """{ "scenarioPosition": 1, "pageSize": 500 }""");
        Assert.Empty(after.GetProperty("rows").EnumerateArray());
    }

    /// <summary>
    /// 排序與重複值不同，但正規化後的集合相同時，設定仍算等價，這時不能誤清已有的結果。
    /// </summary>
    [Theory]
    [InlineData("sqlite")]
    public async Task SaveEquivalentNonWorkingDays_AfterRunsAndFilterCommit_PreservesResults(
        string databaseProvider)
    {
        using var root = new TempProjectRoot();
        string projectId;

        using (var host = new HandlerTestHost(projectsRootPath: root.Path))
        {
            var context = await DemoProjectPipeline.SetupAsync(host, databaseProvider: databaseProvider);
            projectId = context.ProjectId;

            await host.DispatchAsync("validate.run");
            await host.DispatchAsync("prescreen.run");
            await CommitWeekendScenarioAsync(host);

            await host.DispatchAsync(
                "calendar.setNonWorkingDays", """{ "days": [6, 0, 6] }""");
        }

        using var reopened = new HandlerTestHost(projectsRootPath: root.Path);
        var loaded = await LoadAsync(reopened, projectId);

        Assert.NotEqual(JsonValueKind.Null, LatestResultKind(loaded, "validate"));
        Assert.NotEqual(JsonValueKind.Null, LatestResultKind(loaded, "prescreen"));
        Assert.Single(loaded.GetProperty("filterScenarios").EnumerateArray());

        var hits = await reopened.DispatchAsync(
            "query.filterHitsPage", """{ "scenarioPosition": 1, "pageSize": 500 }""");
        Assert.NotEmpty(hits.GetProperty("rows").EnumerateArray());
    }
}
