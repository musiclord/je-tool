using System.Globalization;
using System.Text.Json;
using JET.Domain;
using static JET.Infrastructure.ProcessingLogFile;

namespace JET.Infrastructure;

/// <summary>案件記錄裡的段落。</summary>
internal enum ProcessingLogTarget
{
    Gl,
    Tb
}

internal sealed record ProcessingLogEntry(ProcessingLogTarget Target, string Title, IReadOnlyList<string> Lines);

/// <summary>只記錄 PBC 來源和確認配對時的轉換。SQL 用於呈現欄位及條件，不會重新執行查詢。</summary>
internal static class ProcessingLogEntries
{
    private const string NotFilled = "（未填）";

    private static string SourceFile(JsonElement payload, JsonElement result) =>
        Path.GetFileName(Text(payload, "filePath") ?? Text(result, "fileName")) ?? NotFilled;

    internal static ProcessingLogEntry Imported(DatasetKind kind, JsonElement payload, JsonElement result)
    {
        var dataset = kind == DatasetKind.Gl ? "PBC-GL" : "PBC-TB";
        var requested = Array(payload, "sources") is { } list ? list.EnumerateArray().ToArray() : [payload];
        var sources = Array(result, "sources")?.EnumerateArray().ToArray() ?? [];
        // 只有追加成功時，回應才會在這次匯入的檔案前面保留原有來源。
        var offset = Math.Max(0, sources.Length - requested.Length);
        var append = offset > 0;
        var lines = new List<string> { Item("匯入方式", append ? "加在原有資料之後" : "取代原有資料") };
        var files = new List<(string Source, string Rows, string[] Settings)>();
        for (var index = 0; index < requested.Length; index++)
        {
            var source = offset + index < sources.Length ? sources[offset + index] : default;
            var file = SourceFile(requested[index], source);
            var number = Long(source, "sourceNo") ?? index + 1;
            var sheet = Text(source, "sheetName") ?? Text(requested[index], "sheetName");
            var header = Item("欄名列", $"第 {Long(source, "headerRow") ?? 1} 列");
            string[] settings = Path.GetExtension(file).ToLowerInvariant() switch
            {
                ".mdb" or ".accdb" => [Item("資料表", sheet ?? NotFilled)],
                ".xlsx" or ".xlsm" or ".xls" => [Item("工作表", sheet ?? "第一個工作表"), header],
                _ => [
                    Item("編碼", Text(source, "encoding") ?? "自動偵測"),
                    Item("分隔符", Text(source, "delimiter") switch { "\t" => "Tab", null => "自動偵測", var value => value }),
                    header
                ]
            };
            files.Add((Item($"來源 {number}", file), Item("匯入筆數", $"{Count(Long(source, "rowCount"))} 筆"), settings));
        }

        // 多檔設定相同時合併列在來源清單下方。設定不同時各自跟在檔名及筆數後。
        var common = files.Count > 1 && files.All(file => file.Settings.SequenceEqual(files[0].Settings));
        foreach (var file in files)
        {
            lines.Add("");
            lines.Add(file.Source);
            lines.Add(file.Rows);
            if (!common) lines.AddRange(file.Settings);
        }

        lines.Add("");
        if (common)
        {
            lines.Add("各檔讀取方式:");
            lines.AddRange(files[0].Settings.Select(setting => "    " + setting));
            lines.Add("");
        }

        if (append)
        {
            lines.Add(Item("這次加入", $"{Count(Long(result, "addedRowCount"))} 筆"));
        }

        lines.Add(Item($"{dataset} 合計", $"{Count(Long(result, "rowCount"))} 筆"));
        lines.Add(Item("欄位數", $"{Strings(result, "columns").Count} 欄"));
        return new ProcessingLogEntry(kind == DatasetKind.Gl ? ProcessingLogTarget.Gl : ProcessingLogTarget.Tb,
            $"匯入 {dataset}", lines);
    }

    internal static ProcessingLogEntry Mapped(ProjectDocument project, CommittedMapping mapping, JsonElement result)
    {
        var gl = mapping.Kind == DatasetKind.Gl;
        var lines = new List<string>();
        var options = mapping.GlOptions;
        if (gl && options is not null)
        {
            var fill = GlStagingFillDown.SourceColumns(mapping.Mapping, options);
            if (fill.Count > 0)
            {
                lines.Add(Item("往下填補空白", string.Join("、", fill.Select(Column))));
                lines.Add(Item("填補方式", "各來源分開處理，空白格沿用同欄上方最近的非空白值。"));
                lines.Add(Item("填補格數", $"{Count(options.FillDownCount)} 格"));
                lines.Add("");
            }

            var dates = JetFieldCatalog.GlFields
                .Where(field => field.Kind == JetFieldValueKind.Date && mapping.Mapping.ContainsKey(field.SemanticIdentity))
                .Select(field => mapping.Mapping[field.SemanticIdentity])
                .Concat(options.RdeFields.Where(field => field.ValueType == RdeFieldValueTypeNames.Date)
                    .Select(field => field.SourceColumn))
                .Distinct(StringComparer.Ordinal).Select(Column);
            lines.Add(Item("日期格式", $"{string.Join("、", dates)} 轉為 yyyy-MM-dd"));
            lines.Add(Item("民國年辨識", project.DateParseOptions.RocYearEnabled ? "啟用" : "未啟用"));
            lines.Add(Item("無法辨識日期", "留空"));
            lines.Add("");
        }

        lines.Add(Item("金額格式", "移除千分位逗號，括號表示負數。"));
        lines.Add(Item("空白及「-」", "以 0 計算"));
        if (options?.RdeFields.Any(field => field.ValueType == RdeFieldValueTypeNames.Amount) == true)
        {
            lines.Add(Item("攸關資料元素", "金額欄空白時保留空白。"));
        }

        lines.Add("");
        var autoLineItem = gl && string.IsNullOrWhiteSpace(mapping.Mapping.GetValueOrDefault(JetFieldCatalog.GlLineItem));
        if (autoLineItem)
        {
            lines.Add(Item("傳票文件項次", "同一張傳票依整批列號 row_number 編號，先按來源順序，再按檔內列號。"));
            lines.Add("");
        }

        lines.Add("欄位轉換（以 SQL 表示）:");
        var fields = gl ? JetFieldCatalog.GlFields : JetFieldCatalog.TbFields;
        var decimals = FieldInfoProjector.DecimalPlacesForScale(project.MoneyScale);
        var expressions = new List<string>();
        foreach (var field in fields)
        {
            var key = field.SemanticIdentity;
            var source = mapping.Mapping.GetValueOrDefault(key);
            var expression = key switch
            {
                JetFieldCatalog.GlAmount or JetFieldCatalog.TbChangeAmount =>
                    $"ROUND({Amount(mapping)}, {decimals})",
                JetFieldCatalog.GlLineItem when autoLineItem =>
                    $"ROW_NUMBER() OVER (PARTITION BY {Column(mapping.Mapping[GlMappingKeys.VoucherNumber])} ORDER BY row_number)",
                JetFieldCatalog.GlApprovalDate when options?.ApprovalDateMode == ApprovalDateModeNames.SameAsGlDate =>
                    Column(mapping.Mapping[GlMappingKeys.GlDate]),
                JetFieldCatalog.GlManual when !string.IsNullOrWhiteSpace(source) && options is not null =>
                    Manual(Column(source), options.ManualAutoPolicy),
                _ => string.IsNullOrWhiteSpace(source) ? null : Column(source)
            };
            if (expression is not null)
            {
                expressions.Add($"{expression} AS {Column(field.LegacyFieldName!)}");
            }
        }

        if (options is { RdeFields.Count: > 0 })
        {
            var names = GlRdeOutputNames.Resolve(options.RdeFields);
            foreach (var field in options.RdeFields)
            {
                var source = Column(field.SourceColumn);
                var value = field.ValueType == RdeFieldValueTypeNames.Amount ? $"ROUND({source}, {decimals})" : source;
                expressions.Add($"{value} AS {Column(names[field.FieldId])}");
            }
        }

        for (var i = 0; i < expressions.Count; i++)
        {
            lines.Add("    " + (i == 0 ? "SELECT " : "       ") + expressions[i] + (i < expressions.Count - 1 ? "," : ""));
        }

        lines.Add(gl ? "    FROM [PBC-GL]" : "    FROM [PBC-TB]");
        if (!gl)
        {
            // TB 成功時每一列都存入。任一列轉換失敗會撤回整批，沒有部分排除的情況。
            var rows = Count(Long(result, "projectedRowCount"));
            lines.Add("");
            lines.Add(Item("PBC-TB", $"{rows} 筆"));
            lines.Add(Item("納入 TB", $"{rows} 筆"));
            lines.Add(Item("未納入", "0 筆"));
            return new ProcessingLogEntry(ProcessingLogTarget.Tb, "確認 TB 欄位配對", lines);
        }

        lines.Add("");
        lines.Add("納入 GL 的條件:");
        lines.Add($"    WHERE {GlName(GlMappingKeys.GlDate)} BETWEEN '{project.PeriodStart}' AND '{project.PeriodEnd}'");
        if (options?.PostingStatusPolicy is { } policy)
        {
            var status = $"NULLIF(TRIM({GlName(GlMappingKeys.PostingStatus)}), '')";
            var accepted = new List<string>();
            if (policy.AcceptedValues.Count > 0)
            {
                accepted.Add(Codes(status, policy.AcceptedValues));
            }

            if (policy.IncludeBlank)
            {
                accepted.Add($"{status} IS NULL");
            }

            lines.Add(accepted.Count == 1
                ? $"      AND {accepted[0]}"
                : "      AND (" + string.Join("\n            OR ", accepted) + ")");
        }

        lines.Add("");
        if (mapping.GlTotals is { } totals)
        {
            var excluded = totals.ExcludedByPeriodCount + totals.ExcludedByPostingStatusCount;
            lines.Add(Item("PBC-GL", $"{Count(totals.PbcRowCount)} 筆"));
            lines.Add(Item("納入 GL", $"{Count(totals.GlRowCount)} 筆"));
            lines.Add(Item("未納入測試", $"{Count(excluded)} 筆"));
            if (excluded > 0)
            {
                lines.Add("");
                lines.Add("未納入原因:");
                if (totals.ExcludedByPeriodCount > 0)
                    lines.Add("    " + Item("日期不符", $"{Count(totals.ExcludedByPeriodCount)} 筆"));
                if (totals.ExcludedByPostingStatusCount > 0)
                    lines.Add("    " + Item("過帳狀態不符", $"{Count(totals.ExcludedByPostingStatusCount)} 筆"));
            }
        }

        if (Array(result, "dateNotices") is { } notices && notices.GetArrayLength() > 0)
        {
            lines.Add("");
            foreach (var notice in notices.EnumerateArray())
            {
                lines.Add(Item("日期提醒", DateNotice(notice)));
            }
        }

        return new ProcessingLogEntry(ProcessingLogTarget.Gl, "確認 GL 欄位配對", lines);
    }

    // 依這次配對的金額模式，用原始欄名寫出金額怎麼算的 SQL 算式。算式只寫進案件記錄，不會執行。
    private static string Amount(CommittedMapping mapping)
    {
        string Source(string key) => Column(mapping.Mapping[key]);
        return mapping.ModeName switch
        {
            GlAmountModeNames.Signed => Source(GlMappingKeys.Amount),
            GlAmountModeNames.Dual => $"{Source(GlMappingKeys.DebitAmount)} - {Source(GlMappingKeys.CreditAmount)}",
            GlAmountModeNames.Side or GlAmountModeNames.Flag => SignedByCode(mapping.Mapping),
            TbChangeModeNames.Direct => Source(TbMappingKeys.ChangeAmount),
            TbChangeModeNames.DebitCredit => $"{Source(TbMappingKeys.DebitAmount)} - {Source(TbMappingKeys.CreditAmount)}",
            TbChangeModeNames.OpenClose => $"{Source(TbMappingKeys.ClosingBalance)} - {Source(TbMappingKeys.OpeningBalance)}",
            TbChangeModeNames.OpenCloseBySide =>
                $"({Source(TbMappingKeys.ClosingDebitBalance)} - {Source(TbMappingKeys.ClosingCreditBalance)}) - " +
                $"({Source(TbMappingKeys.OpeningDebitBalance)} - {Source(TbMappingKeys.OpeningCreditBalance)})",
            _ => throw new ArgumentOutOfRangeException(nameof(mapping))
        };
    }

    private static string SignedByCode(IReadOnlyDictionary<string, string> columns)
    {
        var code = $"TRIM({Column(columns[GlMappingKeys.DrCr])})";
        var amount = Column(columns[GlMappingKeys.Amount]);
        var debit = columns.GetValueOrDefault(GlMappingKeys.DrCrDebitCode);
        var credit = columns.GetValueOrDefault(GlMappingKeys.DrCrCreditCode);
        var sides = new List<string>();
        if (!string.IsNullOrWhiteSpace(debit)) sides.Add($"WHEN {Codes(code, [debit])} THEN {amount}");
        if (!string.IsNullOrWhiteSpace(credit)) sides.Add($"WHEN {Codes(code, [credit])} THEN -{amount}");
        if (sides.Count == 1) sides.Add(string.IsNullOrWhiteSpace(debit) ? $"ELSE {amount}" : $"ELSE -{amount}");
        return CaseWhen(sides);
    }

    private static string Manual(string source, GlManualAutoPolicy policy)
    {
        var code = $"NULLIF(TRIM({source}), '')";
        var choices = new List<string>();
        var blank = policy.BlankValueKind switch
        {
            ManualAutoValueKindNames.Manual => "1",
            ManualAutoValueKindNames.Automatic => "0",
            _ => "NULL"
        };
        if (policy.ManualValues.Count > 0) choices.Add($"WHEN {Codes(code, policy.ManualValues)} THEN 1");
        if (policy.AutomaticValues.Count > 0) choices.Add($"WHEN {Codes(code, policy.AutomaticValues)} THEN 0");
        if (policy.UnlistedValueKind is ManualAutoValueKindNames.Manual or ManualAutoValueKindNames.Automatic
            || blank != "NULL")
        {
            choices.Add($"WHEN {code} IS NULL THEN {blank}");
        }

        if (policy.UnlistedValueKind == ManualAutoValueKindNames.Manual) choices.Add("ELSE 1");
        if (policy.UnlistedValueKind == ManualAutoValueKindNames.Automatic) choices.Add("ELSE 0");
        return CaseWhen(choices);
    }

    // 每個判斷各占一行，縮排對齊 SELECT 後的欄位。
    private static string CaseWhen(IEnumerable<string> choices) =>
        "CASE\n                   " + string.Join("\n                   ", choices) + "\n               END";

    private static string GlName(string key) =>
        Column(JetFieldCatalog.FindGlFieldBySemanticIdentity(key)!.LegacyFieldName!);

    private static string Column(string name) => "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";

    private static string Codes(string expression, IReadOnlyList<string> values)
    {
        var codes = values.Select(value => "'" + SourceText.ComparisonKey(value).Replace("'", "''", StringComparison.Ordinal) + "'");
        return $"UPPER({expression}) IN ({string.Join(", ", codes)})";
    }

    private static string DateNotice(JsonElement notice)
    {
        var kind = Text(notice, "kind") switch
        {
            "unusualYear" => "年份不在 1900 到 2100 年之間",
            "textInWorkingPaper" => "日期早於 1900-03-01、底稿寫成文字",
            _ => "讀不成日期"
        };
        var handling = Text(notice, "handling") switch
        {
            "excluded" => "整列列入 GL(未納入測試)",
            "notUsed" => "那一格當成沒有日期",
            _ => "照來源資料保留"
        };
        return $"{Text(notice, "label")}（{Text(notice, "sourceColumn")}）有 {Count(Long(notice, "count"))} 筆{kind}，{handling}";
    }

    private static string Count(long? value) =>
        value is { } number ? number.ToString("N0", CultureInfo.InvariantCulture) : "（不明）";

    private static JsonElement? Array(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value
            : null;

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null
            }
            : null;

    private static long? Long(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)
            ? number
            : null;

    private static IReadOnlyList<string> Strings(JsonElement element, string name) =>
        Array(element, name)?.EnumerateArray()
            .Where(static item => item.ValueKind == JsonValueKind.String)
            .Select(static item => item.GetString()!)
            .ToArray() ?? [];
}
