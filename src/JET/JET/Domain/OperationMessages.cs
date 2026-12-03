namespace JET.Domain;

/// <summary>作業因為執行狀態不能開始時的句子。同一種情況全程式只用這一句。</summary>
public static class OperationMessages
{
    /// <summary>
    /// 已有一項會修改資料的作業在進行，這次的請求沒有開始執行。動作分派、放掉案件鎖，以及查詢前要補算篩選結果時取不到執行閘，都回這一句。
    /// 畫面程式 ui-core.js 的 OTHER_OPERATION_RUNNING 也是同一句。
    /// </summary>
    public const string OtherOperationRunning = "另一項作業還在進行，請等它完成後再試。";
}
