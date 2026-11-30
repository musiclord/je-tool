using JET.Domain;

namespace JET.AuditCore;

/// <summary>
/// 預篩選報告用這個介面讀取一條規則的全部明細。介面不綁定特定資料庫，用一個查詢讀完全部命中分錄的 entry_id。
/// 讀出的分錄與順序，和畫面用的 <see cref="IPrescreenPageRepository"/> 在沒有指定排序時逐頁讀完的結果相同：依 entry_id 升冪。
/// 列出整張命中傳票的規則（未預期借貸組合）用這個介面讀，命中傳票只要算一次。如果逐頁讀，每一頁都會重算全部命中傳票。
/// </summary>
internal interface IPrescreenHitEntryStreamRepository
{
    IAsyncEnumerable<long> StreamEntryIdsAsync(
        string projectId,
        string ruleKey,
        FilterConditionContext context,
        CancellationToken cancellationToken);
}
