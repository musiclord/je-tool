using System.Globalization;
using JET.Domain;

namespace JET.AuditCore;

/// <summary>
/// 欄位配對無法轉換時給使用者看的說明。同一個來源欄的同一種問題只寫一次處理方式，再依值列出列號。
/// 空白值直接寫成「空白」，避免出現「值「」」這種寫法。列號本身已經用「、」與「，」分開，所以同一欄的不同值之間用全形空白分開。
/// 每一組也放進 <see cref="JetErrorDetail"/> 並帶上來源欄，
/// 第三步據此逐組列出並提供「前往設定」。<c>message</c> 是開頭一句再依序接上各組文字，
/// 前端拿掉各組文字就得到開頭那句。
/// </summary>
internal static class ProjectionFailureText
{
    // 每組最多列出幾個不同的值，以及每個值最多列出幾個列號。超過時改為寫出總數，避免錯誤區比資料本身還長。
    internal const int MaxValuesPerGroup = 10;
    internal const int MaxRowsPerValue = 10;
    // 超過文字上限的值可能整段很長，所以只顯示前 50 字再加「…」，分組時仍用完整的值。
    internal const int MaxDisplayedValueLength = 50;
    // 同一欄不同值之間的分隔。
    private const string ValueSeparator = "　";

    internal static JetActionException Create(ProjectionResult projection)
    {
        ArgumentNullException.ThrowIfNull(projection);
        var errors = projection.Errors;
        // 先寫開頭一句，清單只列出一部分時在句尾註明。
        var partial = projection.ErrorGroups is null
            ? projection.TotalErrorCount > errors.Count && errors.Count > 0
            : projection.ErrorGroups.Any(group => group.OmittedValueRowCount > 0
                || group.Values.Any(value => value.Count > value.Rows.Count));
        var lead = $"有 {CountText.Format(projection.TotalErrorCount)} 列的值無法讀取，本次配對未儲存"
            + (partial ? "，僅列出部分的值與列號。" : "。");

        var details = projection.ErrorGroups is { } summaries
            ? summaries.Select(group => new JetErrorDetail(null, null, GroupText(group))
            { SourceColumn = group.Field, ReasonCode = group.ReasonCode }).ToList()
            : errors
            .GroupBy(error => (error.Field, error.Reason))
            .Select(group => new JetErrorDetail(null, null, GroupText(group.Key.Field, group.Key.Reason, group.ToList()))
            {
                SourceColumn = group.Key.Field,
                ReasonCode = group.First().ReasonCode
            })
            .ToList();

        return new JetActionException(
            JetErrorCodes.ProjectionFailed,
            lead + string.Concat(details.Select(detail => detail.Message)))
        {
            Details = details
        };
    }

    private static string GroupText(ProjectionErrorGroupSummary group)
    {
        var (problem, instruction) = SplitReason(group.Reason);
        var singleValue = group.Values.Count == 1 && group.OmittedValueRowCount == 0;
        var located = string.Join(ValueSeparator, group.Values.Select(value =>
        {
            var rowsText = RowsText(value.Rows, countAlreadyStated: true);
            if (value.Count > value.Rows.Count)
                rowsText += singleValue ? "等" : $"，共 {CountText.Format(value.Count)} 列";
            if (singleValue && value.Value.Length == 0) return rowsText;
            var where = rowsText.StartsWith('第') ? "在" + rowsText : "在 " + rowsText;
            return Quote(value.Value) + where;
        }));
        if (group.OmittedValueRowCount > 0)
            located += $"{ValueSeparator}另有 {CountText.Format(group.OmittedValueRowCount)} 列的值未列出";
        var text = $"來源欄「{group.Field}」有 {CountText.Format(group.Count)} 列{problem}：{located}。";
        return instruction.Length == 0 ? text : text + instruction + "。";
    }

    // 例：來源欄「人工註記」有 8 列未歸類為人工或自動：「調整」在第 2、3、568 列　「補登」在第 139、140 列。請將這些值歸類…。
    private static string GroupText(string field, string reason, IReadOnlyList<RowProjectionError> rows)
    {
        var (problem, instruction) = SplitReason(reason);
        var values = rows
            .GroupBy(row => IsBlank(row.RawValue) ? string.Empty : row.RawValue.Trim())
            .ToList();
        // 只有一個值時，開頭已經寫了這組有幾列，所以列號被截斷時只標「等」，不再重複寫總數。
        var singleValue = values.Count == 1;
        string located;
        if (singleValue && values[0].Key.Length == 0)
        {
            located = RowsText(values[0].ToList(), singleValue);
        }
        else
        {
            located = string.Join(ValueSeparator, values.Take(MaxValuesPerGroup).Select(value =>
            {
                // 多來源時列號前面是檔名（例如「JE.csv 第 7 列」），中文與英文之間留一格。
                var rowsText = RowsText(value.ToList(), singleValue);
                var where = rowsText.StartsWith('第') ? "在" + rowsText : "在 " + rowsText;
                return Quote(value.Key) + where;
            }));
            if (values.Count > MaxValuesPerGroup)
            {
                located += $"{ValueSeparator}另有 {CountText.Format(values.Count - MaxValuesPerGroup)} 個值";
            }
        }

        var text = $"來源欄「{field}」有 {CountText.Format(rows.Count)} 列{problem}：{located}。";
        return instruction.Length == 0 ? text : text + instruction + "。";
    }

    // 多來源批次的列號要帶來源名稱（例如「JE-q2.csv 第 5 列」），不同來源之間用逗號分開。
    private static string RowsText(IReadOnlyList<RowProjectionError> rows, bool countAlreadyStated) =>
        string.Join("，", rows
            .GroupBy(row => row.SourceLabel)
            .Select(source =>
            {
                var numbers = source.Select(row => row.SourceRowNumber).Distinct().ToList();
                var shown = string.Join("、", numbers.Take(MaxRowsPerValue)
                    .Select(number => number.ToString(CultureInfo.InvariantCulture)));
                var text = $"第 {shown} 列";
                if (numbers.Count > MaxRowsPerValue)
                {
                    text += countAlreadyStated ? "等" : $"，共 {CountText.Format(numbers.Count)} 列";
                }
                return source.Key is null ? text : $"{source.Key} {text}";
            }));

    // ProjectionErrorReasons 的句型是「值有什麼問題。接下來能做什麼」，以第一個句號分開。
    private static (string Problem, string Instruction) SplitReason(string reason)
    {
        var trimmed = reason.Trim().TrimEnd('。');
        var index = trimmed.IndexOf('。', StringComparison.Ordinal);
        return index < 0
            ? (trimmed, string.Empty)
            : (trimmed[..index], trimmed[(index + 1)..].Trim());
    }

    private static bool IsBlank(string? value) => string.IsNullOrWhiteSpace(value);

    private static string Quote(string value)
    {
        if (value.Length == 0) return "空白";
        if (value.Length <= MaxDisplayedValueLength) return $"「{value}」";
        // 截斷處如果是代理字組的前半，就少取一格，避免把一個字拆成兩半。
        var length = char.IsHighSurrogate(value[MaxDisplayedValueLength - 1])
            ? MaxDisplayedValueLength - 1
            : MaxDisplayedValueLength;
        return $"「{value[..length]}…」";
    }
}
