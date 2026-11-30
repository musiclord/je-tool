using System.Text.Json;
using JET.Application;
using JET.Domain;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// log.append 與 log.recent 的契約測試。
/// 涵蓋寫入後讀回的回應格式、level 白名單、缺少 text、超長訊息截斷、limit 的範圍限制，以及沒有作用中案件時的錯誤。
/// </summary>
public sealed class MessageLogHandlersTests
{
    private const string CreatePayload =
        """
        { "projectCode": "LOG-001", "clientName": "訊息測試", "operatorId": "op",
          "periodStart": "2025-01-01", "periodEnd": "2025-12-31" }
        """;

    [Fact]
    public async Task AppendAndRecent_RoundtripsNewestFirst()
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);

        await host.DispatchAsync("log.append", """{ "level": "info", "text": "第一則" }""");
        await host.DispatchAsync("log.append", """{ "level": "warn", "text": "第二則" }""");
        await host.DispatchAsync("log.append", """{ "text": "第三則（level 缺省 info）" }""");

        var data = await host.DispatchAsync("log.recent", "{}");
        var messages = data.GetProperty("messages").EnumerateArray().ToList();

        Assert.Equal(3, messages.Count);

        // 結果依時間由新到舊排序，occurredUtc 為可解析的 ISO 時間戳。
        Assert.Equal("第三則（level 缺省 info）", messages[0].GetProperty("text").GetString());
        Assert.Equal("info", messages[0].GetProperty("level").GetString());
        Assert.Equal("warn", messages[1].GetProperty("level").GetString());
        Assert.Equal("第一則", messages[2].GetProperty("text").GetString());
        Assert.True(DateTimeOffset.TryParse(messages[0].GetProperty("occurredUtc").GetString(), out _));
    }

    [Fact]
    public async Task Append_InvalidLevel_ThrowsInvalidPayload()
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);

        // 訊息分成三級，error 也是合法等級，所以不合法的例子改用不在清單裡的 warning。
        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync("log.append", """{ "level": "warning", "text": "x" }"""));

        Assert.Equal(JetErrorCodes.InvalidPayload, ex.Code);
    }

    // 訊息分成三級：操作失敗寫成 error，存進案件後重開仍讀得回來。
    [Fact]
    public async Task Append_ErrorLevel_IsSavedAndReadBack()
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);

        await host.DispatchAsync("log.append", """{ "level": "ERROR", "text": "產生工作底稿失敗：合成原因。" }""");

        var data = await host.DispatchAsync("log.recent", "{}");
        var message = Assert.Single(data.GetProperty("messages").EnumerateArray());
        Assert.Equal("error", message.GetProperty("level").GetString());
        Assert.Equal("產生工作底稿失敗：合成原因。", message.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Append_MissingText_ThrowsInvalidPayload()
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);

        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync("log.append", """{ "level": "info" }"""));

        Assert.Equal(JetErrorCodes.InvalidPayload, ex.Code);
    }

    [Fact]
    public async Task Append_WithoutActiveProject_ThrowsNoActiveProject()
    {
        using var host = new HandlerTestHost();

        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync("log.append", """{ "text": "x" }"""));

        Assert.Equal(JetErrorCodes.NoActiveProject, ex.Code);
    }

    [Fact]
    public async Task Append_OverlongText_IsTruncatedNotRejected()
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);

        // 超過 4000 字元的訊息（例如 column_mismatch 的雙向差集）會直接截斷，這次寫入照常完成。
        var longText = new string('長', LogAppendHandler.MaxTextLength + 100);
        await host.DispatchAsync("log.append", JsonSerializer.Serialize(new { text = longText }));

        var data = await host.DispatchAsync("log.recent", """{ "limit": 1 }""");
        var stored = data.GetProperty("messages")[0].GetProperty("text").GetString();
        Assert.Equal(LogAppendHandler.MaxTextLength, stored!.Length);
    }

    [Fact]
    public async Task Recent_LimitClampedToWhitelist()
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);

        for (var i = 1; i <= 5; i++)
        {
            await host.DispatchAsync("log.append", JsonSerializer.Serialize(new { text = $"訊息 {i}" }));
        }

        // limit 下限為 1，傳入 0 時會調整為 1。
        var one = await host.DispatchAsync("log.recent", """{ "limit": 0 }""");
        Assert.Equal(1, one.GetProperty("messages").GetArrayLength());
        Assert.Equal("訊息 5", one.GetProperty("messages")[0].GetProperty("text").GetString());

        var two = await host.DispatchAsync("log.recent", """{ "limit": 2 }""");
        Assert.Equal(2, two.GetProperty("messages").GetArrayLength());
    }
}
