using System.Text.Json;
using JET.Domain;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 測試 filter.commit 寫入的命中結果。filter.commit 保存情境後，
/// 必須把每個情境命中的 entry_id 寫入 filter_hit，筆數要等於獨立 SQL 重算的結果。
/// 任何一次重新投影（GL re-commit）都會讓這張表和同一組失效的結果一起清空。
///
/// 這組測試結合狀態轉換與獨立重算兩種核對方式：
///   - filter_hit 的命中數要等於對 gl 的獨立 SQL 重算。
///     這裡用 nonAuthorizedPreparer 情境（示範資料的「未授權者」分錄，示範 GL 一定有命中），
///     重算直接用建立人員名稱計數，沒有用 C# 重寫規則，所以不會拿程式自己的結果驗證自己。
///   - 失效檢查：重投影後 filter_hit 是空的，和 validation_result、prescreen_result 及抽樣一起失效。
/// 每個測試都會變更狀態，所以各自建立 host，不共用 DemoProjectFixture。
/// </summary>
public sealed class FilterHitMaterializeTests
{
    [Fact]
    public async Task SavedScenarioWithUnreadableStructure_QueryAndExportUseScenarioError()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);
        await host.DispatchAsync("filter.commit", ScenarioPayload("合成損壞情境"));
        var loaded = await host.DispatchAsync("project.load", JsonSerializer.Serialize(new { projectId = context.ProjectId }));
        var exportPayload = JsonSerializer.Serialize(new
        {
            validationResultId = loaded.GetProperty("validationResult").GetProperty("resultRef").GetProperty("resultId").GetString(),
            revision = loaded.GetProperty("filterResultRef").GetProperty("revision").GetString()
        });
        var database = new SqliteProjectDatabase(new JetProjectFolder(host.ProjectsRoot));
        await using (var connection = database.CreateConnection(context.ProjectId))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE filter_scenario SET definition_json = json_set(definition_json, '$.editorOrigins', json(@origins));";
            command.AddWithValue("@origins", """{"version":"two","groups":[{"cards":[null]}]}""");
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }

        foreach (var action in new[] { "query.highRiskSummaryScenarios", "export.criteriaSelectionReport" })
        {
            var exception = await Assert.ThrowsAsync<JetActionException>(() => host.DispatchAsync(action,
                action == "export.criteriaSelectionReport" ? exportPayload : "{}"));
            Assert.Equal(JetErrorCodes.InvalidScenario, exception.Code);
            Assert.DoesNotContain("two", exception.Message);
        }
    }

    // 重算時計算示範資料裡建立人員是「未授權者」的分錄數。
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
                    new { join = "and", type = "prescreen", prescreenKey = "nonAuthorizedPreparer" } } } }
            } }
        });

    [Fact]
    public async Task FilterCommit_MaterializesHitEntryIds_MatchingRecount()
    {
        using var host = new HandlerTestHost();
        var ctx = await DemoProjectPipeline.SetupAsync(host);

        await host.DispatchAsync("filter.commit", ScenarioPayload("非授權編製人員"));

        var hits = await DemoProjectPipeline.QueryScalarAsync(host, ctx.ProjectId,
            "SELECT COUNT(*) FROM filter_hit WHERE scenario_id = 1;");
        var recount = await DemoProjectPipeline.QueryScalarAsync(host, ctx.ProjectId, NonAuthorizedRecount);

        Assert.True(hits > 0); // 示範 GL 一定要有命中，以免兩邊都是 0 時誤判通過
        Assert.Equal(recount, hits);
    }

    [Fact]
    public async Task Reprojection_ClearsFilterHit()
    {
        using var host = new HandlerTestHost();
        var ctx = await DemoProjectPipeline.SetupAsync(host);
        await host.DispatchAsync("filter.commit", ScenarioPayload("非授權編製人員"));
        Assert.True(await DemoProjectPipeline.QueryScalarAsync(host, ctx.ProjectId,
            "SELECT COUNT(*) FROM filter_hit;") > 0);

        // 重新確認 GL 配對（GL re-commit）會在同一個交易裡重新投影，並清除同一組失效的結果，filter_hit 也在其中。
        await host.DispatchAsync("mapping.commit.gl", JsonSerializer.Serialize(new
        {
            mapping = JsonSerializer.Deserialize<Dictionary<string, string>>(
                ctx.Demo.GetProperty("gl").GetProperty("mapping").GetRawText()),
            amountMode = ctx.Demo.GetProperty("gl").GetProperty("amountMode").GetString()
        }));

        Assert.Equal(0, await DemoProjectPipeline.QueryScalarAsync(host, ctx.ProjectId,
            "SELECT COUNT(*) FROM filter_hit;"));
    }
}
