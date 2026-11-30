namespace JET.Domain;

/// <summary>一則已儲存的狀態訊息，由 log.append 寫入、log.recent 讀出。</summary>
public sealed record MessageLogEntry(
    DateTimeOffset OccurredUtc,
    string Level,
    string Text);

/// <summary>
/// 前端「狀態與訊息」在每個案件裡的儲存。這些訊息只方便使用者回頭查看操作經過，正式的結果另外存在 validation_result、
/// prescreen_result 等結果表與工作底稿。每個案件只保留最近若干則，較舊的會自動刪除。
/// </summary>
public interface IMessageLogStore
{
    Task AppendAsync(string projectId, string level, string text, CancellationToken cancellationToken);

    /// <summary>取回最近的訊息，由新到舊排列。</summary>
    Task<IReadOnlyList<MessageLogEntry>> GetRecentAsync(string projectId, int limit, CancellationToken cancellationToken);
}
