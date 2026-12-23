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

/// <summary>結果失效測試：GL 重投影、篩選命中，以及配對匯入失敗時的回復。</summary>
public sealed class ResultInvalidationProjectionAndFilterTests
{
    [Theory]
    [InlineData("sqlite")]
    public Task GlProjection_LocalProviders_UpdateControlTotalAndPreserveExactInvalidationMatrixExceptions(
        string databaseProvider) =>
        RunGlProjectionInvalidationAsync(databaseProvider);

    [Fact]
    public async Task ReimportTb_AfterFilterCommit_ClearsHitsAndScenarioDefinitions()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);
        await CommitBroadScenarioAsync(host);
        var before = await DemoProjectPipeline.QueryScalarAsync(
            host, context.ProjectId, "SELECT COUNT(*) FROM filter_hit;");
        Assert.True(before > 0);

        var tbFile = await DemoProjectPipeline.DispatchDemoFixtureAsync("demo.exportTbFile");
        await host.DispatchAsync("import.tb.fromFile", JsonSerializer.Serialize(new
        {
            filePath = tbFile.GetProperty("filePath").GetString(),
            fileName = tbFile.GetProperty("fileName").GetString()
        }));

        Assert.Equal(0, await DemoProjectPipeline.QueryScalarAsync(
            host, context.ProjectId, "SELECT COUNT(*) FROM filter_hit;"));
        Assert.Equal(0, await DemoProjectPipeline.QueryScalarAsync(
            host, context.ProjectId, "SELECT COUNT(*) FROM filter_scenario;"));
    }

    [Fact]
    public async Task ImportAccountMapping_AfterFilterCommit_ClearsHitsAndScenarioDefinitions()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host, importAccountMapping: false);
        await CommitBroadScenarioAsync(host);
        Assert.True(await DemoProjectPipeline.QueryScalarAsync(
            host, context.ProjectId, "SELECT COUNT(*) FROM filter_hit;") > 0);

        var file = await DemoProjectPipeline.DispatchDemoFixtureAsync(
            "demo.exportAccountMappingFile");
        await host.DispatchAsync("import.accountMapping.fromFile", JsonSerializer.Serialize(new
        {
            filePath = file.GetProperty("filePath").GetString(),
            fileName = file.GetProperty("fileName").GetString()
        }));

        Assert.Equal(0, await DemoProjectPipeline.QueryScalarAsync(
            host, context.ProjectId, "SELECT COUNT(*) FROM filter_hit;"));
        // 上游修改會清除下游：科目配對匯入也清掉已儲存情境。
        Assert.Equal(0, await DemoProjectPipeline.QueryScalarAsync(
            host, context.ProjectId, "SELECT COUNT(*) FROM filter_scenario;"));
    }

    /// <summary>
    /// 清除結果與改寫上游資料必須在同一筆交易內完成，失敗時一起回復，
    /// 所以不會出現「資料已更新或清除，舊結果卻還在」或「舊結果已清除，資料卻沒換」的中間狀態。
    /// 這裡讓科目配對重新匯入時因為非法分類而投影失敗，應回傳 projection_failed，
    /// 原有的 account_mapping（示範 TB 每個科目一列）與 prescreen 結果都要完整保留。
    /// </summary>
    [Fact]
    public async Task FailedAccountMappingReimport_RollsBackResultClearAndKeepsOldData()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host, importAccountMapping: false);

        // 先成功匯入科目配對，讓 account_mapping 裡示範 TB 的每個科目各有一列，再執行預篩選並確認結果已儲存。
        var goodFile = await DemoProjectPipeline.DispatchDemoFixtureAsync(
            "demo.exportAccountMappingFile");
        await host.DispatchAsync("import.accountMapping.fromFile", JsonSerializer.Serialize(new
        {
            filePath = goodFile.GetProperty("filePath").GetString(),
            fileName = goodFile.GetProperty("fileName").GetString()
        }));
        await host.DispatchAsync("prescreen.run");
        Assert.NotEqual(JsonValueKind.Null, LatestResultKind(await LoadAsync(host, context.ProjectId), "prescreen"));

        // 失敗的重新匯入：檔案含非法分類，投影層應整批回復。
        var badPath = Path.Combine(
            Path.GetTempPath(), "jet-invalidation-tests", Guid.NewGuid().ToString("N") + ".csv");
        Directory.CreateDirectory(Path.GetDirectoryName(badPath)!);
        // 欄名認不出來時分類欄照欄位順序認，案件沒有的分類名稱就是非法分類。
        await File.WriteAllTextAsync(badPath, "甲,乙,丙\n1101,現金,Cash\n9999,神祕科目,NotACategory\n");

        var ex = await Assert.ThrowsAsync<JetActionException>(() => host.DispatchAsync(
            "import.accountMapping.fromFile", JsonSerializer.Serialize(new { filePath = badPath })));
        Assert.Equal("projection_failed", ex.Code);

        // 原有的 account_mapping 要完整保留，因為 replace 的清理與結果清除都隨交易回復。
        Assert.Equal(DemoDataFactory.TbAccountCount, await DemoProjectPipeline.QueryScalarAsync(
            host, context.ProjectId, "SELECT COUNT(*) FROM account_mapping;"));
        // 舊結果也要保留，表示資料改寫成功之前，結果不會先被清除。
        Assert.NotEqual(JsonValueKind.Null, LatestResultKind(await LoadAsync(host, context.ProjectId), "prescreen"));
    }

    /// <summary>
    /// 重投影會讓 AUTOINCREMENT 的 entry_id 重新編號，但
    /// INF 抽樣依批次內固定不變的 source_row_number 排序，所以同一份 pbc_gl 重投影並重跑後，一定會抽出相同的樣本。
    /// 這裡也驗證結果失效的規則：重投影後、重跑前，抽樣表必須是空的，因為舊樣本會隨結果失效清除。
    /// 抽中的 (voucher_number, line_item) 集合要維持不變。
    /// </summary>
    [Fact]
    public async Task RecommitGlMapping_SampleReproducesAcrossReprojection()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host, runValidation: false);

        await host.DispatchAsync("validate.run");
        var before = await ReadSampleKeysAsync(host, context.ProjectId);
        Assert.Equal(59, before.Count); // 前置檢查：沒有指定抽樣筆數時預設抽 59 筆，確認樣本已寫入

        // 重投影會讓 entry_id 全部重新編號，舊抽樣應隨結果失效清除。
        await host.DispatchAsync("mapping.commit.gl", JsonSerializer.Serialize(new
        {
            mapping = JsonSerializer.Deserialize<Dictionary<string, string>>(
                context.Demo.GetProperty("gl").GetProperty("mapping").GetRawText()),
            amountMode = context.Demo.GetProperty("gl").GetProperty("amountMode").GetString()
        }));

        Assert.Empty(await ReadSampleKeysAsync(host, context.ProjectId)); // 驗證結果失效時，先前抽出的樣本一起清除

        await host.DispatchAsync("validate.run");
        var after = await ReadSampleKeysAsync(host, context.ProjectId);

        // source_row_number 的順序固定，所以重投影並重跑後會抽出完全相同的分錄。
        Assert.Equal(before, after);
    }
}
