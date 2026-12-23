using System.Text.Json;
using JET.AuditCore;
using JET.Domain;
using Microsoft.Extensions.Logging;

namespace JET.Application;

/// <summary>
/// 存、刪、改名或重新檢查情境時用到的資料庫介面，由 handler 從作用中案件逐一取出後傳入。
/// 報告清單也從這裡標記先前的版本並讀回，讓第六步不必重新開啟案件就看得到。
/// </summary>
internal sealed record FilterScenarioStores(
    IFilterScenarioStore Scenarios,
    IFilterFactsPort Facts,
    IResultStore Results,
    IResultStaleStateStore StaleStates,
    IMappingStateStore MappingStates,
    IAccountMappingStore AccountMappings,
    IAuthorizedPreparerStore AuthorizedPreparers,
    IAccountCategoryStore AccountCategories,
    ICalendarStore Calendar,
    IReportStore ReportStore);

/// <summary>
/// 第五步一次只存、刪或改名一個情境，重新檢查則一次檢查全部已儲存情境。只改名稱與動機時不經過下面的整批寫回，
/// 只更新那一個情境的定義列，存好的結果都不動。
/// 後端是已儲存情境的唯一來源：畫面只送正在處理的那一個，其他情境由這裡從資料庫讀出、照原樣寫回，
/// 不經畫面重組，也不用儲存規則重新檢查。寫回的內容由 <see cref="FilterScenarioRuleUpgrade.PlanWrite"/> 決定：
/// 平常儲存只算這一個情境的結果、移除只刪這一個的結果，其他情境存好的結果不重算。有不合格的情境時只寫定義、
/// 清掉結果，高風險條件彙總、報告與第六步維持鎖住。
/// </summary>
internal static class FilterScenarioBatchWriter
{
    internal const string SaveAction = "filter.scenario.save";
    internal const string RemoveAction = "filter.scenario.remove";
    internal const string RecheckAction = "filter.scenario.recheck";
    internal const string RenameAction = "filter.scenario.rename";

    /// <summary>三個動作共用的前置條件與驗證環境，與 filter.commit 相同。</summary>
    internal sealed record Prepared(
        string ProjectId,
        ProjectDocument Document,
        FilterValidationContext Validation,
        FilterConditionContext Rule,
        GlPopulationScope PopulationScope,
        FilterScenarioMetadataContext Metadata);

    /// <summary>要寫回的整批，以及這次存下的那一個在清單上的位置（儲存才有）或移除的那一個（移除才有）。</summary>
    internal sealed record Change(
        IReadOnlyList<SavedFilterScenario> Batch,
        int? EditedPosition,
        FilterScenarioWriteMode Mode,
        SavedFilterScenario? Removed = null);

    internal static async Task<Prepared> LoadAsync(
        IProjectStore projectStore,
        string projectId,
        FilterScenarioStores stores,
        JsonElement payload,
        CancellationToken cancellationToken)
    {
        // 和 filter.commit 一樣要求驗證結果是目前的。
        await CompletenessEligibilitySupport.RequireCurrentAsync(stores.Results, projectId, cancellationToken);

        var document = await projectStore.FindAsync(projectId, cancellationToken)
            ?? throw new JetActionException(JetErrorCodes.ProjectNotFound, ProjectFolderMessages.ActiveProjectMissing);

        var glMapping = await stores.MappingStates.FindAsync(projectId, DatasetKind.Gl, cancellationToken)
            ?? throw new JetActionException(JetErrorCodes.GlMappingNotConfirmed, MappingMessages.GlNotConfirmed);

        if (payload.ValueKind != JsonValueKind.Object)
        {
            throw new JetActionException(JetErrorCodes.InvalidPayload, FilterScenarioRuleMessages.ContentMissing);
        }

        var populationScope = FilterPopulationScopeParser.ReadPayload(payload);
        var accountMappingState = await stores.AccountMappings.FindStateAsync(projectId, cancellationToken);
        var hasAuthorizedPreparers = await stores.AuthorizedPreparers.CountAsync(projectId, cancellationToken) > 0;
        var calendarLists = await FilterCalendarLists.ReadAsync(stores.Calendar, projectId, cancellationToken);
        var categorySnapshot = await stores.AccountCategories.ReadAsync(projectId, cancellationToken);

        var validation = FilterValidationContextFactory.Create(
            document,
            glMapping,
            accountMappingState,
            hasAuthorizedPreparers,
            populationScope,
            categorySnapshot,
            calendarLists);
        var rule = new FilterConditionContext(
            document.MoneyScale,
            document.LastAccountingPeriodDate,
            document.PeriodStart,
            document.PeriodEnd,
            document.NonWorkingDays,
            populationScope)
        {
            RdeFields = glMapping.GlOptions?.RdeFields ?? [],
            DateParseOptions = document.DateParseOptions,
            ZerosThreshold = TrailingZeroThreshold.FromCommittedGl(glMapping, document.MoneyScale)
        };
        return new Prepared(projectId, document, validation, rule, populationScope,
            FilterScenarioMetadataContext.Create(document, glMapping, categorySnapshot));
    }

    /// <summary>
    /// 儲存一個情境。<c>position</c> 為 null 表示新增情境或「另存為新情境」，加在清單最後。有值時取代清單上那一個，
    /// 而且 <c>expectedName</c> 必須是資料庫那一筆的名稱，否則不寫入。只用儲存規則檢查這一個。
    /// </summary>
    internal static Change PlanSave(
        Prepared prepared,
        IReadOnlyList<SavedFilterScenario> saved,
        JsonElement payload,
        DateTimeOffset nowUtc)
    {
        if (!payload.TryGetProperty("scenario", out var scenarioElement))
        {
            throw new JetActionException(JetErrorCodes.InvalidPayload, FilterScenarioRuleMessages.ContentMissing);
        }

        var position = ReadPosition(payload, required: false);
        int target;
        if (position is null)
        {
            if (saved.Count >= FilterScenarioLimits.MaxSavedScenarios)
            {
                throw new JetActionException(
                    JetErrorCodes.ScenarioLimitReached,
                    FilterScenarioLimits.MaxSavedScenariosMessage);
            }

            target = saved.Count + 1;
        }
        else
        {
            RequireShownScenario(saved, position.Value, ReadExpectedName(payload));
            target = position.Value;
        }

        CanonicalFilterDocument canonical;
        try
        {
            canonical = FilterScenarioPayloadParser.ParseDocument(
                scenarioElement,
                prepared.Document.MoneyScale,
                target);
        }
        catch (JetActionException exception) when (exception.Code == JetErrorCodes.InvalidScenario)
        {
            // 形狀錯誤（例如條件類型或比較方式已停用）也標上是這個情境，畫面才知道錯誤屬於目前草稿。
            throw FilterScenarioErrorDetails.ForScenario(exception, target, ShownName(scenarioElement));
        }

        // 名稱或動機留白時依條件補上自動文字。撞名時和第五步畫面一樣附上數字，編輯中的情境不和自己比。
        var (persistName, persistRationale) = FilterScenarioAutomaticMetadata.Resolve(
            scenarioElement,
            canonical.Spec,
            prepared.Metadata,
            saved.Where((_, index) => index != target - 1).Select(other => other.Name));
        canonical = canonical with { Spec = canonical.Spec with { Name = persistName, Rationale = persistRationale } };
        var errors = FilterScenarioValidator.Validate(canonical.Spec, prepared.Validation, forSave: true);
        if (errors.Count > 0)
        {
            throw FilterScenarioErrorDetails.InvalidScenario(errors, target, persistName);
        }

        if (saved.Where((_, index) => index != target - 1)
            .Any(other => string.Equals(other.Name, persistName, StringComparison.Ordinal)))
        {
            throw DuplicateName(persistName);
        }

        using var raw = JsonDocument.Parse(canonical.RawJson);
        var row = new SavedFilterScenario(
            target,
            persistName,
            persistRationale,
            // 驗證通過後才整理：這個情境的條件只保留各類型用得到的屬性。
            RuleLogicVersions.StampSavedFilterDefinition(raw.RootElement),
            nowUtc)
        {
            // 修改沿用原本的情境編號。新增時取目前最大的編號加一，所以不會和還在的情境重複。
            ScenarioId = target <= saved.Count
                ? saved[target - 1].ScenarioId
                : saved.Count == 0 ? 1 : saved.Max(other => other.ScenarioId) + 1
        };
        var batch = saved.ToList();
        if (target <= batch.Count)
        {
            batch[target - 1] = row;
        }
        else
        {
            batch.Add(row);
        }

        return new Change(batch, target, FilterScenarioWriteMode.KeepOthersVerbatim);
    }

    /// <summary>移除清單上的一個情境。其他情境不重新檢查、不改內容。</summary>
    internal static Change PlanRemove(IReadOnlyList<SavedFilterScenario> saved, JsonElement payload)
    {
        var position = ReadPosition(payload, required: true)!.Value;
        RequireShownScenario(saved, position, ReadExpectedName(payload));
        var batch = saved.Where((_, index) => index != position - 1).ToArray();
        return new Change(batch, null, FilterScenarioWriteMode.KeepOthersVerbatim, saved[position - 1]);
    }

    /// <summary>重新檢查：能套用目前規則的情境改用目前規則，不能套用的照原樣保留並列出原因。</summary>
    internal static Change PlanRecheck(IReadOnlyList<SavedFilterScenario> saved) =>
        new(saved, null, FilterScenarioWriteMode.UpgradeApplicable);

    /// <summary>
    /// 寫回並組成回應。儲存或移除時，其他情境都合格、已是目前規則而且存好的結果沒有過期，就只寫這一個：
    /// 儲存只算這一個情境的結果，移除只刪這一個的定義與結果，其他情境不重新檢查版本也不重算。
    /// 否則照整批處理：全部合格時由 <see cref="IFilterFactsPort"/> 一次寫入定義與命中，篩選結果的過期旗標也清掉，並把案件至少推進到 <paramref name="advancesTo"/> 這一步。
    /// 有不合格的情境時只寫定義，同一筆交易清掉命中並標成失效，結果維持鎖住。
    /// 清單是空的而且不必寫入（重新檢查時沒有情境）就直接回應。
    /// </summary>
    internal static async Task<object> PublishAsync(
        string action,
        WorkflowStep advancesTo,
        IProjectStore projectStore,
        FilterScenarioStores stores,
        Prepared prepared,
        Change change,
        bool skipWhenEmpty,
        DateTimeOffset nowUtc,
        ILogger? logger,
        CancellationToken cancellationToken)
    {
        var resultsCurrent = !(await stores.StaleStates.ReadAsync(prepared.ProjectId, cancellationToken)).Filter;
        var write = FilterScenarioRuleUpgrade.PlanWrite(
            change.Batch,
            change.EditedPosition,
            change.Mode,
            prepared.Validation,
            prepared.Document.MoneyScale,
            nowUtc,
            othersResultsCurrent: resultsCurrent);
        FilterScenarioDiagnostics.LogProblems(logger, action, write.Problems);

        if (!(skipWhenEmpty && write.Rows.Count == 0))
        {
            if (write.KeepsOtherResults)
            {
                if (change.EditedPosition is int edited)
                {
                    var row = write.Rows[edited - 1];
                    using var definition = JsonDocument.Parse(row.DefinitionJson);
                    var document = FilterScenarioPayloadParser.ParseDocument(
                        definition.RootElement,
                        prepared.Document.MoneyScale,
                        row.Position);
                    var plan = JetAuditProgram.PlanOneScenario(
                        new FilterRequest(action, prepared.ProjectId, [document], prepared.Rule, prepared.Validation),
                        row);
                    JetAuditProgram.Finalize(plan, await stores.Facts.ExecuteAsync(plan, cancellationToken));
                }
                else if (change.Removed is not null)
                {
                    await stores.Scenarios.RemoveAsync(prepared.ProjectId, change.Removed, cancellationToken);
                }

                if (write.Rows.Count > 0)
                {
                    await MappingCommitShared.AdvanceStepAsync(
                        projectStore,
                        prepared.Document,
                        advancesTo,
                        CancellationToken.None,
                        logger);
                }
            }
            else if (write.AllValid)
            {
                var documents = write.Rows.Select(row =>
                {
                    using var definition = JsonDocument.Parse(row.DefinitionJson);
                    return FilterScenarioPayloadParser.ParseDocument(
                        definition.RootElement,
                        prepared.Document.MoneyScale,
                        row.Position);
                }).ToArray();
                var plan = JetAuditProgram.Plan(
                    new FilterRequest(action, prepared.ProjectId, documents, prepared.Rule, prepared.Validation),
                    write.Rows);
                var facts = await stores.Facts.ExecuteAsync(plan, cancellationToken);
                var result = JetAuditProgram.Finalize(plan, facts);
                if (result.MaterializedScenarioCount > 0)
                {
                    await MappingCommitShared.AdvanceStepAsync(
                        projectStore,
                        prepared.Document,
                        advancesTo,
                        CancellationToken.None,
                        logger);
                }
            }
            else
            {
                await stores.Scenarios.ReplaceAllAsync(prepared.ProjectId, write.Rows, cancellationToken);
            }
        }

        var (current, reports, reportWarning) = await ReadStateAfterWriteAsync(prepared, stores, !write.AllValid, logger);
        return Response(change.EditedPosition, write.Rows, current?.FilterRevision, write.Problems, write.UpgradedOthers,
            current?.StaleState, reports, reportWarning);
    }

    /// <summary>
    /// 只改清單上一個情境的名稱與篩選動機。條件、篩選範圍與規則版本照原樣寫回，所以不重算命中。
    /// 名稱或動機留白時和儲存一樣依條件補上，撞名與名稱長度也用儲存的規則檢查。
    /// 名稱與動機都和原本相同時回 null，不寫入，儲存時間也不變。
    /// </summary>
    internal static (int Position, SavedFilterScenario? Renamed) PlanRename(
        Prepared prepared,
        IReadOnlyList<SavedFilterScenario> saved,
        JsonElement payload,
        DateTimeOffset nowUtc)
    {
        var position = ReadPosition(payload, required: true)!.Value;
        RequireShownScenario(saved, position, ReadExpectedName(payload));
        var current = saved[position - 1];
        var typedName = ReadText(payload, "name").Trim();
        var typedRationale = ReadText(payload, "rationale").Trim();

        JsonDocument definition;
        try
        {
            definition = JetJsonStorage.Parse(current.DefinitionJson);
        }
        catch (JsonException)
        {
            throw FilterScenarioCorruption.Exception(null, "definition_parse_failed");
        }

        using (definition)
        {
            var root = definition.RootElement;
            if (!FilterScenarioPayloadParser.HasReadableStructure(root))
            {
                throw FilterScenarioCorruption.Exception(null, "definition_structure_invalid");
            }

            var others = saved.Where((_, index) => index != position - 1).Select(other => other.Name).ToArray();
            var (persistName, persistRationale) = FilterScenarioAutomaticMetadata.Resolve(
                root,
                new FilterScenarioSpec(typedName, typedRationale, []),
                prepared.Metadata,
                others);
            if (persistName.Length > FilterScenarioLimits.MaxNameLength)
            {
                throw new JetActionException(JetErrorCodes.InvalidScenario, FilterScenarioLimits.NameTooLongMessage);
            }

            if (others.Any(other => string.Equals(other, persistName, StringComparison.Ordinal)))
            {
                throw DuplicateName(persistName);
            }

            var nameChanged = !string.Equals(persistName, current.Name, StringComparison.Ordinal);
            var rationaleChanged = !string.Equals(persistRationale, current.Rationale, StringComparison.Ordinal);
            if (!nameChanged && !rationaleChanged)
            {
                return (position, null);
            }

            // 留白時補上的文字標成自動產生，自己打的標成使用者寫的，沒有改的那一項維持原本的標記。
            var definitionJson = RewriteMetadata(
                root,
                persistName,
                persistRationale,
                nameChanged ? typedName.Length == 0 : null,
                rationaleChanged ? typedRationale.Length == 0 : null);
            return (position, current with
            {
                Name = persistName,
                Rationale = persistRationale,
                DefinitionJson = definitionJson,
                SavedUtc = nowUtc
            });
        }
    }

    /// <summary>
    /// 只改名稱與動機時的回應，形狀和儲存情境相同。命中沒有重算，所以結果狀態照資料庫讀回。
    /// 有情境要修改時和開啟案件一樣不給版本，篩選結果視為過期。
    /// </summary>
    internal static async Task<object> RespondAfterRenameAsync(
        FilterScenarioStores stores,
        Prepared prepared,
        int position,
        IReadOnlyList<SavedFilterScenario> scenarios,
        ILogger? logger)
    {
        var problems = FilterScenarioRuleUpgrade.ReviewProblems(scenarios, prepared.Validation, prepared.Document.MoneyScale);
        FilterScenarioDiagnostics.LogProblems(logger, RenameAction, problems);
        var (current, reports, reportWarning) = await ReadStateAfterWriteAsync(prepared, stores, problems.Count > 0, logger);
        return Response(position, scenarios, current?.FilterRevision, problems, 0,
            current?.StaleState, reports, reportWarning);
    }

    /// <summary>
    /// 寫入已經提交，之後即使請求被取消，也照樣讀回寫入後的狀態放進回應，所以這裡不帶呼叫端的取消。
    /// 有沒有情境要修改，和開啟案件一樣交給結果狀態的判斷，有的話不給版本，篩選結果視為過期。
    /// 報告清單依這份狀態標出先前的版本後讀回，讀不回時回 null 並附提醒，已提交的變更不會因此報成失敗。
    /// </summary>
    private static async Task<(WorkflowResultStateSupport.CurrentSnapshot? Current, object[]? Reports, string? ReportWarning)> ReadStateAfterWriteAsync(
        Prepared prepared,
        FilterScenarioStores stores,
        bool needsEdit,
        ILogger? logger)
    {
        WorkflowResultStateSupport.CurrentSnapshot current;
        try
        {
            current = await WorkflowResultStateSupport.ReadCurrentAsync(
                prepared.ProjectId,
                stores.Results,
                stores.StaleStates,
                stores.Scenarios,
                scenariosNeedEdit: needsEdit,
                CancellationToken.None);
        }
        catch (Exception error)
        {
            if (logger is not null)
                WorkflowResultStateSupport.StateReadFailed(logger, "result_state", error.GetType().Name);
            return (null, null, WorkflowResultStateSupport.MutationStateWarning);
        }

        var catalog = await ReportExportSupport.ReadReportCatalogAfterPublicationAsync(
            stores.ReportStore, prepared.ProjectId,
            refreshSources: token => WorkflowResultStateSupport.MarkReportsAsync(prepared.ProjectId, stores.ReportStore, current, token),
            unavailableMessage: WorkflowResultStateSupport.MutationCatalogWarning);
        return (current, catalog.Reports, catalog.Warning);
    }

    private static object Response(
        int? position,
        IReadOnlyList<SavedFilterScenario> rows,
        CurrentFilterRevision? revision,
        IReadOnlyList<FilterScenarioUpgradeProblem> problems,
        int recalculatedCount,
        AuditResultStaleState? staleState,
        object[]? reports,
        string? reportWarning) => new
        {
            ok = true,
            position,
            savedCount = rows.Count,
            scenarios = rows.Select(FilterScenarioSummaryRenderer.Render).ToArray(),
            resultRef = revision is null ? null : new
            {
                revision = revision.Revision,
                generatedUtc = revision.GeneratedUtc,
                logicVersion = RuleLogicVersions.Filter,
                populationScope = GlPopulationScopeValues.ToValue(revision.PopulationScope)
            },
            filterScenarioCheck = new
            {
                status = problems.Count == 0 ? "current" : "needsEdit",
                recalculatedCount,
                problems = problems.Select(problem => new
                {
                    position = problem.Position,
                    name = problem.Name,
                    messages = problem.Messages
                }).ToArray()
            },
            staleState = staleState is null ? null : new
            {
                validation = staleState.Validation,
                prescreen = staleState.Prescreen,
                filter = staleState.Filter
            },
            reports,
            reportWarning
        };

    /// <summary>把定義裡的名稱、動機與自動產生的標記換成新的值，其他屬性照原樣保留。標記傳 null 表示不改。</summary>
    private static string RewriteMetadata(
        JsonElement root,
        string name,
        string rationale,
        bool? nameIsAutomatic,
        bool? rationaleIsAutomatic)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            var wroteName = false;
            var wroteRationale = false;
            foreach (var property in root.EnumerateObject())
            {
                if (property.NameEquals("name"))
                {
                    writer.WriteString("name", name);
                    wroteName = true;
                }
                else if (property.NameEquals("rationale"))
                {
                    writer.WriteString("rationale", rationale);
                    wroteRationale = true;
                }
                else if (property.NameEquals("editorOrigins") && property.Value.ValueKind == JsonValueKind.Object)
                {
                    writer.WritePropertyName("editorOrigins");
                    WriteOrigins(writer, property.Value, nameIsAutomatic, rationaleIsAutomatic);
                }
                else
                {
                    property.WriteTo(writer);
                }
            }

            if (!wroteName) writer.WriteString("name", name);
            if (!wroteRationale) writer.WriteString("rationale", rationale);
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteOrigins(Utf8JsonWriter writer, JsonElement origins, bool? nameIsAutomatic, bool? rationaleIsAutomatic)
    {
        writer.WriteStartObject();
        foreach (var property in origins.EnumerateObject())
        {
            if (nameIsAutomatic is not null && property.NameEquals("nameIsAutomatic")
                || rationaleIsAutomatic is not null && property.NameEquals("rationaleIsAutomatic"))
            {
                continue;
            }

            property.WriteTo(writer);
        }

        if (nameIsAutomatic is bool name) writer.WriteBoolean("nameIsAutomatic", name);
        if (rationaleIsAutomatic is bool rationale) writer.WriteBoolean("rationaleIsAutomatic", rationale);
        writer.WriteEndObject();
    }

    private static JetActionException DuplicateName(string name) =>
        new(JetErrorCodes.InvalidScenario, $"情境名稱重複：「{name}」。");

    /// <summary>名稱與動機必須是文字，可以是空字串。不是文字時當成畫面送錯資料。</summary>
    private static string ReadText(JsonElement payload, string name) =>
        payload.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()!
            : throw new JetActionException(JetErrorCodes.InvalidPayload, FilterScenarioRuleMessages.ContentMissing);

    /// <summary>位置是畫面清單上的第幾個（從 1 起算）。省略或 null 只在 <paramref name="required"/> 為 false 時允許。</summary>
    private static int? ReadPosition(JsonElement payload, bool required)
    {
        if (!payload.TryGetProperty("position", out var property)
            || property.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return required
                ? throw new JetActionException(JetErrorCodes.InvalidPayload, FilterScenarioRuleMessages.ContentMissing)
                : null;
        }

        if (property.ValueKind != JsonValueKind.Number || !property.TryGetInt32(out var position) || position < 1)
        {
            throw new JetActionException(JetErrorCodes.InvalidPayload, FilterScenarioRuleMessages.ContentMissing);
        }

        return position;
    }

    /// <summary>畫面上這個情境目前的名稱。比對時不修剪空白，必須與資料庫那一筆完全相同。</summary>
    private static string ReadExpectedName(JsonElement payload) =>
        payload.TryGetProperty("expectedName", out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()!
            : throw new JetActionException(JetErrorCodes.InvalidPayload, FilterScenarioRuleMessages.ContentMissing);

    private static void RequireShownScenario(IReadOnlyList<SavedFilterScenario> saved, int position, string expectedName)
    {
        if (position > saved.Count
            || !string.Equals(saved[position - 1].Name, expectedName, StringComparison.Ordinal))
        {
            throw new JetActionException(JetErrorCodes.StaleResult, FilterScenarioRuleMessages.ScenarioListOutOfDate);
        }
    }

    private static string? ShownName(JsonElement scenario) =>
        scenario.ValueKind == JsonValueKind.Object
        && scenario.TryGetProperty("name", out var name)
        && name.ValueKind == JsonValueKind.String
        && !string.IsNullOrWhiteSpace(name.GetString())
            ? name.GetString()!.Trim()
            : null;
}
