using JET.Application;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// NullEventPublisher 是沒有 WebView 時使用的事件 port，收到任何事件都不做事。事件只用來回報畫面上的進度，程式的狀態不靠事件判斷。
/// </summary>
public sealed class NullEventPublisherTests
{
    [Fact]
    public void Publish_AnyEvent_DoesNotThrow()
    {
        var publisher = new NullEventPublisher();

        publisher.Publish("import.progress", new { rowsRead = 20_000 });
    }
}
