using System.Text.Json;

namespace JET.Domain;

/// <summary>依操作結果寫入案件記錄。記錄檔的狀態不影響操作結果。</summary>
public interface IProcessingLog
{
    /// <summary>
    /// 操作成功完成後呼叫。<paramref name="projectId"/> 是操作完成時開著的案件，沒有開著的案件時就不寫紀錄。
    /// </summary>
    Task RecordAsync(string action, JsonElement payload, object? result, string? projectId);
}
