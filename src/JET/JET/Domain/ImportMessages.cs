namespace JET.Domain;

/// <summary>匯入時的錯誤句。</summary>
public static class ImportMessages
{
    /// <summary>附加匯入的檔案沒有任何資料列。</summary>
    public static string EmptyAppend(string fileName) =>
        $"檔案「{fileName}」沒有任何資料列，本次未匯入。";

    /// <summary>匯入時來源檔正被其他程式開著。JET 照樣匯入最後一次存檔的內容，並提醒使用者。</summary>
    public static string SourceFileOpenElsewhere(string fileName) =>
        $"檔案「{fileName}」正被其他程式開啟，已匯入最後一次存檔的內容。";

    /// <summary>
    /// 來源檔裡有公式但沒有存計算結果的儲存格。JET 不重算公式，這些格子照樣匯入成空白，匯入完成後再提醒使用者。
    /// 沒有這種格子時回空陣列。格數是整個來源的總數，位置只寫第一格，訊息裡不逐格列出。
    /// </summary>
    public static string[] FormulaWithoutResult(string fileName, FormulaWithoutResultTally? tally) =>
        tally is { Count: > 0, SheetName: { } sheetName, FirstCell: { } firstCell }
            ? [$"檔案「{fileName}」工作表「{sheetName}」有 {CountText.Format(tally.Count)} 個公式儲存格沒有計算結果（第一格 {firstCell}），已匯入為空白。"
                + "請用 Excel 開啟並存檔後重新匯入。"]
            : [];

    /// <summary>匯入前記下哪些來源檔正被其他程式開著。同一個檔案只提醒一次，順序和選檔順序相同。</summary>
    public static string[] SourceFilesOpenElsewhere(
        ITabularFileReader reader,
        IEnumerable<(string FilePath, string FileName)> sources) =>
        sources
            .Where(source => reader.IsOpenElsewhere(source.FilePath))
            .Select(source => source.FileName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(SourceFileOpenElsewhere)
            .ToArray();
}
