namespace JET.Domain;

/// <summary>驗證結果與預篩選結果不能沿用時的句子。同一種情況全程式只用這一句。</summary>
public static class ResultMessages
{
    /// <summary>
    /// 資料驗證結果過期時的句子。結果是舊規則算的，或存下的產生時間讀不出來時，篩選、情境的儲存與改名、預篩選與匯出都回這一句。
    /// </summary>
    public const string ValidationStale = "資料驗證結果已過期，請按「重新執行驗證」。";

    /// <summary>預篩選結果過期時的句子。查詢命中明細時結果已經不能用，或存下的產生時間讀不出來時，都回這一句。</summary>
    public const string PrescreenStale = "預篩選結果已過期，請按「重新執行預篩選」。";

    /// <summary>依結果的種類取過期時的句子。</summary>
    public static string Stale(ResultKind kind) =>
        kind == ResultKind.Prescreen ? PrescreenStale : ValidationStale;

    /// <summary>
    /// 匯出報告時，報告依據的結果已不是目前可用的結果，或存下的預篩選摘要讀不出來時的句子。
    /// 使用者是在匯出的地方看到這句，所以寫出要到哪一步按哪個按鈕。
    /// </summary>
    public static string ReportSourceStale(ResultKind kind) =>
        $"這份報告依據的結果已過期，請到「資料驗證與測試」按「{(kind == ResultKind.Prescreen ? "重新執行預篩選" : "重新執行驗證")}」。";
}
