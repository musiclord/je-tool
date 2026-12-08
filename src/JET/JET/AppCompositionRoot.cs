using JET.Application;
using JET.AuditCore;
using JET.Bridge;
using JET.Domain;
using JET.Infrastructure;
using Microsoft.Extensions.Logging;

namespace JET;

/// <summary>
/// 程式啟動時建立各層物件並把它們接在一起的地方。這裡建立案件設定檔的存取、SQLite 案件資料庫、整組 repository、
/// 日誌、全部的 action handler 與 <see cref="ActionDispatcher"/>，再包成 <see cref="JetApplicationRuntime"/> 交給視窗。
/// 這些物件只在這個類別建立。視窗只呼叫 <c>CreateRuntime</c>。
/// </summary>
public static partial class AppCompositionRoot
{
    /// <summary>開發用診斷日誌 ring buffer 容量，寫滿時會覆寫最舊的紀錄。</summary>
    private const int DiagnosticLogCapacity = 10_000;
    private const int SupportLogCapacity = 2_000;

    public static JetApplicationRuntime CreateRuntime(IHostShell hostShell, IJetEventPublisher? eventPublisher = null)
    {
        // 開發者工具（dev.db.*）只存在於 Debug 組建：Release 組建不註冊相關 action，
        // 前端則依 system.ping.devToolsEnabled 隱藏開發面板。
#if DEBUG
        const bool enableDevTools = true;
#else
        const bool enableDevTools = false;
#endif
        var projectStorage = ProjectStoragePathResolver.ResolveEnvironment();
        return CreateRuntime(
            hostShell, projectStorage.ProjectsRootPath, enableDevTools, eventPublisher,
            diagnosticLogDirectory: GetDiagnosticLogDirectory());
    }

    /// <summary>
    /// 測試可以指定暫存的案件根目錄與開發工具開關。開關預設開啟，測試才涵蓋得到 dev.db.* 這些 action。
    /// 測試還可以多交一個觀察 SQL 語句的物件，用來量資料庫的工作量。它排在監看模組之外，不影響監看模組的紀錄。
    /// 呼叫端也可以包裝每個 action handler，並交給 runtime 一段啟動後在背景執行的工作。桌面程式本身兩者都不用。
    /// </summary>
    public static JetApplicationRuntime CreateRuntime(
        IHostShell hostShell,
        string projectsRootPath,
        bool enableDevTools = true,
        IJetEventPublisher? eventPublisher = null,
        RingBufferLoggerProvider? diagnosticLoggerProvider = null,
        string? diagnosticLogDirectory = null,
        string? principalName = null,
        string? userProfileDirectory = null,
        Func<IApplicationActionHandler, ProjectSession, IApplicationActionHandler>? decorateHandler = null,
        Func<ActionDispatcher, CancellationToken, Task>? startupWork = null,
        string? userFullName = null,
        OperationMonitorOptions? operationMonitorOptions = null,
        ISqlStatementObserver? additionalSqlStatementObserver = null)
    {
        var folder = new JetProjectFolder(projectsRootPath);
        var projectStore = new JsonFileProjectStore(folder);

        // 案件鎖是跨程序的檔案鎖。鎖的 handle 由 runtime 擁有，關閉視窗或測試的 host dispose 時一定釋放。
        var localFileLockService = new LocalFileLockService(folder);

        // 使用者身分取自目前執行程序的 Windows 帳號，不採用前端傳入的 operatorId。
        // 帳號保留網域或電腦名稱，避免不同電腦上的同名本機帳號互相混淆。
        // 建案者所需的使用者全名在背景開始查詢，以免拖慢視窗啟動速度。
        // 測試透過 principalName 注入隔離身分時不會查詢本機帳號，使用者全名只採用 userFullName 傳入的測試值，
        // 避免把開發者的真實姓名寫進測試案件或報告。
        CurrentPrincipal currentPrincipal;
        if (principalName is null)
        {
            var windowsAccount = QualifiedWindowsName();
            currentPrincipal = new CurrentPrincipal(windowsAccount)
            {
                UserFullName = UserFullNameLookup.Start(windowsAccount)
            };
        }
        else
        {
            currentPrincipal = new CurrentPrincipal(principalName)
            {
                UserFullName = userFullName is null ? null : Task.FromResult<string?>(userFullName)
            };
        }

        // 支援日誌在 Debug 與 Release 都註冊，只收 Information 以上、列在允許清單裡的事件，寫進 buffer 前先去識別。
        // Debug 另外掛上完整的診斷日誌，寫到 ring buffer 與檔案。Release 的最低層級是 Information，
        // 不會格式化 sql、tx 這些 Debug 層級的內容。
        // 屬於案件的事件另外附加到案件資料夾的支援紀錄，跨次開啟仍匯出得到。
        var supportCaseHistory = new SupportCaseHistoryStore(folder);
        var supportDiagnostic = new SupportRingBufferLoggerProvider(SupportLogCapacity, supportCaseHistory);
        var diagnostic = enableDevTools
            ? diagnosticLoggerProvider ?? new RingBufferLoggerProvider(DiagnosticLogCapacity)
            : null;
        // 診斷日誌的檔案輸出只給開發用，和 ring buffer 同時收日誌。程式結束後可以直接讀這份 NDJSON 格式的執行紀錄。
        // 只有啟用開發工具而且指定了目錄才建立。Release 不建立這份沒有去識別的檔案，只有上面去識別過的支援日誌。
        var diagnosticFile = diagnostic is not null && diagnosticLogDirectory is not null
            ? new NdjsonFileLoggerProvider(diagnosticLogDirectory)
            : null;
        var loggerFactory = LoggerFactory.Create(builder =>
        {
            builder.SetMinimumLevel(diagnostic is null ? LogLevel.Information : LogLevel.Trace);
            builder.AddProvider(supportDiagnostic);
            if (diagnostic is not null)
            {
                builder.AddProvider(diagnostic);
                if (diagnosticFile is not null)
                {
                    builder.AddProvider(diagnosticFile);
                }
            }
        });
        // 操作監看模組只從旁記錄長時間的操作、跑太久或沒有正常結束的 SQL 與匯出進度，操作的流程與結果不受它影響。
        // 它只接在 dispatcher、SQLite 命令、事件發布與進入步驟的紀錄這四個地方。
        var operationMonitor = new OperationMonitor(loggerFactory.CreateLogger<OperationMonitor>(), operationMonitorOptions);
        // 處理紀錄模組在操作成功後，把處理 GL 與 TB 的經過寫進案件資料夾給使用者追蹤，同樣不改變操作的流程與結果。
        // 它只接在 dispatcher 與事件發布兩個地方。讀情境的條件與筆數時，它執行和畫面相同的唯讀查詢。
        IReadOnlyDictionary<string, IApplicationActionHandler>? queryHandlers = null;
        var processingLog = new ProcessingLogRecorder(
            folder,
            currentPrincipal.ResolveCreatorNameAsync,
            (action, payload, cancellationToken) =>
                queryHandlers is not null && queryHandlers.TryGetValue(action, out var handler)
                    ? handler.HandleAsync(payload, cancellationToken)
                    : throw new InvalidOperationException($"處理紀錄只能執行唯讀查詢，沒有 {action}。"),
            loggerFactory.CreateLogger<ProcessingLogRecorder>());
        // 只支援 SQLite 案件，每個案件資料夾一個 jet.db。
        var sqliteDatabase = new SqliteProjectDatabase(
            folder,
            additionalSqlStatementObserver is null
                ? operationMonitor
                : new AdditionalSqlStatementObserver(operationMonitor, additionalSqlStatementObserver));
        var baseReportStore = new ProjectReportStore(
            folder,
            logger: loggerFactory.CreateLogger<ProjectReportStore>());
        var session = new ProjectSession();
        // 開啟中的案件讀設定時，以案件資料庫記的設定為準。案件清單、建案、開案、刪除案件與刪除前預覽的 handler，
        // 以及只顯示資料庫種類的開發者資料庫總覽，直接使用設定檔的 store。開案會自己比對兩邊的設定並提醒使用者，
        // 其他幾個 handler 的作業不依賴這些設定。
        IProjectStore protectedProjectStore = new ProtectedSettingsProjectStore(
            projectStore, new LocalProjectSettingStore(sqliteDatabase));
        // LoggerFactory.Create 不會釋放以執行個體加入的 provider，所以支援日誌由這裡最後釋放，先寫完排隊中的案件紀錄，
        // 包括放開案件鎖的那一筆。結束 JET 時先關閉目前案件的資料庫連線，再放開案件鎖。
        // 監看模組最先釋放：它另開的唯讀連線要在關閉案件資料庫之前結束，最後寫的紀錄也要在 logger 釋放前寫完。
        var runtimeResources = new RuntimeOwnedResources(
            supportDiagnostic,
            loggerFactory,
            localFileLockService,
            new ProjectDatabaseShutdown(session, sqliteDatabase, loggerFactory.CreateLogger<ProjectDatabaseShutdown>()),
            operationMonitor);

        JetApplicationRuntime? runtime = null;
        try
        {
            // dispatcher 與 concurrent query 的條件式補算共用同一個非阻塞的作業互斥鎖。
            var actionExecutionGate = new ActionExecutionGate();

            // SQLite 的整組 repository 只組一次。建案與載入依案件的資料庫種類從 catalog 選組，連同案件編號存進 session。
            // 其他動作在一開始取 session 的快照，只用快照裡那一組。刪除沒有開啟的案件時，依那個案件自己的 project.json
            // 從 catalog 選組，不會動到 session。catalog 只認得 SQLite，其他種類回 unsupported_provider。
            var repositoryCatalog = CreateProjectRepositoryCatalog(
                new ProjectRepositoryAssembly(
                    protectedProjectStore,
                    new ProjectCreateBackendPort(sqliteDatabase),
                    localFileLockService,
                    baseReportStore,
                    loggerFactory,
                    session,
                    actionExecutionGate),
                sqliteDatabase);
            // 寫出空白的科目配對範本，讓使用者填分類。範本的資料列由資料庫組的 AccountMappingExport 讀出。
            var accountMappingTemplateWriter = new AccountMappingTemplateWriter();

            var fileReader = new CompositeTabularFileReader(new OpenXmlSaxTableReader(), new CsvTableReader(),
                new BinaryExcelTableReader(), new AccessTableReader());
            var mappingMetadataReader = new OpenXmlMappingMetadataReader();
            var mappingRestoreAuthorizations = new MappingRestoreDraftAuthorizationStore();
#if DEBUG
            var demoFileWriter = new DemoWorkbookWriter();
#endif
            var hostDialogProjectContext = new HostDialogProjectContext(session, folder);
            // 建案與開案在進入新案件之前，先離開畫面沒有離開成的前一個案件。
            var sessionDeparture = new ProjectSessionDeparture(
                session, currentPrincipal, sqliteDatabase, loggerFactory.CreateLogger<ProjectSessionDeparture>());
            // 發給前端的事件照原樣送出後，匯出進度另外交給監看模組寫進日誌。
            var events = new MonitoredEventPublisher(eventPublisher ?? new NullEventPublisher(), operationMonitor, processingLog);
            var cancellationRegistry = new RequestCancellationRegistry();

            List<IApplicationActionHandler> handlers =
            [
                // 正式契約 handlers
                new SystemPingHandler(enableDevTools),
            new OperationCancelHandler(cancellationRegistry),
            // 使用者身分徽章：直接讀取本機的完整 Windows 帳號（網域\帳號）與短名，不需要網路連線，也不會失敗。
            new SystemWhoAmIHandler(currentPrincipal),
            new ProjectListLocalHandler(projectStore),
            new ProjectCreateHandler(
                projectStore, repositoryCatalog, currentPrincipal, session,
                supportCaseHistory, loggerFactory.CreateLogger<ProjectCreateHandler>(), sessionDeparture),
            new ProjectUpdateHandler(protectedProjectStore, session, loggerFactory.CreateLogger<ProjectUpdateHandler>()),
            new ProjectLoadHandler(
                projectStore, repositoryCatalog, currentPrincipal, session,
                loggerFactory.CreateLogger<ProjectLoadHandler>(), supportCaseHistory, sqliteDatabase, sessionDeparture),
            new AccountCategorySaveHandler(session, loggerFactory.CreateLogger<AccountCategorySaveHandler>()),
            new QueryAccountMappingPageHandler(session),
            new AccountMappingSaveHandler(session, loggerFactory.CreateLogger<AccountMappingSaveHandler>()),
            new ProjectDeleteHandler(
                projectStore, repositoryCatalog, currentPrincipal, session,
                loggerFactory.CreateLogger<ProjectDeleteHandler>(), supportCaseHistory),
            new ProjectDeletePreviewHandler(projectStore, repositoryCatalog),
            new ProjectReleaseLockHandler(
                currentPrincipal,
                session,
                actionExecutionGate,
                sqliteDatabase,
                loggerFactory.CreateLogger<ProjectReleaseLockHandler>()),
#if DEBUG
            new ProjectLoadDemoHandler(),
            new DemoExportGlFileHandler(demoFileWriter),
            new DemoExportTbFileHandler(demoFileWriter),
            new DemoExportAccountMappingFileHandler(demoFileWriter),
            new DemoExportAuthorizedPreparerFileHandler(demoFileWriter),
#endif
            new ImportGlFromFileHandler(fileReader, protectedProjectStore, session, events, loggerFactory.CreateLogger<ImportGlFromFileHandler>()),
            new ImportTbFromFileHandler(fileReader, protectedProjectStore, session, events, loggerFactory.CreateLogger<ImportTbFromFileHandler>()),
            new ImportAccountMappingFromFileHandler(fileReader, session, loggerFactory.CreateLogger<ImportAccountMappingFromFileHandler>()),
            new ImportAuthorizedPreparerFromFileHandler(fileReader, session, loggerFactory.CreateLogger<ImportAuthorizedPreparerFromFileHandler>()),
            new ImportAuthorizedPreparerClearHandler(session, loggerFactory.CreateLogger<ImportAuthorizedPreparerClearHandler>()),
            new ImportInspectFileHandler(fileReader, loggerFactory.CreateLogger<ImportInspectFileHandler>()),
            new ImportPreviewFileHandler(fileReader),
            new ImportHolidayHandler(protectedProjectStore, session, loggerFactory.CreateLogger<ImportHolidayHandler>()),
            new ImportMakeupDayHandler(protectedProjectStore, session, loggerFactory.CreateLogger<ImportMakeupDayHandler>()),
            new ImportHolidayFromFileHandler(fileReader, protectedProjectStore, session,
                loggerFactory.CreateLogger<ImportHolidayFromFileHandler>()),
            new ImportMakeupDayFromFileHandler(fileReader, protectedProjectStore, session,
                loggerFactory.CreateLogger<ImportMakeupDayFromFileHandler>()),
            new CalendarSetNonWorkingDaysHandler(
                protectedProjectStore, session, loggerFactory.CreateLogger<CalendarSetNonWorkingDaysHandler>()),
            new MappingRestoreDraftHandler(mappingMetadataReader, mappingRestoreAuthorizations, session),
            new MappingValueProfileHandler(session),
            new MappingCommitGlHandler(mappingRestoreAuthorizations, protectedProjectStore, session, events, loggerFactory.CreateLogger<MappingCommitGlHandler>()),
            new MappingCommitTbHandler(protectedProjectStore, session, events, loggerFactory.CreateLogger<MappingCommitTbHandler>()),
            new ValidateRunHandler(protectedProjectStore, session, loggerFactory.CreateLogger<ValidateRunHandler>()),
            new PrescreenRunHandler(protectedProjectStore, session, loggerFactory.CreateLogger<PrescreenRunHandler>()),
            new FilterPreviewHandler(protectedProjectStore, session),
            new FilterCommitHandler(protectedProjectStore, session, loggerFactory.CreateLogger<FilterCommitHandler>()),
            new FilterScenarioSaveHandler(protectedProjectStore, session, loggerFactory.CreateLogger<FilterScenarioSaveHandler>()),
            new FilterScenarioRemoveHandler(protectedProjectStore, session, loggerFactory.CreateLogger<FilterScenarioRemoveHandler>()),
            new FilterScenarioRecheckHandler(protectedProjectStore, session, loggerFactory.CreateLogger<FilterScenarioRecheckHandler>()),
            new FilterScenarioRenameHandler(protectedProjectStore, session, loggerFactory.CreateLogger<FilterScenarioRenameHandler>()),
            new ProjectSaveProgressHandler(protectedProjectStore, session),
            new QueryDataPreviewHandler(protectedProjectStore, session),
            new QueryCompletenessDiffPageHandler(protectedProjectStore, session),
            new QueryAccountMappingBlankPageHandler(session),
            new QueryAccountMappingDifferencePageHandler(session),
            new QueryVoucherBalancePageHandler(protectedProjectStore, session),
            new QueryBlankRecordsPageHandler(protectedProjectStore, session),
            new QuerySourceQualityPageHandler(session),
            new QueryFilterHitsPageHandler(protectedProjectStore, session),
            new QueryFilterVoucherPageHandler(session),
            new QueryFilterVoucherRowsPageHandler(session),
            new QueryPrescreenPageHandler(protectedProjectStore, session),
            new QueryInfSamplePageHandler(protectedProjectStore, session),
            new QueryHighRiskSummaryScenariosHandler(protectedProjectStore, session),
            new QueryHighRiskSummaryVoucherPageHandler(protectedProjectStore, session),
            new QueryHighRiskSummaryRowPageHandler(protectedProjectStore, session),
            new ExportWorkingPaperStreamHandler(protectedProjectStore, session, events),
            new ExportValidationReportsHandler(protectedProjectStore, session, events),
            new ExportPrescreenReportHandler(protectedProjectStore, session, events),
            new ExportCriteriaSelectionReportHandler(protectedProjectStore, session, events),
            // 科目配對範本是給使用者填寫的工作檔，直接寫進案件資料夾，不經過報告 store。
            new ExportAccountMappingTemplateHandler(
                accountMappingTemplateWriter, protectedProjectStore, folder, new LocalExportOutputFiles(), session, events),
            new LogAppendHandler(session),
            new LogRecentHandler(session),
            new SupportLogExportHandler(
                supportDiagnostic,
                folder,
                // 省略 projectId 時輸出到 %LOCALAPPDATA%\JET\logs\。測試會改用暫存目錄，以免寫進實際的 %LOCALAPPDATA%。
                Path.Combine(userProfileDirectory ?? GetUserProfileDirectory(), "logs"),
                supportCaseHistory),
            new HostSelectFileHandler(hostShell, hostDialogProjectContext),
            new HostSelectFilesHandler(hostShell, hostDialogProjectContext),
            new HostOpenFolderHandler(hostShell, folder, session),
            new HostExitAppHandler(hostShell)
            ];

            // 開發者工具 action 只在 Debug 組建註冊，所以 Release 組建呼叫 dev.db.* 會回傳 unknown action。
            if (enableDevTools)
            {
                handlers.Add(new DevDbOverviewHandler(projectStore, session));
                handlers.Add(new DevDbTableDataHandler(session));
                // dev.log.exportFile：按一次就把完整診斷日誌篩出目前案件的部分，直接寫進這個案件的資料夾。
                // 檔案 sink 無法讀取時會改用同一程序的 ring buffer，不會另選其他輸出路徑，也不會退回到 %LOCALAPPDATA%。
                handlers.Add(new DevLogExportFileHandler(
                    diagnostic!,
                    diagnosticFile?.FilePath,
                    folder,
                    MonitorSettings(operationMonitor.Options)));
            }

            if (decorateHandler is not null)
            {
                for (var index = 0; index < handlers.Count; index++)
                {
                    handlers[index] = decorateHandler(handlers[index], session);
                }
            }

            queryHandlers = handlers
                .Where(static handler => handler.Action.StartsWith("query.", StringComparison.Ordinal))
                .ToDictionary(static handler => handler.Action, StringComparer.Ordinal);

            // SQLite 的錯誤由 LocalEngineErrors 轉成 JET 的錯誤碼。Bridge 只收這個 delegate，所以不依賴 Infrastructure。
            // 認不得的例外仍回 bridge_error。
            var dispatcher = new ActionDispatcher(
                handlers, loggerFactory.CreateLogger<ActionDispatcher>(), session,
                exception => LocalEngineErrors.TryTranslate(exception),
                cancellationRegistry,
                actionExecutionGate,
                // SQLite 案件在變更型作業結束後把記錄檔併回資料庫檔。
                sqliteDatabase,
                operationMonitor,
                processingLog);

            runtime = new JetApplicationRuntime(dispatcher, runtimeResources);
            // 啟動工作在背景執行，視窗照常立即顯示。
            runtime.Start(startupWork is null ? null : cancellationToken => startupWork(dispatcher, cancellationToken));
            return runtime;
        }
        catch
        {
            if (runtime is null)
            {
                runtimeResources.Dispose();
            }
            else
            {
                runtime.Dispose();
            }

            throw;
        }
    }

    private static string GetDiagnosticLogDirectory()
    {
        // 開發用診斷日誌檔：每次啟動會在 %LOCALAPPDATA%\JET\logs\ 建立一個檔案，供診斷時讀取執行期間的日誌。
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JET", "logs");
    }

    private static string GetUserProfileDirectory()
    {
        // 使用者層級的 JET 目錄是 %LOCALAPPDATA%\JET\，省略 projectId 的支援日誌會寫到其下的 logs。
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JET");
    }

    private static string QualifiedWindowsName()
    {
        // 取得完整的 Windows 帳號（網域\帳號），避免不同電腦上的同名本機帳號互相混淆，案件鎖的持有人也採用相同格式。
        // 無法取得程序權杖時改用 UserDomainName\UserName，維持網域\帳號的完整格式，不會只記錄帳號名稱。
        try
        {
            return System.Security.Principal.WindowsIdentity.GetCurrent().Name;
        }
        catch
        {
            return Environment.UserDomainName + "\\" + Environment.UserName;
        }
    }

    /// <summary>診斷日誌匯出檔第一行記下的監看門檻，讀日誌的人才知道多久算跑太久。</summary>
    private static IReadOnlyDictionary<string, object?> MonitorSettings(OperationMonitorOptions options) =>
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["check_interval_ms"] = options.CheckInterval.TotalMilliseconds,
            ["slow_sql_threshold_ms"] = options.SlowSqlThreshold.TotalMilliseconds,
            ["slow_sql_repeat_ms"] = options.SlowSqlRepeat.TotalMilliseconds,
            ["still_running_after_ms"] = options.StillRunningAfter.TotalMilliseconds,
            ["still_running_repeat_ms"] = options.StillRunningRepeat.TotalMilliseconds,
            ["export_progress_interval_ms"] = options.ExportProgressInterval.TotalMilliseconds,
            ["summary_after_ms"] = options.SummaryAfter.TotalMilliseconds,
        };

    /// <summary>每條 SQL 語句先讓額外的觀察者看過，再照常交給監看模組。語句的紀錄仍由監看模組負責。</summary>
    private sealed class AdditionalSqlStatementObserver(
        ISqlStatementObserver monitor,
        ISqlStatementObserver additional) : ISqlStatementObserver
    {
        public SqlStatementWatch? Begin(System.Data.Common.DbCommand command)
        {
            additional.Begin(command);
            return monitor.Begin(command);
        }
    }

    /// <summary>
    /// 先把事件照原樣交給原本的發布者，再讓監看模組與處理紀錄模組讀取匯出進度。
    /// 兩者在記錄過程中發生錯誤時會直接忽略，不會影響前端收到的事件與原本的發布結果。
    /// </summary>
    private sealed class MonitoredEventPublisher(
        IJetEventPublisher inner, IOperationMonitor monitor, IProcessingLog processingLog) : IJetEventPublisher
    {
        public void Publish(string eventName, object payload)
        {
            inner.Publish(eventName, payload);
            try
            {
                monitor.ObservePublishedEvent(eventName, payload);
            }
            catch (Exception)
            {
                // 監看只做記錄，出錯時直接略過，事件已經照常發布。
            }

            try
            {
                processingLog.ObservePublishedEvent(eventName, payload);
            }
            catch (Exception)
            {
                // 處理紀錄只做記錄，出錯時直接略過，事件已經照常發布。
            }
        }
    }

    private sealed class RuntimeOwnedResources(params IDisposable[] resources) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            // 照列出的相反順序釋放：後列出的先釋放，所以本機檔案鎖會在 logger 之前釋放。
            for (var index = resources.Length - 1; index >= 0; index--)
            {
                resources[index].Dispose();
            }
        }
    }
}
