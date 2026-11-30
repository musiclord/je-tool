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

/// <summary>結果失效：GL、TB、假日、科目配對與授權編製人員清單改寫後，驗證與預篩選結果的去留。</summary>
public sealed class ResultInvalidationUpstreamRewriteTests
{
    [Fact]
    public async Task ReimportGl_AfterValidate_InvalidatesValidateRun()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);
        await host.DispatchAsync("validate.run");
        await host.DispatchAsync("prescreen.run");

        // 前置檢查：確認結果已儲存，避免「失效」測試假性通過。
        Assert.NotEqual(JsonValueKind.Null, LatestResultKind(await LoadAsync(host, context.ProjectId), "validate"));
        Assert.NotEqual(JsonValueKind.Null, LatestResultKind(await LoadAsync(host, context.ProjectId), "prescreen"));

        // 上游改寫：重新匯入 GL，走 replace 的清理交易。
        var glFile = await DemoProjectPipeline.DispatchDemoFixtureAsync("demo.exportGlFile");
        await host.DispatchAsync("import.gl.fromFile", JsonSerializer.Serialize(new
        {
            filePath = glFile.GetProperty("filePath").GetString(),
            fileName = glFile.GetProperty("fileName").GetString()
        }));

        Assert.Equal(JsonValueKind.Null, LatestResultKind(await LoadAsync(host, context.ProjectId), "validate"));
        Assert.Equal(JsonValueKind.Null, LatestResultKind(await LoadAsync(host, context.ProjectId), "prescreen"));
    }

    [Fact]
    public async Task RecommitGlMapping_AfterValidate_InvalidatesValidateRun()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);
        await host.DispatchAsync("validate.run");
        await host.DispatchAsync("prescreen.run");
        Assert.NotEqual(JsonValueKind.Null, LatestResultKind(await LoadAsync(host, context.ProjectId), "validate"));
        Assert.NotEqual(JsonValueKind.Null, LatestResultKind(await LoadAsync(host, context.ProjectId), "prescreen"));

        // 上游改寫：重新提交 GL 配對，走重新投影的交易。
        await host.DispatchAsync("mapping.commit.gl", JsonSerializer.Serialize(new
        {
            mapping = JsonSerializer.Deserialize<Dictionary<string, string>>(
                context.Demo.GetProperty("gl").GetProperty("mapping").GetRawText()),
            amountMode = context.Demo.GetProperty("gl").GetProperty("amountMode").GetString()
        }));

        Assert.Equal(JsonValueKind.Null, LatestResultKind(await LoadAsync(host, context.ProjectId), "validate"));
        Assert.Equal(JsonValueKind.Null, LatestResultKind(await LoadAsync(host, context.ProjectId), "prescreen"));
    }

    [Fact]
    public async Task ReimportTb_AfterValidate_InvalidatesValidationAndPrescreenResults()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);
        await host.DispatchAsync("validate.run");
        await host.DispatchAsync("prescreen.run");
        Assert.NotEqual(JsonValueKind.Null, LatestResultKind(await LoadAsync(host, context.ProjectId), "validate"));
        Assert.NotEqual(JsonValueKind.Null, LatestResultKind(await LoadAsync(host, context.ProjectId), "prescreen"));

        // TB 與 GL 同層級修改，一起清除驗證與預篩選。
        var tbFile = await DemoProjectPipeline.DispatchDemoFixtureAsync("demo.exportTbFile");
        await host.DispatchAsync("import.tb.fromFile", JsonSerializer.Serialize(new
        {
            filePath = tbFile.GetProperty("filePath").GetString(),
            fileName = tbFile.GetProperty("fileName").GetString()
        }));

        Assert.Equal(JsonValueKind.Null, LatestResultKind(await LoadAsync(host, context.ProjectId), "validate"));
        Assert.Equal(JsonValueKind.Null, LatestResultKind(await LoadAsync(host, context.ProjectId), "prescreen"));
    }

    [Fact]
    public async Task ImportHoliday_AfterPrescreen_InvalidatesPrescreenResult()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);
        await host.DispatchAsync("validate.run");
        await host.DispatchAsync("prescreen.run");
        Assert.NotEqual(JsonValueKind.Null, LatestResultKind(await LoadAsync(host, context.ProjectId), "validate"));
        Assert.NotEqual(JsonValueKind.Null, LatestResultKind(await LoadAsync(host, context.ProjectId), "prescreen"));

        // 上游改寫：重新匯入假日曆，走行事曆的 replace 交易。假日曆供週末與假日預篩選使用。
        var holidays = context.Demo.GetProperty("holidays").EnumerateArray().Select(h => h.GetString()).ToList();
        await host.DispatchAsync("import.holiday", JsonSerializer.Serialize(new { dates = holidays }));

        Assert.Equal(JsonValueKind.Null, LatestResultKind(await LoadAsync(host, context.ProjectId), "prescreen"));
        Assert.NotEqual(JsonValueKind.Null, LatestResultKind(await LoadAsync(host, context.ProjectId), "validate"));
    }

    [Fact]
    public async Task ImportHolidayFromFile_AfterPrescreen_InvalidatesPrescreenResult()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);
        await host.DispatchAsync("validate.run");
        await host.DispatchAsync("prescreen.run");
        Assert.NotEqual(JsonValueKind.Null, LatestResultKind(await LoadAsync(host, context.ProjectId), "validate"));
        Assert.NotEqual(JsonValueKind.Null, LatestResultKind(await LoadAsync(host, context.ProjectId), "prescreen"));

        // 上游改寫：從檔案匯入行事曆，同樣走行事曆的 replace 交易。
        var path = TestWorkbookBuilder.WriteWorkbook(ws =>
        {
            ws.Cell(1, 2).Value = "Holiday Table";
            ws.Cell(2, 1).Value = "Date_of_Holiday";
            ws.Cell(2, 2).Value = "Holiday_Name";
            ws.Cell(2, 3).Value = "IS_Holiday";
            ws.Cell(3, 1).Value = new DateTime(2025, 1, 1);
            ws.Cell(3, 2).Value = "元旦";
            ws.Cell(3, 3).Value = "Y";
        });

        try
        {
            await host.DispatchAsync("import.holiday.fromFile", JsonSerializer.Serialize(new { filePath = path }));
            Assert.Equal(JsonValueKind.Null, LatestResultKind(await LoadAsync(host, context.ProjectId), "prescreen"));
            Assert.NotEqual(JsonValueKind.Null, LatestResultKind(await LoadAsync(host, context.ProjectId), "validate"));
        }
        finally
        {
            TestWorkbookBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task ImportAccountMapping_AfterPrescreen_InvalidatesPrescreenResult()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host, importAccountMapping: false);
        await host.DispatchAsync("validate.run");
        await host.DispatchAsync("prescreen.run");
        Assert.NotEqual(JsonValueKind.Null, LatestResultKind(await LoadAsync(host, context.ProjectId), "validate"));
        Assert.NotEqual(JsonValueKind.Null, LatestResultKind(await LoadAsync(host, context.ProjectId), "prescreen"));

        // 上游改寫：匯入科目配對，和重新匯入 GL 一樣走 replace 的清理交易。科目配對供未預期借貸組合規則使用。
        var file = await DemoProjectPipeline.DispatchDemoFixtureAsync(
            "demo.exportAccountMappingFile");
        await host.DispatchAsync("import.accountMapping.fromFile", JsonSerializer.Serialize(new
        {
            filePath = file.GetProperty("filePath").GetString(),
            fileName = file.GetProperty("fileName").GetString()
        }));

        Assert.Equal(JsonValueKind.Null, LatestResultKind(await LoadAsync(host, context.ProjectId), "prescreen"));
        Assert.NotEqual(JsonValueKind.Null, LatestResultKind(await LoadAsync(host, context.ProjectId), "validate"));
    }

    [Fact]
    public async Task ImportAuthorizedPreparer_AfterRuns_InvalidatesOnlyPrescreenResult()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);
        await host.DispatchAsync("validate.run");
        await host.DispatchAsync("prescreen.run");

        var file = await DemoProjectPipeline.DispatchDemoFixtureAsync(
            "demo.exportAuthorizedPreparerFile");
        await host.DispatchAsync("import.authorizedPreparer.fromFile", JsonSerializer.Serialize(new
        {
            filePath = file.GetProperty("filePath").GetString(),
            fileName = file.GetProperty("fileName").GetString(),
            // 匯入人員清單必須指定 sourceColumn。
            sourceColumn = "姓名"
        }));

        var loaded = await LoadAsync(host, context.ProjectId);
        Assert.NotEqual(JsonValueKind.Null, LatestResultKind(loaded, "validate"));
        Assert.Equal(JsonValueKind.Null, LatestResultKind(loaded, "prescreen"));
    }
}
