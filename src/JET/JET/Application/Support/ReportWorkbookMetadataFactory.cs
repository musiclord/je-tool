using JET.Domain;

namespace JET.Application;

internal static class ReportWorkbookMetadataFactory
{
    public static async Task<ReportWorkbookMetadata> LoadAsync(
        string projectId,
        ProjectDocument document,
        IMappingStateStore mappingStore,
        IAccountCategoryStore categoryStore,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(mappingStore);
        ArgumentNullException.ThrowIfNull(categoryStore);

        var gl = await mappingStore.FindAsync(
            projectId,
            DatasetKind.Gl,
            cancellationToken).ConfigureAwait(false);
        if (gl is null)
        {
            throw new JetActionException(JetErrorCodes.StaleResult, MappingMessages.GlNotConfirmed);
        }

        var tb = await mappingStore.FindAsync(
            projectId,
            DatasetKind.Tb,
            cancellationToken).ConfigureAwait(false);

        var categorySnapshot = await categoryStore.ReadAsync(projectId, cancellationToken).ConfigureAwait(false);
        var metadata = new ReportWorkbookMetadata(
            document.PeriodStart,
            document.PeriodEnd,
            categorySnapshot.Revision,
            NormalizeGl(gl),
            tb);
        try
        {
            ReportWorkbookMetadataInvariant.Validate(metadata);
        }
        catch (ArgumentException exception)
        {
            // 走到這裡時一定已有確認過的 GL 配對，這時「欄位配對」的按鈕顯示「重新確認配對」，所以句子寫這個按鈕名稱。
            throw new JetActionException(
                JetErrorCodes.StaleResult,
                "已確認的欄位配對不完整，請到「欄位配對」按「重新確認配對」後再匯出。",
                innerException: exception);
        }

        return metadata;
    }

    public static IReadOnlyList<GlRdeFieldMetadata> AllRdeFields(ReportWorkbookMetadata metadata)
    {
        ReportWorkbookMetadataInvariant.Validate(metadata);
        var fields = (metadata.GlMapping.GlOptions
                      ?? GlMappingOptions.NormalizeLegacy(metadata.GlMapping.Mapping))
            .RdeFields;
        return ReportWorkbookMetadataInvariant.ValidateCustomFields(metadata, fields);
    }

    private static CommittedMapping NormalizeGl(CommittedMapping mapping) =>
        mapping.GlOptions is not null
            ? mapping
            : mapping with { GlOptions = GlMappingOptions.NormalizeLegacy(mapping.Mapping) };
}
