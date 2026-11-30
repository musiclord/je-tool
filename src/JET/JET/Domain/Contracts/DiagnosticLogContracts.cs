namespace JET.Domain;

/// <summary>
/// 診斷日誌的一筆紀錄，只給開發者在 Debug 組建使用，和 validation_result、prescreen_result 等審計結果表，
/// 以及 IMessageLogStore 的畫面訊息彼此獨立。
/// 這是純資料，不引用 Microsoft.Extensions.Logging，由 Infrastructure 的 RingBufferLogger 從 M.E.Logging 的
/// state、active scopes 與 exception 轉換而來。Fields 包含結構化欄位（SQL、參數、duration_ms、rows_affected 等）
/// 與 id 以外的 scope 值，例如 action。CorrelationId、TransactionId 與 ProjectId 是攤平出來的常用 scope 鍵。
/// </summary>
public sealed record DiagnosticLogEntry(
    DateTimeOffset Timestamp,
    string Level,
    string Category,
    string EventName,
    string Message,
    string? CorrelationId,
    string? TransactionId,
    string? ProjectId,
    IReadOnlyDictionary<string, object?> Fields,
    string? Exception);

/// <summary>
/// 診斷日誌的讀取埠，給開發者工具匯出用，寫法沿用 <see cref="IMessageLogStore"/> 與 IDevDatabaseInspector 的埠慣例。
/// 由 Infrastructure 的 ring buffer provider 實作。dev.log.exportFile 讀不到檔案 sink 時，改從這裡取得紀錄。
/// </summary>
public interface IDiagnosticLogStore
{
    /// <summary>目前的 ring buffer 內容，依時間由舊到新排列（重啟後清空，寫滿時會覆寫最舊的紀錄）。</summary>
    IReadOnlyList<DiagnosticLogEntry> Snapshot();
}
