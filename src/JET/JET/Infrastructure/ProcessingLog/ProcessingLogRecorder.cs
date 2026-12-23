using System.Text.Json;
using JET.Domain;
using Microsoft.Extensions.Logging;

namespace JET.Infrastructure;

/// <summary>
/// 匯入原始資料與確認配對成功後，寫下來源及轉換方式。底稿匯出資料另從報告清單補齊。
/// 案件記錄暫時無法寫入時，操作照常完成。下次寫入會先補前面的步驟。
/// </summary>
public sealed partial class ProcessingLogRecorder : IProcessingLog
{
    // 寫不進去的紀錄最多留這麼多筆，再多就放棄最舊的，避免檔案持續被鎖定時占用記憶體。
    private const int MaxPendingEntries = 200;

    private static readonly JsonSerializerOptions WireOptions = new(JsonSerializerDefaults.Web);

    private readonly JetProjectFolder _folder;
    private readonly Func<CancellationToken, Task<string>> _operatorName;
    private readonly Func<string, DatasetKind, Task<(ProjectDocument? Project, CommittedMapping? Mapping)>> _readMapping;
    private readonly ILogger _logger;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly ISupportCaseHistory? _history;
    private readonly Dictionary<string, List<ProcessingLogRecord>> _pending = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="folder">案件資料夾的位置。</param>
    /// <param name="operatorName">取得執行人員的名稱。</param>
    /// <param name="readMapping">讀取案件設定與本次儲存的配對，包含 GL 的納入及排除筆數。</param>
    /// <param name="logger">寫不進檔案時記一筆支援日誌。</param>
    /// <param name="clock">取得紀錄時間的來源，測試時可以換掉。</param>
    /// <param name="history">案件的支援紀錄。報告清單沒有記下匯出版本的底稿，從這裡當次成功匯出的事件找出 JET 版本。</param>
    public ProcessingLogRecorder(
        JetProjectFolder folder,
        Func<CancellationToken, Task<string>> operatorName,
        Func<string, DatasetKind, Task<(ProjectDocument? Project, CommittedMapping? Mapping)>> readMapping,
        ILogger logger,
        TimeProvider? clock = null,
        ISupportCaseHistory? history = null)
    {
        _folder = folder;
        _operatorName = operatorName;
        _readMapping = readMapping;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
        _history = history;
    }

    public async Task RecordAsync(string action, JsonElement payload, object? result, string? projectId)
    {
        if (projectId is null)
        {
            return;
        }

        try
        {
            // 建立案件時只清除同名舊案件還沒寫入的步驟。開啟案件和匯出工作底稿時沒有新的步驟要記，只補寫先前寫不進去的步驟與案件記錄缺少的底稿。
            if (action is "project.create" or "project.load" or WorkingPaperHistory.Action)
            {
                await WriteAsync(projectId, action, []);
                return;
            }

            var entry = action switch
            {
                "import.gl.fromFile" => ProcessingLogEntries.Imported(DatasetKind.Gl, payload, Serialize(result)),
                "import.tb.fromFile" => ProcessingLogEntries.Imported(DatasetKind.Tb, payload, Serialize(result)),
                "mapping.commit.gl" => await MappingAsync(projectId, DatasetKind.Gl, Serialize(result)),
                "mapping.commit.tb" => await MappingAsync(projectId, DatasetKind.Tb, Serialize(result)),
                _ => null
            };
            if (entry is null)
            {
                return;
            }

            var name = await OperatorNameAsync();
            var date = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
            await WriteAsync(projectId, action, [new ProcessingLogRecord(entry, date, name)]);
        }
        catch (Exception exception)
        {
            WriteFailed(_logger, action, "none", exception.GetType().Name, 0);
        }
    }

    private static JsonElement Serialize(object? result) => JsonSerializer.SerializeToElement(result, WireOptions);

    private async Task<ProcessingLogEntry> MappingAsync(string projectId, DatasetKind kind, JsonElement result)
    {
        var (project, mapping) = await _readMapping(projectId, kind);
        if (project is null || mapping is null || mapping.Kind != kind
            || mapping.SourceBatchId != result.GetProperty("batchId").GetString())
        {
            throw new InvalidOperationException("找不到本次匯入資料的配對。");
        }

        return ProcessingLogEntries.Mapped(project, mapping, result);
    }

    private async Task<string> OperatorNameAsync()
    {
        try
        {
            return await _operatorName(CancellationToken.None);
        }
        catch (Exception)
        {
            return "（不明）";
        }
    }

    /// <summary>先補上之前寫不進去的幾筆，再寫這次的。寫不進去時全部留著，下次依原順序再寫。</summary>
    private async Task WriteAsync(string projectId, string action, IEnumerable<ProcessingLogRecord> records)
    {
        await _writeGate.WaitAsync();
        try
        {
            // 案件刪除後，同一個名稱可以再拿來建立案件，所以新建案件時丟掉同名舊案件還沒寫入的步驟，不寫進新案件的記錄。
            _pending.Remove(projectId, out var pending);
            if (action == "project.create")
            {
                return;
            }

            var batch = pending ?? [];
            var checkPapers = action is "project.load" or WorkingPaperHistory.Action || pending is not null;
            batch.AddRange(records);
            try
            {
                await ProcessingLogFile.WriteAsync(_folder.GetProjectDirectory(projectId), projectId, batch,
                    checkPapers, _history);
            }
            catch (Exception exception)
            {
                if (batch.Count > MaxPendingEntries)
                {
                    batch.RemoveRange(0, batch.Count - MaxPendingEntries);
                }

                _pending[projectId] = batch;
                WriteFailed(_logger, null, "case", exception.GetType().Name, batch.Count);
            }
        }
        finally
        {
            _writeGate.Release();
        }
    }

    [LoggerMessage(EventId = 2700, EventName = SupportEventNames.ProcessingLogWriteFailed, Level = LogLevel.Warning,
        Message = "processing log entry not written action={action} target={log_target} error={error_type} pending={pending_entries}")]
    private static partial void WriteFailed(ILogger logger, string? action, string log_target, string error_type, int pending_entries);
}
