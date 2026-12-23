using System.Text;
using JET.Domain;

namespace JET.Infrastructure;

internal sealed record ProcessingLogRecord(ProcessingLogEntry Entry, DateOnly Date, string OperatorName);

/// <summary>同一案件只寫一份記錄。新底稿列在最前面，各段的處理步驟依原順序保留。</summary>
internal static class ProcessingLogFile
{
    private const string FileName = "案件記錄.txt";
    private const string DateLabel = "處理日期";
    private const string OperatorLabel = "執行人員";
    private const string NewLine = "\r\n";
    private static readonly UTF8Encoding Encoding = new(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);
    private static readonly int[] RetryDelaysMilliseconds = [20, 80, 240];
    // 整理底稿清單和一般記錄都會讀取並替換同一份檔案，必須依序完成。
    private static readonly SemaphoreSlim WriteGate = new(1, 1);
    private const string Rule = "========================================";
    private static readonly (ProcessingLogTarget Target, string Title)[] Sections =
    [
        (ProcessingLogTarget.Gl, "  GL 處理記錄"),
        (ProcessingLogTarget.Tb, "  TB 處理記錄")
    ];

    internal static async Task WriteAsync(
        string directory, string projectId, IReadOnlyList<ProcessingLogRecord> records,
        bool checkPapers, ISupportCaseHistory? history, IReadOnlyList<Report>? beforeCleanup = null)
    {
        await WriteGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await WriteCoreAsync(directory, projectId, records, checkPapers, history, beforeCleanup).ConfigureAwait(false);
        }
        finally
        {
            WriteGate.Release();
        }
    }

    private static async Task WriteCoreAsync(
        string directory, string projectId, IReadOnlyList<ProcessingLogRecord> records,
        bool checkPapers, ISupportCaseHistory? history, IReadOnlyList<Report>? beforeCleanup)
    {
        if (!Directory.Exists(directory) || IsLinked(directory))
        {
            throw new DirectoryNotFoundException("案件資料夾不存在或是連結。");
        }

        var path = Path.Combine(directory, FileName);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (File.Exists(path) && IsLinked(path))
                {
                    throw new IOException("案件記錄檔是連結。");
                }

                var headers = checkPapers
                    ? await WorkingPaperHistory.MissingAsync(
                        beforeCleanup ?? await ProjectReportStore.ReadReportsAsync(directory, CancellationToken.None),
                        projectId, await RecordedNamesAsync(path), history)
                    : string.Empty;
                if (records.Count > 0 || headers.Length > 0)
                {
                    await MergeAsync(path, headers, records);
                }

                return;
            }
            // 檔案被其他程式開著時，讀檔回報 IOException，換檔回報 UnauthorizedAccessException。
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                && attempt < RetryDelaysMilliseconds.Length)
            {
                await Task.Delay(RetryDelaysMilliseconds[attempt]);
            }
        }
    }

    private static async Task<HashSet<string>> RecordedNamesAsync(string path)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path))
        {
            return names;
        }

        using var reader = new StreamReader(path, Encoding);
        while (await reader.ReadLineAsync() is { } line && line != Rule)
        {
            if (line.StartsWith(WorkingPaperHistory.FileLabel + ":", StringComparison.Ordinal))
            {
                names.Add(line[(WorkingPaperHistory.FileLabel.Length + 1)..].TrimStart(' '));
            }
        }

        return names;
    }

    // 逐行搬移舊記錄，避免一次載入歷次的匯入來源與配對記錄。整份寫好才替換，重試時不會重複寫入半筆資料。
    private static async Task MergeAsync(string path, string headers, IReadOnlyList<ProcessingLogRecord> records)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $".case-record-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 65536, FileOptions.Asynchronous))
            await using (var writer = new StreamWriter(output, Encoding) { NewLine = NewLine })
            {
                using var reader = File.Exists(path) ? new StreamReader(path, Encoding, true, 65536) : null;
                await writer.WriteAsync(headers);
                var block = await CopyBlockAsync(reader, writer);
                var hasContent = headers.Length > 0 || block.HasContent;
                foreach (var (target, title) in Sections)
                {
                    var existing = block.Next == title;
                    var additions = records.Where(record => record.Entry.Target == target).ToArray();
                    if (!existing && additions.Length == 0)
                    {
                        continue;
                    }

                    if (hasContent)
                    {
                        await writer.WriteLineAsync();
                        await writer.WriteLineAsync();
                    }

                    await writer.WriteLineAsync(Rule);
                    await writer.WriteLineAsync(title);
                    await writer.WriteLineAsync(Rule);
                    await writer.WriteLineAsync();
                    hasContent = true;
                    string? previous = null;
                    if (existing)
                    {
                        block = await CopyBlockAsync(reader, writer);
                        previous = block.Stamp;
                    }

                    foreach (var record in additions)
                    {
                        var stamp = Item(DateLabel, $"{record.Date:yyyy-MM-dd}") + NewLine
                            + Item(OperatorLabel, record.OperatorName);
                        if (stamp != previous)
                        {
                            if (previous is not null)
                            {
                                await writer.WriteLineAsync();
                            }

                            await writer.WriteLineAsync(stamp);
                            previous = stamp;
                        }

                        await writer.WriteLineAsync();
                        await writer.WriteLineAsync("■ " + record.Entry.Title);
                        await writer.WriteLineAsync();
                        foreach (var value in record.Entry.Lines)
                        {
                            // 多行條件式與原始欄位內容保留原來的換行和縮排。
                            await writer.WriteLineAsync(value.Length == 0 ? "" : "    " + value.ReplaceLineEndings(NewLine));
                        }
                    }
                }

                if (block.Next is not null)
                {
                    throw new InvalidDataException("案件記錄含有無法辨識的段落，保留原檔。");
                }

                // 換掉原檔之前先確認內容已寫進磁碟，避免斷電後只剩空的記錄。
                await writer.FlushAsync();
                output.Flush(flushToDisk: true);
            }

            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    // 換段用的空行由寫入端補上。只有標題和兩條橫線同時吻合才換段，避免誤認來源欄名中的分隔線。
    private static async Task<(string? Next, string? Stamp, bool HasContent)> CopyBlockAsync(
        StreamReader? reader, StreamWriter writer)
    {
        string? stamp = null;
        var hasContent = false;
        var blanks = 0;
        while (reader is not null && await reader.ReadLineAsync() is { } line)
        {
            if (line.Length == 0)
            {
                if (hasContent)
                {
                    blanks++;
                }

                continue;
            }

            if (line == Rule && (!hasContent || blanks >= 2))
            {
                var title = await reader.ReadLineAsync();
                var end = await reader.ReadLineAsync();
                if (end == Rule && Sections.Any(section => section.Title == title))
                {
                    return (title, stamp, hasContent);
                }

                if (title != null) line += NewLine + title;
                if (end != null) line += NewLine + end;
            }

            while (blanks > 0)
            {
                await writer.WriteLineAsync();
                blanks--;
            }

            if (line.StartsWith(DateLabel + ":", StringComparison.Ordinal))
            {
                stamp = line;
            }
            else if (line.StartsWith(OperatorLabel + ":", StringComparison.Ordinal) && stamp is not null)
            {
                stamp += NewLine + line;
            }

            hasContent = true;
            await writer.WriteLineAsync(line);
        }

        return (null, stamp, hasContent);
    }

    // 每行只列一個欄位。冒號標示欄名的結尾，空格讓等寬字型下的值對齊。
    internal static string Item(string label, string value)
    {
        var spaces = Math.Max(2, 14 - label.Sum(c => c <= 127 ? 1 : 2));
        return label + ":" + new string(' ', spaces) + value;
    }

    private static bool IsLinked(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
}
