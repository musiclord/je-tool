using JET.Domain;

namespace JET.AuditCore;

/// <summary>Field Info 工作表上看得到的一列。實際的列位置與段落之間的空白由 renderer 決定。</summary>
internal sealed record FieldInfoRow(
    string DisplayName,
    string FieldType,
    int? TextLength,
    int? DecimalPlaces,
    string? ActualFieldName);

/// <summary>Field Info 工作表的全部內容：TB 與 GL 配對後的欄位各一組，由配對後的欄位定義產生。</summary>
internal sealed record FieldInfoProjection(
    IReadOnlyList<FieldInfoRow> TbRows,
    IReadOnlyList<FieldInfoRow> GlRows);

public static partial class JetAuditProgram
{
    /// <summary>
    /// 把配對後的欄位定義依欄位序號（從 1 起算）排好，轉成 Field Info 的列。
    /// 欄位定義由呼叫端先讀好，這個方法只負責轉換，不會查詢資料庫。
    /// </summary>
    internal static FieldInfoProjection ProjectFieldInfo(
        IReadOnlyList<FieldInfo> targetTbDefinitions,
        IReadOnlyList<FieldInfo> targetGlDefinitions)
    {
        ArgumentNullException.ThrowIfNull(targetTbDefinitions);
        ArgumentNullException.ThrowIfNull(targetGlDefinitions);

        return new FieldInfoProjection(
            ProjectRows(targetTbDefinitions),
            ProjectRows(targetGlDefinitions));
    }

    /// <summary>
    /// 依配對後的欄位定義，替來源檔的每一欄取一個報告上的名稱，名稱和 Field Info 相同，長度與順序和來源欄一致。
    /// 配對後的欄位定義前面幾欄和來源欄一一對應，同一個位置的定義記著這一欄原本的來源欄名，對得上才採用。
    /// 在原位置改名的標準欄位寫配對後的名稱。數字型的傳票號碼與科目編號在原位置是 _Temp 原欄，
    /// 這時寫另外追加、轉成文字的那一欄的名稱。其他來源欄寫 Field Info 上的名稱，通常就是來源欄名，
    /// 只有來源欄名剛好和配對後的名稱相同時，才是讓出原名後的名稱。
    /// 明細的值是原始資料列的值，所以值和 JET 整理後不同的欄照舊寫來源欄名：
    /// 往下填補空白的來源欄在原始列仍是空白，人工/自動分錄的原始值是來源的代碼。
    /// 攸關資料元素的來源欄也照舊寫來源欄名。只有條件篩選報告與「可靠性樣本_所有欄位」會在明細最後另外接上攸關資料元素欄，
    /// 那幾欄寫配對後的名稱。
    /// 照舊寫的來源欄名撞到配對後的名稱時，照 Field Info 讓出原名的寫法加「（來源）」，同一張表才不會出現兩欄同名。
    /// 對不上或沒有配對後欄位定義時，一律寫來源欄名。
    /// </summary>
    internal static IReadOnlyList<string> ReportNamesForSourceColumns(
        IReadOnlyList<string> sourceColumns,
        IReadOnlyList<FieldInfo> targetGlDefinitions,
        IReadOnlyCollection<string> filledDownSourceColumns)
    {
        ArgumentNullException.ThrowIfNull(sourceColumns);
        ArgumentNullException.ThrowIfNull(targetGlDefinitions);
        ArgumentNullException.ThrowIfNull(filledDownSourceColumns);

        var byOrdinal = new Dictionary<int, FieldInfo>(targetGlDefinitions.Count);
        foreach (var definition in targetGlDefinitions)
        {
            byOrdinal.TryAdd(definition.Ordinal, definition);
        }

        var filledDown = filledDownSourceColumns.ToHashSet(StringComparer.Ordinal);
        var names = new string?[sourceColumns.Count];
        for (var index = 0; index < sourceColumns.Count; index++)
        {
            var sourceName = sourceColumns[index];
            names[index] = !filledDown.Contains(sourceName)
                           && byOrdinal.TryGetValue(index + 1, out var definition)
                           && string.Equals(definition.Description ?? definition.FieldName, sourceName, StringComparison.Ordinal)
                ? ReportNameAtSourcePosition(definition, targetGlDefinitions)
                : null;
        }

        var taken = targetGlDefinitions
            .Where(static definition => definition.Origin != FieldInfoOrigin.Source)
            .Select(static definition => definition.FieldName)
            .Concat(names.OfType<string>())
            .ToHashSet(StringComparer.Ordinal);
        var sourceNames = sourceColumns.ToHashSet(StringComparer.Ordinal);
        var result = new string[sourceColumns.Count];
        for (var index = 0; index < sourceColumns.Count; index++)
        {
            if (names[index] is { } reportName)
            {
                result[index] = reportName;
                continue;
            }

            var candidate = sourceColumns[index];
            if (taken.Contains(candidate))
            {
                candidate = FieldInfoProjector.YieldedSourceName(candidate, taken, sourceNames.Contains);
            }

            taken.Add(candidate);
            result[index] = candidate;
        }

        return Array.AsReadOnly(result);
    }

    private static string? ReportNameAtSourcePosition(FieldInfo definition, IReadOnlyList<FieldInfo> targetGlDefinitions) =>
        definition.Origin switch
        {
            FieldInfoOrigin.Source => definition.FieldName,
            FieldInfoOrigin.Renamed when definition.JetField is { } jetField
                                         && jetField != JetFieldCatalog.GlManual
                                         && JetFieldCatalog.FindGlFieldBySemanticIdentity(jetField) is not null =>
                definition.FieldName,
            FieldInfoOrigin.Temp => targetGlDefinitions.FirstOrDefault(other =>
                other.Origin == FieldInfoOrigin.Renamed
                && string.Equals(other.JetField, definition.JetField, StringComparison.Ordinal)
                && string.Equals(other.Description, definition.Description, StringComparison.Ordinal))?.FieldName,
            _ => null
        };

    private static IReadOnlyList<FieldInfoRow> ProjectRows(IReadOnlyList<FieldInfo> definitions) =>
        Array.AsReadOnly(definitions
            .OrderBy(static definition => definition.Ordinal)
            .Select(ProjectRow)
            .ToArray());

    /// <summary>
    /// 「配對前欄位名稱」依欄位的來歷決定：原始來源欄寫欄名本身，配對後改名與 _Temp 原欄寫來源欄名，系統產生的欄寫說明句。
    /// 來源欄名和來源檔的欄名一字不差，前後不加任何符號，使用者才不會把符號當成原始資料的一部分。
    /// 「配對後欄位名稱」只有 JET 欄位才填，是不是 JET 欄位依來歷判斷，不從欄名結尾推斷。
    /// </summary>
    private static FieldInfoRow ProjectRow(FieldInfo definition)
    {
        var fieldType = definition.Kind switch
        {
            LegacyFieldKind.Text => "文字型態",
            LegacyFieldKind.Number => "數字型態",
            LegacyFieldKind.Date => "日期型態",
            LegacyFieldKind.Time => "時間型態",
            _ => throw new ArgumentOutOfRangeException(
                nameof(definition),
                definition.Kind,
                "未登錄的 Legacy 欄位型態。")
        };

        var displayName = definition.Origin is FieldInfoOrigin.Renamed or FieldInfoOrigin.Temp or FieldInfoOrigin.Generated
                          && !string.IsNullOrWhiteSpace(definition.Description)
            ? definition.Description
            : definition.FieldName;

        return new FieldInfoRow(
            displayName,
            fieldType,
            definition.Kind == LegacyFieldKind.Text ? definition.TextLength : null,
            definition.Kind == LegacyFieldKind.Number ? definition.DecimalPlaces : null,
            definition.IsJetField ? definition.FieldName : null);
    }
}
