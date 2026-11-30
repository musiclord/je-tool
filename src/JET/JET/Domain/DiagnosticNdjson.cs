using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace JET.Domain;

/// <summary>
/// 診斷日誌的 NDJSON 序列化只在這裡定義。Application 的 dev.log.exportFile 在日誌檔無法使用時改從 ring buffer 匯出，
/// 這條備用路徑和 Infrastructure 的診斷日誌檔案 sink 共用這份定義，所以兩邊的格式一致：欄位名稱用 camelCase，null 欄位省略。
/// </summary>
public static class DiagnosticNdjson
{
    private static readonly JsonSerializerOptions Options = DiagnosticNdjsonOptions.Create(encoder: null);

    /// <summary>把一筆紀錄序列化成一行 JSON，結尾不含換行；呼叫端再用 \n 串成 NDJSON。</summary>
    public static string SerializeLine(DiagnosticLogEntry entry) => JsonSerializer.Serialize(entry, Options);
}

internal static class DiagnosticNdjsonOptions
{
    internal static JsonSerializerOptions Create(JavaScriptEncoder? encoder) => new(JsonSerializerDefaults.Web)
    {
        Encoder = encoder,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}
