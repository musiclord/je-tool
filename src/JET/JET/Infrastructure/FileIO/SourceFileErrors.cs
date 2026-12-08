using System.Text;
using JET.Domain;

namespace JET.Infrastructure;

/// <summary>
/// 來源檔讀不到時給使用者看的訊息。訊息只寫檔名，不寫完整路徑，也不放進 .NET 的英文例外文字。
/// 每一句都寫出接下來能做什麼。原始例外保留在 InnerException，支援日誌只取具名的安全欄位。
/// </summary>
internal static class SourceFileErrors
{
    /// <summary>Windows 的共用違規：ERROR_SHARING_VIOLATION（32）與 ERROR_LOCK_VIOLATION（33）。</summary>
    public static bool IsInUse(Exception error) =>
        error is IOException io && (io.HResult & 0xFFFF) is 32 or 33;

    public static JetActionException CannotOpen(string filePath, Exception error)
    {
        var name = Path.GetFileName(filePath);
        if (IsInUse(error))
        {
            return new JetActionException(
                JetErrorCodes.FileReadError,
                $"檔案「{name}」正被其他程式開啟，請關閉後重試。",
                innerException: error);
        }

        if (error is UnauthorizedAccessException)
        {
            return new JetActionException(
                JetErrorCodes.FileReadError,
                $"沒有權限讀取檔案「{name}」，請確認存取權限，或把檔案複製到自己的資料夾後重試。",
                innerException: error);
        }

        return new JetActionException(
            JetErrorCodes.FileReadError,
            $"無法讀取檔案「{name}」，請確認檔案可以正常開啟，或另存新檔後重試。",
            innerException: error);
    }

    public static JetActionException CannotDecode(string filePath, Encoding encoding, DecoderFallbackException error) =>
        CannotDecode(filePath, EncodingDetector.WireNameOf(encoding), error);

    public static JetActionException CannotDecode(string filePath, string encodingName, DecoderFallbackException error)
    {
        return new JetActionException(
            JetErrorCodes.FileReadError,
            $"檔案「{Path.GetFileName(filePath)}」有無法以 {EncodingDetector.DisplayNameOf(encodingName)} 解讀的內容，" +
            "請改選編碼（UTF-8、Big5 或 UTF-16），或把檔案另存為 UTF-8。",
            innerException: error);
    }

    /// <summary>
    /// 使用者指定的欄名列之後沒有任何內容。錯誤代碼和空白檔相同，但三個讀取器在略過列數大於 0 又找不到欄名時，
    /// 都回這一句而不說成檔案是空的。訊息直接寫出畫面上「欄名在第幾列」這一格的名稱，畫面不再另外提示。略過列數是匯入版面固定的
    /// （<see cref="TabularSourceRequest.FixedLeadingRows"/>，行事曆與科目配對舊範本）時不用這一句。
    /// </summary>
    public static JetActionException HeaderRowBeyondContent(string filePath, int leadingRowsToSkip) => new(
        JetErrorCodes.EmptyWorkbook,
        $"檔案「{Path.GetFileName(filePath)}」從第 {leadingRowsToSkip + 1} 列起沒有內容，請確認「欄名在第幾列」。");

    /// <summary>
    /// 共用字串格記的編號在共用字串表裡找不到，這一格原本的文字已經讀不到。當成空白匯入的話，使用者看不出少了資料，
    /// 所以停下來寫出工作表與儲存格位址，請使用者用 Excel 開啟確認後另存新檔再匯入。
    /// </summary>
    public static JetActionException MissingSharedString(string filePath, string sheetName, string cellAddress) => new(
        JetErrorCodes.FileReadError,
        $"檔案「{Path.GetFileName(filePath)}」工作表「{sheetName}」的儲存格 {cellAddress} 讀不到文字內容，" +
        "請用 Excel 開啟確認並另存新檔後再匯入。");

    public static JetActionException UnbalancedQuote(string filePath, CsvStructureException error)
    {
        return new JetActionException(
            JetErrorCodes.FileReadError,
            $"檔案「{Path.GetFileName(filePath)}」第 {error.RecordNumber} 列開始的引號沒有成對，" +
            "請用 Excel 另存成 CSV，或修正該列的引號後重試。",
            innerException: error);
    }
}
