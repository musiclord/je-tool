using System.Linq;
using JET.Domain;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// calendar.setNonWorkingDays 與 project.load 的非工作日契約。
/// 星期的編碼一律採用 .NET DayOfWeek，週日是 0，週六是 6。未設定時預設週六與週日。
/// </summary>
public sealed class CalendarNonWorkingDaysHandlerTests
{
    private const string CreatePayload =
        """
        {
          "projectCode": "ENG-2024-001",
          "clientName": "範例股份有限公司",
          "operatorId": "auditor01",
          "periodStart": "2024-01-01",
          "periodEnd": "2024-12-31",
          "prepStartDate": "2024-12-31"
        }
        """;

    private static int[] CalendarNonWorkingDays(System.Text.Json.JsonElement loaded) =>
        loaded.GetProperty("importState").GetProperty("calendar")
            .GetProperty("nonWorkingDays").EnumerateArray().Select(e => e.GetInt32()).ToArray();

    private static System.Text.Json.JsonElement CalendarState(System.Text.Json.JsonElement loaded) =>
        loaded.GetProperty("importState").GetProperty("calendar");

    // 新案件尚未設定時，project.load 回傳預設的週日（0）與週六（6）。
    [Fact]
    public async Task ProjectLoad_FreshProject_ReturnsDefaultSatSun()
    {
        using var host = new HandlerTestHost();
        var created = await host.DispatchAsync("project.create", CreatePayload);
        var projectId = created.GetProperty("projectId").GetString()!;

        var loaded = await host.DispatchAsync("project.load", $$"""{ "projectId": "{{projectId}}" }""");

        Assert.Equal(new[] { 0, 6 }, CalendarNonWorkingDays(loaded));
        Assert.False(CalendarState(loaded).GetProperty("calendarImported").GetBoolean());
        Assert.False(CalendarState(loaded).GetProperty("nonWorkingDaysConfigured").GetBoolean());
    }

    // 設定週五（5）與週六（6）後，回傳的值會去除重複並排序，project.load 也讀得到這項設定。
    [Fact]
    public async Task SetNonWorkingDays_FridaySaturday_PersistsAndReflectsInLoad()
    {
        using var host = new HandlerTestHost();
        var created = await host.DispatchAsync("project.create", CreatePayload);
        var projectId = created.GetProperty("projectId").GetString()!;

        var set = await host.DispatchAsync("calendar.setNonWorkingDays", """{ "days": [6, 5, 5] }""");
        Assert.Equal(new[] { 5, 6 },
            set.GetProperty("nonWorkingDays").EnumerateArray().Select(e => e.GetInt32()).ToArray());

        var loaded = await host.DispatchAsync("project.load", $$"""{ "projectId": "{{projectId}}" }""");
        Assert.Equal(new[] { 5, 6 }, CalendarNonWorkingDays(loaded));
        Assert.False(CalendarState(loaded).GetProperty("calendarImported").GetBoolean());
        Assert.True(CalendarState(loaded).GetProperty("nonWorkingDaysConfigured").GetBoolean());
    }

    [Fact]
    public async Task SetNonWorkingDays_SundayOnly_PersistsExactPayloadAndReflectsInLoad()
    {
        using var host = new HandlerTestHost();
        var created = await host.DispatchAsync("project.create", CreatePayload);
        var projectId = created.GetProperty("projectId").GetString()!;

        var set = await host.DispatchAsync(
            "calendar.setNonWorkingDays",
            """{ "days": [0] }""");
        Assert.Equal(
            new[] { 0 },
            set.GetProperty("nonWorkingDays").EnumerateArray().Select(e => e.GetInt32()).ToArray());

        var projectPath = Path.Combine(host.ProjectsRoot, projectId, "project.json");
        using var persisted = System.Text.Json.JsonDocument.Parse(
            await File.ReadAllTextAsync(projectPath));
        Assert.Equal(
            new[] { 0 },
            persisted.RootElement.GetProperty("nonWorkingDays")
                .EnumerateArray().Select(e => e.GetInt32()).ToArray());

        var loaded = await host.DispatchAsync(
            "project.load",
            $$"""{ "projectId": "{{projectId}}" }""");
        Assert.Equal(new[] { 0 }, CalendarNonWorkingDays(loaded));
    }

    // 空集合代表整週都是工作日，這是合法的設定。
    [Fact]
    public async Task SetNonWorkingDays_Empty_PersistsEmpty()
    {
        using var host = new HandlerTestHost();
        var created = await host.DispatchAsync("project.create", CreatePayload);
        var projectId = created.GetProperty("projectId").GetString()!;

        var set = await host.DispatchAsync("calendar.setNonWorkingDays", """{ "days": [] }""");

        Assert.Empty(set.GetProperty("nonWorkingDays").EnumerateArray());

        var loaded = await host.DispatchAsync(
            "project.load",
            $$"""{ "projectId": "{{projectId}}" }""");
        Assert.Empty(CalendarNonWorkingDays(loaded));
        Assert.True(CalendarState(loaded).GetProperty("nonWorkingDaysConfigured").GetBoolean());
    }

    // 傳入超出範圍的值 7 時，應回報 invalid_payload。
    [Fact]
    public async Task SetNonWorkingDays_OutOfRange_ReturnsInvalidPayload()
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);

        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync("calendar.setNonWorkingDays", """{ "days": [0, 7] }"""));
        Assert.Equal(JetErrorCodes.InvalidPayload, ex.Code);
    }
}
