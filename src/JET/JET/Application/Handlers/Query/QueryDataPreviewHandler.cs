using System.Globalization;
using System.Text.Json;
using JET.Domain;

namespace JET.Application;

/// <summary>
/// query.dataPreview：給使用者看的資料預覽，只讀取資料，不會修改案件內容。
/// 用途是欄位配對時對照欄名與實際內容，以及進階篩選前先看數值、日期與摘要大概是什麼樣子。
/// 用 limit 與 offset 分批讀，每次最多回傳 200 筆，不會一次讀完整份資料。
/// GL(未納入測試) 可以用 exclusionReason 只看一種未納入原因。
/// GL 與 GL(未納入測試) 依已確認的 GL 配對列出欄位，回應另帶 columnDetails，寫出每欄的名稱與型別。
/// 金額一律是照存下的值換算的精確字串，由畫面補成四位小數。
/// </summary>
public sealed class QueryDataPreviewHandler(
    IProjectStore projectStore,
    ProjectSession session) : IApplicationActionHandler
{
    private const int DefaultLimit = 200;

    public string Action => "query.dataPreview";

    public async Task<object?> HandleAsync(JsonElement payload, CancellationToken cancellationToken)
    {
        var (projectId, repositories) = session.RequireActive();

        var datasetName = PayloadReader.GetRequiredString(payload, "dataset");
        if (!DataPreviewDatasetNames.TryParse(datasetName, out var dataset))
        {
            throw JetPayloadRejection.Create(JetErrorCodes.InvalidPayload, "preview_dataset_invalid");
        }

        var limit = PageRequestReader.ReadPageSize(payload, "limit", DefaultLimit);

        var offset = Math.Max(0, PayloadReader.GetOptionalInt(payload, "offset") ?? 0);

        // 畫面只在查詢 GL(未納入測試) 時送出五種原因之一，其他值只會在程式送錯資料時出現。
        GlExclusionReason? exclusionReason = null;
        var exclusionReasonName = PayloadReader.GetOptionalString(payload, "exclusionReason");
        if (exclusionReasonName is not null)
        {
            if (dataset != DataPreviewDataset.GlExcluded
                || !GlExclusionReasonNames.TryParse(exclusionReasonName, out var parsedReason))
            {
                throw JetPayloadRejection.Create(JetErrorCodes.InvalidPayload, "preview_exclusion_reason_invalid");
            }

            exclusionReason = parsedReason;
        }

        var document = await projectStore.FindAsync(projectId, cancellationToken)
            ?? throw new JetActionException(
                JetErrorCodes.ProjectNotFound,
                ProjectFolderMessages.ActiveProjectMissing);

        // GL 兩頁的欄位由已確認的配對決定：可用欄位和第四步、第五步讀同一份欄位目錄的答案。
        IReadOnlyList<DataPreviewGlColumn>? glColumns = null;
        if (dataset is DataPreviewDataset.Gl or DataPreviewDataset.GlExcluded)
        {
            var glMapping = await repositories.MappingStates.FindAsync(projectId, DatasetKind.Gl, cancellationToken);
            glColumns = DataPreviewGlColumns.For(dataset, glMapping?.Mapping, glMapping?.GlOptions);
        }

        var preview = await Task.Run(
            () => repositories.DataPreview.GetPreviewAsync(
                projectId, dataset, document.MoneyScale, limit, cancellationToken, offset, exclusionReason, glColumns),
            cancellationToken);

        // TB、科目配對與 PBC 兩頁也帶欄名與型別，畫面依型別決定哪一欄靠右，不必逐格判斷是不是數字。
        // PBC 兩頁的欄名就是來源欄名。只有已確認配對到金額位置的來源欄標成金額，還沒確認配對時全部是文字。
        object[]? columnDetails = dataset switch
        {
            DataPreviewDataset.Gl or DataPreviewDataset.GlExcluded => preview.ColumnDetails?
                .Select(static column => Detail(column.Key, column.Label, column.ValueType))
                .ToArray(),
            DataPreviewDataset.Tb => preview.Columns.Select(TbDetail).ToArray(),
            DataPreviewDataset.AccountMapping => preview.Columns.Select(AccountMappingDetail).ToArray(),
            DataPreviewDataset.PbcGl or DataPreviewDataset.PbcTb => await SourceDetailsAsync(),
            _ => null
        };

        async Task<object[]> SourceDetailsAsync()
        {
            var kind = dataset == DataPreviewDataset.PbcGl ? DatasetKind.Gl : DatasetKind.Tb;
            var state = await repositories.MappingStates.FindAsync(projectId, kind, cancellationToken);
            var amountKeys = JetFieldCatalog.AmountMappingKeys(kind);
            var amountColumns = (state?.Mapping ?? new Dictionary<string, string>())
                .Where(pair => amountKeys.Contains(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
                .Select(static pair => pair.Value)
                .ToHashSet(StringComparer.Ordinal);
            return preview.Columns
                .Select(column => Detail(
                    column,
                    column,
                    amountColumns.Contains(column) ? RdeFieldValueTypeNames.Amount : RdeFieldValueTypeNames.Text))
                .ToArray();
        }

        return new
        {
            dataset = datasetName,
            columns = preview.Columns,
            columnDetails,
            rows = preview.Rows,
            totalCount = preview.TotalCount,
            stats = ToWireStats(preview.Stats)
        };
    }

    private static object Detail(string key, string label, string valueType) =>
        new { key, label, valueType };

    /// <summary>
    /// TB 的欄名和資料驗證報告的檔案欄位資訊寫的配對後欄位名稱相同，例如「會計科目編號_TB」「試算表變動金額_TB」。
    /// 只有變動金額是金額。
    /// </summary>
    private static object TbDetail(string column) => column switch
    {
        JetFieldCatalog.TbChangeAmount => Detail(column, TbReportName(column), RdeFieldValueTypeNames.Amount),
        JetFieldCatalog.TbAccountNumber or JetFieldCatalog.TbAccountName =>
            Detail(column, TbReportName(column), RdeFieldValueTypeNames.Text),
        _ => throw new InvalidOperationException($"TB 的資料預覽沒有欄位 '{column}'。")
    };

    /// <summary>
    /// 科目配對不在報告的檔案欄位資訊裡，沒有配對後的名稱，所以欄名和欄位配對畫面相同，例如「會計科目編號」。
    /// 第三欄是已存的分類，畫面寫成「科目分類」。
    /// </summary>
    private static object AccountMappingDetail(string column) => column switch
    {
        JetFieldCatalog.TbAccountNumber or JetFieldCatalog.TbAccountName =>
            Detail(column, TbSlotLabel(column), RdeFieldValueTypeNames.Text),
        "standardizedCategory" => Detail(column, "科目分類", RdeFieldValueTypeNames.Text),
        _ => throw new InvalidOperationException($"科目配對的資料預覽沒有欄位 '{column}'。")
    };

    private static string TbReportName(string key) =>
        JetFieldCatalog.TbFields.Single(field => field.SemanticIdentity == key).LegacyFieldName
        ?? throw new InvalidOperationException($"TB 欄位 '{key}' 沒有報告上的名稱。");

    private static string TbSlotLabel(string key) =>
        JetFieldCatalog.TbMappingSlots.Single(slot => slot.Key == key).Label;

    private static object? ToWireStats(DataPreviewStats? stats) => stats switch
    {
        null => null,
        // 金額和明細一樣用字串傳，畫面補四位小數時不經過浮點數。
        GlPreviewStats gl => new
        {
            amountAbsMin = gl.AmountAbsMin.ToString(CultureInfo.InvariantCulture),
            amountAbsMax = gl.AmountAbsMax.ToString(CultureInfo.InvariantCulture),
            glDateMin = gl.GlDateMin,
            glDateMax = gl.GlDateMax,
            voucherCount = gl.VoucherCount
        },
        GlExcludedPreviewStats excluded => new
        {
            blankGlDateCount = excluded.BlankGlDateCount,
            unrecognizedGlDateCount = excluded.UnrecognizedGlDateCount,
            beforePeriodCount = excluded.BeforePeriodCount,
            afterPeriodCount = excluded.AfterPeriodCount,
            postingStatusCount = excluded.PostingStatusCount
        },
        _ => throw new InvalidOperationException(
            $"不支援的 data preview stats 型別 '{stats.GetType().Name}'。")
    };
}
