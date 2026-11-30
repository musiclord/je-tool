namespace JET.Domain;

internal static class ManualAutoPolicyErrors
{
    internal const string OverlapValueKey = "JET.ManualAutoOverlapValue";

    internal static ArgumentException Overlap(string value)
    {
        var error = new ArgumentException($"manualAutoPolicy 的 manual/automatic 代碼不得重疊：'{value}'。", "options");
        error.Data[OverlapValueKey] = value;
        return error;
    }
}

/// <summary>
/// JET 報告內嵌欄位配對 metadata 的固定位置與版本。檔案有這組 marker、version 與 payload 時，帶入配對一律以它為準。
/// 檔案沒有 JET 記下的隱藏配對時，例如舊版的底稿，改讀同一張工作表上看得見的配對前後欄位對照表，推得一份草稿。
/// </summary>
public static class MappingMetadataFormat
{
    public const string WorksheetName = "自動化工具-檔案欄位資訊";
    public const string Marker = "JET_MAPPING_METADATA";
    public const int CurrentVersion = 2;
    public const string MarkerCell = "F1";
    public const string VersionCell = "G1";
    public const string PayloadCell = "H1";
}

public static class ApprovalDateModeNames
{
    public const string Unmapped = "unmapped";
    public const string Mapped = "mapped";
    public const string SameAsGlDate = "sameAsGlDate";

    public static bool IsCanonical(string? value) => value is Unmapped or Mapped or SameAsGlDate;
}

public static class RdeFieldValueTypeNames
{
    public const string Text = "text";
    public const string Date = "date";
    public const string Amount = "amount";

    public static bool IsCanonical(string? value) => value is Text or Date or Amount;

    /// <summary>畫面與訊息上的名稱，和第三步下拉選單 ui-core.js 的 RDE_VALUE_TYPES 相同。</summary>
    public static string DisplayName(string? value) => value switch
    {
        Date => "日期",
        Amount => "金額",
        _ => "文字"
    };
}

/// <summary>
/// 攸關資料元素的值與顯示名稱的長度上限，以 .NET 的 UTF-16 code unit 數計算，超過上限的內容不會被截斷。
/// 文字值超過上限時記成投影錯誤，顯示名稱超過上限時，驗證配對設定就會拒絕。
/// </summary>
public static class GlRdeStorageLimits
{
    public const int TextValueUtf16CodeUnits = TextStorageLimits.KeyUtf16CodeUnits;
    public const int LabelUtf16CodeUnits = TextStorageLimits.TextUtf16CodeUnits;
}

public sealed record GlPostingStatusPolicy(
    IReadOnlyList<string> AcceptedValues,
    bool IncludeBlank);

public sealed record GlManualAutoPolicy(
    IReadOnlyList<string> ManualValues,
    IReadOnlyList<string> AutomaticValues)
{
    // 沒有指定時逐值判定。補集與空白要由使用者分別指定。
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? UnlistedValueKind { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? BlankValueKind { get; init; }
}

public static class ManualAutoValueKindNames
{
    public const string Reject = "reject";
    public const string Manual = "manual";
    public const string Automatic = "automatic";
    public const string Unclassified = "unclassified";
    public static bool IsUnlisted(string? value) => value is null or Reject or Manual or Automatic;
    public static bool IsBlank(string? value) => IsUnlisted(value) || value == Unclassified;
    public static bool HasRequiredCodes(GlManualAutoPolicy policy) =>
        (policy.ManualValues.Count > 0 || policy.UnlistedValueKind == Manual)
        && (policy.AutomaticValues.Count > 0 || policy.UnlistedValueKind == Automatic);
}

public sealed record GlRdeFieldMetadata(
    string FieldId,
    string SourceColumn,
    string Label,
    string ValueType);

/// <summary>
/// GL mapping v2 的投影設定。過帳狀態、核准日、人工與自動分錄、RDE 與往下填補的欄位，
/// 都由這一份 options 驗證、投影並保存，免得 provider 或 metadata reader 各自解讀。
/// </summary>
public sealed record GlMappingOptions(
    string ApprovalDateMode,
    GlPostingStatusPolicy? PostingStatusPolicy,
    GlManualAutoPolicy ManualAutoPolicy,
    IReadOnlyList<GlRdeFieldMetadata> RdeFields)
{
    /// <summary>
    /// 確認配對時要「往下填補空白」的 GL 欄位（mapping key），照欄位目錄的順序、不重複，只能是有來源欄的非字面值欄位。
    /// 投影時，把這些欄位所用來源欄的空白補成同一來源裡上一列的值，PBC-GL 本身不會被修改。配對沒有這份設定時是空清單。
    /// </summary>
    public IReadOnlyList<string> FillDownFields { get; init; } = [];

    /// <summary>
    /// 確認配對時往下填補了幾格。這個數字由投影算出並跟著配對保存，重開案件後，第三步摘要與報告的配對資訊才寫得出來。
    /// 請求不帶這個數字，配對沒有這個數字時是 0。
    /// </summary>
    public long FillDownCount { get; init; }

    public static GlMappingOptions NormalizeLegacy(IReadOnlyDictionary<string, string> mapping)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        var approvalDateMode = mapping.TryGetValue(GlMappingKeys.ApprovalDate, out var approvalDate)
                               && !string.IsNullOrWhiteSpace(approvalDate)
            ? ApprovalDateModeNames.Mapped
            : ApprovalDateModeNames.Unmapped;

        return new GlMappingOptions(
            approvalDateMode,
            null,
            new GlManualAutoPolicy(["1"], ["0"]),
            []);
    }
}

/// <summary>GL mapping v2 options 的正規化與完整驗證，不依賴任何 provider。</summary>
public static class GlMappingOptionsRules
{
    public static GlMappingOptions NormalizeAndValidate(
        IReadOnlyDictionary<string, string> mapping,
        IReadOnlyList<string> sourceColumns,
        GlMappingOptions options)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(sourceColumns);
        ArgumentNullException.ThrowIfNull(options);

        if (!ApprovalDateModeNames.IsCanonical(options.ApprovalDateMode))
        {
            throw new ArgumentException(
                "approvalDateMode 必須是 unmapped、mapped 或 sameAsGlDate。",
                nameof(options));
        }

        var approvalMapped = HasMappedColumn(mapping, GlMappingKeys.ApprovalDate);
        if (options.ApprovalDateMode == ApprovalDateModeNames.Mapped && !approvalMapped)
        {
            throw new ArgumentException(
                "approvalDateMode 為 mapped 時必須配對 approvalDate。",
                nameof(options));
        }

        if (options.ApprovalDateMode != ApprovalDateModeNames.Mapped && approvalMapped)
        {
            throw new ArgumentException(
                $"approvalDateMode 為 {options.ApprovalDateMode} 時不得配對 approvalDate。",
                nameof(options));
        }

        var manualValues = NormalizeCodes(options.ManualAutoPolicy.ManualValues, "manualValues");
        var automaticValues = NormalizeCodes(options.ManualAutoPolicy.AutomaticValues, "automaticValues");
        var normalizedManualPolicy = options.ManualAutoPolicy with { ManualValues = manualValues, AutomaticValues = automaticValues };
        if (!ManualAutoValueKindNames.IsUnlisted(normalizedManualPolicy.UnlistedValueKind)
            || !ManualAutoValueKindNames.IsBlank(normalizedManualPolicy.BlankValueKind))
            throw new ArgumentException("人工與自動分錄的補集或空白處理設定不正確。", nameof(options));
        if (!ManualAutoValueKindNames.HasRequiredCodes(normalizedManualPolicy))
        {
            throw new ArgumentException(
                "人工與自動代碼各需至少一個非空白值；使用單側清單時，另一側須明確指定為補集。",
                nameof(options));
        }

        var automaticSet = automaticValues.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var overlap = manualValues.FirstOrDefault(automaticSet.Contains);
        if (overlap is not null)
        {
            throw ManualAutoPolicyErrors.Overlap(overlap);
        }

        var sourceSet = sourceColumns.ToHashSet(StringComparer.Ordinal);
        var mappedSourceSet = mapping
            .Where(static pair => !JetFieldCatalog.IsGlLiteralMappingKey(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
            .Select(static pair => pair.Value)
            .ToHashSet(StringComparer.Ordinal);
        var fieldIds = new HashSet<string>(StringComparer.Ordinal);
        var rdeSources = new HashSet<string>(StringComparer.Ordinal);
        var canonicalRde = new List<GlRdeFieldMetadata>(options.RdeFields.Count);
        foreach (var field in options.RdeFields)
        {
            if (!IsCanonicalFieldId(field.FieldId))
            {
                throw new ArgumentException(
                    "rdeFields.fieldId 必須是後端產生的 rde.<32 lowercase hex> stable ID。",
                    nameof(options));
            }

            if (!fieldIds.Add(field.FieldId))
            {
                throw new ArgumentException($"rdeFields.fieldId 重複：'{field.FieldId}'。", nameof(options));
            }

            if (string.IsNullOrWhiteSpace(field.SourceColumn) || !sourceSet.Contains(field.SourceColumn))
            {
                throw new ArgumentException(
                    $"rdeFields.sourceColumn 不存在於目前來源批次：'{field.SourceColumn}'。",
                    nameof(options));
            }

            if (!rdeSources.Add(field.SourceColumn))
            {
                throw new ArgumentException(
                    $"rdeFields.sourceColumn 重複：'{field.SourceColumn}'。",
                    nameof(options));
            }

            if (mappedSourceSet.Contains(field.SourceColumn))
            {
                throw new ArgumentException(
                    $"RDE 來源欄不得與核心 mapping 重複：'{field.SourceColumn}'。",
                    nameof(options));
            }

            var label = field.Label?.Trim() ?? string.Empty;
            if (label.Length == 0 || label.Length > GlRdeStorageLimits.LabelUtf16CodeUnits)
            {
                throw new ArgumentException(
                    $"rdeFields.label 必須是 1–{GlRdeStorageLimits.LabelUtf16CodeUnits} 個 UTF-16 code units。",
                    nameof(options));
            }

            if (!RdeFieldValueTypeNames.IsCanonical(field.ValueType))
            {
                throw new ArgumentException(
                    "rdeFields.valueType 必須是 text、date 或 amount。",
                    nameof(options));
            }

            canonicalRde.Add(field with { Label = label });
        }

        return options with
        {
            ManualAutoPolicy = normalizedManualPolicy,
            RdeFields = canonicalRde,
            FillDownFields = NormalizeFillDownFields(mapping, options.FillDownFields)
        };
    }

    /// <summary>
    /// 往下填補的欄位只能是有來源欄的 GL 非字面值欄位，而且不能重複。回傳的清單照欄位目錄的順序排好。
    /// 借方與貸方代碼是字面值而非來源欄，傳票文件項次自動編號與「與總帳日期相同」的核准日則沒有來源欄，所以這些都不能填補。
    /// 填補是針對來源欄做的，配到同一個來源欄的其他欄位實際上也會被填補，所以依來源欄成組一起列入，
    /// 回應、保存與摘要才寫得出所有被填補的欄位。
    /// </summary>
    public static IReadOnlyList<string> NormalizeFillDownFields(
        IReadOnlyDictionary<string, string> mapping,
        IReadOnlyList<string> fields)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(fields);
        var chosen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in fields)
        {
            if (string.IsNullOrWhiteSpace(key) || !JetFieldCatalog.IsGlMappingKey(key) || JetFieldCatalog.IsGlLiteralMappingKey(key))
            {
                throw new ArgumentException($"fillDownFields 只能是 GL 的來源欄位：'{key}'。", nameof(fields));
            }

            if (!HasMappedColumn(mapping, key))
            {
                throw new ArgumentException($"fillDownFields 的欄位沒有來源欄：'{key}'。", nameof(fields));
            }

            if (!chosen.Add(key))
            {
                throw new ArgumentException($"fillDownFields 重複：'{key}'。", nameof(fields));
            }
        }

        var columns = chosen.Select(key => mapping[key]).ToHashSet(StringComparer.Ordinal);
        return JetFieldCatalog.GlMappingKeys
            .Where(key => !JetFieldCatalog.IsGlLiteralMappingKey(key)
                          && mapping.TryGetValue(key, out var column)
                          && column is not null
                          && columns.Contains(column))
            .ToArray();
    }

    public static bool IsCanonicalFieldId(string? fieldId) =>
        fieldId is not null
        && fieldId.Length == 36
        && fieldId.StartsWith("rde.", StringComparison.Ordinal)
        && fieldId.AsSpan(4).IndexOfAnyExcept("0123456789abcdef") < 0;

    private static IReadOnlyList<string> NormalizeCodes(
        IReadOnlyList<string> values,
        string fieldName)
    {
        ArgumentNullException.ThrowIfNull(values);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>(values.Count);
        foreach (var raw in values)
        {
            var value = raw?.Trim() ?? string.Empty;
            if (value.Length == 0)
            {
                throw new ArgumentException(
                    $"manualAutoPolicy.{fieldName} 不得包含空白代碼。",
                    nameof(values));
            }

            if (seen.Add(value))
            {
                result.Add(value);
            }
        }

        return result;
    }

    private static bool HasMappedColumn(IReadOnlyDictionary<string, string> mapping, string key) =>
        mapping.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value);
}

public sealed record GlMappingDraftMetadata(
    IReadOnlyDictionary<string, string> Mapping,
    string AmountMode,
    string ApprovalDateMode,
    GlPostingStatusPolicy? PostingStatusPolicy,
    GlManualAutoPolicy ManualAutoPolicy,
    IReadOnlyList<GlRdeFieldMetadata> RdeFields)
{
    /// <summary>往下填補的欄位，報告裡沒有這一項時是空清單。</summary>
    public IReadOnlyList<string> FillDownFields { get; init; } = [];

    public GlMappingOptions ToOptions() => new(
        ApprovalDateMode,
        PostingStatusPolicy,
        ManualAutoPolicy,
        RdeFields)
    {
        FillDownFields = FillDownFields
    };
}

public sealed record TbMappingDraftMetadata(
    IReadOnlyDictionary<string, string> Mapping,
    string ChangeMode);

/// <summary>
/// 帶入第三步的欄位配對草稿，有兩種來源：檔案隱藏紀錄記下的確認配對，以及由「自動化工具-檔案欄位資訊」
/// 看得見的對照表推得的草稿（FieldInfoSheetMapping）。
/// 隱藏紀錄如果是報表共用中繼資料（JET_Metadata），而且匯出時 TB 還沒確認配對，紀錄裡就沒有 TB，Tb 是 null。
/// 「自動化工具-檔案欄位資訊」F1:H1 的紀錄則一定同時有 GL 與 TB。
/// 推得的草稿在沒有匯入 TB，或 TB 段沒有任何配對、也沒有要重選的項目時，Tb 是 null。
/// </summary>
public sealed record MappingDraftMetadata(
    int FormatVersion,
    GlMappingDraftMetadata Gl,
    TbMappingDraftMetadata? Tb);

/// <summary>
/// 「自動化工具-檔案欄位資訊」看得見的一列：A 欄「配對前欄位名稱」、B 欄「欄位型態」、E 欄「配對後欄位名稱」，
/// 值照儲存格原文保留，空白與【】都不去掉。
/// </summary>
public sealed record FieldInfoSheetRow(
    string BeforeName,
    string? FieldType,
    string? AfterName);

/// <summary>
/// 「自動化工具-檔案欄位資訊」看得見的 TB 與 GL 配對前後欄位對照表，各段只有資料列，標題與表頭已經去掉。
/// 舊版與新版 JET 寫的都是這張表，怎麼從這張表推得配對，見 FieldInfoSheetMapping。
/// </summary>
public sealed record FieldInfoSheet(
    IReadOnlyList<FieldInfoSheetRow> Tb,
    IReadOnlyList<FieldInfoSheetRow> Gl);

/// <summary>
/// 從檔案讀到、要帶入第三步的配對來源，Recorded 與 FieldInfoSheet 恰好只有一個有值。Recorded 是 JET 記下的隱藏配對紀錄，
/// 也就是 JET_Metadata 或 F1:H1。檔案沒有隱藏紀錄時改用 FieldInfoSheet，也就是看得見的對照表，由 handler 從它推得草稿。
/// </summary>
public sealed record MappingDraftSource(
    MappingDraftMetadata? Recorded,
    FieldInfoSheet? FieldInfoSheet)
{
    public MappingDraftMetadata? Recorded { get; init; } = (Recorded is null) != (FieldInfoSheet is null)
        ? Recorded
        : throw new ArgumentException("Recorded 與 FieldInfoSheet 必須恰有一個。", nameof(Recorded));
}
