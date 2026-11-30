namespace JET.Domain;

/// <summary>科目配對範本是工作檔，不經過報告的生命週期，但正式寫出時仍會帶上工作簿中繼資料。</summary>
internal interface IFormalAccountMappingTemplateWriter : IAccountMappingTemplateWriter
{
    Task WriteFormalAsync(
        Stream output,
        IReadOnlyList<AccountMappingTemplateRow> rows,
        IReadOnlyList<AccountCategory> categories,
        ReportWorkbookMetadata workbookMetadata,
        CancellationToken cancellationToken,
        Action<WorkingPaperProgress>? progress = null);
}
