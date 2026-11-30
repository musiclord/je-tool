using JET.Application;
using JET.Domain;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// project.saveProgress 的契約測試。
/// 依規格，currentStep 是 0 到 5 的步驟索引，共 6 步，儲存後由 project.load 與 project.listLocal 讀回。
/// </summary>
public sealed class ProjectSaveProgressHandlerTests
{
    private const string CreatePayload =
        """
        {
          "projectCode": "ENG-2026-010",
          "clientName": "進度保存測試公司",
          "operatorId": "auditor01",
          "periodStart": "2025-01-01",
          "periodEnd": "2025-12-31"
        }
        """;

    [Fact]
    public async Task SaveProgress_PersistsStepForLoadAndListResume()
    {
        using var host = new HandlerTestHost();
        var created = await host.DispatchAsync("project.create", CreatePayload);
        var projectId = created.GetProperty("projectId").GetString()!;

        var saved = await host.DispatchAsync("project.saveProgress", """{ "currentStep": 4 }""");

        Assert.True(saved.GetProperty("ok").GetBoolean());
        Assert.Equal(4, saved.GetProperty("currentStep").GetInt32());

        // 從 project.load 續作時，讀回儲存的步驟
        var loaded = await host.DispatchAsync("project.load", $$"""{ "projectId": "{{projectId}}" }""");
        Assert.Equal(4, loaded.GetProperty("project").GetProperty("currentStep").GetInt32());

        // 從案件清單續作時，project.listLocal 的摘要也是同一個步驟
        var list = await host.DispatchAsync("project.listLocal");
        Assert.Equal(4, list.GetProperty("projects")[0].GetProperty("currentStep").GetInt32());
    }

    [Fact]
    public async Task SaveProgress_AllowsMovingBackward()
    {
        // 與匯入及配對使用的 AdvanceStep（只前進不後退）不同：使用者切回較早步驟時也要記錄。
        using var host = new HandlerTestHost();
        var created = await host.DispatchAsync("project.create", CreatePayload);
        var projectId = created.GetProperty("projectId").GetString()!;

        await host.DispatchAsync("project.saveProgress", """{ "currentStep": 4 }""");
        await host.DispatchAsync("project.saveProgress", """{ "currentStep": 0 }""");

        var loaded = await host.DispatchAsync("project.load", $$"""{ "projectId": "{{projectId}}" }""");
        Assert.Equal(0, loaded.GetProperty("project").GetProperty("currentStep").GetInt32());
    }

    // 邊界值：步驟索引 0 與 5 都是合法值，共 6 步。
    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public async Task SaveProgress_BoundaryStepIndex_IsAccepted(int step)
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);

        var saved = await host.DispatchAsync(
            "project.saveProgress", $$"""{ "currentStep": {{step}} }""");

        Assert.Equal(step, saved.GetProperty("currentStep").GetInt32());
    }

    // 緊鄰邊界外的 -1 與 6 必須被拒絕。
    [Theory]
    [InlineData(-1)]
    [InlineData(6)]
    public async Task SaveProgress_OutOfRangeStepIndex_ThrowsInvalidPayload(int step)
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);

        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync("project.saveProgress", $$"""{ "currentStep": {{step}} }"""));

        Assert.Equal(JetErrorCodes.InvalidPayload, ex.Code);
        // 畫面只會送出 0 到 5，其他值只會在程式送錯資料時出現。這時顯示非預期錯誤那一句，檢查代號記進支援日誌。
        Assert.Equal(JetPayloadRejection.UnexpectedErrorMessage, ex.Message);
        Assert.Equal("current_step_out_of_range", JetPayloadRejection.CheckOf(ex));
    }

    [Fact]
    public async Task SaveProgress_MissingCurrentStep_ThrowsInvalidPayload()
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);

        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync("project.saveProgress", "{}"));

        Assert.Equal(JetErrorCodes.InvalidPayload, ex.Code);
        Assert.Equal(JetPayloadRejection.UnexpectedErrorMessage, ex.Message);
        Assert.Equal("current_step_missing", JetPayloadRejection.CheckOf(ex));
    }

    [Fact]
    public async Task SaveProgress_NoActiveProject_ThrowsNoActiveProject()
    {
        using var host = new HandlerTestHost();

        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync("project.saveProgress", """{ "currentStep": 1 }"""));

        Assert.Equal(JetErrorCodes.NoActiveProject, ex.Code);
    }
}
