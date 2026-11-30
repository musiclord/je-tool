using JET.Domain;

namespace JET.AuditCore;

/// <summary>
/// 資料驗證報告 V_Report 6 用這個介面讀取借貸不平傳票的全部有效分錄。介面不綁定特定資料庫，
/// 實作用一個查詢依 entry_id 升冪讀完全部 entry_id，所以哪些傳票不平只算一次。
/// </summary>
internal interface IUnbalancedVoucherEntryStreamRepository
{
    IAsyncEnumerable<long> StreamEntryIdsAsync(string projectId, CancellationToken cancellationToken);
}
