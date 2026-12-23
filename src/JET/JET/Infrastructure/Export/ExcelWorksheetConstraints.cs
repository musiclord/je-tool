using JET.Domain;

namespace JET.Infrastructure;

/// <summary>
/// Excel 工作表的列數、欄數、每格字數與名稱長度上限，以及續頁工作表的命名。寫出報告與底稿的程式不能寫出超過上限的列號或欄號。
/// 大型明細在到達列數上限之前，由各自的寫出流程換到下一張工作表。
/// </summary>
internal static class ExcelWorksheetConstraints
{
    public const uint MaxRows = 1_048_576;
    public const uint MaxColumns = 16_384;
    public const int MaxSheetNameLength = 31;

    /// <summary>Excel 的列高上限是 409 點。</summary>
    public const double MaxRowHeight = 409D;

    /// <summary>
    /// Excel 一格最多 32,767 個字元。截斷提醒的句子在 Domain 也要寫出這個數字，所以數字定義在
    /// <see cref="ReportMessages.ExcelCellTextLimit"/>，這裡引用它。
    /// </summary>
    public const int MaxCellTextLength = ReportMessages.ExcelCellTextLimit;

    private static readonly char[] InvalidSheetNameCharacters = ['[', ']', ':', '*', '?', '/', '\\'];

    public static void EnsureCell(uint row, uint column)
    {
        if (row is 0 or > MaxRows)
        {
            throw new InvalidOperationException(
                $"Excel row index {row} is outside 1..{MaxRows}.");
        }

        if (column is 0 or > MaxColumns)
        {
            throw new InvalidOperationException(
                $"Excel column index {column} is outside 1..{MaxColumns}.");
        }
    }

    public static string ContinuationSheetName(string baseName, int pageNumber)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseName);
        if (pageNumber < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(pageNumber));
        }

        var safeBase = string.Concat(baseName.Select(character =>
            InvalidSheetNameCharacters.Contains(character) ? '_' : character)).Trim().Trim('\'');
        if (safeBase.Length == 0)
        {
            safeBase = "Sheet";
        }

        if (pageNumber == 1)
        {
            return safeBase[..Math.Min(safeBase.Length, MaxSheetNameLength)];
        }

        var suffix = $" (續{pageNumber})";
        var prefixLength = MaxSheetNameLength - suffix.Length;
        if (prefixLength <= 0)
        {
            throw new InvalidOperationException("Excel continuation suffix is longer than the sheet-name limit.");
        }

        var prefix = safeBase[..Math.Min(safeBase.Length, prefixLength)].TrimEnd().TrimEnd('\'');
        return prefix + suffix;
    }
}

/// <summary>
/// 測試可以縮小大型明細換到續頁的列數上限。正式執行預設用 Excel 的列數上限 1,048,576 列。
/// 這個選項只影響會換到續頁的明細，其他固定版面不會跟著縮到測試的上限。
/// </summary>
internal sealed record WorkingPaperWriterOptions(uint ContinuationRowLimit = ExcelWorksheetConstraints.MaxRows)
{
    public uint ValidateAndGetLimit()
    {
        if (ContinuationRowLimit is < 20 or > ExcelWorksheetConstraints.MaxRows)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ContinuationRowLimit),
                $"WorkingPaper continuation row limit must be between 20 and {ExcelWorksheetConstraints.MaxRows}.");
        }

        return ContinuationRowLimit;
    }
}

/// <summary>
/// 報告寫出程式給測試用的設定。測試可以縮小資料驗證、預篩選與條件篩選報告的明細換到續頁的列數上限，正式執行仍用 Excel 的列數上限。
/// ValidationReport step1-3 差異表的固定版面占到第 16 列，所以至少要留第 17 列給一筆資料。測試也可以改報告收尾時的寫法，見 <see cref="Layout"/>。
/// </summary>
internal sealed record LegacyReportWriterOptions(uint ContinuationRowLimit = ExcelWorksheetConstraints.MaxRows)
{
    /// <summary>
    /// 資料驗證、預篩選與條件篩選報告收尾時的寫法。正式執行一律是 <see cref="FormalWorkbookLayout.SameAsExcel"/>。
    /// 測試改成 <see cref="FormalWorkbookLayout.AsWritten"/>，用同一份資料比對兩種寫法的內容與外觀。INF 不受影響，一律照原樣寫出。
    /// </summary>
    public FormalWorkbookLayout Layout { get; init; } = FormalWorkbookLayout.SameAsExcel;

    public uint ValidateAndGetLimit()
    {
        if (ContinuationRowLimit is < 17 or > ExcelWorksheetConstraints.MaxRows)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ContinuationRowLimit),
                $"Legacy report continuation row limit must be between 17 and {ExcelWorksheetConstraints.MaxRows}.");
        }

        return ContinuationRowLimit;
    }
}
