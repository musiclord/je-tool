namespace JET.Domain;

/// <summary>預篩選 R6「較少使用之科目」的完整科目使用彙總。每個不重複的科目一列，列上是這個科目的分錄筆數與借貸方合計。</summary>
public sealed record AccountUsageExportRow(
    string AccountNumber,
    string? AccountName,
    long EntryCount,
    long DebitTotalScaled,
    long CreditTotalScaled);

public interface IAccountUsageExportRepository
{
    Task<IReadOnlyList<AccountUsageExportRow>> FetchAllAsync(
        string projectId,
        string periodStart,
        string periodEnd,
        CancellationToken cancellationToken);
}
