using JET.Domain;

namespace JET.AuditCore;

/// <summary>
/// 工作底稿 step4 匯出專用的一列傳票。傳票摘要和所選情境的標記由同一句 SQL 產生，
/// 正式匯出就不必重複呼叫畫面用的分頁查詢，也不必一再掃描 GL。
/// </summary>
internal sealed record WorkingPaperHighRiskVoucherRow(
    VoucherTagRow Voucher,
    IReadOnlyList<int> MatchedPositions);

/// <summary>
/// 工作底稿 step4 的傳票讀取介面。介面不綁定特定資料庫，實作用一次查詢從頭讀到尾。
/// 畫面用的 <c>query.highRiskSummaryVoucherPage</c> 是分頁讀取，
/// 正式匯出則只透過這個介面，依排序順序一張一張往下讀傳票，讀過的不會回頭再讀。
/// </summary>
internal interface IWorkingPaperHighRiskVoucherStreamRepository
{
    IAsyncEnumerable<WorkingPaperHighRiskVoucherRow> StreamAsync(
        string projectId,
        GlPopulationContext context,
        IReadOnlyList<int> scenarioPositions,
        CancellationToken cancellationToken);
}
