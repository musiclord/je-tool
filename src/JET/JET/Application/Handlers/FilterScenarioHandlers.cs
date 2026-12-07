using System.Text.Json;
using JET.Domain;
using Microsoft.Extensions.Logging;

namespace JET.Application;

// 第五步一次只存、刪或改名一個情境，重新檢查則一次檢查全部已儲存情境。
// 四個 handler 只負責取出用到的資料庫介面。讀出整批、決定寫回內容與組回應都在 FilterScenarioBatchWriter。
// filter.commit 整批取代全部情境，正式畫面不呼叫，供程式直接建立情境與測試使用。

/// <summary>filter.scenario.save：新增、另存或取代一個情境，只計算並存下這個情境的結果，其他情境照資料庫原樣保留。</summary>
public sealed class FilterScenarioSaveHandler : IApplicationActionHandler
{
    private readonly IProjectStore _projectStore;
    private readonly ProjectSession _session;
    private readonly ILogger? _logger;

    internal FilterScenarioSaveHandler(IProjectStore projectStore, ProjectSession session, ILogger? logger = null)
    {
        this._projectStore = projectStore;
        this._session = session;
        this._logger = logger;
    }

    public string Action => FilterScenarioBatchWriter.SaveAction;

    /// <summary>存下情境後，案件至少推進到匯出底稿這一步。</summary>
    internal const WorkflowStep AdvancesTo = WorkflowStep.Export;

    public async Task<object?> HandleAsync(JsonElement payload, CancellationToken cancellationToken)
    {
        var (projectId, repositories) = _session.RequireActive();
        var stores = new FilterScenarioStores(
            repositories.FilterScenarios,
            repositories.FilterFacts,
            repositories.Results,
            repositories.ResultStaleStates,
            repositories.MappingStates,
            repositories.AccountMappings,
            repositories.AuthorizedPreparers,
            repositories.AccountCategories,
            repositories.Calendar,
            repositories.ReportStore);
        var prepared = await FilterScenarioBatchWriter.LoadAsync(_projectStore, projectId, stores, payload, cancellationToken);
        var saved = await stores.Scenarios.ListAsync(projectId, cancellationToken);
        var nowUtc = DateTimeOffset.UtcNow;
        var change = FilterScenarioBatchWriter.PlanSave(prepared, saved, payload, nowUtc);
        return await FilterScenarioBatchWriter.PublishAsync(
            Action, AdvancesTo, _projectStore, stores, prepared, change, skipWhenEmpty: false, nowUtc, _logger, cancellationToken);
    }
}

/// <summary>filter.scenario.remove：移除一個情境，同一個交易只刪它的定義與結果，其他情境照資料庫原樣保留。</summary>
public sealed class FilterScenarioRemoveHandler : IApplicationActionHandler
{
    private readonly IProjectStore _projectStore;
    private readonly ProjectSession _session;
    private readonly ILogger? _logger;

    internal FilterScenarioRemoveHandler(IProjectStore projectStore, ProjectSession session, ILogger? logger = null)
    {
        this._projectStore = projectStore;
        this._session = session;
        this._logger = logger;
    }

    public string Action => FilterScenarioBatchWriter.RemoveAction;

    /// <summary>移除情境後，案件至少推進到匯出底稿這一步。</summary>
    internal const WorkflowStep AdvancesTo = WorkflowStep.Export;

    public async Task<object?> HandleAsync(JsonElement payload, CancellationToken cancellationToken)
    {
        var (projectId, repositories) = _session.RequireActive();
        var stores = new FilterScenarioStores(
            repositories.FilterScenarios,
            repositories.FilterFacts,
            repositories.Results,
            repositories.ResultStaleStates,
            repositories.MappingStates,
            repositories.AccountMappings,
            repositories.AuthorizedPreparers,
            repositories.AccountCategories,
            repositories.Calendar,
            repositories.ReportStore);
        var prepared = await FilterScenarioBatchWriter.LoadAsync(_projectStore, projectId, stores, payload, cancellationToken);
        var saved = await stores.Scenarios.ListAsync(projectId, cancellationToken);
        var change = FilterScenarioBatchWriter.PlanRemove(saved, payload);
        return await FilterScenarioBatchWriter.PublishAsync(
            Action, AdvancesTo, _projectStore, stores, prepared, change, skipWhenEmpty: false, DateTimeOffset.UtcNow, _logger,
            cancellationToken);
    }
}

/// <summary>
/// filter.scenario.rename：只改一個情境的名稱與篩選動機。條件沒有改變，所以不重新計算命中，存好的結果照原樣保留。
/// 這個情境的儲存時間會更新，已經產生的報告依版本判斷要重新產生。
/// </summary>
public sealed class FilterScenarioRenameHandler : IApplicationActionHandler
{
    private readonly IProjectStore _projectStore;
    private readonly ProjectSession _session;
    private readonly ILogger? _logger;

    internal FilterScenarioRenameHandler(IProjectStore projectStore, ProjectSession session, ILogger? logger = null)
    {
        this._projectStore = projectStore;
        this._session = session;
        this._logger = logger;
    }

    public string Action => FilterScenarioBatchWriter.RenameAction;

    public async Task<object?> HandleAsync(JsonElement payload, CancellationToken cancellationToken)
    {
        var (projectId, repositories) = _session.RequireActive();
        var stores = new FilterScenarioStores(
            repositories.FilterScenarios,
            repositories.FilterFacts,
            repositories.Results,
            repositories.ResultStaleStates,
            repositories.MappingStates,
            repositories.AccountMappings,
            repositories.AuthorizedPreparers,
            repositories.AccountCategories,
            repositories.Calendar,
            repositories.ReportStore);
        var prepared = await FilterScenarioBatchWriter.LoadAsync(_projectStore, projectId, stores, payload, cancellationToken);
        var saved = await stores.Scenarios.ListAsync(projectId, cancellationToken);
        var (position, renamed) = FilterScenarioBatchWriter.PlanRename(prepared, saved, payload, DateTimeOffset.UtcNow);
        var scenarios = saved;
        if (renamed is not null)
        {
            await stores.Scenarios.RenameAsync(projectId, renamed, cancellationToken);
            scenarios = saved.Select(scenario => scenario.ScenarioId == renamed.ScenarioId ? renamed : scenario).ToArray();
        }

        return await FilterScenarioBatchWriter.RespondAfterRenameAsync(stores, prepared, position, scenarios, _logger);
    }
}

/// <summary>
/// filter.scenario.recheck：用目前規則重新檢查全部已儲存情境。能套用的改用目前規則，不能套用的列出原因，有情境不能套用時整批也不會失敗。
/// </summary>
public sealed class FilterScenarioRecheckHandler : IApplicationActionHandler
{
    private readonly IProjectStore _projectStore;
    private readonly ProjectSession _session;
    private readonly ILogger? _logger;

    internal FilterScenarioRecheckHandler(IProjectStore projectStore, ProjectSession session, ILogger? logger = null)
    {
        this._projectStore = projectStore;
        this._session = session;
        this._logger = logger;
    }

    public string Action => FilterScenarioBatchWriter.RecheckAction;

    /// <summary>重新檢查後，案件至少推進到匯出底稿這一步。</summary>
    internal const WorkflowStep AdvancesTo = WorkflowStep.Export;

    public async Task<object?> HandleAsync(JsonElement payload, CancellationToken cancellationToken)
    {
        var (projectId, repositories) = _session.RequireActive();
        var stores = new FilterScenarioStores(
            repositories.FilterScenarios,
            repositories.FilterFacts,
            repositories.Results,
            repositories.ResultStaleStates,
            repositories.MappingStates,
            repositories.AccountMappings,
            repositories.AuthorizedPreparers,
            repositories.AccountCategories,
            repositories.Calendar,
            repositories.ReportStore);
        var prepared = await FilterScenarioBatchWriter.LoadAsync(_projectStore, projectId, stores, payload, cancellationToken);
        var saved = await stores.Scenarios.ListAsync(projectId, cancellationToken);
        // 清單是空的就不寫入。畫面在沒有情境時本來就不會送出。
        return await FilterScenarioBatchWriter.PublishAsync(
            Action, AdvancesTo, _projectStore, stores, prepared, FilterScenarioBatchWriter.PlanRecheck(saved), skipWhenEmpty: true,
            DateTimeOffset.UtcNow, _logger, cancellationToken);
    }
}
