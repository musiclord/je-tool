namespace JET.Domain;

/// <summary>支援日誌裡用來判斷狀況的事件名稱。寫入端與讀取端都引用這裡的常數，兩邊的字串才會一致。</summary>
public static class SupportEventNames
{
    public const string ActionStart = "action.start";
    public const string ActionEnd = "action.end";
    public const string ActionError = "action.error";
    public const string ActionCancelled = "action.cancelled";
    public const string ActionStepFailed = "action.step_failed";
    public const string ActionPayloadRejected = "action.payload_rejected";
    public const string HistoryProcess = "support.history_process";
    public const string HistoryStarted = "support.history_started";
    public const string HistoryGap = "support.history_gap";
    public const string CaseOpened = "support.case_opened";
    // 開啟或建立另一個案件時，後端會自動離開前一個案件，這筆事件記在被離開的那個案件。
    public const string CaseLeft = "support.case_left";

    // 操作監看模組寫的事件：長時間操作、跑太久或沒有正常結束的 SQL，以及匯出進度。
    public const string ActionStillRunning = "action.still_running";
    public const string ActionSummary = "action.summary";
    public const string ActionStageEntered = "action.stage_entered";
    public const string SqlSlow = "sql.slow";
    public const string SqlCancelled = "sql.cancelled";
    public const string SqlFailed = "sql.failed";
    public const string SqlPlan = "sql.plan";
    public const string ExportProgress = "export.progress";

    // 案件記錄寫入失敗時，只記下操作代號、失敗的環節、錯誤類型與還沒寫入的筆數。
    public const string ProcessingLogWriteFailed = "processing_log.write_failed";
}
