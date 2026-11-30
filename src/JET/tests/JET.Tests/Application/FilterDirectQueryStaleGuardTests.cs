using JET.Domain;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 即使 filter_hit 裡已有命中資料，定義是舊版時查詢仍要判定為過期。四支直接讀取篩選結果的查詢都必須先確認目前的 revision，
/// 再讀取 filter_hit。否則非空的舊資料會繞過「空頁才惰性補算」這道既有的檢查。
/// </summary>
public sealed class FilterDirectQueryStaleGuardTests
{
    private const string CommitPayload =
        """
        {
          "populationScope": "auditPeriod",
          "scenarios": [
            {
              "name": "舊版命中守衛",
              "rationale": "直接查詢不得讀取舊版落地資料",
              "groups": [
                {
                  "join": "AND",
                  "conditions": [
                    { "join": "AND", "type": "drCrOnly", "drCr": "debit" }
                  ]
                }
              ]
            }
          ]
        }
        """;

    // 先提交目前版本、有命中的結果，再只把定義的 logicVersion 改成舊版，之後任一支直接查詢都應回報過期。
    [Theory]
    [InlineData("query.filterHitsPage", "{\"scenarioPosition\":1,\"pageSize\":50}")]
    [InlineData("query.highRiskSummaryScenarios", "{}")]
    [InlineData("query.highRiskSummaryRowPage", "{\"pageSize\":50}")]
    [InlineData("query.highRiskSummaryVoucherPage", "{\"pageSize\":50}")]
    public async Task DirectQuery_NonEmptyOldVersionHits_RejectsStaleResult(
        string action,
        string payloadJson)
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);
        await host.DispatchAsync("filter.commit", CommitPayload);

        var retainedHitCount = await DemoProjectPipeline.QueryScalarAsync(
            host,
            context.ProjectId,
            """
            UPDATE filter_scenario
            SET definition_json = json_set(definition_json, '$.logicVersion', 'old-filter-version');
            SELECT COUNT(*) FROM filter_hit;
            """);
        Assert.True(retainedHitCount > 0);

        var exception = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync(action, payloadJson));

        Assert.Equal(JetErrorCodes.StaleResult, exception.Code);
    }
}
