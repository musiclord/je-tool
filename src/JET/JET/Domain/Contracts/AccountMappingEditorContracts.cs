namespace JET.Domain;

public sealed record AccountMappingEditRow(string AccountNumber, string? AccountName, string? CategoryId);
public sealed record AccountMappingChange(string AccountNumber, string CategoryId);

/// <summary>分頁讀取科目清單並儲存局部修改。從 Excel 匯入時，改由 <see cref="IAccountMappingStore"/> 整份取代。</summary>
public interface IAccountMappingEditorRepository
{
    Task<PageResult<AccountMappingEditRow>> GetPageAsync(
        string projectId, PageRequest request, string? search, CancellationToken cancellationToken,
        string? categoryId = null);
    Task SaveAsync(string projectId, IReadOnlyList<AccountMappingChange> changes,
        CancellationToken cancellationToken);
}
