namespace JET.Domain;

public enum GlFieldKind
{
    Text,
    Date,
    Amount
}

public sealed record GlFieldColumn(string Column, GlFieldKind Kind);

/// <summary>
/// 把進階篩選 AST 的邏輯欄位 id 對應到 gl 實體欄位的白名單。
/// SQL 識別字只會取自這份對照，參數化查詢裡的識別字靠它把關，
/// 使用者輸入的值則一律用參數綁定。amount 對應 amount_scaled，
/// SQL builder 會用 ABS() 包住它，再用 scaled 整數比較。
/// </summary>
public static class GlFieldWhitelist
{
    public static bool TryResolve(string? fieldId, out GlFieldColumn column) =>
        JetFieldCatalog.TryResolveGlFilterField(fieldId, out column);
}
