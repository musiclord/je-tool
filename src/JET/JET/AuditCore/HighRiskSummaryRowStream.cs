using JET.Domain;

namespace JET.AuditCore;

/// <summary>
/// 條件篩選報告「#Criteria Select n」用這個介面讀取整張傳票的分錄。介面不綁定特定資料庫，實作每個情境只用一個查詢從頭讀到尾。
/// 讀出的分錄和畫面用的 <see cref="IHighRiskSummaryRowPageRepository"/> 只指定這個情境時逐頁讀完相同，
/// 也就是命中傳票的全部有效分錄，但不含傳票號碼空白的分錄。順序照舊版的明細表依傳票號碼升冪，傳票號碼依字元碼比較，
/// 同一張傳票照原本的列順序，也就是 entry_id 升冪。畫面沒有指定排序時照 entry_id 升冪，使用者可以自己改排序。
/// 命中傳票只算一次，逐頁讀取則是每一頁都要重算一次。<c>IsHit</c> 是這筆分錄本身是否命中這個情境。
/// </summary>
internal interface IHighRiskSummaryRowStreamRepository
{
    IAsyncEnumerable<(long EntryId, bool IsHit)> StreamAsync(
        string projectId,
        GlPopulationContext context,
        int scenarioPosition,
        CancellationToken cancellationToken);
}
