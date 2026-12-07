using System.Text.Json;
using JET.Domain;
using JET.Tests.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

public sealed class FilterWorkflowPreviewTests
{
    [Theory]
    [InlineData("nameIsAutomatic")]
    [InlineData("rationaleIsAutomatic")]
    public void EditorOrigins_RejectsNonBooleanNamingOwnership(string key)
    {
        var scenario = JsonDocument.Parse("""
          {"name":"Synthetic","rationale":"Synthetic",
           "editorOrigins":{"version":1,"groups":[{"letters":[null]}],"KEY":"true"},
           "groups":[{"conditions":[{"type":"drCrOnly","drCr":"debit"}]}]}
          """.Replace("KEY", key)).RootElement;
        var error = Assert.Throws<JetActionException>(() => JET.Application.FilterScenarioPayloadParser.Parse(scenario, 4));
        Assert.Equal(JetErrorCodes.InvalidScenario, error.Code);
    }

    [Theory]
    [InlineData("sqlite")]
    public async Task AutomaticAndManualNames_SurviveReopenWithoutChangingHits(string provider)
    {
        using var host = new HandlerTestHost();
        var setup = await DemoProjectPipeline.SetupAsync(host, databaseProvider: provider);
        // 資料是現行前端送出的第 2 版編輯來源與 source:common，名稱是卡片名稱。
        var scenario = JsonDocument.Parse("""
          {"name":"空白摘要","rationale":"Synthetic","source":"common",
           "editorOrigins":{"version":2,"nameIsAutomatic":true,"rationaleIsAutomatic":false,
                            "groups":[{"cards":["blankDescription"]}]},
           "groups":[{"conditions":[{"type":"prescreen","prescreenKey":"blankDescription"}]}]}
          """).RootElement;
        var saved = await host.DispatchAsync("filter.commit", JsonSerializer.Serialize(new { scenarios = new[] { scenario } }));
        Assert.True(JsonElement.DeepEquals(scenario.GetProperty("editorOrigins"), saved.GetProperty("scenarios")[0].GetProperty("editorOrigins")));
        var withoutOrigins = JsonSerializer.SerializeToElement(new { name = "空白摘要", rationale = "Synthetic", source = "common", groups = scenario.GetProperty("groups") });
        var withPreview = await host.DispatchAsync("filter.preview", JsonSerializer.Serialize(new { scenario }));
        var withoutPreview = await host.DispatchAsync("filter.preview", JsonSerializer.Serialize(new { scenario = withoutOrigins }));
        // Demo 的期間內空白摘要固定為 18 筆，編輯來源不得參與命中判定。
        Assert.Equal(18, withPreview.GetProperty("scenario").GetProperty("count").GetInt64());
        Assert.Equal(18, withoutPreview.GetProperty("scenario").GetProperty("count").GetInt64());
        await host.DispatchAsync("project.releaseLock");
        var loaded = await host.DispatchAsync("project.load", JsonSerializer.Serialize(new { projectId = setup.ProjectId }));
        Assert.True(JsonElement.DeepEquals(scenario.GetProperty("editorOrigins"), loaded.GetProperty("filterScenarios")[0].GetProperty("editorOrigins")));
    }

    [Theory]
    [InlineData("sqlite")]
    public async Task EditorOrigins_SurviveSaveAndReopen(string provider)
    {
        using var host = new HandlerTestHost();
        var setup = await DemoProjectPipeline.SetupAsync(host, databaseProvider: provider);
        var scenario = JsonDocument.Parse("""
          {"name":"Origins","rationale":"Synthetic","source":"common",
           "editorOrigins":{"version":2,"groups":[{"cards":["blankDescription",null]}]},
           "groups":[{"conditions":[{"type":"prescreen","prescreenKey":"blankDescription"},{"join":"OR","type":"drCrOnly","drCr":"debit"}]}]}
          """).RootElement;
        var saved = await host.DispatchAsync("filter.commit", JsonSerializer.Serialize(new { scenarios = new[] { scenario } }));
        Assert.Equal(scenario.GetProperty("editorOrigins").GetRawText(), saved.GetProperty("scenarios")[0].GetProperty("editorOrigins").GetRawText());
        // 空白名稱不會讓儲存失敗，而這裡需要一次失敗的儲存，所以改用不存在的欄位，
        // 再核對失敗的儲存沒有覆蓋已儲存情境。
        var invalid = JsonDocument.Parse("""{"name":"","groups":[{"conditions":[{"type":"fieldValue","field":"no_such_field","operator":"contains","values":["x"]}]}]}""").RootElement;
        var failedSave = await Assert.ThrowsAsync<JetActionException>(() => host.DispatchAsync("filter.commit",
            JsonSerializer.Serialize(new { scenarios = new[] { invalid } })));
        Assert.Equal(JetErrorCodes.InvalidScenario, failedSave.Code);
        await host.DispatchAsync("project.releaseLock");
        var loaded = await host.DispatchAsync("project.load", JsonSerializer.Serialize(new { projectId = setup.ProjectId }));
        Assert.Equal(scenario.GetProperty("editorOrigins").GetRawText(), loaded.GetProperty("filterScenarios")[0].GetProperty("editorOrigins").GetRawText());
        Assert.Equal("Origins", loaded.GetProperty("filterScenarios")[0].GetProperty("name").GetString());
        var page = await host.DispatchAsync("query.filterVoucherPage", JsonSerializer.Serialize(new { scenario, pageSize = 1 }));
        Assert.NotNull(page.GetProperty("nextCursor").GetString());
        Assert.False(page.TryGetProperty("resultKind", out _));
    }

    // 沒有名稱的草稿也能儲存，系統會依條件補上名稱與動機。
    // 這裡確認存下的是自動產生的名稱與動機。
    [Fact]
    public async Task UnnamedDraft_CanPreviewReadAndSaveWithGeneratedName()
    {
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host);
        var scenario = JsonSerializer.SerializeToElement(new { groups = new[] { new { conditions = new[] { new { type = "drCrOnly", drCr = "debit" } } } } });
        var preview = await host.DispatchAsync("filter.preview", JsonSerializer.Serialize(new { scenario }));
        Assert.True(preview.GetProperty("scenario").GetProperty("count").GetInt64() > 0);
        Assert.False(preview.GetProperty("scenario").TryGetProperty("pendingVoucherCount", out _));
        var page = await host.DispatchAsync("query.filterVoucherPage", JsonSerializer.Serialize(new { scenario }));
        Assert.NotEmpty(page.GetProperty("rows").EnumerateArray());
        var saved = await host.DispatchAsync("filter.commit", JsonSerializer.Serialize(new { scenarios = new[] { scenario } }));
        Assert.Equal("僅借方", saved.GetProperty("scenarios")[0].GetProperty("name").GetString());
        Assert.Equal("檢視符合以下條件的分錄：僅借方。", saved.GetProperty("scenarios")[0].GetProperty("rationale").GetString());
    }
}
