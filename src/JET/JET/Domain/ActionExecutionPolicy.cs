namespace JET.Domain;

/// <summary>
/// 每個 action 的執行分類只寫在這裡：要不要和其他作業互斥、會不會開啟目前案件的資料庫，以及事件記不記進支援日誌。
/// dispatcher 依這份分類決定要不要先取得共用的閘。這個類別不依賴任何框架，所以 Bridge 可以直接引用 Domain 裡的這個類別。
/// </summary>
/// <remarks>
/// 分類原則：
/// <list type="bullet">
///   <item><b>變更型（exclusive）</b>：會改案件資料庫或案件中繼資料的動作，以及耗時的匯出。
///   同一時間最多執行一項，第二項會回 <see cref="JetErrorCodes.OperationInProgress"/>。</item>
///   <item><b>由 handler 自己取閘（conditional gate）</b>：handler 自己試著取得共用的閘，取不到時不會等待。
///   這樣不做事或只讀取的分支不必取閘，真正改資料的部分則整段包在閘裡。</item>
///   <item><b>併行（concurrent）</b>：唯讀的查詢、檢視、計算與選檔案，可以和其他作業同時進行，不需要取閘。
///   其中只有 <c>log.append</c> 會寫目前案件的資料庫，而且只寫 <c>message_log</c>。</item>
/// </list>
/// 四支篩選命中查詢歸在併行，因為讀取目前的結果不必寫入。只有結果已標成失效、要在查詢時補算的那個分支會寫入，
/// 這個分支會另外嘗試取得共用的 <see cref="ActionExecutionGate"/>，取不到時直接回傳 operation_in_progress。
/// <c>project.releaseLock</c> 放開案件鎖並離開 session 的整段動作，由 handler 取同一把閘。
/// dispatcher 不先替它取閘，因為這把閘不能重複取得，先取了 handler 就會卡住自己。
/// 新增 action 時一定要在這裡歸類：測試會走過 dispatcher 註冊的每個 action，用 <see cref="IsClassified"/> 檢查，
/// 沒有歸類就失敗。執行時遇到沒有歸類的 action，<see cref="IsExclusive"/> 回 true，當成變更型處理，寧可多擋。
/// </remarks>
public static class ActionExecutionPolicy
{
    /// <summary>
    /// 資料庫的 async API 可能其實是同步執行。除了原生主機介面與取消控制，dispatcher 一律在背景執行 action，
    /// 包含唯讀查詢裡等到查詢時才做的補算。是否互斥則由這個類別的分類決定。
    /// </summary>
    public static bool RunsInBackground(string action) => action is not
        ("host.selectFile" or "host.selectFiles" or "host.openFolder" or "host.exitApp" or "operation.cancel");

    // 變更型：同一時間最多執行一項。
    private static readonly HashSet<string> ExclusiveActions = new(StringComparer.Ordinal)
    {
        "project.create",
        "project.load",
        "project.delete",
        "project.saveProgress",
        "project.update",
        "accountCategory.save",
        "accountMapping.save",
        "import.gl.fromFile",
        "import.tb.fromFile",
        "import.accountMapping.fromFile",
        "import.authorizedPreparer.fromFile",
        "import.authorizedPreparer.clear",
        "import.holiday",
        "import.makeupDay",
        "import.holiday.fromFile",
        "import.makeupDay.fromFile",
        "calendar.setNonWorkingDays",
        "mapping.commit.gl",
        "mapping.commit.tb",
        "validate.run",
        "prescreen.run",
        "filter.commit",
        "filter.scenario.save",
        "filter.scenario.remove",
        "filter.scenario.recheck",
        "filter.scenario.rename",
        "export.validationReports",
        "export.prescreenReport",
        "export.criteriaSelectionReport",
        "export.workingPaperStream",
        "export.accountMappingTemplate",
    };

    // 這些 action 由 handler 自己試著取共用的閘。不要同時放進 ExclusiveActions，否則 dispatcher 先取了閘，handler 會卡住自己。
    private static readonly HashSet<string> ConditionalGateActions = new(StringComparer.Ordinal)
    {
        JetActionNames.ProjectReleaseLock,
    };

    // 併行：可以和變更型作業同時執行，不占用閘。其中不取閘就寫入目前案件資料庫的只有 log.append，而且寫入的紀錄數量有上限。
    private static readonly HashSet<string> ConcurrentActions = new(StringComparer.Ordinal)
    {
        "system.ping",
        "system.whoAmI",
        "project.listLocal",
        "project.deletePreview",
        "operation.cancel",     // 變更型作業進行中也要能執行，才能取消正在執行的那個請求

        "project.loadDemo", // 只取 demo metadata，尚未建立案件
        "demo.exportGlFile",
        "demo.exportTbFile",
        "demo.exportAccountMappingFile",
        "demo.exportAuthorizedPreparerFile",
        "import.inspectFile",
        "import.previewFile",
        "mapping.restoreDraft",
        "mapping.valueProfile",
        "filter.preview",
        "query.dataPreview",
        "query.completenessDiffPage",
        "query.voucherBalancePage",
        "query.blankRecordsPage",
        "query.sourceQualityPage",
        "query.filterHitsPage",
        "query.filterVoucherPage",
        "query.filterVoucherRowsPage",
        "query.prescreenPage",
        "query.infSamplePage",
        "query.highRiskSummaryScenarios",
        "query.highRiskSummaryVoucherPage",
        "query.highRiskSummaryRowPage",
        "query.accountMappingBlankPage",
        "query.accountMappingDifferencePage",
        "query.accountMappingPage",
        "log.append", // 併行 action 中只有它不取閘就寫目前案件資料庫，而且只寫 message_log，不碰案件資料
        "log.recent",
        "host.selectFile",
        "host.selectFiles",
        "host.openFolder",
        "host.exitApp",
        "dev.db.overview",
        "dev.db.tableData",
        "dev.log.exportFile", // 讀取日誌檔或 ring buffer，在選定案件資料夾寫入獨立的 DEV 文字檔
        "support.log.export", // 在選定的案件資料夾寫一份獨立的支援文字檔，沒有指定案件時寫到 JET 的日誌資料夾，不改業務資料或報告清單
    };

    // 確實會開啟目前案件資料庫的 action。其中的變更型作業結束後，dispatcher 會把記錄檔併回，見 CheckpointsProjectDatabase。
    // 沒列在這裡的就不併回。project.load 也不在其中，開啟案件失敗由 handler 自己處理。project.create、project.delete、
    // project.releaseLock 會建立、刪除或離開案件，同樣不列在這裡。
    private static readonly HashSet<string> ProjectDatabaseActions = new(StringComparer.Ordinal)
    {
        // 變更型
        "project.update",
        "accountCategory.save",
        "accountMapping.save",
        "import.gl.fromFile",
        "import.tb.fromFile",
        "import.accountMapping.fromFile",
        "import.authorizedPreparer.fromFile",
        "import.authorizedPreparer.clear",
        "import.holiday",
        "import.makeupDay",
        "import.holiday.fromFile",
        "import.makeupDay.fromFile",
        "calendar.setNonWorkingDays",
        "mapping.commit.gl",
        "mapping.commit.tb",
        "validate.run",
        "prescreen.run",
        "filter.commit",
        "filter.scenario.save",
        "filter.scenario.remove",
        "filter.scenario.recheck",
        "filter.scenario.rename",
        "export.validationReports",
        "export.prescreenReport",
        "export.criteriaSelectionReport",
        "export.workingPaperStream",
        "export.accountMappingTemplate",

        // 併行
        "mapping.restoreDraft",
        "mapping.valueProfile",
        "filter.preview",
        "query.dataPreview",
        "query.completenessDiffPage",
        "query.voucherBalancePage",
        "query.blankRecordsPage",
        "query.sourceQualityPage",
        "query.filterHitsPage",
        "query.filterVoucherPage",
        "query.filterVoucherRowsPage",
        "query.prescreenPage",
        "query.infSamplePage",
        "query.highRiskSummaryScenarios",
        "query.highRiskSummaryVoucherPage",
        "query.highRiskSummaryRowPage",
        "query.accountMappingBlankPage",
        "query.accountMappingDifferencePage",
        "query.accountMappingPage",
        "log.recent",
        "dev.db.overview",
        "dev.db.tableData",
    };

    // 事件不記進支援日誌的 action。匯出支援日誌本身不記，反覆匯出時才不會擠掉緩衝區裡較早的事件。
    private static readonly HashSet<string> SupportLogExcludedActions = new(StringComparer.Ordinal)
    {
        "support.log.export",
    };

    /// <summary>這個 action 的事件是否不記進支援日誌。</summary>
    public static bool IsExcludedFromSupportLog(string action)
        => SupportLogExcludedActions.Contains(action);

    /// <summary>
    /// 這個 action 是否會開啟目前案件的資料庫。沒有列出的 action 一律當成不會開啟。
    /// </summary>
    public static bool OpensProjectDatabase(string action)
        => ProjectDatabaseActions.Contains(action);

    /// <summary>全部會開啟目前案件資料庫的 action，給測試檢查用。</summary>
    public static IReadOnlyCollection<string> ProjectDatabaseActionNames
        => [.. ProjectDatabaseActions];

    /// <summary>
    /// dispatcher 是否在這個 action 結束後，把目前案件資料庫的記錄檔併回，做法見 IProjectDatabaseCheckpoint。
    /// 會開啟目前案件資料庫的變更型作業，不論成功、失敗或取消都會併回。建立案件、開啟案件、刪除案件與離開案件不在其中，
    /// 離開案件與開啟案件失敗時由 handler 自己關閉資料庫。
    /// </summary>
    public static bool CheckpointsProjectDatabase(string action)
        => ExclusiveActions.Contains(action) && ProjectDatabaseActions.Contains(action);

    /// <summary>這個 action 是否為變更型，同一時間只能執行一項。沒有歸類的 action 也回 true，當成變更型處理。</summary>
    public static bool IsExclusive(string action)
        => ExclusiveActions.Contains(action) || !IsClassified(action);

    /// <summary>這個 action 是否由 handler 在真正要改資料的地方，自己試著取共用的閘，取不到時不等待。</summary>
    public static bool RequiresConditionalGate(string action)
        => ConditionalGateActions.Contains(action);

    /// <summary>這個 action 是否已經明確歸類。測試用它檢查，新增的 action 沒有歸類時測試會失敗。</summary>
    public static bool IsClassified(string action)
        => ExclusiveActions.Contains(action)
            || ConditionalGateActions.Contains(action)
            || ConcurrentActions.Contains(action);
}
