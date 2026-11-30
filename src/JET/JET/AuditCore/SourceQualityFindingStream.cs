using JET.Domain;

namespace JET.AuditCore;

/// <summary>
/// 資料驗證報告用這個介面讀取來源資料品質的全部明細。介面不綁定特定資料庫，用一個查詢從頭讀到尾。
/// 讀出的分錄與順序，和畫面用的 <see cref="ISourceQualityPageRepository"/> 在沒有指定排序與搜尋時逐頁讀完的結果相同：
/// 讀出總帳日期空白的分錄，未納入測試的分錄也一起讀，依 entry_id 升冪。
/// </summary>
internal interface ISourceQualityFindingStreamRepository
{
    IAsyncEnumerable<SourceQualityFindingRow> StreamAsync(string projectId, CancellationToken cancellationToken);
}
