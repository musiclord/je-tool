namespace JET.Domain;

/// <summary>
/// 寫出案件資料夾裡給使用者編輯的工作檔，例如科目配對範本。這類檔案不列入報告清單，JET 也不核對內容。
/// 使用者用 Excel 開啟、填寫、存回原檔再匯回，都是預期中的用法。
/// </summary>
public interface IProjectWorkFileWriter
{
    /// <summary>
    /// 寫出一份工作檔。預設覆蓋同名檔案。內容沒有完整寫好、取消或失敗時，原本的檔案不變。
    /// </summary>
    /// <param name="projectId">案件代號，決定寫進哪一個案件資料夾。</param>
    /// <param name="fileName">檔名，不能包含路徑。</param>
    /// <param name="writeAsync">把內容寫進串流，不可以關閉串流。它丟出的例外照原樣往外丟，只有檔案被占用時改成請使用者關閉檔案的訊息。</param>
    /// <param name="cancellationToken">取消寫檔。</param>
    /// <param name="publishing">內容完整寫好之後、換成正式檔名之前呼叫一次。</param>
    /// <param name="onlyIfMissing">true 時保留已經存在的檔案，不覆蓋。</param>
    Task<ProjectWorkFile> WriteAsync(
        string projectId,
        string fileName,
        Func<Stream, CancellationToken, Task> writeAsync,
        CancellationToken cancellationToken,
        Action? publishing = null,
        bool onlyIfMissing = false);
}

/// <summary>工作檔的完整路徑，以及這次有沒有寫出新檔。保留既有檔案時 <c>Created</c> 是 false。</summary>
public sealed record ProjectWorkFile(string FilePath, bool Created);
