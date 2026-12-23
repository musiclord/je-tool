namespace JET.Domain;

/// <summary>
/// 把日誌逐行寫成一個新的文字檔，回傳完整路徑。每次都寫成新檔，不覆蓋既有檔案，失敗時不留下半份檔案。
/// 讀取 <c>lines</c> 時的例外照原樣往外丟，呼叫端可以依例外型別改用其他來源。
/// 寫不進輸出檔時，丟出錯誤碼是 <see cref="JetErrorCodes.SupportLogExportFailed"/> 的 <see cref="JetActionException"/>。
/// </summary>
public interface IProjectLogFileWriter
{
    /// <summary>
    /// 寫進案件資料夾，不讀取案件設定，所以載入失敗的案件也能輸出日誌。找不到案件資料夾時丟出
    /// <see cref="JetErrorCodes.ProjectNotFound"/>。案件資料夾連結到其他位置時不寫檔，丟出 <see cref="JetErrorCodes.SupportLogExportFailed"/>。
    /// </summary>
    Task<string> WriteAsync(
        string projectId,
        ProjectLogFile log,
        IAsyncEnumerable<string> lines,
        CancellationToken cancellationToken);

    /// <summary>寫進 JET 的日誌資料夾，用在不屬於任何案件的日誌。資料夾不存在時會建立。</summary>
    Task<string> WriteToLogDirectoryAsync(
        ProjectLogFile log,
        IAsyncEnumerable<string> lines,
        CancellationToken cancellationToken);
}

/// <summary>
/// 一種可以輸出成檔案的日誌：檔名開頭，以及失敗訊息裡對使用者與開發人員說的名稱。
/// 支援日誌與診斷日誌共用寫檔的程式，失敗時各自寫出按下的是哪一種。
/// </summary>
public readonly record struct ProjectLogFile(string Prefix, string Name)
{
    public static ProjectLogFile Support { get; } = new("JET-support", "支援日誌");

    public static ProjectLogFile Diagnostic { get; } = new("JET-dev-log", "診斷日誌");
}
