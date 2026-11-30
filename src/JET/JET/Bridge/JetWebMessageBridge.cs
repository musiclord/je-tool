using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using JET.Application;
using JET.Domain;
using Microsoft.Web.WebView2.Core;

namespace JET.Bridge;

public sealed class JetWebMessageBridge(CoreWebView2 webView, ActionDispatcher dispatcher)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private bool _attached;

    public void Attach()
    {
        if (_attached)
        {
            return;
        }

        webView.WebMessageReceived += OnWebMessageReceived;
        _attached = true;
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JetRequestEnvelope? request = null;
        var requestId = string.Empty;
        var correlationId = Guid.NewGuid().ToString("N");

        try
        {
            request = JsonSerializer.Deserialize<JetRequestEnvelope>(e.WebMessageAsJson, JsonOptions);

            if (request is null)
            {
                throw new InvalidOperationException("JET bridge request is empty.");
            }

            requestId = request.RequestId ?? string.Empty;

            if (string.IsNullOrWhiteSpace(request.RequestId))
            {
                throw new InvalidOperationException("JET bridge requestId is required.");
            }

            if (string.IsNullOrWhiteSpace(request.Action))
            {
                throw new InvalidOperationException("JET bridge action is required.");
            }

            var data = await dispatcher.CancellationRegistry.RunAsync(
                request.RequestId,
                cancellationToken => dispatcher.DispatchAsync(
                    request.Action,
                    request.Payload,
                    cancellationToken,
                    correlationId));
            Post(new JetResponseEnvelope(request.RequestId, true, data, null, correlationId));
        }
        catch (Exception ex)
        {
            Post(new JetResponseEnvelope(requestId, false, null, ToErrorDto(ex), correlationId));
        }
    }

    /// <summary>
    /// 非預期例外回給畫面的固定訊息。例外原文可能是英文，也可能含有本機路徑，所以不送到畫面。
    /// ActionDispatcher 在丟出例外前已經把它寫進日誌，支援人員可以從支援日誌與本機診斷日誌判斷原因。
    /// </summary>
    public const string UnexpectedErrorMessage = JetPayloadRejection.UnexpectedErrorMessage;

    /// <summary>JetActionException 與取消各有穩定的 wire code。其他例外一律回傳 bridge_error 和固定訊息，例外原文不會送到畫面。</summary>
    public static JetErrorDto ToErrorDto(Exception exception)
    {
        return exception switch
        {
            JetActionException actionException => new JetErrorDto(
                actionException.Code,
                actionException.Message,
                actionException.Field,
                actionException.Details),
            OperationCanceledException => new JetErrorDto(JetErrorCodes.OperationCancelled, "作業已取消。"),
            _ => new JetErrorDto(JetErrorCodes.BridgeError, UnexpectedErrorMessage)
        };
    }

    private void Post(JetResponseEnvelope response)
    {
        var json = JsonSerializer.Serialize(response, JsonOptions);
        PostSafely(json, webView.PostWebMessageAsJson);
    }

    internal static void PostSafely(string json, Action<string> post)
    {
        try
        {
            post(json);
        }
        catch (Exception exception) when (
            exception is COMException or ObjectDisposedException or InvalidOperationException)
        {
            // 關閉視窗途中 WebView 已經拆除，晚到的 response 沒有人接收，所以直接丟棄。
            // 如果例外往外拋，async void 的處理程序會在 catch 裡再 Post 一次，再失敗時沒有地方接住，程式就會崩潰。
        }
    }
}

internal sealed record JetRequestEnvelope(
    string? RequestId,
    string? Action,
    JsonElement Payload);

internal sealed record JetResponseEnvelope(
    string RequestId,
    bool Ok,
    object? Data,
    JetErrorDto? Error,
    string CorrelationId);

public sealed record JetErrorDto(
    string Code,
    string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Field = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<JetErrorDetail>? Details = null);
