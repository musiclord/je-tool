using JET.AuditCore;
using JET.Domain;
using Microsoft.Extensions.Logging;

namespace JET.Application;

/// <summary>
/// 會改資料的 action 寫入之後，回應裡附上這次寫入作廢了哪些結果，以及目前的結果狀態與報告清單。
/// 畫面只照這些內容顯示，不自己推算。
/// 驗證、預篩選與篩選結果現在能不能當成目前的結果，只由 <see cref="Resolve"/> 判斷。開啟案件、寫入情境、其他會改資料的 action
/// 與匯出之後都用它。單筆驗證或預篩選結果能不能用，由 <see cref="Resolve"/>、查詢與匯出共用 <see cref="IsUsableResult"/> 判斷。
/// 相近的另外三個問題各有負責的地方，不在這裡判斷。存好的命中要不要重算、查詢途中資料有沒有變，由
/// <see cref="FilterHitMaterializeService"/> 判斷。這次輸出用到的情境能不能套用目前規則，由重算前的檢查與
/// <see cref="FilterScenarioRuleUpgrade"/> 的逐筆檢查判斷。請求帶來的結果編號與情境版本是不是目前的，由
/// <see cref="ReportExportSupport"/> 判斷。
/// </summary>
internal static partial class WorkflowResultStateSupport
{
    /// <summary>
    /// 案件資料變更後依失效政策作廢的結果。FilterScenarios 表示已儲存情境也一併清除
    /// （上游修改清除下游），JSON 名稱為 filterScenarios。
    /// </summary>
    internal sealed record Invalidation(bool Validation, bool Prescreen, bool Filter, bool FilterScenarios, bool AccountMapping);

    internal sealed record CurrentSnapshot(
        AuditResultStaleState StaleState,
        ResultRecord? ValidationRecord,
        ResultRecord? PrescreenRecord,
        CurrentFilterRevision? FilterRevision,
        IReadOnlyList<int> ScenarioPositions,
        string FilterDataRevision);

    internal sealed record MutationState(
        Invalidation InvalidatedResults,
        AuditResultStaleState? StaleState,
        object[]? Reports,
        string? ReportWarning);

    internal const string MutationCatalogWarning =
        "變更已儲存，但報告清單沒有更新，重新開啟案件就會更新。";

    // 變更已提交、卻讀不回畫面要用的狀態時的提醒，句型比照上一句。
    internal const string MutationStateWarning =
        "變更已儲存，但畫面上的結果狀態與報告清單沒有更新，重新開啟案件就會更新。";

    /// <summary>
    /// 變更已提交、但讀不回畫面要用的狀態時，不能把已提交的變更報成失敗。結果狀態與報告清單回 null，
    /// 前端保留畫面上的值並顯示提醒，重新開啟案件時全部重讀。
    /// </summary>
    internal static MutationState StateUnavailable(Invalidation invalidation) =>
        new(invalidation, null, null, MutationStateWarning);

    /// <summary>
    /// 讀不回狀態時仍回報成功，所以不會留下失敗動作的錯誤紀錄。這裡在支援日誌補記讀取階段與錯誤類型，
    /// 不記訊息內容。phase 是 result_state 或 authorized_preparer_state。
    /// </summary>
    [LoggerMessage(EventName = "workflow_state.read_failed", Level = LogLevel.Warning,
        Message = "Change committed; {phase} not read back. Error type: {error_type}")]
    internal static partial void StateReadFailed(ILogger logger, string phase, string error_type);

    /// <summary>
    /// 單筆驗證或預篩選結果能不能當成目前的結果。結果要是目前的規則版本，摘要的形狀也要正確。
    /// 沒有結果，或是其他種類的結果，都不能用。
    /// </summary>
    internal static bool IsUsableResult(ResultRecord? record) => record switch
    {
        { Kind: ResultKind.Validation } => RuleLogicVersions.IsCurrent(record)
            && ValidationSummaryShapeValidator.IsValid(record.SummaryJson),
        { Kind: ResultKind.Prescreen } => RuleLogicVersions.IsCurrent(record)
            && ValidationSummaryShapeValidator.IsValidPrescreen(record.SummaryJson),
        _ => false
    };

    /// <summary>
    /// 把資料庫記的過期旗標，和讀到的驗證結果、預篩選結果與已儲存情境合起來，決定哪些結果能當成目前的結果。
    /// 驗證或預篩選結果讀不出產生時間，或不能用時，不當成目前的結果，對應的旗標標成過期。
    /// 已儲存情境的版本對不上，或呼叫端剛做完的逐筆檢查發現有情境要修改時，篩選結果不給版本，篩選旗標標成過期。
    /// 情境要修改這個結論只放進回應，不寫回資料庫，因為資料庫的篩選旗標表示存好的命中要不要重算。
    /// 如果把它寫回去，修好最後一個要修改的情境時，其他情境存好的命中就不能照留，只能全部重算。
    /// </summary>
    internal static CurrentSnapshot Resolve(
        AuditResultStaleState stored,
        ResultRecord? validation,
        bool validationUnreadable,
        ResultRecord? prescreen,
        bool prescreenUnreadable,
        IReadOnlyList<SavedFilterScenario> scenarios,
        bool scenariosNeedEdit,
        string filterDataRevision)
    {
        var oldValidation = validation is not null && !IsUsableResult(validation);
        var oldPrescreen = prescreen is not null && !IsUsableResult(prescreen);
        CurrentFilterRevision? revision = null;
        if (scenarios.Count > 0 && !scenariosNeedEdit)
        {
            try { revision = FilterPopulationScopeParser.RequireCurrentRevision(scenarios); }
            catch (JetActionException exception) when (exception.Code == JetErrorCodes.StaleResult)
            {
                // 情境的定義留著讓使用者修正，但舊的命中不當成目前的結果：版本留 null，下面把篩選結果標成過期。
            }
        }
        return new CurrentSnapshot(
            new AuditResultStaleState(
                stored.Validation || validationUnreadable || oldValidation,
                stored.Prescreen || prescreenUnreadable || oldPrescreen,
                stored.Filter || scenarios.Count > 0 && revision is null),
            oldValidation ? null : validation,
            oldPrescreen ? null : prescreen,
            revision,
            scenarios.Select(item => item.Position).ToArray(),
            filterDataRevision);
    }

    /// <summary>
    /// 讀出目前的結果狀態。<paramref name="scenariosNeedEdit"/> 是呼叫端剛做完的逐筆檢查結論，
    /// 有情境要修改時，篩選結果不算目前的結果。
    /// </summary>
    internal static async Task<CurrentSnapshot> ReadCurrentAsync(
        string projectId, IResultStore results, IResultStaleStateStore staleStates,
        IFilterScenarioStore filterScenarios, bool scenariosNeedEdit, CancellationToken cancellationToken)
    {
        var stale = await staleStates.ReadAsync(projectId, cancellationToken);
        var validationUnreadable = false;
        var prescreenUnreadable = false;
        var validation = await ReadResultForStateAsync(projectId, ResultKind.Validation, results,
            () => validationUnreadable = true, cancellationToken);
        var prescreen = await ReadResultForStateAsync(projectId, ResultKind.Prescreen, results,
            () => prescreenUnreadable = true, cancellationToken);
        var scenarios = await filterScenarios.ListAsync(projectId, cancellationToken);
        var revision = await staleStates.ReadFilterDataRevisionAsync(projectId, cancellationToken);
        return Resolve(stale, validation, validationUnreadable, prescreen, prescreenUnreadable,
            scenarios, scenariosNeedEdit, revision);
    }

    /// <summary>
    /// 沒有逐筆檢查結論時用這個入口，當成沒有情境要修改。會改資料的 action 與匯出之後走這裡，它們的回應不帶篩選版本與待修正清單。
    /// 會讓篩選命中過期的修改都會一併清掉全部情境，匯出也不改情境的條件，所以這裡不重新檢查。
    /// </summary>
    internal static Task<CurrentSnapshot> ReadCurrentAsync(
        string projectId, IResultStore results, IResultStaleStateStore staleStates,
        IFilterScenarioStore filterScenarios, CancellationToken cancellationToken) =>
        ReadCurrentAsync(projectId, results, staleStates, filterScenarios, scenariosNeedEdit: false, cancellationToken);

    internal static async Task<ResultRecord?> ReadResultForStateAsync(
        string projectId, ResultKind kind, IResultStore results, Action markStale, CancellationToken cancellationToken)
    {
        try
        {
            return await results.FindLatestAsync(projectId, kind, cancellationToken);
        }
        catch (JetActionException error) when (error.Code == JetErrorCodes.StaleResult)
        {
            markStale();
            return null;
        }
    }

    internal static async Task<MutationState> AfterMutationAsync(
        string projectId, IResultStore results, IResultStaleStateStore staleStates,
        IFilterScenarioStore filterScenarios, IReportStore reportStore, AuditMutationEffects? effects,
        ILogger? logger)
    {
        var invalidation = new Invalidation(effects?.InvalidateValidation ?? false, effects?.InvalidatePrescreen ?? false,
            effects?.InvalidateFilterHits ?? false, effects?.InvalidateFilterScenarioDefinitions ?? false,
            effects?.ClearAccountMapping ?? false);

        // 變更已經提交。之後才到的取消不能讓寫入後的狀態回不到畫面，所以讀狀態時不帶呼叫端的取消。
        CurrentSnapshot current;
        try
        {
            current = await ReadCurrentAsync(projectId, results, staleStates, filterScenarios, CancellationToken.None);
        }
        catch (Exception error)
        {
            if (logger is not null) StateReadFailed(logger, "result_state", error.GetType().Name);
            return StateUnavailable(invalidation);
        }

        var catalog = await ReportExportSupport.ReadReportCatalogAfterPublicationAsync(
            reportStore, projectId,
            refreshSources: token => MarkReportsAsync(projectId, reportStore, current, token),
            unavailableMessage: MutationCatalogWarning);
        return new MutationState(invalidation, current.StaleState, catalog.Reports, catalog.Warning);
    }

    internal static Task<ReportExportSupport.PublishedReportCatalog> AfterPublicationAsync(
        string projectId, IResultStore results, IResultStaleStateStore staleStates,
        IFilterScenarioStore filterScenarios, IReportStore reportStore) =>
        ReportExportSupport.ReadReportCatalogAfterPublicationAsync(
            reportStore, projectId,
            refreshSources: async token =>
            {
                var current = await ReadCurrentAsync(projectId, results, staleStates, filterScenarios, token);
                await MarkReportsAsync(projectId, reportStore, current, token);
            });

    internal static Task MarkReportsAsync(string projectId, IReportStore store,
        CurrentSnapshot current, CancellationToken cancellationToken) =>
        ReportExportSupport.RefreshReportsAsync(projectId, current.ValidationRecord, current.PrescreenRecord,
            current.StaleState.Filter, current.FilterRevision?.Revision, current.ScenarioPositions,
            store, cancellationToken, current.FilterDataRevision);
}
