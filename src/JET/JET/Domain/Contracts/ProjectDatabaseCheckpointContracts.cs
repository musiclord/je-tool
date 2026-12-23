namespace JET.Domain;

/// <summary>
/// 案件資料庫在作業結束與離開案件時的收尾。SQLite 先把資料寫進記錄檔，再併回資料庫檔。記錄檔用過不會自己縮小，
/// 一百萬筆的匯入會留下幾百 MB 的記錄檔，而且記錄檔還有資料沒併回時，只複製資料庫檔會拿到不完整的副本。
/// 所以每項改資料的作業結束後併回並清空記錄檔，離開案件與結束 JET 時再關閉這個案件的連線。
/// </summary>
/// <remarks>
/// 介面放在 Domain，讓 Bridge 與 Application 都能使用而不依賴 Infrastructure。
/// 收尾失敗不會改變作業結果，因為已提交的資料在記錄檔裡照樣完整，下一次併回或關閉時再處理。
/// </remarks>
public interface IProjectDatabaseCheckpoint
{
    /// <summary>
    /// 改資料的作業結束後呼叫，不論成功、失敗或取消都要呼叫。它把記錄檔裡已提交的資料併回資料庫檔，再把記錄檔清空。
    /// 資料庫檔不存在時什麼都不做。有其他連線正在讀寫時，只併回能併的部分，不會等待其他連線。
    /// </summary>
    Task CheckpointAsync(string projectId, CancellationToken cancellationToken);

    /// <summary>
    /// 離開案件、開啟案件失敗與結束 JET 時呼叫。先併回並清空記錄檔，再關閉 JET 對這個案件資料庫的所有連線。
    /// 正在執行的查詢用完連線後才關閉。資料庫檔不存在時不建立新檔。
    /// </summary>
    Task CloseAsync(string projectId, CancellationToken cancellationToken);
}
