namespace JET.Infrastructure;

/// <summary>
/// 來源檔的開檔方式。使用者常在 Excel 開著來源檔時匯入，所以共用讀寫開檔：Excel 開著也讀得到，
/// 讀到的是最後一次存檔的內容。FileShare.Delete 讓 Excel 存檔換檔時不受這個 handle 阻擋，
/// 已開著的 handle 繼續讀換檔前的內容。
/// </summary>
internal static class SourceFileAccess
{
    internal const FileShare ReadShare = FileShare.ReadWrite | FileShare.Delete;

    internal static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, ReadShare);

    /// <summary>
    /// 其他程式（例如 Excel）是否正以可寫入的方式開著這個檔案：試開一個不准別人寫入的唯讀 handle，
    /// 發生共用違規就代表有其他程式以可寫入的方式開著它，這個檢查不讀檔案內容。檔案不存在或無法判斷時回傳 false，
    /// 之後讀檔時照原本的流程回報錯誤。
    /// </summary>
    internal static bool IsOpenElsewhere(string path)
    {
        try
        {
            using var probe = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return false;
        }
        catch (IOException error) when (SourceFileErrors.IsInUse(error))
        {
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}
