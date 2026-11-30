using JET.Domain;

namespace JET.AuditCore;

/// <summary>
/// 資料可靠性抽樣清單與底稿 step2 用這個介面讀取一次驗證的全部樣本。介面不綁定特定資料庫，用一個查詢從頭讀到尾。
/// 讀出的樣本與順序，和畫面用的 <see cref="IInfSamplePageRepository"/> 在沒有指定排序與搜尋時逐頁讀完的結果相同：
/// 只讀 <c>resultId</c> 那一次驗證抽出、而且納入測試的樣本，依 entry_id 升冪。
/// </summary>
internal interface IInfSampleStreamRepository
{
    IAsyncEnumerable<InfSampleRow> StreamAsync(string projectId, string resultId, CancellationToken cancellationToken);
}
