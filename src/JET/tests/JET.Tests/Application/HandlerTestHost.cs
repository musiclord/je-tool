using System.Text.Json;
using JET.Application;
using JET.Bridge;
using JET.Domain;
using JET.Infrastructure;
using JET.Tests.Infrastructure;

namespace JET.Tests.Application;

/// <summary>
/// Handler 測試用 host：以正式 ActionDispatcher 搭配暫存案件根目錄組裝完整流程。
/// PublishedEvents 記錄 handler 經 IJetEventPublisher 推播到前端網頁的事件。
/// </summary>
internal sealed class HandlerTestHost : IDisposable
{
    private readonly TempProjectRoot _root;
    private readonly string _projectsRoot;
    private readonly RecordingEventPublisher _events = new();
    private readonly RingBufferLoggerProvider? _diagnostic;
    private readonly JetApplicationRuntime _runtime;

    public HandlerTestHost(
        IHostShell? hostShell = null,
        bool enableDevTools = true,
        bool withDiagnosticLogFile = false,
        string? principalName = null,
        IJetEventPublisher? eventPublisher = null,
        string? projectsRootPath = null,
        string? userFullName = null,
        OperationMonitorOptions? operationMonitorOptions = null,
        ISqlStatementObserver? sqlStatementObserver = null)
    {
        _root = new TempProjectRoot();
        _projectsRoot = projectsRootPath ?? _root.Path;
        _diagnostic = enableDevTools ? new RingBufferLoggerProvider(capacity: 10_000) : null;
        DiagnosticLogDirectory = withDiagnosticLogFile ? Path.Combine(_root.Path, "logs") : null;
        // 每個 host 預設有唯一的 principal，各測試的身分互不相同；需要兩個 host 用同一個身分的測試，要明確傳入同一個 principalName。
        Principal = principalName ?? $"test-principal-{Guid.NewGuid():N}";
        MonitorOptions = operationMonitorOptions ?? QuietMonitorOptions;
        _runtime =AppCompositionRoot.CreateRuntime(
            hostShell ?? new StubHostShell(),
            _projectsRoot,
            enableDevTools,
            eventPublisher ?? _events,
            _diagnostic,
            DiagnosticLogDirectory,
            principalName: Principal,
            // 支援日誌所在的使用者資料目錄固定放在本 host 的暫存根目錄下，比照 DiagnosticLogDirectory 的做法，測試不會碰到真正的 %LOCALAPPDATA%\JET。
            userProfileDirectory: Path.Combine(_root.Path, "user-profile"),
            // 測試只用合成的使用者全名。沒有傳入時，建案者用帳號短名，不會去查這台電腦的 Windows 帳號。
            userFullName: userFullName,
            operationMonitorOptions: MonitorOptions,
            additionalSqlStatementObserver: sqlStatementObserver);
        Dispatcher = _runtime.Dispatcher;
        SupportLogDirectory = Path.Combine(_root.Path, "user-profile", "logs");
    }

    /// <summary>
    /// 沒有指定門檻時，監看模組的時間門檻都拉長到一小時：支援日誌與診斷日誌不會因為這台電腦跑得快慢，
    /// 多出定時紀錄、慢查詢或記成 Information 的摘要。要測監看行為的測試自己傳門檻。
    /// </summary>
    public static OperationMonitorOptions QuietMonitorOptions { get; } = new()
    {
        SlowSqlThreshold = TimeSpan.FromHours(1),
        SlowSqlRepeat = TimeSpan.FromHours(1),
        StillRunningAfter = TimeSpan.FromHours(1),
        StillRunningRepeat = TimeSpan.FromHours(1),
        ExportProgressInterval = TimeSpan.FromHours(1),
        SummaryAfter = TimeSpan.FromHours(1),
    };

    /// <summary>本 host 交給監看模組的門檻。</summary>
    public OperationMonitorOptions MonitorOptions { get; }

    public ActionDispatcher Dispatcher { get; }

    /// <summary>本 host 注入 composition 的目前身分，預設每個 host 都不同。</summary>
    public string Principal { get; }

    /// <summary>診斷日誌檔案 sink 的目錄（withDiagnosticLogFile 為 true 時位於暫存根目錄下，否則為 null）。</summary>
    public string? DiagnosticLogDirectory { get; }

    /// <summary>診斷日誌（僅開發工具啟用時提供，enableDevTools 為 false 時為 null），供測試讀取 ring buffer。</summary>
    public IDiagnosticLogStore? DiagnosticLog => _diagnostic;

    public string ProjectsRoot => _projectsRoot;

    /// <summary>support.log.export 省略 projectId 時的輸出位置（正式程式是 %LOCALAPPDATA%\JET\logs\）。</summary>
    public string SupportLogDirectory { get; }

    public IReadOnlyList<(string EventName, object Payload)> PublishedEvents => _events.Published;

    /// <summary>手寫的 recording stub；host 邊界不使用 mock framework。</summary>
    private sealed class RecordingEventPublisher : IJetEventPublisher
    {
        public List<(string EventName, object Payload)> Published { get; } = [];

        public void Publish(string eventName, object payload)
        {
            Published.Add((eventName, payload));
        }
    }

    public async Task<JsonElement> DispatchAsync(
        string action,
        string payloadJson = "{}",
        CancellationToken cancellationToken = default,
        string? correlationId = null)
    {
        using var payload = JsonDocument.Parse(payloadJson);
        var data = await Dispatcher.DispatchAsync(
            action,
            payload.RootElement,
            cancellationToken,
            correlationId);

        // 把匿名物件回應轉成 JsonElement，斷言時核對的是實際傳給前端的 JSON 形狀
        var json = JsonSerializer.Serialize(data, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    public void Dispose()
    {
        try
        {
            _runtime.Dispose();
        }
        finally
        {
            _root.Dispose();
        }
    }

    private sealed class StubHostShell : IHostShell
    {
        public Task<string?> PickOpenFileAsync(
            string title,
            IReadOnlyList<string> extensions,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<string?>(null);
        }

        public Task<IReadOnlyList<string>> PickOpenFilesAsync(
            string title,
            IReadOnlyList<string> extensions,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }

        public Task RevealInExplorerAsync(string path, CancellationToken cancellationToken)
        {
            // 測試環境不開啟檔案總管；host.openFolder 的委派驗證改由 recording stub 處理。
            return Task.CompletedTask;
        }

        public void RequestExit()
        {
            // 測試環境沒有視窗可關閉；host.exitApp 的呼叫驗證改由 recording stub 處理。
        }
    }
}
