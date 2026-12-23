using System.Globalization;
using System.Text;
using System.Text.Json;
using JET.Domain;
using static JET.Infrastructure.ProcessingLogFile;

namespace JET.Infrastructure;

/// <summary>只補上案件記錄缺少的底稿。報告清單沒有記下匯出版本時，依報告識別碼從案件的支援紀錄找出當次成功匯出這份底稿的 JET 版本。</summary>
internal static class WorkingPaperHistory
{
    internal const string FileLabel = "工作底稿";
    internal const string Action = "export.workingPaperStream";

    internal static async Task<string> MissingAsync(
        IReadOnlyList<Report> reports, string projectId, HashSet<string> recorded, ISupportCaseHistory? history)
    {
        var missing = reports.Where(report => report.Kind == ReportKind.WorkingPaper
            && !recorded.Contains(report.RelativeFileName)).Reverse().ToArray();
        var earlier = missing.Where(report => report.WorkingPaperExport is null)
            .Select(report => report.ReportId).ToHashSet(StringComparer.Ordinal);
        var versions = earlier.Count == 0 ? [] : await EarlierVersionsAsync(history, projectId, earlier);

        var text = new StringBuilder();
        const string separator = "--------------------------";
        foreach (var report in missing)
        {
            if (text.Length > 0)
            {
                text.AppendLine().AppendLine(separator).AppendLine();
            }

            var export = report.WorkingPaperExport;
            var version = export?.AppVersion ?? versions.GetValueOrDefault(report.ReportId);
            var date = report.GeneratedUtc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            text.AppendLine(Item("匯出版本", Version.TryParse(version, out var value) && value.Revision >= 0
                ? $"JET {value}" : "未記錄"));
            text.AppendLine(Item(FileLabel, report.RelativeFileName));
            text.AppendLine();
            text.AppendLine(Item("案件名稱", projectId));
            text.AppendLine(Item("案件編號", export is null ? "未記錄" : Field(export.ProjectCode, "（未填）")));
            text.AppendLine(Item("匯出人員", Field(export?.OperatorName, "未記錄")));
            text.AppendLine(Item("匯出日期", date));
        }

        if (text.Length > 0 && recorded.Count > 0)
        {
            text.AppendLine().AppendLine(separator).AppendLine();
        }

        return text.ToString().ReplaceLineEndings("\r\n");
    }

    private static string Field(string? value, string empty) =>
        string.IsNullOrWhiteSpace(value) ? empty : value.ReplaceLineEndings(" ");

    private static async Task<Dictionary<string, string?>> EarlierVersionsAsync(
        ISupportCaseHistory? history, string projectId, HashSet<string> ids)
    {
        var versions = new Dictionary<string, string?>(StringComparer.Ordinal);
        var processes = new Dictionary<string, string?>(StringComparer.Ordinal);
        const string prefix = "publishedReport.reportId=";
        try
        {
            if (history?.OpenReader(projectId) is not { } reader)
            {
                return [];
            }

            await foreach (var line in reader.ReadLinesAsync(CancellationToken.None))
            {
                if (!line.Contains(SupportEventNames.HistoryProcess, StringComparison.Ordinal)
                    && !line.Contains(Action, StringComparison.Ordinal))
                {
                    continue;
                }

                try
                {
                    using var json = JsonDocument.Parse(line);
                    var entry = json.RootElement;
                    var process = Text(entry, "processInstance");
                    if (string.IsNullOrWhiteSpace(process) || !entry.TryGetProperty("fields", out var fields))
                    {
                        continue;
                    }

                    var name = Text(entry, "eventName");
                    if (name == SupportEventNames.HistoryProcess)
                    {
                        Remember(versions, process, Text(fields, "app_version"));
                    }
                    else if (name == SupportEventNames.ActionEnd && Text(fields, "action") == Action
                        && Text(fields, "result_status") == "ok" && Text(fields, "result_refs") is { } refs)
                    {
                        foreach (var item in refs.Split(';'))
                        {
                            if (item.StartsWith(prefix, StringComparison.Ordinal) && ids.Contains(item[prefix.Length..]))
                            {
                                Remember(processes, item[prefix.Length..], process);
                            }
                        }
                    }
                }
                catch (JsonException)
                {
                    // 不完整的事件無法用來確認版本。
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        return processes.ToDictionary(pair => pair.Key,
            pair => pair.Value is { } process ? versions.GetValueOrDefault(process) : null, StringComparer.Ordinal);
    }

    private static string? Text(JsonElement entry, string key) =>
        entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty(key, out var value)
            && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // 同一識別碼對應到不同資料時保留「未記錄」，避免選到另一次啟動的版本。
    private static void Remember(Dictionary<string, string?> map, string key, string? value)
    {
        if (!map.TryAdd(key, value) && map[key] != value)
        {
            map[key] = null;
        }
    }
}
