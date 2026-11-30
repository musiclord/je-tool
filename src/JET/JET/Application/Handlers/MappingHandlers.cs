using System.Globalization;
using System.Text.Json;
using JET.AuditCore;
using JET.Domain;
using Microsoft.Extensions.Logging;

namespace JET.Application;

/// <summary>
/// mapping.restoreDraft：從檔案讀回 GL 與 TB 的欄位配對草稿，也就是第三步的「由底稿匯入欄位」。
/// 這個動作只讀檔案，不會儲存配對、不會把資料轉進正式資料表，也不會推進流程。
/// 檔案有 JET 記下的隱藏配對紀錄時照那一份帶入。沒有隱藏紀錄時，從「自動化工具-檔案欄位資訊」看得見的對照表推得草稿，
/// 所以舊版產生的底稿也能帶入。
/// 檔案裡選的來源欄在目前資料找不到時，對得上的欄位照樣帶入，找不到的欄位連同綁在它上面的設定一起拿掉，
/// 列在 unmatchedFields 請使用者重選。沒有匯入 TB、檔案匯出時 TB 還沒確認配對，或推得的 TB 段既沒有配對也沒有要重選的項目時，
/// 只帶入 GL，tb 回 null。
/// 隱藏紀錄本身缺少必要欄位，或用了不支援的金額計算方式時，整份拒絕帶入。從對照表推得的草稿缺少欄位時，照樣帶入其他欄位。
/// </summary>
public sealed class MappingRestoreDraftHandler(
    IMappingMetadataReader metadataReader,
    MappingRestoreDraftAuthorizationStore restoreAuthorizations,
    ProjectSession session) : IApplicationActionHandler
{
    private const string NextStep = "無法帶入。請直接在下方選擇欄位。";

    public string Action => "mapping.restoreDraft";

    public async Task<object?> HandleAsync(JsonElement payload, CancellationToken cancellationToken)
    {
        var (projectId, repositories) = session.RequireActive();
        var filePath = PayloadReader.GetRequiredString(payload, "filePath");
        var source = await metadataReader.ReadAsync(filePath, cancellationToken);

        var glBatch = await repositories.Imports.GetLatestBatchAsync(
            projectId, DatasetKind.Gl, cancellationToken)
            ?? throw new JetActionException(
                JetErrorCodes.NoImportBatch,
                "還沒有匯入 GL，無法帶入欄位配對。請先匯入 GL。");
        var unmatched = new List<UnmatchedMappingField>();
        MappingDraftMetadata metadata;
        ImportBatchInfo? tbBatch;
        if (source.Recorded is { } recorded)
        {
            metadata = recorded;
            // 沒有匯入 TB，或檔案匯出時 TB 還沒確認配對，都只帶入 GL。
            tbBatch = metadata.Tb is null
                ? null
                : await repositories.Imports.GetLatestBatchAsync(projectId, DatasetKind.Tb, cancellationToken);
        }
        else
        {
            // 沒有隱藏紀錄時，從看得見的對照表推得草稿。沒有匯入 TB 時不推 TB 的配對。
            tbBatch = await repositories.Imports.GetLatestBatchAsync(projectId, DatasetKind.Tb, cancellationToken);
            var inferred = FieldInfoSheetMapping.Infer(
                source.FieldInfoSheet!,
                glBatch.Columns,
                tbBatch?.Columns,
                static () => "rde." + Guid.NewGuid().ToString("N"));
            metadata = inferred.Draft;
            unmatched.AddRange(inferred.Unmatched);
            // 帶入時 GL 草稿會整份換掉，所以 GL 的對照表推不出任何欄位時整份不帶入，使用者已選的欄位保持不變。
            // 對照表只有讀不懂的列時也一樣。這時也不看 TB 段，和讀檔時找不到 GL 的對照表相同。
            if (metadata.Gl.Mapping.Count == 0 && metadata.Gl.RdeFields.Count == 0)
            {
                throw new JetActionException(
                    JetErrorCodes.MappingMetadataMissing,
                    "這份檔案裡 GL 的欄位對照表沒有可帶入的欄位，" + NextStep);
            }
        }

        var tbMetadata = tbBatch is null ? null : metadata.Tb;

        var tbMode = default(TbChangeMode);
        if (!GlAmountModeNames.TryParse(metadata.Gl.AmountMode, out var glMode)
            || (tbMetadata is not null && !TbChangeModeNames.TryParse(tbMetadata.ChangeMode, out tbMode)))
        {
            throw new JetActionException(
                JetErrorCodes.MappingMetadataInvalid,
                "檔案裡的欄位配對使用了目前版本不支援的金額計算方式，" + NextStep);
        }

        if (source.Recorded is not null)
        {
            RejectIncompleteRecordedMapping(metadata.Gl.Mapping, glMode, glBatch, tbMetadata, tbMode, tbBatch);
        }

        var glMapping = KeepMatchedColumns(
            metadata.Gl.Mapping, glBatch.Columns, "gl", JetFieldCatalog.GlMappingSlots, unmatched);
        var draftOptions = FitOptions(metadata.Gl.ToOptions(), glMapping, glBatch.Columns, unmatched);
        var tbMapping = tbBatch is null || tbMetadata is null
            ? null
            : KeepMatchedColumns(tbMetadata.Mapping, tbBatch.Columns, "tb", JetFieldCatalog.TbMappingSlots, unmatched);

        GlMappingOptions glOptions;
        try
        {
            glOptions = GlMappingOptionsRules.NormalizeAndValidate(
                glMapping,
                glBatch.Columns,
                draftOptions);
        }
        catch (ArgumentException exception)
        {
            throw new JetActionException(
                JetErrorCodes.MappingMetadataInvalid,
                "檔案裡的欄位配對進階設定與目前匯入的資料不一致，" + NextStep,
                innerException: exception);
        }

        // 攸關資料元素欄位的 fieldId 由後端產生。要把既有的 fieldId 帶回一份已經失效的配對，只能經過 mapping.restoreDraft。
        // 這裡依目前案件與目前的 GL 匯入批次，記下可以沿用的完整欄位定義；呼叫端不能自己編 fieldId。
        restoreAuthorizations.Authorize(projectId, glBatch.BatchId, glOptions.RdeFields);

        return new
        {
            formatVersion = MappingMetadataFormat.CurrentVersion,
            gl = new
            {
                mapping = glMapping,
                amountMode = metadata.Gl.AmountMode,
                approvalDateMode = glOptions.ApprovalDateMode,
                postingStatusPolicy = glOptions.PostingStatusPolicy,
                manualAutoPolicy = glOptions.ManualAutoPolicy,
                rdeFields = glOptions.RdeFields,
                fillDownFields = glOptions.FillDownFields
            },
            tb = tbMapping is null || tbMetadata is null ? null : new { mapping = tbMapping, changeMode = tbMetadata.ChangeMode },
            unmatchedFields = UnmatchedFields(unmatched)
        };
    }

    /// <summary>
    /// 隱藏紀錄是使用者確認過的配對，所以紀錄本身缺少必要欄位或沒有借貸代碼時，整份拒絕帶入。
    /// 必要欄位只看紀錄本身有沒有選。紀錄選了、但在目前資料找不到的欄位屬於要請使用者重選的欄位，這裡先放行，之後再列進 unmatched。
    /// </summary>
    private static void RejectIncompleteRecordedMapping(
        IReadOnlyDictionary<string, string> glMapping,
        GlAmountMode glMode,
        ImportBatchInfo glBatch,
        TbMappingDraftMetadata? tbMetadata,
        TbChangeMode tbMode,
        ImportBatchInfo? tbBatch)
    {
        var glValidation = MappingValidator.ValidateGl(
            new GlMappingSpec(glMapping, glMode), glBatch.Columns.ToList());
        var tbValidation = tbBatch is null || tbMetadata is null
            ? null
            : MappingValidator.ValidateTb(new TbMappingSpec(tbMetadata.Mapping, tbMode), tbBatch.Columns.ToList());

        var missing = glValidation.MissingRequiredKeys
            .Select(key => "GL " + JetFieldCatalog.MappingSlotLabel(JetFieldCatalog.GlMappingSlots, key))
            .Concat((tbValidation?.MissingRequiredKeys ?? [])
                .Select(key => "TB " + JetFieldCatalog.MappingSlotLabel(JetFieldCatalog.TbMappingSlots, key)))
            .ToArray();
        if (missing.Length == 0)
        {
            return;
        }

        if (glValidation.MissingRequiredKeys.Any(key => key is "drCrDebitCode" or "drCrCreditCode"))
        {
            throw new JetActionException(
                JetErrorCodes.MappingMetadataInvalid,
                "檔案裡的欄位配對沒有借貸代碼，" + NextStep);
        }

        throw new JetActionException(
            JetErrorCodes.MappingMetadataInvalid,
            $"檔案裡的欄位配對缺少必要欄位：{string.Join("、", missing)}，" + NextStep);
    }

    /// <summary>回應的 unmatchedFields：同一個 dataset 與 key 只列一次，GL 在前、TB 在後，各自保持加入的順序。</summary>
    private static object[] UnmatchedFields(IEnumerable<UnmatchedMappingField> unmatched)
    {
        var seen = new HashSet<(string Dataset, string Key)>();
        return unmatched
            .Where(field => seen.Add((field.Dataset, field.Key)))
            .OrderBy(static field => field.Dataset == "gl" ? 0 : 1)
            .Select(static field => (object)new
            {
                dataset = field.Dataset,
                key = field.Key,
                label = field.Label,
                sourceColumn = field.SourceColumn
            })
            .ToArray();
    }

    /// <summary>
    /// 只保留來源欄在目前資料找得到的配對。借方與貸方代碼是字面值，照原樣帶入。
    /// 找不到的欄位寫進 unmatched，內容是 dataset、配對位置的鍵與名稱，以及檔案裡選的來源欄。
    /// </summary>
    private static Dictionary<string, string> KeepMatchedColumns(
        IReadOnlyDictionary<string, string> mapping,
        IReadOnlyList<string> columns,
        string dataset,
        IReadOnlyList<JetMappingSlot> slots,
        List<UnmatchedMappingField> unmatched)
    {
        var available = columns.ToHashSet(StringComparer.Ordinal);
        var kept = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var slot in slots)
        {
            if (!mapping.TryGetValue(slot.Key, out var column) || string.IsNullOrWhiteSpace(column))
            {
                continue;
            }

            if (slot.IsLiteral || available.Contains(column))
            {
                kept[slot.Key] = column;
            }
            else
            {
                unmatched.Add(new UnmatchedMappingField(dataset, slot.Key, slot.Label, column));
            }
        }

        return kept;
    }

    /// <summary>
    /// 拿掉綁在找不到的來源欄上的設定：核准日的來源欄不見時改成沒有核准日，過帳狀態的來源欄不見時不帶過帳政策，
    /// 往下填補只留還有來源欄的欄位。攸關資料元素的來源欄不見時，把這個欄位寫進 unmatched。
    /// </summary>
    private static GlMappingOptions FitOptions(
        GlMappingOptions options,
        IReadOnlyDictionary<string, string> mapping,
        IReadOnlyList<string> columns,
        List<UnmatchedMappingField> unmatched)
    {
        var available = columns.ToHashSet(StringComparer.Ordinal);
        var rdeFields = new List<GlRdeFieldMetadata>(options.RdeFields.Count);
        foreach (var field in options.RdeFields)
        {
            if (available.Contains(field.SourceColumn))
            {
                rdeFields.Add(field);
            }
            else
            {
                unmatched.Add(new UnmatchedMappingField("gl", field.FieldId, field.Label, field.SourceColumn));
            }
        }

        var approvalDateMode = options.ApprovalDateMode == ApprovalDateModeNames.Mapped
                               && !mapping.ContainsKey(JetFieldCatalog.GlApprovalDate)
            ? ApprovalDateModeNames.Unmapped
            : options.ApprovalDateMode;
        return options with
        {
            ApprovalDateMode = approvalDateMode,
            PostingStatusPolicy = mapping.ContainsKey(JetFieldCatalog.GlPostingStatus) ? options.PostingStatusPolicy : null,
            RdeFields = rdeFields,
            FillDownFields = options.FillDownFields.Where(mapping.ContainsKey).ToArray()
        };
    }
}

public sealed class MappingCommitGlHandler : IApplicationActionHandler
{
    private readonly MappingRestoreDraftAuthorizationStore _restoreAuthorizations;
    private readonly IProjectStore _projectStore;
    private readonly ProjectSession _session;
    private readonly IJetEventPublisher _eventPublisher;
    private readonly ILogger? _logger;

    internal MappingCommitGlHandler(
        MappingRestoreDraftAuthorizationStore restoreAuthorizations,
        IProjectStore projectStore,
        ProjectSession session,
        IJetEventPublisher eventPublisher, ILogger? logger = null)
    {
        this._restoreAuthorizations = restoreAuthorizations;
        this._projectStore = projectStore;
        this._session = session;
        this._eventPublisher = eventPublisher;
        this._logger = logger;
    }

    public string Action => "mapping.commit.gl";

    /// <summary>配對確認後，案件至少推進到資料驗證與測試這一步。</summary>
    internal const WorkflowStep AdvancesTo = WorkflowStep.Validate;

    public async Task<object?> HandleAsync(JsonElement payload, CancellationToken cancellationToken)
    {
        var (projectId, repositories) = _session.RequireActive();

        var mapping = PayloadReader.GetStringMap(payload, "mapping");
        var amountModeName = PayloadReader.GetRequiredString(payload, "amountMode");
        var amountMode = JetAuditProgram.ParseGlAmountMode(amountModeName);
        var postingStatusPolicy = MappingCommitGlPayloadReader.ReadPostingStatusPolicy(payload);

        SupportOperationStage.Enter("state_read");
        var batch = await repositories.Imports.GetLatestBatchAsync(projectId, DatasetKind.Gl, cancellationToken)
            ?? throw new JetActionException(
                JetErrorCodes.NoImportBatch,
                "尚未匯入 PBC-GL，請先在第二步匯入總帳。");
        var existingMapping = await repositories.MappingStates.FindAsync(
            projectId,
            DatasetKind.Gl,
            cancellationToken);
        // 已有確認的配對就要記重新配對；沒有時讀紀錄表判斷，本機案件讀不到時是 null（無法判斷）。
        var recordsRecommit = existingMapping is not null
            ? true
            : await repositories.ProjectOperationLog.TryRequiresMappingRecommitAuditAsync(projectId, "gl", cancellationToken);
        // 重新匯入會刪掉已確認的配對，但畫面的草稿仍帶著上次確認時發出的攸關資料元素欄位身分。
        // 還沒重新確認時沿用那一份，草稿才送得出去。已儲存情境會隨重新匯入一併清除。
        var reusableMapping = existingMapping
            ?? await repositories.MappingStates.FindPreviousAsync(projectId, DatasetKind.Gl, cancellationToken);
        var existingRdeIds = reusableMapping?.GlOptions?.RdeFields
            .Select(static field => field.FieldId)
            .ToHashSet(StringComparer.Ordinal)
            ?? [];
        var permittedRdeIds = existingRdeIds.ToHashSet(StringComparer.Ordinal);
        permittedRdeIds.UnionWith(
            _restoreAuthorizations.GetAuthorizedFieldIds(projectId, batch.BatchId));
        var projectionOptions = MappingCommitGlPayloadReader.ReadProjectionOptions(
            payload,
            mapping,
            postingStatusPolicy,
            permittedRdeIds);
        SupportOperationStage.Enter("metadata_read");
        var document = await _projectStore.FindAsync(projectId, cancellationToken)
            ?? throw new JetActionException(JetErrorCodes.ProjectNotFound, ProjectFolderMessages.ActiveProjectMissing);

        SupportOperationStage.Enter("plan");
        var plan = JetAuditProgram.Plan(
            new GlMappingRequest(
                projectId,
                batch.BatchId,
                mapping,
                amountMode,
                batch.Columns,
                document.MoneyScale,
                document.DateParseOptions,
                DateOnly.ParseExact(document.PeriodStart, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                DateOnly.ParseExact(document.PeriodEnd, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                postingStatusPolicy,
                DateTimeOffset.UtcNow)
            {
                ProjectionOptions = projectionOptions
            });
        _restoreAuthorizations.EnsureMatches(
            projectId,
            batch.BatchId,
            payload,
            plan.Spec.Options.RdeFields,
            existingRdeIds);

        SupportOperationStage.Enter("projection");
        var projection = await Task.Run(
            () => repositories.MappingFacts.ExecuteAsync(
                plan,
                cancellationToken,
                progress => _eventPublisher.Publish("mapping.progress", new
                {
                    kind = "gl",
                    rowsProcessed = progress.RowsProcessed,
                    totalRows = batch.RowCount
                })),
            cancellationToken);

        var result = JetAuditProgram.Finalize(plan, projection);
        _restoreAuthorizations.Clear(projectId, batch.BatchId);

        SupportOperationStage.Enter("after_commit");
        await MappingCommitShared.AdvanceStepAsync(
            _projectStore,
            document,
            AdvancesTo,
            CancellationToken.None, _logger);

        var operationLogWarning = await CommittedOperationLog.AppendMappingRecommitAsync(
            repositories.ProjectOperationLog, projectId, recordsRecommit, "gl", result.Projection.ProjectedRowCount, _logger);

        var mutationState = await WorkflowResultStateSupport.AfterMutationAsync(projectId, repositories.Results, repositories.ResultStaleStates,
            repositories.FilterScenarios, repositories.ReportStore, plan.Effects, _logger);
        // 不會擋住確認的提醒，例如必填欄整欄空白、可能配錯欄。前端在確認成功後一併顯示，大多數時候是空陣列。
        var warnings = CommittedOperationLog.WithWarning(result.Projection.Warnings, operationLogWarning);
        // 第五步依這份清單停用用到未配對欄位的入口；和驗證器、第四步讀同一份欄位目錄的答案。
        var availableGlFields = JetFieldCatalog.AvailableGlFields(result.Spec.Mapping, result.Spec.Options);
        // GL 中每一筆都有值的欄位；第五步不替它們提供「空白」的比較方式。
        var neverBlankGlFields = JetFieldCatalog.NeverBlankGlFields(result.Spec.Mapping, result.Spec.Options);
        // 用這次確認配對轉入 GL 時算出的控制總數，決定尾數 0 的個數；畫面不用重開案件就能更新第四步卡片與第五步的預設。
        int? zerosThreshold = result.Projection.GlTotals is { } glTotals
            ? TrailingZeroThreshold.FromGlTotals(glTotals, document.MoneyScale)
            : null;
        AuthorizedPreparerState? authorizedPreparerState;
        try
        {
            authorizedPreparerState = await repositories.AuthorizedPreparers.FindStateAsync(projectId, CancellationToken.None);
        }
        catch (Exception error)
        {
            // 變更已提交，讀不到授權清單比對狀態時和讀不回結果狀態相同處理：回報成功、附提醒，
            // 回應不帶這個欄位，前端保留畫面上的狀態。支援日誌記下錯誤類型。
            if (_logger is not null) WorkflowResultStateSupport.StateReadFailed(_logger, "authorized_preparer_state", error.GetType().Name);
            var unavailable = WorkflowResultStateSupport.StateUnavailable(mutationState.InvalidatedResults);
            return new
            {
                ok = true,
                mapping = result.Spec.Mapping,
                amountMode = GlAmountModeNames.ToWireName(result.Spec.AmountMode),
                postingStatusPolicy = plan.GlExcludedPopulationPlan.PostingStatusPolicy,
                approvalDateMode = result.Spec.Options.ApprovalDateMode,
                manualAutoPolicy = result.Spec.Options.ManualAutoPolicy,
                rdeFields = result.Spec.Options.RdeFields,
                fillDownFields = result.Spec.Options.FillDownFields,
                availableGlFields,
                neverBlankGlFields,
                batchId = batch.BatchId,
                projectedRowCount = result.Projection.ProjectedRowCount,
                fillDownCount = result.Projection.FillDownCellCount,
                zerosThreshold,
                warnings,
                dateNotices = result.Projection.DateNotices,
                invalidatedResults = unavailable.InvalidatedResults,
                staleState = unavailable.StaleState,
                reports = unavailable.Reports,
                reportWarning = unavailable.ReportWarning
            };
        }

        return new
        {
            ok = true,
            mapping = result.Spec.Mapping,
            amountMode = GlAmountModeNames.ToWireName(result.Spec.AmountMode),
            postingStatusPolicy = plan.GlExcludedPopulationPlan.PostingStatusPolicy,
            approvalDateMode = result.Spec.Options.ApprovalDateMode,
            manualAutoPolicy = result.Spec.Options.ManualAutoPolicy,
            rdeFields = result.Spec.Options.RdeFields,
            // 往下填補的欄位照欄位目錄順序回傳；fillDownCount 是這次確認配對時，把空白補成上一列值的格數。
            fillDownFields = result.Spec.Options.FillDownFields,
            availableGlFields,
            neverBlankGlFields,
            batchId = batch.BatchId,
            projectedRowCount = result.Projection.ProjectedRowCount,
            fillDownCount = result.Projection.FillDownCellCount,
            zerosThreshold,
            warnings,
            // 日期提醒：哪個欄位有讀不成日期的值或年份不尋常的日期，第三步依這份清單顯示提醒。
            dateNotices = result.Projection.DateNotices,
            authorizedPreparerState,
            invalidatedResults = mutationState.InvalidatedResults,
            staleState = mutationState.StaleState,
            reports = mutationState.Reports,
            reportWarning = mutationState.ReportWarning
        };
    }
}

public sealed class MappingCommitTbHandler : IApplicationActionHandler
{
    private readonly IProjectStore _projectStore;
    private readonly ProjectSession _session;
    private readonly IJetEventPublisher _eventPublisher;
    private readonly ILogger? _logger;

    internal MappingCommitTbHandler(
        IProjectStore projectStore,
        ProjectSession session,
        IJetEventPublisher eventPublisher, ILogger? logger = null)
    {
        this._projectStore = projectStore;
        this._session = session;
        this._eventPublisher = eventPublisher;
        this._logger = logger;
    }

    public string Action => "mapping.commit.tb";

    /// <summary>配對確認後，案件至少推進到資料驗證與測試這一步。</summary>
    internal const WorkflowStep AdvancesTo = WorkflowStep.Validate;

    public async Task<object?> HandleAsync(JsonElement payload, CancellationToken cancellationToken)
    {
        var (projectId, repositories) = _session.RequireActive();

        var mapping = PayloadReader.GetStringMap(payload, "mapping");
        var changeModeName = PayloadReader.GetRequiredString(payload, "changeMode");
        var changeMode = JetAuditProgram.ParseTbChangeMode(changeModeName);

        SupportOperationStage.Enter("state_read");
        var batch = await repositories.Imports.GetLatestBatchAsync(projectId, DatasetKind.Tb, cancellationToken)
            ?? throw new JetActionException(
                JetErrorCodes.NoImportBatch,
                "尚未匯入 PBC-TB，請先在第二步匯入試算表。");
        var existingMapping = await repositories.MappingStates.FindAsync(
            projectId,
            DatasetKind.Tb,
            cancellationToken);
        // 判斷方式同 GL：本機案件讀不到紀錄表時是 null（無法判斷）。
        var recordsRecommit = existingMapping is not null
            ? true
            : await repositories.ProjectOperationLog.TryRequiresMappingRecommitAuditAsync(projectId, "tb", cancellationToken);

        SupportOperationStage.Enter("metadata_read");
        var document = await _projectStore.FindAsync(projectId, cancellationToken)
            ?? throw new JetActionException(JetErrorCodes.ProjectNotFound, ProjectFolderMessages.ActiveProjectMissing);

        SupportOperationStage.Enter("plan");
        var plan = JetAuditProgram.Plan(
            new TbMappingRequest(
                projectId,
                batch.BatchId,
                mapping,
                changeMode,
                batch.Columns,
                document.MoneyScale,
                DateTimeOffset.UtcNow));

        SupportOperationStage.Enter("projection");
        var projection = await Task.Run(
            () => repositories.MappingFacts.ExecuteAsync(
                plan,
                cancellationToken,
                progress => _eventPublisher.Publish("mapping.progress", new
                {
                    kind = "tb",
                    rowsProcessed = progress.RowsProcessed,
                    totalRows = batch.RowCount
                })),
            cancellationToken);

        var result = JetAuditProgram.Finalize(plan, projection);

        SupportOperationStage.Enter("after_commit");
        await MappingCommitShared.AdvanceStepAsync(
            _projectStore,
            document,
            AdvancesTo,
            CancellationToken.None, _logger);

        var operationLogWarning = await CommittedOperationLog.AppendMappingRecommitAsync(
            repositories.ProjectOperationLog, projectId, recordsRecommit, "tb", result.Projection.ProjectedRowCount, _logger);

        var mutationState = await WorkflowResultStateSupport.AfterMutationAsync(projectId, repositories.Results, repositories.ResultStaleStates,
            repositories.FilterScenarios, repositories.ReportStore, plan.Effects, _logger);
        return new
        {
            ok = true,
            mapping = result.Spec.Mapping,
            changeMode = TbChangeModeNames.ToWireName(result.Spec.ChangeMode),
            batchId = batch.BatchId,
            projectedRowCount = result.Projection.ProjectedRowCount,
            warnings = CommittedOperationLog.WithWarning(result.Projection.Warnings, operationLogWarning),
            invalidatedResults = mutationState.InvalidatedResults,
            staleState = mutationState.StaleState,
            reports = mutationState.Reports,
            reportWarning = mutationState.ReportWarning
        };
    }
}

internal static class MappingCommitShared
{
    public static async Task AdvanceStepAsync(
        IProjectStore projectStore,
        JET.Domain.ProjectDocument document,
        WorkflowStep milestone,
        CancellationToken cancellationToken,
        ILogger? logger = null)
    {
        await AfterCommitAsync(async () =>
        {
            var nextStep = Math.Max(document.CurrentStep, (int)milestone);
            if (nextStep != document.CurrentStep)
                await projectStore.SaveAsync(document with { CurrentStep = nextStep }, cancellationToken);
        }, logger);
    }

    internal static async Task AfterCommitAsync(Func<Task> updateProgress, ILogger? logger)
    {
        try { await updateProgress(); }
        catch (Exception exception)
        {
            // 資料已經提交，失敗的只是記下案件進行到第幾步，所以不重做已經完成的作業，也不把路徑帶進錯誤訊息，
            // 只在支援日誌記下例外的型別與位置。
            if (logger is not null) SupportStepDiagnostics.StepFailed(logger, "workflow.milestone", exception);
        }
    }
}

/// <summary>
/// mapping.restoreDraft 驗證成功後，暫時記住哪些後端產生的攸關資料元素 fieldId 可以沿用。
/// 只有同一個案件、同一個 GL 匯入批次的下一次確認配對能用，而且送來的欄位定義要和記下的完整定義相同。
/// 這些授權只放在記憶體裡，不會另存成草稿，也不會改動已確認的配對。
/// </summary>
public sealed class MappingRestoreDraftAuthorizationStore
{
    private readonly object _sync = new();
    private readonly Dictionary<string, Grant> _grants = new(StringComparer.Ordinal);

    public void Authorize(
        string projectId,
        string batchId,
        IReadOnlyList<GlRdeFieldMetadata> fields)
    {
        lock (_sync)
        {
            _grants[projectId] = new Grant(
                batchId,
                fields.ToDictionary(static field => field.FieldId, StringComparer.Ordinal));
        }
    }

    public IReadOnlySet<string> GetAuthorizedFieldIds(string projectId, string batchId)
    {
        lock (_sync)
        {
            return _grants.TryGetValue(projectId, out var grant)
                   && string.Equals(grant.BatchId, batchId, StringComparison.Ordinal)
                ? grant.Fields.Keys.ToHashSet(StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);
        }
    }

    public void EnsureMatches(
        string projectId,
        string batchId,
        JsonElement payload,
        IReadOnlyList<GlRdeFieldMetadata> fields,
        IReadOnlySet<string> existingFieldIds)
    {
        lock (_sync)
        {
            _grants.TryGetValue(projectId, out var grant);
            var canonicalFields = fields.ToDictionary(static field => field.FieldId, StringComparer.Ordinal);
            if (!payload.TryGetProperty("rdeFields", out var rdeElement)
                || rdeElement.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var item in rdeElement.EnumerateArray())
            {
                if (!item.TryGetProperty("fieldId", out var fieldIdElement)
                    || fieldIdElement.ValueKind != JsonValueKind.String)
                {
                    // 沒帶 fieldId 或是 null 的欄位，這次確認配對時由後端產生新的 ID，不需要 mapping.restoreDraft 的授權。
                    continue;
                }

                var fieldId = fieldIdElement.GetString()!;
                if (existingFieldIds.Contains(fieldId))
                {
                    continue;
                }

                if (grant is null
                    || !string.Equals(grant.BatchId, batchId, StringComparison.Ordinal)
                    || !grant.Fields.TryGetValue(fieldId, out var authorized)
                    || !canonicalFields.TryGetValue(fieldId, out var field)
                    || authorized != field)
                {
                    // fieldId 只能沿用目前案件已有的欄位，或 mapping.restoreDraft 對目前匯入批次驗證過、定義完全相同的欄位；新欄位不要帶 fieldId。
                    throw JetPayloadRejection.Create(JetErrorCodes.InvalidPayload, "rde_field_id_not_authorized");
                }
            }
        }
    }

    public void Clear(string projectId, string batchId)
    {
        lock (_sync)
        {
            if (_grants.TryGetValue(projectId, out var grant)
                && string.Equals(grant.BatchId, batchId, StringComparison.Ordinal))
            {
                _grants.Remove(projectId);
            }
        }
    }

    private sealed record Grant(
        string BatchId,
        IReadOnlyDictionary<string, GlRdeFieldMetadata> Fields);
}

/// <summary>
/// 從 mapping.commit.gl 的 payload 讀出 GL 配對的進階設定：傳票核准日的配對方式、過帳狀態的取捨、人工與自動分錄的判斷、
/// 攸關資料元素欄位，以及往下填補的欄位。這裡只檢查 JSON 的形狀；正規化與跨欄位的驗證由 AuditCore 與 Domain 執行。
/// </summary>
internal static class MappingCommitGlPayloadReader
{
    internal static GlMappingOptions ReadProjectionOptions(
        JsonElement payload,
        IReadOnlyDictionary<string, string> mapping,
        GlPostingStatusPolicy? postingStatusPolicy,
        IReadOnlySet<string> existingRdeIds)
    {
        var defaults = GlMappingOptions.NormalizeLegacy(mapping);
        var approvalDateMode = defaults.ApprovalDateMode;
        if (payload.TryGetProperty("approvalDateMode", out var approvalElement))
        {
            if (approvalElement.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(approvalElement.GetString()))
            {
                throw Invalid("approval_date_mode_not_string");
            }

            approvalDateMode = approvalElement.GetString()!;
        }

        var manualPolicy = defaults.ManualAutoPolicy;
        if (payload.TryGetProperty("manualAutoPolicy", out var manualElement))
        {
            if (manualElement.ValueKind != JsonValueKind.Object
                || !manualElement.TryGetProperty("manualValues", out var manualValues)
                || !manualElement.TryGetProperty("automaticValues", out var automaticValues))
            {
                throw Invalid("manual_auto_policy_missing_value_lists");
            }

            manualPolicy = new GlManualAutoPolicy(
                ReadStringArray(manualValues, "manualAutoPolicy.manualValues"),
                ReadStringArray(automaticValues, "manualAutoPolicy.automaticValues"))
            {
                UnlistedValueKind = manualElement.TryGetProperty("unlistedValueKind", out var unlisted)
                    ? RequireString(manualElement, "unlistedValueKind", "manualAutoPolicy.unlistedValueKind") : null,
                BlankValueKind = manualElement.TryGetProperty("blankValueKind", out var blank)
                    ? RequireString(manualElement, "blankValueKind", "manualAutoPolicy.blankValueKind") : null
            };
        }

        IReadOnlyList<GlRdeFieldMetadata> rdeFields = [];
        if (payload.TryGetProperty("rdeFields", out var rdeElement))
        {
            if (rdeElement.ValueKind != JsonValueKind.Array)
            {
                throw Invalid("rde_fields_not_array");
            }

            var fields = new List<GlRdeFieldMetadata>();
            foreach (var item in rdeElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    throw Invalid("rde_field_not_object");
                }

                var sourceColumn = RequireString(item, "sourceColumn", "rdeFields[].sourceColumn");
                var label = RequireString(item, "label", "rdeFields[].label");
                var valueType = RequireString(item, "valueType", "rdeFields[].valueType");
                string fieldId;
                if (!item.TryGetProperty("fieldId", out var fieldIdElement)
                    || fieldIdElement.ValueKind == JsonValueKind.Null)
                {
                    fieldId = "rde." + Guid.NewGuid().ToString("N");
                }
                else if (fieldIdElement.ValueKind == JsonValueKind.String
                         && !string.IsNullOrWhiteSpace(fieldIdElement.GetString()))
                {
                    fieldId = fieldIdElement.GetString()!;
                    if (!existingRdeIds.Contains(fieldId))
                    {
                        // fieldId 只能沿用 existingRdeIds 裡的：目前案件已有的，或 mapping.restoreDraft 授權的。新欄位不要帶 fieldId。
                        throw Invalid("rde_field_id_not_existing");
                    }
                }
                else
                {
                    throw Invalid("rde_field_id_invalid");
                }

                fields.Add(new GlRdeFieldMetadata(fieldId, sourceColumn, label, valueType));
            }

            rdeFields = fields;
        }

        // 往下填補的欄位在這裡只檢查 JSON 的形狀，哪些欄位能填由 Domain 的規則決定。
        IReadOnlyList<string> fillDownFields = [];
        if (payload.TryGetProperty("fillDownFields", out var fillDownElement))
        {
            fillDownFields = ReadStringArray(fillDownElement, "fillDownFields");
        }

        return new GlMappingOptions(
            approvalDateMode,
            postingStatusPolicy,
            manualPolicy,
            rdeFields)
        {
            FillDownFields = fillDownFields
        };
    }

    internal static GlPostingStatusPolicy? ReadPostingStatusPolicy(JsonElement payload)
    {
        if (payload.ValueKind == JsonValueKind.Object
            && payload.TryGetProperty("mapping", out var rawMapping)
            && rawMapping.ValueKind == JsonValueKind.Object
            && rawMapping.TryGetProperty(GlMappingKeys.PostingStatus, out var rawPostingStatus)
            && (rawPostingStatus.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(rawPostingStatus.GetString())))
        {
            throw Invalid("posting_status_column_blank");
        }

        if (!payload.TryGetProperty("postingStatusPolicy", out var policyElement)
            || policyElement.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (policyElement.ValueKind != JsonValueKind.Object
            || !policyElement.TryGetProperty("acceptedValues", out var acceptedElement)
            || acceptedElement.ValueKind != JsonValueKind.Array
            || !policyElement.TryGetProperty("includeBlank", out var includeBlankElement)
            || includeBlankElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw Invalid("posting_status_policy_shape");
        }

        var acceptedValues = new List<string>();
        foreach (var item in acceptedElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw Invalid("posting_status_accepted_values_not_strings");
            }

            acceptedValues.Add(item.GetString() ?? string.Empty);
        }

        return new GlPostingStatusPolicy(
            acceptedValues,
            includeBlankElement.GetBoolean());
    }

    private static IReadOnlyList<string> ReadStringArray(JsonElement element, string path)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            throw Invalid($"string_array_expected:{path}");
        }

        var result = new List<string>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw Invalid($"string_array_expected:{path}");
            }

            result.Add(item.GetString() ?? string.Empty);
        }

        return result;
    }

    private static string RequireString(JsonElement item, string property, string path)
    {
        if (!item.TryGetProperty(property, out var element)
            || element.ValueKind != JsonValueKind.String)
        {
            throw Invalid($"string_expected:{path}");
        }

        return element.GetString() ?? string.Empty;
    }

    // 照畫面的正常操作送不出這些資料，出現時只會是程式送錯資料或存檔損毀，使用者在畫面上沒辦法修正。
    // 所以畫面只顯示非預期錯誤那一句，檢查代號記進支援日誌供查原因。path 是程式寫死的 payload 位置，不含使用者資料。
    private static JetActionException Invalid(string check) =>
        JetPayloadRejection.Create(JetErrorCodes.InvalidPayload, check);
}
