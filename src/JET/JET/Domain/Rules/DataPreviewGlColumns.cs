namespace JET.Domain;

/// <summary>
/// 資料預覽 GL 與 GL(未納入測試) 的欄位清單與順序。
/// 核心欄位在前，接著是已配對的選填欄位與攸關資料元素欄位。沒有配對的欄位不列出，借方與貸方金額也不分成兩欄。
/// 兩頁列出同一組欄位，GL(未納入測試) 最後多一欄未納入原因。選填欄位算不算已配對，和第四步、第五步讀同一份
/// <see cref="JetFieldCatalog.AvailableGlFields"/>，所以傳票核准日選「與總帳日期相同」時也會列出。
/// 傳票文件項次是核心欄位，自動編號時照樣列出。
/// 欄名和資料驗證報告的檔案欄位資訊寫的配對後欄位名稱相同，例如「過帳碼_JE」，使用者在預覽與報告看到同一個名稱。
/// 標準欄位取欄位目錄的 <see cref="JetFieldDefinition.LegacyFieldName"/>，攸關資料元素取 <see cref="GlRdeOutputNames"/>。
/// 借貸別與未納入原因在報告上沒有配對後的名稱，照畫面的名稱。查詢也依這份欄位清單產生。
/// </summary>
internal static class DataPreviewGlColumns
{
    /// <summary>核心欄位與它在回應裡的鍵，依 GL 頁的欄位順序排列。</summary>
    private static readonly (string Field, string Key)[] CoreFields =
    [
        (JetFieldCatalog.GlVoucherNumber, "voucherNumber"),
        (JetFieldCatalog.GlLineItem, "lineItem"),
        (JetFieldCatalog.GlDate, "glDate"),
        (JetFieldCatalog.GlAccountNumber, "accountNumber"),
        (JetFieldCatalog.GlAccountName, "accountName"),
        (JetFieldCatalog.GlDescription, "description"),
        (JetFieldCatalog.GlAmount, "amount")
    ];

    /// <summary>選填欄位的回應鍵。列出的順序依欄位目錄，已配對的才列出。</summary>
    private static readonly IReadOnlyDictionary<string, string> OptionalFieldKeys =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [JetFieldCatalog.GlApprovalDate] = "approvalDate",
            [JetFieldCatalog.GlSourceModule] = "sourceModule",
            [JetFieldCatalog.GlCreatedBy] = "createdBy",
            [JetFieldCatalog.GlApprovedBy] = "approvedBy",
            [JetFieldCatalog.GlManual] = "manualAuto",
            [JetFieldCatalog.GlPostingStatus] = "postingStatus"
        };

    /// <summary>借貸別由金額的配對方式決定，每筆分錄都有，接在金額後面。名稱和配對畫面的借貸別欄位相同。</summary>
    private static readonly DataPreviewGlColumn DebitCredit = new(
        "drCr",
        JetFieldCatalog.GlMappingSlots.Single(static slot => slot.Key == JetFieldCatalog.GlDrCr).Label,
        RdeFieldValueTypeNames.Text,
        DataPreviewGlValueSource.EntryText,
        "dr_cr");

    private static readonly DataPreviewGlColumn ExclusionReason = new(
        "exclusionReason",
        "未納入原因",
        RdeFieldValueTypeNames.Text,
        DataPreviewGlValueSource.EntryExclusionReason,
        "exclusion_reason");

    /// <param name="mapping">已確認的 GL 配對。還沒確認時是 null，這時不列選填欄位與攸關資料元素欄位。</param>
    /// <param name="options">配對的投影設定。沒有時依配對本身推出傳票核准日的模式，也不會有攸關資料元素欄位。</param>
    internal static IReadOnlyList<DataPreviewGlColumn> For(
        DataPreviewDataset dataset,
        IReadOnlyDictionary<string, string>? mapping,
        GlMappingOptions? options)
    {
        if (dataset is not (DataPreviewDataset.Gl or DataPreviewDataset.GlExcluded))
        {
            throw new ArgumentOutOfRangeException(nameof(dataset), dataset, "只有 GL 與 GL(未納入測試) 依配對列欄位。");
        }

        var available = mapping is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : JetFieldCatalog.AvailableGlFields(mapping, options).ToHashSet(StringComparer.Ordinal);

        var columns = CoreFields.Select(static core => EntryColumn(core.Field, core.Key)).ToList();
        columns.Add(DebitCredit);
        columns.AddRange(JetFieldCatalog.GlFields
            .Where(field => OptionalFieldKeys.ContainsKey(field.SemanticIdentity) && available.Contains(field.SemanticIdentity))
            .Select(static field => EntryColumn(field.SemanticIdentity, OptionalFieldKeys[field.SemanticIdentity])));
        if (mapping is not null)
        {
            var rdeFields = options?.RdeFields ?? [];
            var rdeNames = GlRdeOutputNames.Resolve(rdeFields);
            columns.AddRange(rdeFields.Select(field => new DataPreviewGlColumn(
                field.FieldId, rdeNames[field.FieldId], field.ValueType, DataPreviewGlValueSource.Rde, field.FieldId)));
        }

        if (dataset == DataPreviewDataset.GlExcluded)
        {
            columns.Add(ExclusionReason);
        }

        return columns;
    }

    private static DataPreviewGlColumn EntryColumn(string semanticIdentity, string key)
    {
        var field = JetFieldCatalog.GlFields.Single(field => field.SemanticIdentity == semanticIdentity);
        var (valueType, source) = field.Kind switch
        {
            JetFieldValueKind.Date => (RdeFieldValueTypeNames.Date, DataPreviewGlValueSource.EntryText),
            JetFieldValueKind.Amount => (RdeFieldValueTypeNames.Amount, DataPreviewGlValueSource.EntryAmount),
            // 目錄裡唯一的布林欄位是人工或自動分錄，畫面寫「人工」「自動」。
            JetFieldValueKind.Boolean => (RdeFieldValueTypeNames.Text, DataPreviewGlValueSource.EntryManualAuto),
            _ => (RdeFieldValueTypeNames.Text, DataPreviewGlValueSource.EntryText)
        };
        return new DataPreviewGlColumn(
            key,
            field.LegacyFieldName ?? throw new InvalidOperationException($"GL 欄位 '{semanticIdentity}' 沒有報告上的名稱。"),
            valueType,
            source,
            field.SemanticSqlTarget);
    }
}
