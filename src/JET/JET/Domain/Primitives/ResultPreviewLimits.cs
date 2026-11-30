namespace JET.Domain;

/// <summary>結果摘要最多先列出的列數。這個上限只決定先顯示幾列，不影響結果的判斷，也不改變明細查詢的分頁預設值。</summary>
public static class ResultPreviewLimits
{
    public const int SummaryRows = 50;
}
