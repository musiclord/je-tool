using JET.Domain;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 開發者工具依組建設定開關。Release 組建不註冊 dev.db.*，system.ping 回報 devToolsEnabled=false，讓前端隱藏開發面板。
/// 正式功能（query.dataPreview）不受影響。
/// </summary>
public sealed class DevToolsGatingTests
{
    private static readonly string[] DemoActions =
    [
        "project.loadDemo",
        "demo.exportGlFile",
        "demo.exportTbFile",
        "demo.exportAccountMappingFile",
        "demo.exportAuthorizedPreparerFile"
    ];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Ping_ReportsDevToolsFlag(bool enableDevTools)
    {
        using var host = new HandlerTestHost(enableDevTools: enableDevTools);

        var data = await host.DispatchAsync("system.ping");

        Assert.Equal(enableDevTools, data.GetProperty("devToolsEnabled").GetBoolean());
    }

    [Fact]
    public async Task ProductionComposition_DoesNotRegisterDevDbActions()
    {
        using var host = new HandlerTestHost(enableDevTools: false);

        // dispatcher 裡沒有 dev.db.*，bridge 端會把這種呼叫轉成 unknown action 的 bridge_error
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => host.DispatchAsync("dev.db.overview"));
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => host.DispatchAsync("dev.db.tableData", """{ "tableName": "import_batch" }"""));
    }

    [Fact]
    public async Task ProductionComposition_DoesNotRegisterDevLogAction()
    {
        using var host = new HandlerTestHost(enableDevTools: false);

        // dev.log.exportFile 和 dev.db.* 一樣，在 Release 組建不會註冊，呼叫時視為未知的 action。
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => host.DispatchAsync("dev.log.exportFile"));

        // 可分享的支援日誌是正式功能，Release 組建也必須註冊，案件載入失敗時才能從 picker 匯出。
        Assert.Contains("support.log.export", host.Dispatcher.RegisteredActions);
    }

    [Fact]
    public async Task ProductionComposition_KeepsUserDataPreviewRegistered()
    {
        using var host = new HandlerTestHost(enableDevTools: false);

        // 正式版仍註冊使用者用的資料預覽。沒有作用中案件時丟出的是 NoActiveProject 業務錯誤，代表 dispatcher 找得到這個 action
        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync("query.dataPreview", """{ "dataset": "pbcGl" }"""));

        Assert.Equal(JetErrorCodes.NoActiveProject, ex.Code);
    }

    [Fact]
    public void ProductionComposition_DemoWireActionsMatchBuildConfiguration()
    {
        // 刻意開啟執行時期的開發旗標，確認 Release 組建是靠條件編譯拿掉示範 action。
        // 如果實作誤用 if (enableDevTools) 判斷，這則測試在 Release 組建會失敗。
        using var host = new HandlerTestHost(enableDevTools: true);

#if DEBUG
        Assert.All(DemoActions, action => Assert.Contains(action, host.Dispatcher.RegisteredActions));
#else
        Assert.DoesNotContain(
            host.Dispatcher.RegisteredActions,
            action => string.Equals(action, "project.loadDemo", StringComparison.Ordinal)
                || action.StartsWith("demo.", StringComparison.Ordinal));
#endif
    }

    [Fact]
    public async Task DiagnosticLogFile_WhenEnabled_WritesNdjsonOnDispatch()
    {
        using var host = new HandlerTestHost(enableDevTools: true, withDiagnosticLogFile: true);

        await host.DispatchAsync("system.ping"); // 產生 action.start/end 診斷日誌

        // 檔案 sink 與 ring buffer 同時寫入，跑完測試後可直接讀取 NDJSON 檔，不必手動複製。
        var file = Assert.Single(Directory.GetFiles(host.DiagnosticLogDirectory!, "jet-dev-*.ndjson"));
        Assert.Contains("action.start", await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task DiagnosticLogFile_WhenDevToolsDisabled_NotWritten()
    {
        using var host = new HandlerTestHost(enableDevTools: false, withDiagnosticLogFile: true);

        await host.DispatchAsync("system.ping");

        // enableDevTools 為 false 時使用 NullLoggerFactory，不註冊檔案 sink，所以不會產生任何 .ndjson 檔。
        var dir = host.DiagnosticLogDirectory!;
        Assert.True(!Directory.Exists(dir) || Directory.GetFiles(dir, "jet-dev-*.ndjson").Length == 0);
    }
}
