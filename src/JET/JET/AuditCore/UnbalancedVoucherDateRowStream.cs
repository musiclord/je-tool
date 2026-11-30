using JET.Domain;

namespace JET.AuditCore;

/// <summary>
/// 底稿 step1-1 用這個介面讀取借貸不平的傳票明細。介面不綁定特定資料庫，用一個查詢從頭讀到尾。
/// 不平的傳票依傳票號碼與總帳日期彙總後依序交出。判定哪些傳票不平時只看傳票號碼，
/// 這點和畫面用的 <see cref="IVoucherBalancePageRepository"/> 相同。
/// </summary>
internal interface IUnbalancedVoucherDateRowStreamRepository
{
    IAsyncEnumerable<UnbalancedVoucherDateRow> StreamVoucherDateRowsAsync(
        string projectId, CancellationToken cancellationToken);
}
