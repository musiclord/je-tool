using System.Diagnostics;
using System.Text.Json;

namespace Jet.GuiDriver;

internal static partial class GuiScenarios
{
    private const int MaximumProjectDocumentBytes = 1_048_576;

    private const string ProbeHelpers = """
          function visible(element) {
            if (!element || element.hidden) { return false; }
            var style = window.getComputedStyle(element);
            var rect = element.getBoundingClientRect();
            return style.display !== 'none' && style.visibility !== 'hidden'
              && Number(style.opacity || '1') > 0 && rect.width > 0 && rect.height > 0;
          }
          function point(element) {
            var rect = element ? element.getBoundingClientRect() : null;
            return { x: rect ? rect.left + rect.width / 2 : 0, y: rect ? rect.top + rect.height / 2 : 0 };
          }
        """;

    private static string Probe(string script) =>
        script.Replace("/* shared GUI helpers */", ProbeHelpers, StringComparison.Ordinal);


    private static readonly string CreateFormProbeScript = Probe("""
        (function () {
          /* shared GUI helpers */
          function field(name) {
            var element = document.querySelector('[data-bind="create-form"] [name="' + name + '"]');
            var rect = element ? element.getBoundingClientRect() : null;
            var x = rect ? rect.left + (rect.width / 2) : 0;
            var y = rect ? rect.top + (rect.height / 2) : 0;
            var hit = rect ? document.elementFromPoint(x, y) : null;
            return {
              visible: visible(element),
              value: element ? element.value : '',
              x: x,
              y: y,
              focused: !!element && document.activeElement === element,
              disabled: !!element && element.disabled,
              centerHitsField: !!element && hit === element,
              centerHitTag: hit ? hit.tagName : '',
              centerHitName: hit ? hit.getAttribute('name') || '' : ''
            };
          }
          var form = document.querySelector('[data-bind="create-form"]');
          var submit = form ? form.querySelector('[type="submit"]') : null;
          var submitRect = submit ? submit.getBoundingClientRect() : null;
          var state = window.JetStore ? window.JetStore.getState() : null;
          var active = document.activeElement;
          return {
            formVisible: visible(form),
            documentFocused: document.hasFocus(),
            activeTag: active ? active.tagName : '',
            activeName: active ? active.getAttribute('name') || '' : '',
            viewportWidth: window.innerWidth,
            viewportHeight: window.innerHeight,
            contentVersion: state ? state.contentVersion : null,
            view: state ? state.view : null,
            userResolved: !!(state && state.currentUser),
            projectName: field('projectName'),
            projectCode: field('projectCode'),
            clientName: field('clientName'),
            periodStart: field('periodStart'),
            periodEnd: field('periodEnd'),
            submitVisible: visible(submit),
            submitX: submitRect ? submitRect.left + (submitRect.width / 2) : 0,
            submitY: submitRect ? submitRect.top + (submitRect.height / 2) : 0
          };
        })()
        """);

    private static readonly string CreatedProjectProbeScript = Probe("""
        (function () {
          /* shared GUI helpers */
          var form = document.querySelector('[data-bind="create-form"]');
          var caseStep = document.querySelector('[data-bind="case-step"]');
          var caseId = document.querySelector('[data-bind="case-id"]');
          var importStep = document.querySelector('[data-bind="step-nav"] [data-step-index="1"][aria-current="step"]');
          var exitButton = document.querySelector('[data-action="app-exit"]');
          var exitRect = exitButton ? exitButton.getBoundingClientRect() : null;
          return {
            formAbsent: !form,
            caseStepVisible: visible(caseStep),
            caseStepText: caseStep ? caseStep.textContent.trim() : '',
            caseIdVisible: visible(caseId),
            caseIdText: caseId ? caseId.textContent.trim() : '',
            importStepVisible: visible(importStep),
            exitButtonVisible: visible(exitButton),
            exitX: exitRect ? exitRect.left + (exitRect.width / 2) : 0,
            exitY: exitRect ? exitRect.top + (exitRect.height / 2) : 0
          };
        })()
        """);

    private static readonly string MappingPickerProbeScript = Probe("""
        (function () {
          /* shared GUI helpers */
          var open = document.querySelector(
            '[data-action="picker-open"][data-project-id="agent-gui-mapping-ready"]');
          var rect = open ? open.getBoundingClientRect() : null;
          return {
            visible: visible(open),
            x: rect ? rect.left + (rect.width / 2) : 0,
            y: rect ? rect.top + (rect.height / 2) : 0
          };
        })()
        """);

    private static readonly string MappingStepProbeScript = Probe("""
        (function () {
          /* shared GUI helpers */
          var section = document.querySelector('[data-bind="mapping-gl"]');
          var state = window.JetStore.getState();
          var suggest = section ? section.querySelector('[data-action="suggest-gl"]') : null;
          var remap = section ? section.querySelector('[data-action="remap-gl"]') : null;
          var commit = section ? section.querySelector('[data-action="commit-gl"]') : null;
          // 右側必填清單拿掉後，還差幾個必填欄位寫在表格上方那一行（裁定 2026-11-05-24）。
          var required = section ? section.querySelector('.map-required__title') : null;
          var requiredSelect = section
            ? section.querySelector('.mapping-table__row.is-required select[data-mapping-key]')
            : null;
          var literal = section ? section.querySelector('input[data-mapping-key="drCrDebitCode"]') : null;
          var creditLiteral = section ? section.querySelector('input[data-mapping-key="drCrCreditCode"]') : null;
          var committedMapping = state.mapping.gl.committed ? state.mapping.gl.committed.mapping || {} : {};
          var exit = document.querySelector('[data-action="app-exit"]');
          var suggestPoint = point(suggest);
          var remapPoint = point(remap);
          var selectPoint = point(requiredSelect);
          var exitPoint = point(exit);
          return {
            visible: visible(section),
            uiMode: state.mappingUiMode,
            draftFieldCount: Object.keys(state.mapping.gl.draft || {}).length,
            committedFieldCount: Object.keys(state.mapping.gl.committed ? state.mapping.gl.committed.mapping : {}).length,
            suggestVisible: visible(suggest),
            suggestX: suggestPoint.x,
            suggestY: suggestPoint.y,
            remapVisible: visible(remap),
            remapX: remapPoint.x,
            remapY: remapPoint.y,
            remapInViewport: remapPoint.x > 0 && remapPoint.y > 0 && remapPoint.x < innerWidth && remapPoint.y < innerHeight,
            remapHit: !!remap && document.elementFromPoint(remapPoint.x, remapPoint.y) === remap,
            requiredTitle: required ? required.textContent.trim() : '',
            missingCount: section ? section.querySelectorAll('.mapping-table__row.is-missing, .map-required__tag.is-missing').length : -1,
            commitDisabled: !commit || commit.disabled,
            selectVisible: visible(requiredSelect),
            selectValue: requiredSelect ? requiredSelect.value : '',
            selectFocusKey: requiredSelect ? requiredSelect.getAttribute('data-focus-key') || '' : '',
            selectFocused: !!requiredSelect && document.activeElement === requiredSelect,
            selectX: selectPoint.x,
            selectY: selectPoint.y,
            literalFocused: !!literal && document.activeElement === literal,
            literalValue: literal ? literal.value : '',
            creditLiteralFocused: !!creditLiteral && document.activeElement === creditLiteral,
            creditLiteralValue: creditLiteral ? creditLiteral.value : '',
            committedDebitCode: committedMapping.drCrDebitCode || '',
            committedCreditCode: committedMapping.drCrCreditCode || '',
            exitVisible: visible(exit),
            exitX: exitPoint.x,
            exitY: exitPoint.y
          };
        })()
        """);

    private static readonly string MappingNavigationProbeScript = Probe("""
        (function () {
          /* shared GUI helpers */
          var nav = document.querySelector('[data-bind="step-nav"] .toc-item[data-step-index="2"]');
          var workflow = document.querySelector('[data-bind="app-body"]');
          var feedback = document.querySelector('.picker-feedback');
          var rect = nav ? nav.getBoundingClientRect() : null;
          return {
            workflowVisible: visible(workflow),
            navVisible: visible(nav),
            navDisabled: !nav || nav.disabled,
            navX: rect ? rect.left + rect.width / 2 : 0,
            navY: rect ? rect.top + rect.height / 2 : 0,
            feedbackVisible: visible(feedback),
            feedbackText: feedback ? feedback.textContent.trim() : ''
          };
        })()
        """);

    private static readonly string EditedReportPickerProbeScript = Probe("""
        (function () {
          /* shared GUI helpers */
          var open = document.querySelector(
            '[data-action="picker-open"][data-project-id="agent-gui-edited-report"]');
          var rect = open ? open.getBoundingClientRect() : null;
          return {
            visible: visible(open),
            x: rect ? rect.left + (rect.width / 2) : 0,
            y: rect ? rect.top + (rect.height / 2) : 0
          };
        })()
        """);

    // 第六步清單、訊息面板與離開按鈕一次量完；報告檔狀態只比對固定的中文標示，不讀檔名。
    private static readonly string EditedReportStepProbeScript = Probe("""
        (function () {
          /* shared GUI helpers */
          function texts(selector) {
            return Array.prototype.slice.call(document.querySelectorAll(selector))
              .map(function (element) { return element.textContent.trim(); });
          }
          var states = texts('.report-item__state');
          var historyRows = Array.prototype.slice.call(document.querySelectorAll('.report-item'));
          var stateReports = window.JetStore.getState().reports || [];
          var firstId = historyRows.length ? historyRows[0].getAttribute('data-report-id') : null;
          var firstReport = stateReports.find(function (report) { return report.reportId === firstId; });
          var workingPaperButton = document.querySelector('[data-action="export-working-paper"]');
          var workingPaperPoint = point(workingPaperButton);
          var messages = texts('.messages__list .messages__text');
          var feedback = document.querySelector('.picker-feedback');
          var rail = document.querySelector('.messages__rail[data-action="messages-toggle"]');
          var exportButton = document.querySelector('[data-action="support-log-export"]');
          var exit = document.querySelector('[data-action="app-exit"]');
          var railPoint = point(rail);
          var exportPoint = point(exportButton);
          var exitPoint = point(exit);
          // 訊息區是從欄底拉開的抽屜：打開的過程中按鈕還會被裁掉、位置也還在動，等抽屜停下、按鈕中心點得到才算可以按。
          var drawer = document.querySelector('.messages__panel');
          var exportHit = exportButton && visible(exportButton) ? document.elementFromPoint(exportPoint.x, exportPoint.y) : null;
          return {
            reportCount: document.querySelectorAll('.report-item').length,
            totalWorkingPaperCount: stateReports.filter(function (report) { return report.kind === 'workingPaper'; }).length,
            totalHistoricalCount: stateReports.filter(function (report) { return report.kind === 'workingPaper' && report.stale; }).length,
            previousPageEnabled: !!document.querySelector('[data-history-page="-1"]:not(:disabled)'),
            nextPageEnabled: !!document.querySelector('[data-history-page="1"]:not(:disabled)'),
            historicalCount: document.querySelectorAll('.report-item__validity').length,
            completionVisible: !!document.querySelector('.completion'),
            oldVersionRevealAvailable: historyRows.some(function (row) {
              return row.querySelector('.report-item__validity') && row.querySelector('[data-open-report]:not(:disabled)');
            }),
            missingVersionRevealDisabled: historyRows.some(function (row) {
              return row.textContent.indexOf('檔案不存在') >= 0 && row.querySelector('[data-open-report]:disabled');
            }),
            newestCurrentFirst: !!firstReport && !firstReport.stale && firstReport.fileState === 'asPublished',
            workingPaperX: workingPaperPoint.x,
            workingPaperY: workingPaperPoint.y,
            modifiedOutsideVisible: states.some(function (text) { return text.indexOf('已在 JET 之外修改') >= 0; }),
            workingPaperExportEnabled: !!document.querySelector('[data-action="export-working-paper"]:not(:disabled)'),
            cleanupPanelAbsent: !document.querySelector('[data-action^="report-cleanup"]')
              && document.body.innerText.indexOf('清理舊報告版本') < 0,
            pickerFeedbackVisible: visible(feedback),
            railVisible: visible(rail),
            railX: railPoint.x,
            railY: railPoint.y,
            exportVisible: visible(exportButton),
            exportReady: visible(exportButton) && !!exportHit && (exportHit === exportButton || exportButton.contains(exportHit))
              && !!drawer && drawer.getAnimations().length === 0,
            exportX: exportPoint.x,
            exportY: exportPoint.y,
            supportLogMessageVisible: messages.some(function (text) { return text.indexOf('支援日誌已輸出') >= 0; }),
            exitVisible: visible(exit),
            exitX: exitPoint.x,
            exitY: exitPoint.y
          };
        })()
        """);

    internal static Task ExecuteAsync(
        GuiScenarioDefinition scenario,
        CdpSession cdp,
        OwnedGuiRun ownedRun,
        Process process,
        GuiRunner.UiProbe initialUi,
        GuiRunOutcome outcome,
        CancellationToken cancellationToken)
    {
        return scenario.Name switch
        {
            GuiScenarioCatalog.StartupSmoke => ExecuteStartupSmokeAsync(
                cdp, process, outcome, cancellationToken),
            GuiScenarioCatalog.SyntheticSqliteCreate => ExecuteSyntheticSqliteCreateAsync(
                cdp, ownedRun, process, initialUi, outcome, cancellationToken),
            GuiScenarioCatalog.MappingRequiredSync => ExecuteMappingRequiredSyncAsync(
                cdp, ownedRun, process, outcome, cancellationToken),
            GuiScenarioCatalog.EditedReportStillLoads => ExecuteEditedReportStillLoadsAsync(
                cdp, ownedRun, process, outcome, cancellationToken),
            GuiScenarioCatalog.ApprovalMappingModes => ExecuteApprovalMappingModesAsync(
                cdp, ownedRun, process, outcome, cancellationToken),
            GuiScenarioCatalog.ValidationAutoOutputs => ExecuteValidationAutoOutputsAsync(
                cdp, ownedRun, process, outcome, cancellationToken),
            GuiScenarioCatalog.FeedbackWorkflow => ExecuteFeedbackWorkflowAsync(cdp, ownedRun, process, outcome, cancellationToken),
            GuiScenarioCatalog.ExtendedConditions => ExecuteExtendedConditionsAsync(cdp, ownedRun, process, outcome, cancellationToken),
            GuiScenarioCatalog.SideMonthWorkflow => ExecuteSideMonthWorkflowAsync(cdp, ownedRun, process, outcome, cancellationToken),
            GuiScenarioCatalog.NestedVoucherWorkflow => ExecuteNestedVoucherWorkflowAsync(cdp, ownedRun, process, outcome, cancellationToken),
            GuiScenarioCatalog.LegacyFormWorkflow => ExecuteLegacyFormWorkflowAsync(cdp, ownedRun, process, outcome, cancellationToken),
            GuiScenarioCatalog.AuthorizedListRecovery => ExecuteAuthorizedListRecoveryAsync(cdp, ownedRun, process, outcome, cancellationToken),
            GuiScenarioCatalog.CommonRemapRecovery => ExecuteCommonRemapRecoveryAsync(cdp, ownedRun, process, outcome, cancellationToken),
            GuiScenarioCatalog.UpstreamChangeAfterExport => ExecuteUpstreamChangeAfterExportAsync(cdp, ownedRun, process, outcome, cancellationToken),
            GuiScenarioCatalog.CaseToWorkingPaper => ExecuteCaseToWorkingPaperAsync(cdp, ownedRun, process, initialUi, outcome, cancellationToken),
            GuiScenarioCatalog.CaseListCleanupCancelExport => ExecuteCaseListCleanupCancelExportAsync(cdp, ownedRun, process, outcome, cancellationToken),
            GuiScenarioCatalog.SingleFileRelaunch => ExecuteSingleFileRelaunchAsync(cdp, ownedRun, process, initialUi, outcome, cancellationToken),
            GuiScenarioCatalog.BlankDetailsRecovery => ExecuteBlankDetailsRecoveryAsync(cdp, ownedRun, process, outcome, cancellationToken),
            GuiScenarioCatalog.FilterCommonEditing or GuiScenarioCatalog.FilterAuditorJourney =>
                ExecuteFilterWorkflowAsync(cdp, ownedRun, process, outcome, cancellationToken),
            _ => throw new GuiInfrastructureException("scenario_not_implemented")
        };
    }

    private const string GlSection = "[data-bind=\"mapping-gl\"] ";
    private static readonly string MappingPolicyProbeScript = Probe("""
        (function () {
          /* shared GUI helpers */
          var state = window.JetStore.getState();
          var mapping = state.mapping.gl;
          var section = document.querySelector('[data-bind="mapping-gl"]');
          var approvalSelect = section ? section.querySelector('[data-approval-choice]') : null;
          var approvalColumn = section ? Array.prototype.find.call(section.querySelectorAll('[data-map-col]'), function (select) {
            return visible(select) && select.value === 'approvalDate';
          }) : null;
          var approvalSameDate = section ? section.querySelector('[data-approval-same-date]') : null;
          var missingTags = section ? Array.prototype.filter.call(section.querySelectorAll('.map-required__tag'), function (tag) {
            return tag.classList.contains('is-missing');
          }) : [];
          return {
            mode: mapping.options.approvalDateMode,
            missingTagLabels: missingTags.map(function (tag) { return tag.firstChild ? tag.firstChild.textContent : ''; }).join('|'),
            requiredTagLinks: section ? section.querySelectorAll('.map-required button, .map-required a, .map-required [data-focus-mapping-field]').length : -1,
            approvalChoice: visible(approvalSelect) ? approvalSelect.value : approvalColumn ? 'column:' + approvalColumn.getAttribute('data-map-col') :
              visible(approvalSameDate) ? (approvalSameDate.checked ? 'mode:sameAsGlDate' : 'mode:unmapped') : '',
            approvalFieldPresent: visible(approvalSelect) || !!approvalColumn || visible(approvalSameDate),
            source: mapping.draft.approvalDate || '',
            manualSource: mapping.draft.isManual || '',
            manualPolicy: JSON.stringify(mapping.options.manualAutoPolicy || {}),
            postingPolicyCleared: mapping.options.postingStatusPolicy === null,
            postingIncludesBlank: !!mapping.options.postingStatusPolicy && mapping.options.postingStatusPolicy.includeBlank,
            rdeCount: mapping.options.rdeFields.length,
            rdeCreationDate: mapping.options.rdeFields.some(f => f.valueType === 'date' && f.label === '傳票建立日'),
            rdeAvailableCount: section ? section.querySelectorAll('[data-rde-column]').length : 0,
            amountMode: mapping.amountMode,
            draftSnapshot: JSON.stringify(mapping.draft),
            optionsSnapshot: JSON.stringify(mapping.options),
            committedDraftSnapshot: mapping.committed ? JSON.stringify(mapping.committed.mapping) : '',
            committedOptionsSnapshot: mapping.committed ? JSON.stringify(mapping.committed.options) : '',
            committedAmountMode: mapping.committed ? mapping.committed.mode : '',
            uiMode: state.mappingUiMode,
            focusedMappingKey: document.activeElement ? document.activeElement.getAttribute('data-mapping-key') || '' : '',
            missingCount: section ? section.querySelectorAll('.mapping-table__row.is-missing, .map-required__tag.is-missing').length : -1,
            optionsRestored: !!mapping.committed && JSON.stringify(mapping.options) === JSON.stringify(mapping.committed.options),
            draftRestored: !!mapping.committed && JSON.stringify(mapping.draft) === JSON.stringify(mapping.committed.mapping),
            amountRestored: !!mapping.committed && mapping.amountMode === mapping.committed.mode,
            dirtyWarningVisible: !!section && Array.prototype.some.call(section.querySelectorAll('.mapping-section__warn'), function (notice) {
              return visible(notice) && notice.textContent.indexOf('配對已修改，請按「重新確認配對」儲存') >= 0;
            }),
            manualDetachedNoteVisible: !!section && section.textContent.indexOf('未指派「人工/自動分錄」來源欄') >= 0,
            remapVisible: visible(section ? section.querySelector('[data-action="remap-gl"]') : null)
          };
        })()
        """);

    private static readonly string ValidationOutputProbeScript = Probe("""
        (function () {
          /* shared GUI helpers */
          var state = window.JetStore.getState();
          var output = state.validationOutput || {};
          var run = state.results.validate;
          var id = run && run.resultRef ? run.resultRef.resultId : '';
          var reports = (state.reports || []).filter(function (report) {
            return !report.stale && (report.kind === 'validationReport' || report.kind === 'infReport')
              && report.sourceRef.validationResultId === id;
          });
          var template = document.querySelector('[data-validation-output="template"]');
          return {
            resultId: id,
            reportsReady: !!output.reports && output.reports.resultId === id && output.reports.status === 'ready' && reports.length === 2,
            templateReady: !!output.template && output.template.resultId === id && output.template.status === 'ready',
            templateKept: !!template && template.textContent.indexOf('案件資料夾已有') >= 0,
            validateEnabled: !!document.querySelector('[data-action="run-validate"]:not(:disabled)')
          };
        })()
        """);

    private static async Task OpenMappingFixtureAsync(CdpSession cdp, OwnedGuiRun ownedRun,
        Process process, GuiRunOutcome outcome, CancellationToken cancellationToken)
    {
        await WaitForFixtureEventAsync(ownedRun, process, "seed-mapping-ready-project", "seed.completed", cancellationToken)
            .ConfigureAwait(false);
        await ClickControlAsync(cdp, process,
            "[data-action=\"picker-open\"][data-project-id=\"agent-gui-mapping-ready\"]", outcome, cancellationToken)
            .ConfigureAwait(false);
    }

    private static Task<JsonElement> WaitForMappingPolicyAsync(CdpSession cdp, Process process,
        Func<JsonElement, bool> accepted, CancellationToken cancellationToken, GuiRunOutcome? outcome = null,
        MappingFixtureSnapshot? original = null) =>
        WaitForProbeAsync(cdp, process, MappingPolicyProbeScript, value => value, accepted,
            "application_exited_during_mapping_policy", cancellationToken,
            probe =>
            {
                if (outcome is null) { return; }
                outcome.LastMappingProbe = new
                {
                    uiMode = ReadString(probe, "uiMode"),
                    approvalMode = ReadString(probe, "mode"),
                    sourceAssigned = !string.IsNullOrEmpty(ReadString(probe, "source")),
                    focusedMappingKey = ReadString(probe, "focusedMappingKey"),
                    missingCount = ReadInt32(probe, "missingCount"),
                    dirtyWarningVisible = ReadBoolean(probe, "dirtyWarningVisible"),
                    optionsRestored = ReadBoolean(probe, "optionsRestored"),
                    draftRestored = ReadBoolean(probe, "draftRestored"),
                    amountRestored = ReadBoolean(probe, "amountRestored"),
                    matchesInitialDraft = original is null ? (bool?)null : original.MatchesDraft(probe),
                    matchesInitialOptions = original is null ? (bool?)null : original.MatchesOptions(probe),
                    matchesInitialAmount = original is null ? (bool?)null : original.MatchesAmount(probe),
                    committedSnapshotPreserved = original is null ? (bool?)null : original.MatchesCommitted(probe)
                };
            });

    // The oracle lives in the driver as immutable strings captured before the first edit.
    // It cannot change when the WebView accidentally aliases draft and committed objects.
    private sealed record MappingFixtureSnapshot(string Draft, string Options, string AmountMode)
    {
        internal static MappingFixtureSnapshot Capture(JsonElement probe)
        {
            var original = new MappingFixtureSnapshot(ReadString(probe, "draftSnapshot"),
                ReadString(probe, "optionsSnapshot"), ReadString(probe, "amountMode"));
            using var mapping = JsonDocument.Parse(original.Draft);
            using var options = JsonDocument.Parse(original.Options);
            // DemoDataFactory 已把來源欄名改為「傳票核准日」；只同步合成來源名，完整快照比較不變。
            // 正式Gui首次失敗留在當時的驗證紀錄。
            if (mapping.RootElement.GetProperty("voucherNumber").GetString() != "傳票號碼"
                || mapping.RootElement.GetProperty("approvalDate").GetString() != "傳票核准日"
                || options.RootElement.GetProperty("approvalDateMode").GetString() != "mapped"
                || original.AmountMode != "flag" || !original.MatchesCommitted(probe))
            {
                throw new GuiCheckException("mapping_fixture_snapshot_invalid");
            }
            return original;
        }

        internal bool MatchesDraft(JsonElement probe) => ReadString(probe, "draftSnapshot") == Draft;
        internal bool MatchesOptions(JsonElement probe) => ReadString(probe, "optionsSnapshot") == Options;
        internal bool MatchesAmount(JsonElement probe) => ReadString(probe, "amountMode") == AmountMode;
        internal bool MatchesCommitted(JsonElement probe) =>
            ReadString(probe, "committedDraftSnapshot") == Draft
            && ReadString(probe, "committedOptionsSnapshot") == Options
            && ReadString(probe, "committedAmountMode") == AmountMode;
    }

    private static Task<JsonElement> ExpectApprovalAsync(CdpSession cdp, Process process,
        string mode, string source, CancellationToken cancellationToken) =>
        WaitForMappingPolicyAsync(cdp, process,
            probe => ReadString(probe, "mode") == mode && ReadString(probe, "source") == source
                && ReadString(probe, "approvalChoice") == (mode == "mapped" ? "column:" + source : "mode:" + mode)
                && ReadBoolean(probe, "approvalFieldPresent"),
            cancellationToken);

    private static async Task ExecuteApprovalMappingModesAsync(CdpSession cdp, OwnedGuiRun ownedRun,
        Process process, GuiRunOutcome outcome, CancellationToken cancellationToken)
    {
        outcome.RecordStage("open-mapping");
        await OpenMappingFixtureAsync(cdp, ownedRun, process, outcome, cancellationToken).ConfigureAwait(false);
        await ClickControlAsync(cdp, process, "[data-bind=\"step-nav\"] [data-step-index=\"2\"]", outcome, cancellationToken).ConfigureAwait(false);
        await ClickControlAsync(cdp, process, GlSection + "[data-action=\"remap-gl\"]", outcome, cancellationToken).ConfigureAwait(false);
        var baseline = await WaitForMappingPolicyAsync(cdp, process,
            probe => ReadString(probe, "uiMode") == "classic" && ReadInt32(probe, "missingCount") == 0
                && ReadBoolean(probe, "optionsRestored") && ReadBoolean(probe, "draftRestored"),
            cancellationToken, outcome).ConfigureAwait(false);
        var original = MappingFixtureSnapshot.Capture(baseline);
        outcome.RecordStage("options-only-dirty-warning");
        // 2026-10-09 第 9 則註解：代碼改成輸入框；合成資料原值為單一字元 1，以鍵盤清空。
        // 選取器第一次失敗是在 FrontendMapping。
        await ClickControlAsync(cdp, process, GlSection + "[data-manual-code-edit=\"manual:0\"]", outcome, cancellationToken).ConfigureAwait(false);
        await PressKeyAsync(cdp, "End", outcome, cancellationToken).ConfigureAwait(false);
        await PressKeyAsync(cdp, "Backspace", outcome, cancellationToken).ConfigureAwait(false);
        await WaitForMappingPolicyAsync(cdp, process,
            probe => ReadBoolean(probe, "draftRestored") && ReadBoolean(probe, "amountRestored")
                && !ReadBoolean(probe, "optionsRestored") && ReadBoolean(probe, "dirtyWarningVisible")
                && original.MatchesDraft(probe) && original.MatchesAmount(probe)
                && !original.MatchesOptions(probe) && original.MatchesCommitted(probe),
            cancellationToken, outcome, original).ConfigureAwait(false);
        outcome.Assertions.MappingOptionsDirtyStateVisible = true;
        outcome.RecordStage("manual-source-lifecycle");
        await ChooseOptionAsync(cdp, process, GlSection + "[data-mapping-key=\"isManual\"]", string.Empty, outcome, cancellationToken)
            .ConfigureAwait(false);
        await WaitForMappingPolicyAsync(cdp, process,
            probe => string.IsNullOrEmpty(ReadString(probe, "manualSource"))
                && ReadString(probe, "manualPolicy") == "{\"manualValues\":[\"1\"],\"automaticValues\":[\"0\"]}"
                && ReadBoolean(probe, "manualDetachedNoteVisible")
                && original.MatchesCommitted(probe),
            cancellationToken, outcome, original).ConfigureAwait(false);
        outcome.Assertions.ManualAutoPolicyResetAfterDetach = true;
        await ClickControlAsync(cdp, process, GlSection + "[data-action=\"restore-gl\"]", outcome, cancellationToken)
            .ConfigureAwait(false);
        await WaitForMappingPolicyAsync(cdp, process,
            probe => ReadBoolean(probe, "optionsRestored") && ReadBoolean(probe, "draftRestored")
                && original.MatchesCommitted(probe), cancellationToken, outcome, original).ConfigureAwait(false);
        await ClickControlAsync(cdp, process, GlSection + "[data-action=\"remap-gl\"]", outcome, cancellationToken)
            .ConfigureAwait(false);
        await WaitForMappingPolicyAsync(cdp, process,
            probe => !ReadBoolean(probe, "remapVisible") && ReadBoolean(probe, "optionsRestored")
                && ReadBoolean(probe, "draftRestored") && original.MatchesCommitted(probe),
            cancellationToken, outcome, original).ConfigureAwait(false);
        outcome.RecordStage("posting-source-and-rde-lifecycle");
        await ChooseOptionAsync(cdp, process, GlSection + "[data-mapping-key=\"postingStatus\"]", "傳票項次", outcome, cancellationToken).ConfigureAwait(false);
        await ClickControlAsync(cdp, process, GlSection + "[data-option-bind=\"includeBlank\"]", outcome, cancellationToken).ConfigureAwait(false);
        await WaitForMappingPolicyAsync(cdp, process, probe => ReadBoolean(probe, "postingIncludesBlank"), cancellationToken).ConfigureAwait(false);
        await ChooseOptionAsync(cdp, process, GlSection + "[data-mapping-key=\"postingStatus\"]", "傳票核准日", outcome, cancellationToken).ConfigureAwait(false);
        await WaitForMappingPolicyAsync(cdp, process, probe => ReadBoolean(probe, "postingPolicyCleared") && original.MatchesCommitted(probe), cancellationToken).ConfigureAwait(false);
        await ChooseOptionAsync(cdp, process, GlSection + "[data-mapping-key=\"postingStatus\"]", string.Empty, outcome, cancellationToken).ConfigureAwait(false);
        outcome.Assertions.PostingStatusPolicyResetAfterSourceChange = true;
        await ClickControlAsync(cdp, process, GlSection + "[data-action=\"restore-gl\"]", outcome, cancellationToken).ConfigureAwait(false);
        await ClickControlAsync(cdp, process, GlSection + "[data-action=\"remap-gl\"]", outcome, cancellationToken).ConfigureAwait(false);
        outcome.RecordStage("classic-approval-modes");
        // 裁定 2026-10-08-09：傳票核准日只有一個下拉，選來源欄即代表由來源欄提供。
        var approvalChoice = GlSection + "[data-approval-choice]";
        await ChooseOptionAsync(cdp, process, approvalChoice, "mode:unmapped", outcome, cancellationToken).ConfigureAwait(false);
        await ExpectApprovalAsync(cdp, process, "unmapped", "", cancellationToken).ConfigureAwait(false);
        await ChooseOptionAsync(cdp, process, approvalChoice, "column:傳票核准日", outcome, cancellationToken).ConfigureAwait(false);
        await ExpectApprovalAsync(cdp, process, "mapped", "傳票核准日", cancellationToken).ConfigureAwait(false);
        await ChooseOptionAsync(cdp, process, approvalChoice, "mode:sameAsGlDate", outcome, cancellationToken).ConfigureAwait(false);
        await ExpectApprovalAsync(cdp, process, "sameAsGlDate", "", cancellationToken).ConfigureAwait(false);
        await WaitForMappingPolicyAsync(cdp, process, probe => ReadBoolean(probe, "dirtyWarningVisible"),
            cancellationToken, outcome).ConfigureAwait(false);
        await ChooseOptionAsync(cdp, process, approvalChoice, "column:傳票核准日", outcome, cancellationToken).ConfigureAwait(false);
        await ExpectApprovalAsync(cdp, process, "mapped", "傳票核准日", cancellationToken).ConfigureAwait(false);
        await ChooseOptionAsync(cdp, process, approvalChoice, "mode:unmapped", outcome, cancellationToken).ConfigureAwait(false);
        await ExpectApprovalAsync(cdp, process, "unmapped", "", cancellationToken).ConfigureAwait(false);
        outcome.Assertions.ClassicApprovalModesCoherent = true;

        outcome.RecordStage("grid-approval-modes");
        await ClickControlAsync(cdp, process, GlSection + "[data-ui-mode=\"grid\"]", outcome, cancellationToken).ConfigureAwait(false);
        var gridSource = GlSection + "[data-map-col=\"傳票核准日\"]";
        await ChooseOptionAsync(cdp, process, gridSource, "approvalDate", outcome, cancellationToken).ConfigureAwait(false);
        await ExpectApprovalAsync(cdp, process, "mapped", "傳票核准日", cancellationToken).ConfigureAwait(false);
        await ChooseOptionAsync(cdp, process, gridSource, "", outcome, cancellationToken).ConfigureAwait(false);
        await ExpectApprovalAsync(cdp, process, "unmapped", "", cancellationToken).ConfigureAwait(false);
        await ChooseOptionAsync(cdp, process, gridSource, "approvalDate", outcome, cancellationToken).ConfigureAwait(false);
        await ExpectApprovalAsync(cdp, process, "mapped", "傳票核准日", cancellationToken).ConfigureAwait(false);
        // 對照表格只在表頭選來源；解除來源後才顯示同日勾選，不借用簡易清單的下拉。
        await ChooseOptionAsync(cdp, process, gridSource, "", outcome, cancellationToken).ConfigureAwait(false);
        await ClickControlAsync(cdp, process, GlSection + "[data-approval-same-date]", outcome, cancellationToken).ConfigureAwait(false);
        await ExpectApprovalAsync(cdp, process, "sameAsGlDate", "", cancellationToken).ConfigureAwait(false);
        await ChooseOptionAsync(cdp, process, gridSource, "approvalDate", outcome, cancellationToken).ConfigureAwait(false);
        await ExpectApprovalAsync(cdp, process, "mapped", "傳票核准日", cancellationToken).ConfigureAwait(false);
        outcome.Assertions.GridApprovalModesCoherent = true;

        // 原本在對照表格點右側必填清單的欄位名稱，切回簡易清單並定位。裁定 2026-11-05-24 拿掉右側清單，
        // 對照表格上方改成不能點的名稱標籤；這一段改成核對取消一欄後那個名稱標成還沒選、標籤不是連結，
        // 再按「簡易清單」回到後面要用的介面，操作次數和原本一樣是兩次。
        outcome.RecordStage("required-field-tags");
        await ChooseOptionAsync(cdp, process, GlSection + "[data-map-col=\"傳票號碼\"]", "", outcome, cancellationToken).ConfigureAwait(false);
        await WaitForMappingPolicyAsync(cdp, process,
            probe => ReadInt32(probe, "missingCount") == 1 && ReadString(probe, "missingTagLabels") == "傳票號碼"
                && ReadInt32(probe, "requiredTagLinks") == 0 && !original.MatchesDraft(probe)
                && original.MatchesCommitted(probe), cancellationToken, outcome, original).ConfigureAwait(false);
        await ClickControlAsync(cdp, process, GlSection + "[data-ui-mode=\"classic\"]", outcome, cancellationToken).ConfigureAwait(false);
        await WaitForMappingPolicyAsync(cdp, process,
            probe => ReadString(probe, "uiMode") == "classic" && ReadInt32(probe, "missingCount") == 1,
            cancellationToken, outcome, original).ConfigureAwait(false);
        outcome.Assertions.RequiredFieldTagsShown = true;

        outcome.RecordStage("restore-mapping-options");
        await ClickControlAsync(cdp, process, GlSection + "[name=\"mode-gl\"][value=\"signed\"]", outcome, cancellationToken).ConfigureAwait(false);
        // The fixture initially maps every source column. Signed mode releases the debit flag column,
        // so select-all is tested only after a real user action makes an RDE candidate available.
        await ClickControlAsync(cdp, process, GlSection + "[data-action=\"select-all-rde\"]", outcome, cancellationToken).ConfigureAwait(false);
        await WaitForMappingPolicyAsync(cdp, process,
            probe => ReadInt32(probe, "rdeCount") > 0 && ReadInt32(probe, "rdeCount") == ReadInt32(probe, "rdeAvailableCount"), cancellationToken).ConfigureAwait(false);
        // A full rerender must not leave focus on body after Select All becomes disabled.
        // 前端重畫後用 setTimeout(0) 把焦點移到第一個攸關資料元素欄位，所以等那一步執行完再判斷，最多 2 秒。
        // 2026-10-07 起立即檢查會比延後的焦點移動早幾毫秒執行（依當時的驗證紀錄）。
        const string rdeFocusScript = "!!document.activeElement?.closest('.map-options__group') && document.activeElement!==document.body && !document.activeElement.disabled";
        var rdeFocused = false;
        for (var attempt = 0; attempt < 20 && !rdeFocused; attempt++)
        {
            if (attempt > 0) await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            rdeFocused = (await cdp.EvaluateAsync(rdeFocusScript, cancellationToken).ConfigureAwait(false)).GetBoolean();
        }
        if (!rdeFocused)
        {
            // 失敗時記下焦點實際停在哪裡，診斷時不必重跑。
            outcome.LastFilterProbe = (await cdp.EvaluateAsync("(()=>{var a=document.activeElement;return {tag:a?a.tagName:null,action:a&&a.getAttribute('data-action'),focusKey:a&&a.getAttribute('data-focus-key'),rdeColumn:a&&a.hasAttribute('data-rde-column'),disabled:!!(a&&a.disabled),inGroup:!!(a&&a.closest('.map-options__group')),visibility:document.visibilityState,hasFocus:document.hasFocus()};})()", cancellationToken).ConfigureAwait(false)).Clone();
            throw new GuiCheckException("rde_select_all_focus_lost");
        }
        await ClickControlAsync(cdp, process, GlSection + "[data-action=\"clear-all-rde\"]", outcome, cancellationToken).ConfigureAwait(false);
        await WaitForMappingPolicyAsync(cdp, process, probe => ReadInt32(probe, "rdeCount") == 0 && original.MatchesCommitted(probe), cancellationToken).ConfigureAwait(false);
        outcome.Assertions.RdeSelectAllAndClearVerified = true;
        await ChooseOptionAsync(cdp, process, GlSection + "select[data-rde-column]", "createdDate", outcome, cancellationToken).ConfigureAwait(false);
        await WaitForMappingPolicyAsync(cdp, process, probe => ReadInt32(probe, "rdeCount") == 1
            && ReadBoolean(probe, "rdeCreationDate") && original.MatchesCommitted(probe), cancellationToken).ConfigureAwait(false);
        await ChooseOptionAsync(cdp, process, GlSection + "[data-mapping-key=\"postingStatus\"]", "傳票項次", outcome, cancellationToken).ConfigureAwait(false);
        await ClickControlAsync(cdp, process, GlSection + "[data-option-bind=\"includeBlank\"]", outcome, cancellationToken).ConfigureAwait(false);
        await ClickControlAsync(cdp, process, GlSection + "[data-action=\"restore-gl\"]", outcome, cancellationToken).ConfigureAwait(false);
        await WaitForMappingPolicyAsync(cdp, process,
            probe => ReadBoolean(probe, "optionsRestored") && ReadBoolean(probe, "draftRestored")
                && ReadBoolean(probe, "amountRestored") && ReadBoolean(probe, "remapVisible")
                && original.MatchesDraft(probe) && original.MatchesOptions(probe)
                && original.MatchesAmount(probe) && original.MatchesCommitted(probe),
            cancellationToken, outcome, original).ConfigureAwait(false);
        outcome.Assertions.CommittedMappingOptionsRestored = true;
        outcome.RecordStage("capture-restored-mapping");
        await ClickControlAsync(cdp, process, GlSection + "[data-action=\"remap-gl\"]", outcome, cancellationToken).ConfigureAwait(false);
        await FindControlPointAsync(cdp, process, GlSection + "[data-approval-choice]", cancellationToken).ConfigureAwait(false);
        await CaptureScreenshotAsync(cdp, outcome, cancellationToken).ConfigureAwait(false);
        outcome.RecordStage("exit");
        await ClickControlAsync(cdp, process, "[data-action=\"app-exit\"]", outcome, cancellationToken).ConfigureAwait(false);
        outcome.Assertions.ExitRequested = true;
    }

    private static async Task ExecuteValidationAutoOutputsAsync(CdpSession cdp, OwnedGuiRun ownedRun,
        Process process, GuiRunOutcome outcome, CancellationToken cancellationToken)
    {
        await OpenMappingFixtureAsync(cdp, ownedRun, process, outcome, cancellationToken).ConfigureAwait(false);
        await ClickControlAsync(cdp, process, "[data-bind=\"step-nav\"] [data-step-index=\"3\"]", outcome, cancellationToken).ConfigureAwait(false);
        await ClickControlAsync(cdp, process, "[data-action=\"run-validate\"]", outcome, cancellationToken).ConfigureAwait(false);
        var first = await WaitForProbeAsync(cdp, process, ValidationOutputProbeScript, value => value,
            probe => ReadBoolean(probe, "reportsReady") && ReadBoolean(probe, "templateReady") && ReadBoolean(probe, "validateEnabled"),
            "application_exited_during_automatic_outputs", cancellationToken).ConfigureAwait(false);
        await WaitForFixtureEventAsync(ownedRun, process, "fill-template-after-auto-export", "template.filled", cancellationToken).ConfigureAwait(false);
        outcome.Assertions.AutomaticValidationReportsCreated = true;
        outcome.Assertions.AutomaticMappingTemplateCreated = true;
        var firstResultId = ReadString(first, "resultId");
        // The template status is shown on the Excel tab; the account mapping card opens on the JET tab.
        await ClickControlAsync(cdp, process, "[data-action=\"toggle-account-excel\"]", outcome, cancellationToken).ConfigureAwait(false);
        await ClickControlAsync(cdp, process, "[data-action=\"run-validate\"]", outcome, cancellationToken).ConfigureAwait(false);
        await WaitForProbeAsync(cdp, process, ValidationOutputProbeScript, value => value,
            probe => ReadString(probe, "resultId") != firstResultId && ReadBoolean(probe, "reportsReady")
                && ReadBoolean(probe, "templateReady") && ReadBoolean(probe, "templateKept") && ReadBoolean(probe, "validateEnabled"),
            "application_exited_during_repeated_validation", cancellationToken).ConfigureAwait(false);
        await WaitForFixtureEventAsync(ownedRun, process, "fill-template-after-auto-export", "template.preserved", cancellationToken).ConfigureAwait(false);
        outcome.Assertions.FilledTemplatePreservedAfterValidation = true;
        // 裁定 2026-10-30-35：會清空分類的「重建科目配對檔」收進「更多」選單，先打開選單才點得到；操作次數因此由 6 次變 7 次。
        await ClickControlAsync(cdp, process, "[aria-controls=\"account-mapping-more\"]", outcome, cancellationToken).ConfigureAwait(false);
        await FindControlPointAsync(cdp, process, "[data-action=\"download-account-mapping-template\"]", cancellationToken).ConfigureAwait(false);
        await CaptureScreenshotAsync(cdp, outcome, cancellationToken).ConfigureAwait(false);
        await ClickControlAsync(cdp, process, "[data-action=\"app-exit\"]", outcome, cancellationToken).ConfigureAwait(false);
        outcome.Assertions.ExitRequested = true;
    }

    private static async Task ExecuteStartupSmokeAsync(
        CdpSession cdp,
        Process process,
        GuiRunOutcome outcome,
        CancellationToken cancellationToken)
    {
        // 啟動時「讀取案件清單」還在進行，「結束 JET」依設計只提示作業進行中、不結束（ui-core.js 的 exitApp）。
        // 原本直接用初始探測的座標點擊，清單載入較慢時點擊被擋下，程式不退出，情境逾時
        // （當時有兩次執行這樣失敗）。
        // 改成先等作業結束、再依按鈕目前的位置點擊；仍要求按下後程式自行退出。
        await WaitForProbeAsync(cdp, process,
            "({idle:!window.JetStore.getState().busy,busyLabel:window.JetStore.getState().busyLabel})",
            value => value,
            value => ReadBoolean(value, "idle"),
            "application_exited_before_exit",
            cancellationToken,
            value => outcome.LastFilterProbe = value.Clone()).ConfigureAwait(false);
        await ClickControlAsync(cdp, process, "[data-action=\"app-exit\"]", outcome, cancellationToken)
            .ConfigureAwait(false);
        outcome.Assertions.ExitRequested = true;
    }

    private static async Task ExecuteSyntheticSqliteCreateAsync(
        CdpSession cdp,
        OwnedGuiRun ownedRun,
        Process process,
        GuiRunner.UiProbe initialUi,
        GuiRunOutcome outcome,
        CancellationToken cancellationToken)
    {
        var suffix = ownedRun.RunId[..12];
        var projectName = "AgentGui-" + suffix;
        const string periodStart = "2025-01-01";
        const string periodEnd = "2025-12-31";

        await ClickAsync(
            cdp,
            initialUi.NewProjectX,
            initialUi.NewProjectY,
            outcome,
            cancellationToken).ConfigureAwait(false);

        var form = await WaitForCreateFormAsync(cdp, process, outcome, cancellationToken).ConfigureAwait(false);
        outcome.Assertions.CreateFormVisible = true;

        form = await FillTextFieldAsync(
            cdp, process, form, CreateField.ProjectName, projectName, outcome, cancellationToken)
            .ConfigureAwait(false);
        form = await FillDateFieldAsync(
            cdp, process, form, CreateField.PeriodStart, periodStart, outcome, cancellationToken)
            .ConfigureAwait(false);
        form = await FillDateFieldAsync(
            cdp, process, form, CreateField.PeriodEnd, periodEnd, outcome, cancellationToken)
            .ConfigureAwait(false);

        outcome.Assertions.RequiredFieldsEntered =
            form.ProjectName.Value == projectName
            && form.ProjectCode.Value.Length == 0
            && form.ClientName.Value.Length == 0
            && form.PeriodStart.Value == periodStart
            && form.PeriodEnd.Value == periodEnd;
        // 原本也核對「資料儲存方式」預設選 SQLite（sqliteSelected）。這一欄隨 DuckDB 與 SQL Server 移除，
        // 建案一律是 SQLite（裁定 2026-11-06-08）；案件確實是 SQLite，由下面核對 jet.db 與 project.json。
        if (!outcome.Assertions.RequiredFieldsEntered)
        {
            throw new GuiCheckException("create_form_values_invalid");
        }

        await ClickControlAsync(cdp, process, "[data-bind=\"create-form\"] [type=\"submit\"]", outcome, cancellationToken)
            .ConfigureAwait(false);
        var created = await WaitForCreatedProjectAsync(cdp, process, projectName, cancellationToken)
            .ConfigureAwait(false);
        outcome.Assertions.ProjectCreated = created.FormAbsent;
        outcome.Assertions.ImportStepVisible = created.ImportStepVisible
            && created.CaseStepText == "匯入資料";
        outcome.Assertions.ProjectNameVisible = created.CaseIdVisible
            && created.CaseIdText == projectName;
        if (!outcome.Assertions.ProjectCreated
            || !outcome.Assertions.ImportStepVisible
            || !outcome.Assertions.ProjectNameVisible)
        {
            throw new GuiCheckException("created_project_ui_invalid");
        }

        ValidateSyntheticProjectFiles(ownedRun, projectName, outcome.Assertions);
        await CaptureScreenshotAsync(cdp, outcome, cancellationToken).ConfigureAwait(false);

        await ClickAsync(cdp, created.ExitX, created.ExitY, outcome, cancellationToken)
            .ConfigureAwait(false);
        outcome.Assertions.ExitRequested = true;
    }

    // 「已確認配對」和 PBC-GL 都顯示同一批來源資料。先量兩張表的資料列，避開表頭、捲軸與下方空白。
    private const string MappingScrollProbe = """
        (() => {
          const content = document.querySelector('[data-bind=content]');
          const grid = document.querySelector('[data-bind=mapping-gl] .mapping-summary .map-grid-wrap');
          const preview = document.querySelector('.data-preview__body');
          const viewport = innerWidth;
          if (!content || !grid?.querySelector('.map-grid__data') || !preview?.querySelector('tbody td')
            || !document.querySelector('.data-preview [data-ds=pbcGl][aria-selected=true]')) {
            return { ready:false, viewport };
          }
          const g = grid.getBoundingClientRect(), p = preview.getBoundingClientRect();
          const gr = grid.querySelector('tbody').getBoundingClientRect();
          const pr = preview.querySelector('tbody').getBoundingClientRect();
          const top = Math.max(gr.top, pr.top, 0);
          const bottom = Math.min(gr.bottom, pr.bottom, g.top + grid.clientHeight, p.top + preview.clientHeight, innerHeight);
          const y = Math.round((top + bottom) / 2);
          const gridX = Math.ceil(g.left + 0.5), previewX = Math.ceil(p.left + 0.5);
          // 捲動時最上層是用來停止捲動的透明區域。分別核對起點與下方實際顯示的資料列。
          const anchor = document.querySelector('.table-scroll-anchor');
          const mark = anchor?.getBoundingClientRect();
          const hit = x => document.elementsFromPoint(x, y).find(node => node !== anchor);
          const overRows = (box, x) => box.contains(hit(x)) && box.contains(hit(x + 16)?.closest('tbody td') ?? null);
          const gridRange = grid.scrollWidth - grid.clientWidth, previewRange = preview.scrollWidth - preview.clientWidth;
          return {
            ready: viewport > 1200 && viewport < 1260 && gridRange > 100 && previewRange > 100
              && p.width > 300 && !preview.closest('.data-preview').getAnimations().some(a => a.playState === 'running'),
            viewport, pixelRatio:devicePixelRatio, gridRange, previewRange,
            active: !!mark, invisible: !!mark && mark.width === 0 && mark.height === 0,
            originX:mark ? mark.left + mark.width / 2 : 0, originY:mark ? mark.top + mark.height / 2 : 0,
            gridX, previewX, y, top, bottom, alignY:Math.round((gr.top + gr.bottom - pr.top - pr.bottom) / 2),
            overlap:bottom - top > 8 && overRows(grid, gridX) && overRows(preview, previewX),
            gridLeft:grid.scrollLeft, previewLeft:preview.scrollLeft, gridTop:grid.scrollTop, previewTop:preview.scrollTop,
            contentLeft:content.scrollLeft, contentTop:content.scrollTop
          };
        })()
        """;

    private static async Task CheckMappingScrollAsync(CdpSession cdp, Process process, GuiRunOutcome outcome,
        CancellationToken ct)
    {
        async Task<JsonElement> Layout(bool requireOverlap)
        {
            var timer = Stopwatch.StartNew();
            string? last = null;
            return await WaitForProbeAsync(cdp, process, MappingScrollProbe, value => value, probe =>
            {
                if (timer.Elapsed > TimeSpan.FromSeconds(8))
                    throw new GuiCheckException(requireOverlap ? "mapping_preview_rows_not_aligned" : "mapping_preview_tables_unavailable");
                var current = probe.GetRawText();
                var settled = current == last;
                last = current;
                return settled && ReadBoolean(probe, "ready") && (!requireOverlap || ReadBoolean(probe, "overlap"));
            }, "application_exited_during_mapping_scroll", ct, probe => outcome.LastMappingProbe = probe);
        }

        outcome.RecordStage("mapping-preview-scroll");
        await ClickControlAsync(cdp, process, ".data-preview__rail", outcome, ct);
        var anchor = await FindControlPointAsync(cdp, process, GlSection + ".mapping-summary__status", ct);
        var original = await Layout(false);
        outcome.RecordAction();
        await cdp.ScrollAsync(ReadDouble(anchor, "x"), ReadDouble(anchor, "y"), 0, ReadDouble(original, "alignY"), ct);

        async Task<bool> Scroll(bool preview, bool hold)
        {
            var before = await Layout(true);
            var target = preview ? "previewLeft" : "gridLeft";
            var other = preview ? "gridLeft" : "previewLeft";
            var x = ReadDouble(before, preview ? "previewX" : "gridX");
            var y = ReadDouble(before, "y");
            var direction = hold ? 1 : -1;
            async Task<double> Measure(bool active)
            {
                var now = await cdp.EvaluateAsync(MappingScrollProbe, ct);
                outcome.LastMappingProbe = new { target, hold, before, now };
                if (ReadBoolean(now, "active") != active)
                    throw new GuiCheckException(active ? "mapping_middle_scroll_not_active" : "mapping_middle_scroll_still_active");
                if (active && (Math.Abs(ReadDouble(now, "originX") - x) > 1 || Math.Abs(ReadDouble(now, "originY") - y) > 1))
                    throw new GuiCheckException("mapping_middle_scroll_wrong_origin");
                if (active && !ReadBoolean(now, "invisible"))
                    throw new GuiCheckException("mapping_middle_scroll_visible_marker");
                if (!ReadBoolean(now, "overlap") || ReadDouble(now, other) != ReadDouble(before, other)
                    || ReadDouble(now, "contentLeft") != ReadDouble(before, "contentLeft")
                    || ReadDouble(now, "contentTop") != ReadDouble(before, "contentTop")
                    || ReadDouble(now, "gridTop") != ReadDouble(before, "gridTop")
                    || ReadDouble(now, "previewTop") != ReadDouble(before, "previewTop")
                    || ReadDouble(now, "previewX") != ReadDouble(before, "previewX"))
                    throw new GuiCheckException(preview ? "preview_middle_scroll_moved_mapping_or_layout"
                        : "mapping_middle_scroll_moved_preview_or_layout");
                return direction * (ReadDouble(now, target) - ReadDouble(before, target));
            }

            // 按住往右捲，放開後應停止。再從同一側點放中鍵往左移出表格，直到按下 Escape。
            outcome.RecordAction();
            await cdp.MiddleScrollAsync(x, y, direction * 96, hold, async () =>
            {
                var timer = Stopwatch.StartNew();
                while (await Measure(active: true) < 48 && timer.Elapsed < TimeSpan.FromSeconds(2))
                    await Task.Delay(50, ct);
            }, ct);
            if (!hold) await PressKeyAsync(cdp, "Escape", outcome, ct);
            await Task.Delay(120, ct);
            var stopped = await Measure(active: false);
            await Task.Delay(150, ct);
            var final = await Measure(active: false);
            outcome.MappingScrolls.Add(outcome.LastMappingProbe!);
            if (final != stopped) throw new GuiCheckException("mapping_middle_scroll_did_not_stop");
            return final > 20;
        }

        foreach (var hold in new[] { true, false })
        {
            var previewMoved = await Scroll(preview: true, hold);
            var gridMoved = await Scroll(preview: false, hold);
            if (!previewMoved && !gridMoved)
                throw new GuiCheckException(hold ? "middle_hold_scroll_not_observed" : "middle_click_scroll_not_observed");
            if (!previewMoved) throw new GuiCheckException("preview_edge_middle_scroll_not_observed");
            if (!gridMoved) throw new GuiCheckException("mapping_edge_middle_scroll_not_observed");
        }

        var aligned = await Layout(true);
        outcome.RecordAction();
        await cdp.ScrollAsync(ReadDouble(aligned, "gridX") + 16, ReadDouble(aligned, "y"), 0,
            ReadDouble(original, "contentTop") - ReadDouble(aligned, "contentTop"), ct);
        await ClickControlAsync(cdp, process, ".data-preview__collapse", outcome, ct);
        outcome.Assertions.MappingPreviewScrollIsolated = true;
    }

    private static async Task ExecuteMappingRequiredSyncAsync(
        CdpSession cdp,
        OwnedGuiRun ownedRun,
        Process process,
        GuiRunOutcome outcome,
        CancellationToken cancellationToken)
    {
        outcome.RecordStage("mapping-fixture-open");
        ResizeFilterWindow(1560, 1100);
        await WaitForFixtureEventAsync(
            ownedRun,
            process,
            "seed-mapping-ready-project",
            "seed.completed",
            cancellationToken).ConfigureAwait(false);
        _ = await WaitForPointAsync(
            cdp,
            process,
            MappingPickerProbeScript,
            "visible",
            "application_exited_before_mapping_fixture",
            cancellationToken).ConfigureAwait(false);
        await ClickControlAsync(cdp, process,
            "[data-action=\"picker-open\"][data-project-id=\"agent-gui-mapping-ready\"]", outcome, cancellationToken).ConfigureAwait(false);

        outcome.RecordStage("mapping-navigation");
        _ = await WaitForMappingNavigationAsync(
            cdp,
            process,
            cancellationToken).ConfigureAwait(false);
        await ClickControlAsync(cdp, process, "[data-bind=\"step-nav\"] [data-step-index=\"2\"]", outcome, cancellationToken).ConfigureAwait(false);

        _ = await WaitForMappingStepAsync(
            cdp,
            process,
            probe => ReadBoolean(probe, "visible")
                && ReadBoolean(probe, "remapVisible"),
            cancellationToken, outcome).ConfigureAwait(false);
        outcome.Assertions.MappingProjectLoaded = true;

        await CheckMappingScrollAsync(cdp, process, outcome, cancellationToken).ConfigureAwait(false);

        outcome.RecordStage("mapping-remap");
        await ClickControlAsync(cdp, process, GlSection + "[data-action=\"remap-gl\"]", outcome, cancellationToken).ConfigureAwait(false);
        var suggested = await WaitForMappingStepAsync(
            cdp,
            process,
            probe => ReadInt32(probe, "missingCount") == 0
                && !string.IsNullOrWhiteSpace(ReadString(probe, "selectValue")),
            cancellationToken, outcome).ConfigureAwait(false);
        outcome.Assertions.MappingBaselineReady = true;
        var baselineCommitDisabled = ReadBoolean(suggested, "commitDisabled");
        var focusKey = ReadString(suggested, "selectFocusKey");
        if (string.IsNullOrWhiteSpace(focusKey))
        {
            throw new GuiCheckException("mapping_focus_key_missing");
        }

        // 裁定 2026-10-02-01：借方代碼改值後不先離開輸入框，直接用滑鼠點一次「重新確認配對」，
        // 後端就要完成配對。舊版在失焦時重建整步，按鈕在按下與放開之間被換掉，第一次點擊沒有送出。
        // 已確認配對只在 mapping.commit.gl 成功後寫入，所以用它的借方代碼判定後端已收到這次確認。
        outcome.RecordStage("mapping-literal-direct-commit");
        // 借、貸兩碼要明確且不同；舊測把借方1改0會和貸方0重複，應被拒絕。
        // 首次失敗留在當時的驗證紀錄。
        // 先用四個真鍵鼠動作把貸方0改1，再沿原借方1改0的一擊提交測試；不放寬期限或預算。
        await ClickControlAsync(cdp, process, GlSection + "input[data-mapping-key=\"drCrCreditCode\"]", outcome, cancellationToken)
            .ConfigureAwait(false);
        await PressKeyAsync(cdp, "End", outcome, cancellationToken).ConfigureAwait(false);
        await PressKeyAsync(cdp, "Backspace", outcome, cancellationToken).ConfigureAwait(false);
        outcome.RecordAction();
        await cdp.TypeTextAsync("1", cancellationToken).ConfigureAwait(false);
        _ = await WaitForMappingStepAsync(
            cdp,
            process,
            probe => ReadBoolean(probe, "creditLiteralFocused") && ReadString(probe, "creditLiteralValue") == "1"
                && ReadString(probe, "committedDebitCode") == "1" && ReadString(probe, "committedCreditCode") == "0",
            cancellationToken, outcome).ConfigureAwait(false);
        await ClickControlAsync(cdp, process, GlSection + "input[data-mapping-key=\"drCrDebitCode\"]", outcome, cancellationToken)
            .ConfigureAwait(false);
        await PressKeyAsync(cdp, "End", outcome, cancellationToken).ConfigureAwait(false);
        await PressKeyAsync(cdp, "Backspace", outcome, cancellationToken).ConfigureAwait(false);
        outcome.RecordAction();
        await cdp.TypeTextAsync("0", cancellationToken).ConfigureAwait(false);
        _ = await WaitForMappingStepAsync(
            cdp,
            process,
            probe => ReadBoolean(probe, "literalFocused") && ReadString(probe, "literalValue") == "0"
                && ReadString(probe, "creditLiteralValue") == "1"
                && ReadString(probe, "committedDebitCode") == "1" && ReadString(probe, "committedCreditCode") == "0"
                && !ReadBoolean(probe, "commitDisabled"),
            cancellationToken, outcome).ConfigureAwait(false);
        await ClickControlAsync(cdp, process, GlSection + "[data-action=\"commit-gl\"]", outcome, cancellationToken)
            .ConfigureAwait(false);
        // 只點一次；有限時間內沒有完成確認就判定第一次點擊遺失，不補點第二次。期限在判定函式內檢查，
        // 不取消 CDP 連線上的讀取，避免中途取消把連線一起中止。
        var firstClickDeadline = Stopwatch.StartNew();
        _ = await WaitForMappingStepAsync(
            cdp,
            process,
            probe =>
            {
                if (ReadString(probe, "committedDebitCode") == "0" && ReadString(probe, "committedCreditCode") == "1"
                    && ReadBoolean(probe, "remapVisible")) { return true; }
                if (firstClickDeadline.Elapsed > TimeSpan.FromSeconds(20))
                {
                    throw new GuiCheckException("mapping_literal_first_click_lost");
                }
                return false;
            },
            cancellationToken, outcome).ConfigureAwait(false);
        outcome.Assertions.LiteralCommitFirstClick = true;

        await ClickControlAsync(cdp, process, GlSection + "[data-action=\"remap-gl\"]", outcome, cancellationToken).ConfigureAwait(false);
        _ = await WaitForMappingStepAsync(
            cdp,
            process,
            probe => ReadInt32(probe, "missingCount") == 0
                && !string.IsNullOrWhiteSpace(ReadString(probe, "selectValue"))
                && ReadBoolean(probe, "commitDisabled") == baselineCommitDisabled,
            cancellationToken, outcome).ConfigureAwait(false);

        const string requiredSelect = GlSection + ".mapping-table__row.is-required select[data-mapping-key]";
        // 人工驗收的清空和補回：做兩次，每次核對缺漏、按鈕與焦點。原本十次，裁定 2026-10-15-01
        // 減為兩次：全程只在前端，逐欄同步另有前端測試；這裡保留真實鍵盤與 WebView2 焦點的檢查。
        outcome.RecordStage("mapping-two-roundtrips");
        for (var cycle = 0; cycle < 2; cycle++)
        {
            await ClickControlAsync(cdp, process, requiredSelect, outcome, cancellationToken).ConfigureAwait(false);
            await PressKeyAsync(cdp, "Home", outcome, cancellationToken).ConfigureAwait(false);
            await PressKeyAsync(cdp, "Enter", outcome, cancellationToken).ConfigureAwait(false);
            var incomplete = await WaitForMappingStepAsync(
                cdp,
                process,
                probe => string.IsNullOrEmpty(ReadString(probe, "selectValue"))
                    && ReadBoolean(probe, "commitDisabled")
                    && ReadInt32(probe, "missingCount") == 1,
                cancellationToken, outcome).ConfigureAwait(false);
            outcome.Assertions.RequiredRailBecameIncomplete = true;

            await ClickControlAsync(cdp, process, requiredSelect, outcome, cancellationToken).ConfigureAwait(false);
            await PressKeyAsync(cdp, "ArrowDown", outcome, cancellationToken).ConfigureAwait(false);
            await PressKeyAsync(cdp, "Enter", outcome, cancellationToken).ConfigureAwait(false);
            var recovered = await WaitForMappingStepAsync(
                cdp,
                process,
                probe => !string.IsNullOrWhiteSpace(ReadString(probe, "selectValue"))
                    && ReadInt32(probe, "missingCount") == 0
                    && ReadBoolean(probe, "commitDisabled") == baselineCommitDisabled,
                cancellationToken, outcome).ConfigureAwait(false);
            outcome.Assertions.RequiredRailRecovered = true;
            outcome.Assertions.MappingFocusPreserved =
                ReadBoolean(incomplete, "selectFocused")
                && ReadBoolean(recovered, "selectFocused")
                && ReadString(incomplete, "selectFocusKey") == focusKey
                && ReadString(recovered, "selectFocusKey") == focusKey;
            if (!outcome.Assertions.MappingFocusPreserved)
            {
                throw new GuiCheckException("mapping_focus_not_preserved");
            }

        }

        outcome.RecordStage("mapping-exit");
        await ClickControlAsync(cdp, process, "[data-action=\"app-exit\"]", outcome, cancellationToken).ConfigureAwait(false);
        outcome.Assertions.ExitRequested = true;
    }

    private static async Task ExecuteEditedReportStillLoadsAsync(
        CdpSession cdp,
        OwnedGuiRun ownedRun,
        Process process,
        GuiRunOutcome outcome,
        CancellationToken cancellationToken)
    {
        // 預設審計員可信：工作底稿在 JET 之外被改過、舊版輸出紀錄檔還留著，案件仍要能開。
        const string projectId = "agent-gui-edited-report";
        await WaitForFixtureEventAsync(
            ownedRun,
            process,
            "seed-edited-report-project",
            "seed.completed",
            cancellationToken).ConfigureAwait(false);
        var picker = await WaitForPointAsync(
            cdp,
            process,
            EditedReportPickerProbeScript,
            "visible",
            "application_exited_before_edited_report_fixture",
            cancellationToken).ConfigureAwait(false);
        await ClickAsync(
            cdp,
            ReadDouble(picker, "x"),
            ReadDouble(picker, "y"),
            outcome,
            cancellationToken).ConfigureAwait(false);

        var exportStep = await WaitForEditedReportStepAsync(
            cdp,
            process,
            probe => ReadInt32(probe, "reportCount") > 0
                && ReadBoolean(probe, "modifiedOutsideVisible"),
            cancellationToken).ConfigureAwait(false);
        outcome.Assertions.EditedReportLoaded = !ReadBoolean(exportStep, "pickerFeedbackVisible");
        outcome.Assertions.ModifiedOutsideVisible = ReadBoolean(exportStep, "modifiedOutsideVisible");
        outcome.Assertions.WorkingPaperExportEnabled = ReadBoolean(exportStep, "workingPaperExportEnabled");
        outcome.Assertions.CleanupPanelAbsent = ReadBoolean(exportStep, "cleanupPanelAbsent");
        if (!outcome.Assertions.EditedReportLoaded)
        {
            throw new GuiCheckException("edited_report_load_feedback_visible");
        }
        if (!outcome.Assertions.ModifiedOutsideVisible
            || !outcome.Assertions.WorkingPaperExportEnabled
            || !outcome.Assertions.CleanupPanelAbsent)
        {
            throw new GuiCheckException("edited_report_workflow_contract_failed");
        }

        outcome.Assertions.WorkingPaperHistoryVisible = ReadInt32(exportStep, "reportCount") == 50
            && ReadInt32(exportStep, "historicalCount") == 50
            && ReadInt32(exportStep, "totalWorkingPaperCount") == 52;
        outcome.Assertions.HistoryDoesNotCompleteCurrentRun = !ReadBoolean(exportStep, "completionVisible");
        outcome.Assertions.OldVersionRevealAvailable = ReadBoolean(exportStep, "oldVersionRevealAvailable");
        outcome.Assertions.MissingVersionRevealDisabled = ReadBoolean(exportStep, "missingVersionRevealDisabled");
        if (!outcome.Assertions.WorkingPaperHistoryVisible || !outcome.Assertions.HistoryDoesNotCompleteCurrentRun
            || !outcome.Assertions.OldVersionRevealAvailable || !outcome.Assertions.MissingVersionRevealDisabled)
        {
            throw new GuiCheckException("working_paper_history_before_export_failed");
        }
        await ClickControlAsync(cdp, process, "[data-history-page=\"1\"]", outcome, cancellationToken).ConfigureAwait(false);
        await WaitForEditedReportStepAsync(cdp, process,
            probe => ReadInt32(probe, "reportCount") == 2 && ReadInt32(probe, "historicalCount") == 2
                && ReadBoolean(probe, "previousPageEnabled") && !ReadBoolean(probe, "nextPageEnabled"),
            cancellationToken).ConfigureAwait(false);
        await ClickControlAsync(cdp, process, "[data-history-page=\"-1\"]", outcome, cancellationToken).ConfigureAwait(false);
        await WaitForEditedReportStepAsync(cdp, process,
            probe => ReadInt32(probe, "reportCount") == 50 && !ReadBoolean(probe, "previousPageEnabled"),
            cancellationToken).ConfigureAwait(false);
        await ClickControlAsync(cdp, process, "[data-action=\"export-working-paper\"]", outcome, cancellationToken).ConfigureAwait(false);
        exportStep = await WaitForEditedReportStepAsync(cdp, process,
            probe => ReadInt32(probe, "reportCount") == 50 && ReadInt32(probe, "totalWorkingPaperCount") == 53
                && ReadBoolean(probe, "completionVisible"),
            cancellationToken).ConfigureAwait(false);
        outcome.Assertions.WorkingPaperHistoryRetainedAfterExport = ReadInt32(exportStep, "historicalCount") == 49
            && ReadInt32(exportStep, "totalHistoricalCount") == 52
            && ReadBoolean(exportStep, "oldVersionRevealAvailable") && ReadBoolean(exportStep, "missingVersionRevealDisabled");
        outcome.Assertions.NewestWorkingPaperFirst = ReadBoolean(exportStep, "newestCurrentFirst");
        if (!outcome.Assertions.WorkingPaperHistoryRetainedAfterExport || !outcome.Assertions.NewestWorkingPaperFirst)
        {
            throw new GuiCheckException("working_paper_history_after_export_failed");
        }
        await ClickControlAsync(cdp, process, "[data-history-page=\"1\"]", outcome, cancellationToken).ConfigureAwait(false);
        await WaitForEditedReportStepAsync(cdp, process,
            probe => ReadInt32(probe, "reportCount") == 3 && ReadInt32(probe, "historicalCount") == 3
                && ReadBoolean(probe, "previousPageEnabled") && !ReadBoolean(probe, "nextPageEnabled"),
            cancellationToken).ConfigureAwait(false);
        await ClickControlAsync(cdp, process, "[data-history-page=\"-1\"]", outcome, cancellationToken).ConfigureAwait(false);
        exportStep = await WaitForEditedReportStepAsync(cdp, process,
            probe => ReadInt32(probe, "reportCount") == 50 && ReadBoolean(probe, "newestCurrentFirst"),
            cancellationToken).ConfigureAwait(false);
        outcome.Assertions.WorkingPaperHistoryPaginationVerified = true;

        if (!ReadBoolean(exportStep, "exportVisible"))
        {
            // 訊息面板預設收合，展開才看得到「輸出支援日誌」。
            await ClickAsync(
                cdp,
                ReadDouble(exportStep, "railX"),
                ReadDouble(exportStep, "railY"),
                outcome,
                cancellationToken).ConfigureAwait(false);
            exportStep = await WaitForEditedReportStepAsync(
                cdp,
                process,
                probe => ReadBoolean(probe, "exportReady"),
                cancellationToken).ConfigureAwait(false);
        }

        outcome.Assertions.SupportExportAvailable = ReadBoolean(exportStep, "exportVisible");
        await ClickAsync(
            cdp,
            ReadDouble(exportStep, "exportX"),
            ReadDouble(exportStep, "exportY"),
            outcome,
            cancellationToken).ConfigureAwait(false);
        var exported = await WaitForEditedReportStepAsync(
            cdp,
            process,
            probe => ReadBoolean(probe, "supportLogMessageVisible"),
            cancellationToken).ConfigureAwait(false);

        ValidateSupportLog(ownedRun, projectId, outcome.Assertions);

        await ClickAsync(
            cdp,
            ReadDouble(exported, "exitX"),
            ReadDouble(exported, "exitY"),
            outcome,
            cancellationToken).ConfigureAwait(false);
        outcome.Assertions.ExitRequested = true;
    }

    private static async Task<CreateFormProbe> FillTextFieldAsync(
        CdpSession cdp,
        Process process,
        CreateFormProbe form,
        CreateField field,
        string expected,
        GuiRunOutcome outcome,
        CancellationToken cancellationToken)
    {
        var target = form.Get(field);
        EnsureEmptyVisibleField(target);
        await ClickAsync(cdp, target.X, target.Y, outcome, cancellationToken).ConfigureAwait(false);
        outcome.RecordAction();
        await cdp.TypeTextAsync(expected, cancellationToken).ConfigureAwait(false);
        return await WaitForFieldValueAsync(cdp, process, form, field, expected, outcome, cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<CreateFormProbe> FillDateFieldAsync(
        CdpSession cdp,
        Process process,
        CreateFormProbe form,
        CreateField field,
        string expected,
        GuiRunOutcome outcome,
        CancellationToken cancellationToken)
    {
        var target = form.Get(field);
        EnsureEmptyVisibleField(target);
        await ClickAsync(cdp, target.X, target.Y, outcome, cancellationToken).ConfigureAwait(false);
        outcome.RecordAction();
        await cdp.TypeDateAsync(expected, cancellationToken).ConfigureAwait(false);
        return await WaitForFieldValueAsync(cdp, process, form, field, expected, outcome, cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task ClickAsync(
        CdpSession cdp,
        double x,
        double y,
        GuiRunOutcome outcome,
        CancellationToken cancellationToken)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || x <= 0 || y <= 0)
        {
            throw new GuiInfrastructureException("click_target_invalid");
        }

        outcome.RecordAction();
        await cdp.ClickAsync(x, y, cancellationToken).ConfigureAwait(false);
    }

    // Selectors are fixed by the scenario code. Evaluation only reads geometry; all navigation is real mouse input.
    private static async Task<JsonElement> FindControlPointAsync(CdpSession cdp, Process process,
        string selector, CancellationToken cancellationToken, Action<JsonElement>? observed = null)
    {
        var script = Probe("""
            (function () {
              /* shared GUI helpers */
              var element = document.querySelector(SELECTOR);
              if (!visible(element)) { return { exists: false, selector: SELECTOR }; }
              // 還有會把這個控制項推開的動畫在播時先不點：控制項本身或外層在位移，或排在它前面的元素正在長高或收起。
              // 這類動畫開頭可能有一段延遲，延遲期間位置不動，連量兩次一樣也不代表已經停好。2026-12-03 案件到工作底稿的情境
              // 量完「開始匯入」的位置後，待匯入清單才開始長出來，把按鈕往下推了約 97px，點擊落在第一列的「納入」勾選框上，
              // 匯入沒有開始，連續單跑五次有一次因此逾時。不會停的動畫（例如不定進度條）不列入，否則會一直等下去。
              var moving = typeof document.getAnimations === 'function' && document.getAnimations().some(function (animation) {
                if (animation.playState !== 'running' && !animation.pending) { return false; }
                var effect = animation.effect;
                var node = effect && effect.target;
                if (!node || !node.isConnected || typeof effect.getComputedTiming !== 'function'
                  || !isFinite(effect.getComputedTiming().endTime)) { return false; }
                var frames = typeof effect.getKeyframes === 'function' ? effect.getKeyframes() : [];
                var animates = function (keys) {
                  return frames.some(function (frame) { return keys.some(function (key) { return key in frame; }); });
                };
                var holdsElement = node === element || node.contains(element);
                var precedesElement = !!(node.compareDocumentPosition(element) & Node.DOCUMENT_POSITION_FOLLOWING);
                return ((holdsElement || precedesElement) && !effect.pseudoElement
                    && animates(['height', 'minHeight', 'maxHeight', 'width', 'minWidth', 'flexBasis', 'marginTop', 'marginBottom',
                      'marginLeft', 'marginRight', 'paddingTop', 'paddingBottom', 'top', 'left']))
                  || (holdsElement && !effect.pseudoElement && animates(['transform', 'translate', 'scale']));
              });
              // 加入條件時，中欄隨標籤逐格捲動。這段位移沒有登記在 getAnimations()。
              var scrolling = element.closest('[data-bind="content"]') && document.querySelector('.arrival-token');
              if (moving || scrolling) { return { exists: true, ready: false, moving: true, selector: SELECTOR }; }
              var rect = element.getBoundingClientRect();
              var x = rect.left + rect.width / 2;
              var y = rect.top + rect.height / 2;
              var hit = x > 0 && y > 0 && x < innerWidth && y < innerHeight ? document.elementFromPoint(x, y) : null;
              if (hit && (hit === element || element.contains(hit))) {
                return { exists: true, ready: !element.disabled, disabled:element.disabled, selector:SELECTOR, x: x, y: y };
              }
              // A pinned table action column can cover the centre of an otherwise visible
              // sort button. Click only a point actually hit-testing to that same control.
              var sortableHeader = element.matches('button.th-sort,th[data-sort-key]');
              for (var candidateX of (sortableHeader ? [rect.left + Math.min(8, rect.width / 2), rect.right - Math.min(8, rect.width / 2)] : [])) {
                var edgeHit = candidateX > 0 && candidateX < innerWidth && y > 0 && y < innerHeight
                  ? document.elementFromPoint(candidateX, y) : null;
                if (edgeHit && (edgeHit === element || element.contains(edgeHit))) {
                  return { exists: true, ready: !element.disabled, disabled:element.disabled, selector:SELECTOR, x:candidateX, y:y };
                }
              }
              var coveringCell = hit?.closest('th,td');
              var stickyOcclusion = sortableHeader && coveringCell && getComputedStyle(coveringCell).position === 'sticky'
                && coveringCell.closest('table') === element.closest('table');
              for (var parent = element.parentElement; parent; parent = parent.parentElement) {
                var box = parent.getBoundingClientRect();
                var style = getComputedStyle(parent);
                var horizontal = /auto|scroll/.test(style.overflowX) && parent.scrollWidth > parent.clientWidth
                  && (x < box.left + 8 || x > box.right - 8 || (stickyOcclusion && parent.contains(coveringCell)));
                // 捲動區的上緣可能藏在玻璃標題列下面；scroll-padding 標出被蓋住的那一段，也算看不到。
                var padTop = parseFloat(style.scrollPaddingTop) || 0;
                var padBottom = parseFloat(style.scrollPaddingBottom) || 0;
                var vertical = /auto|scroll/.test(style.overflowY) && parent.scrollHeight > parent.clientHeight
                  && (y < box.top + padTop + 8 || y > box.bottom - padBottom - 8);
                if ((horizontal || vertical) && box.right > 0 && box.bottom > 0 && box.left < innerWidth && box.top < innerHeight) {
                  // 內層捲軸即使在 viewport 內，仍可能完全被外層 content 裁掉。
                  // 滾輪必須落在所有祖先裁切後實際可見的範圍；不可見時先捲外層。
                  var left = Math.max(0, box.left), right = Math.min(innerWidth, box.right);
                  var top = Math.max(0, box.top), bottom = Math.min(innerHeight, box.bottom);
                  for (var clip = parent.parentElement; clip; clip = clip.parentElement) {
                    var clipBox = clip.getBoundingClientRect(), clipStyle = getComputedStyle(clip);
                    if (/auto|scroll|hidden|clip/.test(clipStyle.overflowX)) {
                      left = Math.max(left, clipBox.left); right = Math.min(right, clipBox.right);
                    }
                    if (/auto|scroll|hidden|clip/.test(clipStyle.overflowY)) {
                      top = Math.max(top, clipBox.top); bottom = Math.min(bottom, clipBox.bottom);
                    }
                  }
                  if (right - left < 2 || bottom - top < 2) { continue; }
                  // 滾輪落點要在這個捲動容器裡，而且從落點往上，第一個能往這個方向捲的就是這個容器。落在容器裡另一個
                  // 捲動區上（例如明細表格本身）時，Chromium 會把接連送出的滾輪都交給那個內層捲動區，這個容器一直不動
                  // （2026-10-15 第五步旅程第一次失敗）。
                  // 數字框會攔截滾輪，也不當落點。從可見範圍的中央往上下每隔約 16px 試，每個高度試中間、左緣、右緣；
                  // 都不行才退回第一個在容器裡的點。
                  var scrollsInside = function (target) {
                    for (var node = target; node && node !== parent; node = node.parentElement) {
                      var nodeStyle = getComputedStyle(node);
                      if ((vertical && /auto|scroll/.test(nodeStyle.overflowY) && node.scrollHeight > node.clientHeight)
                        || (horizontal && /auto|scroll/.test(nodeStyle.overflowX) && node.scrollWidth > node.clientWidth)) { return true; }
                    }
                    return false;
                  };
                  var anchorX, anchorY, fallback = null, middle = (top + bottom) / 2, rows = Math.max(1, Math.floor((bottom - top) / 16));
                  var heights = [];
                  for (var row = 0; row <= rows; row++) { heights.push(top + 2 + (bottom - top - 4) * row / rows); }
                  heights.sort(function (a, b) { return Math.abs(a - middle) - Math.abs(b - middle); });
                  heights.some(function (candidateY) {
                    return [(left + right) / 2, left + 4, right - 20].some(function (candidateX) {
                      var target = document.elementFromPoint(candidateX, candidateY);
                      if (!target || !(target === parent || parent.contains(target)) || target.closest('input[type=number]')) { return false; }
                      if (scrollsInside(target)) { fallback = fallback || [candidateX, candidateY]; return false; }
                      anchorX = candidateX; anchorY = candidateY;
                      return true;
                    });
                  });
                  if (anchorX === undefined && fallback) { anchorX = fallback[0]; anchorY = fallback[1]; }
                  if (anchorX === undefined) { continue; }
                  return { exists: true, ready: false, x: anchorX, y: anchorY,
                    selector:SELECTOR, disabled:element.disabled, target:[rect.x,rect.y,rect.width,rect.height], parent:parent.className,
                    box:[box.x,box.y,box.width,box.height], scroll:[parent.scrollLeft,parent.scrollTop,parent.scrollWidth,parent.scrollHeight,parent.clientWidth,parent.clientHeight],
                    hit:hit?.className,
                    deltaX: horizontal ? Math.max(-4000, Math.min(4000, x - anchorX)) : 0,
                    deltaY: vertical ? Math.max(-4000, Math.min(4000, y - anchorY)) : 0 };
                }
              }
              return { exists: true, ready: false, selector:SELECTOR, disabled:element.disabled, target:[rect.x,rect.y,rect.width,rect.height], hit:hit?.className,
                hitTag:hit?.tagName, hitMarkup:hit?.outerHTML.slice(0,240), stickyOcclusion:!!stickyOcclusion,
                busy:window.JetStore?.getState().busy, busyLabel:window.JetStore?.getState().busyLabel };
            })()
            """.Replace("SELECTOR", JsonSerializer.Serialize(selector), StringComparison.Ordinal));
        var scrollCount = 0;
        var obscuredPolls = 0;
        var previousX = double.NaN;
        var previousY = double.NaN;
        // 滾輪和點擊一樣，要落點與捲動量連續兩次量到一樣才送出。讀完來源值時清單上方的輸入區還在收起，清單一路往上滑；
        // 只量一次就送滾輪，落點會掉到清單下面，捲動的是整個中欄，清單被捲出畫面（2026-10-28 完整 Gui 的回饋流程，
        // 當時第一次失敗；2026-10-14 被 TB 區蓋住的症狀相同，很可能同因）。
        var previousScroll = (X: double.NaN, Y: double.NaN, DeltaX: double.NaN, DeltaY: double.NaN);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ThrowIfExited(process, "application_exited_before_control");
            var probe = await cdp.EvaluateAsync(script, cancellationToken).ConfigureAwait(false);
            observed?.Invoke(probe);
            if (probe.TryGetProperty("hitMarkup", out _) && !ReadBoolean(probe, "busy"))
            {
                if (++obscuredPolls >= 50) throw new GuiCheckException("control_occluded");
            }
            else { obscuredPolls = 0; }
            if (ReadBoolean(probe, "ready") && HasPoint(probe, "x", "y"))
            {
                var x = ReadDouble(probe, "x");
                var y = ReadDouble(probe, "y");
                if (Math.Abs(x - previousX) < 0.5 && Math.Abs(y - previousY) < 0.5) { return probe; }
                previousX = x;
                previousY = y;
            }
            else
            {
                previousX = double.NaN;
                previousY = double.NaN;
            }
            if (HasPoint(probe, "x", "y") && double.IsFinite(ReadDouble(probe, "deltaX"))
                && double.IsFinite(ReadDouble(probe, "deltaY"))
                && (ReadDouble(probe, "deltaX") != 0 || ReadDouble(probe, "deltaY") != 0))
            {
                var scroll = (X: ReadDouble(probe, "x"), Y: ReadDouble(probe, "y"),
                    DeltaX: ReadDouble(probe, "deltaX"), DeltaY: ReadDouble(probe, "deltaY"));
                if (Math.Abs(scroll.X - previousScroll.X) < 0.5 && Math.Abs(scroll.Y - previousScroll.Y) < 0.5
                    && Math.Abs(scroll.DeltaX - previousScroll.DeltaX) < 0.5 && Math.Abs(scroll.DeltaY - previousScroll.DeltaY) < 0.5)
                {
                    if (++scrollCount > 12) { throw new GuiCheckException("control_scroll_limit_exceeded"); }
                    await cdp.ScrollAsync(scroll.X, scroll.Y, scroll.DeltaX, scroll.DeltaY, cancellationToken).ConfigureAwait(false);
                    previousScroll = (double.NaN, double.NaN, double.NaN, double.NaN);
                }
                else { previousScroll = scroll; }
            }
            else { previousScroll = (double.NaN, double.NaN, double.NaN, double.NaN); }
            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task ClickControlAsync(CdpSession cdp, Process process, string selector,
        GuiRunOutcome outcome, CancellationToken cancellationToken)
    {
        var probe = await FindControlPointAsync(cdp, process, selector, cancellationToken,
            probe => outcome.LastFilterProbe = probe.Clone()).ConfigureAwait(false);
        await ClickAsync(cdp, ReadDouble(probe, "x"), ReadDouble(probe, "y"), outcome, cancellationToken).ConfigureAwait(false);
    }

    private static async Task ChooseOptionAsync(CdpSession cdp, Process process, string selector,
        string value, GuiRunOutcome outcome, CancellationToken cancellationToken)
    {
        await ClickControlAsync(cdp, process, selector, outcome, cancellationToken).ConfigureAwait(false);
        // 方向鍵會跳過停用的選項，所以要按幾次是目標前面「能選的」選項個數，不是目標的位置。
        // 2026-10-23 起 GL 沒有配對的欄位在選單裡停用，原本照位置按，子條件選單選到後面的選項
        // （2026-10-28 跨月與巢狀傳票兩個情境都因此第一次失敗，
        // 共兩次執行）。目標本身停用時直接回報，不選到別的選項。
        var optionPosition = await cdp.EvaluateAsync("(function () { var select = document.querySelector(" +
            JsonSerializer.Serialize(selector) + "); if (!select) { return -1; } var enabled = Array.prototype.filter.call(select.options, function (option) { return !option.disabled; });" +
            " var target = Array.prototype.find.call(select.options, function (option) { return option.value === " + JsonSerializer.Serialize(value) + "; });" +
            " return !target ? -1 : target.disabled ? -2 : enabled.indexOf(target); })()", cancellationToken).ConfigureAwait(false);
        if (optionPosition.TryGetInt32(out var position) && position == -2)
        {
            throw new GuiCheckException("closed_select_option_disabled");
        }
        if (!optionPosition.TryGetInt32(out position) || position is < 0 or > 40)
        {
            throw new GuiCheckException("closed_select_option_missing");
        }
        // One bounded keyboard selection gesture, like the existing TypeDate multi-key gesture.
        outcome.RecordAction();
        await cdp.PressKeyAsync("Home", cancellationToken).ConfigureAwait(false);
        for (var step = 0; step < position; step++)
        {
            await cdp.PressKeyAsync("ArrowDown", cancellationToken).ConfigureAwait(false);
        }
        await cdp.PressKeyAsync("Enter", cancellationToken).ConfigureAwait(false);
    }

    private static async Task CaptureScreenshotAsync(CdpSession cdp, GuiRunOutcome outcome,
        CancellationToken cancellationToken)
    {
        if (outcome.Screenshots.Count >= outcome.Scenario.ScreenshotLimit)
        {
            throw new GuiInfrastructureException("screenshot_budget_exceeded");
        }
        outcome.Screenshots.Add(await cdp.CaptureScreenshotAsync(cancellationToken).ConfigureAwait(false));
    }

    private static async Task PressKeyAsync(
        CdpSession cdp,
        string key,
        GuiRunOutcome outcome,
        CancellationToken cancellationToken)
    {
        outcome.RecordAction();
        await cdp.PressKeyAsync(key, cancellationToken).ConfigureAwait(false);
    }

    private static bool HasPoint(JsonElement probe, string x, string y) =>
        double.IsFinite(ReadDouble(probe, x)) && double.IsFinite(ReadDouble(probe, y))
        && ReadDouble(probe, x) > 0 && ReadDouble(probe, y) > 0;

    private static async Task<T> WaitForProbeAsync<T>(
        CdpSession cdp, Process process, string script, Func<JsonElement, T> read,
        Func<T, bool> accepted, string processExitCode, CancellationToken cancellationToken,
        Action<T>? observed = null)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ThrowIfExited(process, processExitCode);
            var probe = read(await cdp.EvaluateAsync(script, cancellationToken).ConfigureAwait(false));
            observed?.Invoke(probe);
            if (accepted(probe)) { return probe; }
            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }
    }

    private static Task<JsonElement> WaitForPointAsync(
        CdpSession cdp, Process process, string script, string visibleProperty,
        string processExitCode, CancellationToken cancellationToken) =>
        WaitForProbeAsync(cdp, process, script, value => value,
            probe => ReadBoolean(probe, visibleProperty) && HasPoint(probe, "x", "y"),
            processExitCode, cancellationToken);

    private static async Task WaitForFixtureEventAsync(
        OwnedGuiRun ownedRun,
        Process process,
        string fixture,
        string expectedEvent,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ThrowIfExited(process, "application_exited_before_fixture_ready");
            var path = ownedRun.FixtureTracePath;
            if (File.Exists(path))
            {
                OwnedGuiRun.RejectReparsePoint(path);
                var info = new FileInfo(path);
                if (info.Length > 65_536)
                {
                    throw new GuiInfrastructureException("fixture_trace_too_large");
                }

                try
                {
                    // Share write access: JET appends to this trace while the driver polls, and an
                    // exclusive read makes the fixture's append fail and lose the event.
                    string text;
                    await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous))
                    using (var reader = new StreamReader(stream))
                    {
                        text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
                    }

                    foreach (var line in text.Split('\n'))
                    {
                        if (string.IsNullOrWhiteSpace(line))
                        {
                            continue;
                        }

                        using var document = JsonDocument.Parse(line);
                        var root = document.RootElement;
                        if (root.TryGetProperty("fixture", out var fixtureProperty)
                            && fixtureProperty.GetString() == fixture
                            && root.TryGetProperty("event", out var eventProperty)
                            && eventProperty.GetString() is { } fixtureEvent)
                        {
                            if (fixtureEvent == "seed.failed")
                            {
                                throw new GuiCheckException("fixture_seed_failed");
                            }
                            if (fixtureEvent == expectedEvent)
                            {
                                return;
                            }
                        }
                    }
                }
                catch (IOException)
                {
                }
                catch (JsonException)
                {
                    // Fixture trace is append-only; a read can catch the writer between bytes.
                }
            }

            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }
    }

    private static Task<JsonElement> WaitForMappingStepAsync(
        CdpSession cdp, Process process, Func<JsonElement, bool> accepted,
        CancellationToken cancellationToken, GuiRunOutcome? outcome = null) =>
        WaitForProbeAsync(cdp, process, MappingStepProbeScript, value => value,
            probe => accepted(probe) && ReadBoolean(probe, "exitVisible") && HasPoint(probe, "exitX", "exitY"),
            "application_exited_during_mapping_sync", cancellationToken, probe =>
            {
                if (outcome is null) { return; }
                outcome.LastMappingProbe = new
                {
                    uiMode = ReadString(probe, "uiMode"),
                    sectionVisible = ReadBoolean(probe, "visible"),
                    remapVisible = ReadBoolean(probe, "remapVisible"),
                    remapInViewport = ReadBoolean(probe, "remapInViewport"),
                    remapHit = ReadBoolean(probe, "remapHit"),
                    selectVisible = ReadBoolean(probe, "selectVisible"),
                    sourceAssigned = !string.IsNullOrWhiteSpace(ReadString(probe, "selectValue")),
                    selectFocused = ReadBoolean(probe, "selectFocused"),
                    commitDisabled = ReadBoolean(probe, "commitDisabled"),
                    missingCount = ReadInt32(probe, "missingCount"),
                    draftFieldCount = ReadInt32(probe, "draftFieldCount"),
                    committedFieldCount = ReadInt32(probe, "committedFieldCount")
                };
            });

    private static Task<JsonElement> WaitForMappingNavigationAsync(
        CdpSession cdp, Process process, CancellationToken cancellationToken) =>
        WaitForProbeAsync(cdp, process, MappingNavigationProbeScript, value => value, probe =>
        {
            if (ReadBoolean(probe, "feedbackVisible")) { throw new GuiCheckException("mapping_project_load_failed"); }
            return ReadBoolean(probe, "workflowVisible") && ReadBoolean(probe, "navVisible")
                && !ReadBoolean(probe, "navDisabled") && HasPoint(probe, "navX", "navY");
        }, "application_exited_before_mapping_navigation", cancellationToken);

    private static Task<JsonElement> WaitForEditedReportStepAsync(
        CdpSession cdp, Process process, Func<JsonElement, bool> accepted,
        CancellationToken cancellationToken) =>
        WaitForProbeAsync(cdp, process, EditedReportStepProbeScript, value => value,
            probe => accepted(probe) && ReadBoolean(probe, "exitVisible") && HasPoint(probe, "exitX", "exitY"),
            "application_exited_during_edited_report_load", cancellationToken);

    private static void ValidateSupportLog(
        OwnedGuiRun ownedRun,
        string projectId,
        GuiAssertions assertions)
    {
        var projectsRoot = Path.GetFullPath(ownedRun.ProjectsRootPath);
        var projectDirectory = Path.GetFullPath(Path.Combine(projectsRoot, projectId));
        if (!Path.GetDirectoryName(projectDirectory)!.Equals(projectsRoot, StringComparison.OrdinalIgnoreCase)
            || !Directory.Exists(projectDirectory))
        {
            throw new GuiCheckException("support_log_project_directory_missing");
        }

        OwnedGuiRun.RejectReparsePoint(projectsRoot);
        OwnedGuiRun.RejectReparsePoint(projectDirectory);
        var files = Directory.GetFiles(projectDirectory, "JET-support-*.txt");
        assertions.SupportLogWritten = files.Length == 1;
        if (!assertions.SupportLogWritten)
        {
            throw new GuiCheckException("support_log_file_count_invalid");
        }

        var file = files[0];
        OwnedGuiRun.RejectReparsePoint(file);
        var info = new FileInfo(file);
        if (info.Length is < 1 or > 1_048_576)
        {
            throw new GuiCheckException("support_log_file_size_invalid");
        }

        var lines = File.ReadAllLines(file)
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .ToArray();
        var eventNames = new List<string>(lines.Length);
        var correlations = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (!root.TryGetProperty("eventName", out var eventName)
                || eventName.ValueKind != JsonValueKind.String)
            {
                throw new GuiCheckException("support_log_line_shape_invalid");
            }

            eventNames.Add(eventName.GetString()!);
            if (root.TryGetProperty("correlationId", out var correlation)
                && correlation.ValueKind == JsonValueKind.String)
            {
                correlations.Add(correlation.GetString()!);
            }
        }

        // 這個關卡防的是「載入被報告檔卡住」與「日誌洩漏檔名或路徑」，不防審計員改檔。
        var text = string.Join('\n', lines).Replace("\\\\", "\\", StringComparison.Ordinal);
        assertions.SupportLogSafe =
            eventNames.Contains("support.snapshot", StringComparer.Ordinal)
            && !eventNames.Contains("action.error", StringComparer.Ordinal)
            && correlations.Count >= 1
            && !text.Contains(projectId, StringComparison.OrdinalIgnoreCase)
            && !text.Contains(projectsRoot, StringComparison.OrdinalIgnoreCase)
            && !text.Contains("WorkingPaper", StringComparison.Ordinal)
            && !text.Contains(".xlsx", StringComparison.OrdinalIgnoreCase)
            && !text.Contains("parameters", StringComparison.OrdinalIgnoreCase);
        if (!assertions.SupportLogSafe)
        {
            throw new GuiCheckException("support_log_content_invalid");
        }
    }

    private static Task<CreateFormProbe> WaitForCreateFormAsync(
        CdpSession cdp, Process process, GuiRunOutcome outcome, CancellationToken cancellationToken) =>
        WaitForProbeAsync(cdp, process, CreateFormProbeScript, ReadCreateFormProbe, probe => probe.IsReady,
            "application_exited_before_create_form", cancellationToken,
            probe => outcome.LastCreateProbe = new { phase = "form-ready", current = probe.Diagnostics });

    private static Task<CreateFormProbe> WaitForFieldValueAsync(
        CdpSession cdp, Process process, CreateFormProbe beforeInput, CreateField field, string expected,
        GuiRunOutcome outcome, CancellationToken cancellationToken) =>
        WaitForProbeAsync(cdp, process, CreateFormProbeScript, ReadCreateFormProbe,
            probe => probe.IsReady && probe.Get(field).Value == expected,
            "application_exited_during_create_form", cancellationToken,
            // GUI failure 112031834-83ece06749ab4a74aece1989cd8d4246: retain only synthetic
            // create fields and bounded UI state. Observe the existing polls without new actions,
            // retries, delays or relaxed acceptance, so late rerenders and missed clicks differ.
            probe => outcome.LastCreateProbe = new
            {
                phase = "field-value", field = field.ToString(), expected,
                beforeInput = beforeInput.Diagnostics, current = probe.Diagnostics
            });

    private static Task<CreatedProjectProbe> WaitForCreatedProjectAsync(
        CdpSession cdp, Process process, string projectName, CancellationToken cancellationToken) =>
        WaitForProbeAsync(cdp, process, CreatedProjectProbeScript, value => new CreatedProjectProbe(
            ReadBoolean(value, "formAbsent"), ReadBoolean(value, "caseStepVisible"), ReadString(value, "caseStepText"),
            ReadBoolean(value, "caseIdVisible"), ReadString(value, "caseIdText"), ReadBoolean(value, "importStepVisible"),
            ReadBoolean(value, "exitButtonVisible"), ReadDouble(value, "exitX"), ReadDouble(value, "exitY")),
            probe => probe.FormAbsent && probe.CaseStepVisible && probe.CaseIdVisible && probe.CaseIdText == projectName
                && probe.ImportStepVisible && probe.ExitButtonVisible && double.IsFinite(probe.ExitX)
                && double.IsFinite(probe.ExitY) && probe.ExitX > 0 && probe.ExitY > 0,
            "application_exited_before_project_created", cancellationToken);

    private static void ValidateSyntheticProjectFiles(
        OwnedGuiRun ownedRun,
        string projectName,
        GuiAssertions assertions)
    {
        var projectsRoot = Path.GetFullPath(ownedRun.ProjectsRootPath);
        var projectRoot = Path.GetFullPath(Path.Combine(projectsRoot, projectName));
        if (!Path.GetDirectoryName(projectRoot)!.Equals(projectsRoot, StringComparison.OrdinalIgnoreCase)
            || !Directory.Exists(projectRoot))
        {
            throw new GuiCheckException("synthetic_project_directory_missing");
        }

        OwnedGuiRun.RejectReparsePoint(projectsRoot);
        OwnedGuiRun.RejectReparsePoint(projectRoot);
        var documentPath = Path.Combine(projectRoot, "project.json");
        var databasePath = Path.Combine(projectRoot, "jet.db");
        assertions.ProjectJsonExists = File.Exists(documentPath);
        assertions.SqliteDatabaseExists = File.Exists(databasePath);
        if (!assertions.ProjectJsonExists || !assertions.SqliteDatabaseExists)
        {
            throw new GuiCheckException("synthetic_project_files_missing");
        }

        OwnedGuiRun.RejectReparsePoint(documentPath);
        OwnedGuiRun.RejectReparsePoint(databasePath);
        var documentInfo = new FileInfo(documentPath);
        var databaseInfo = new FileInfo(databasePath);
        if (documentInfo.Length is < 1 or > MaximumProjectDocumentBytes || databaseInfo.Length < 1)
        {
            throw new GuiCheckException("synthetic_project_files_invalid");
        }

        using var document = JsonDocument.Parse(File.ReadAllBytes(documentPath));
        var root = document.RootElement;
        assertions.StoredProjectMatches =
            ReadRequiredDocumentString(root, "projectId") == projectName
            && ReadRequiredDocumentString(root, "databaseProvider") == "sqlite";
        assertions.StoredOptionalMetadataBlank =
            ReadDocumentStringAllowingEmpty(root, "projectCode").Length == 0
            && ReadDocumentStringAllowingEmpty(root, "clientName").Length == 0;
        assertions.StoredOperatorMatches =
            ReadRequiredDocumentString(root, "operatorId") == "agent-gui";
        if (!assertions.StoredProjectMatches
            || !assertions.StoredOptionalMetadataBlank
            || !assertions.StoredOperatorMatches)
        {
            throw new GuiCheckException("synthetic_project_metadata_invalid");
        }
    }

    private static CreateFormProbe ReadCreateFormProbe(JsonElement value)
    {
        return new CreateFormProbe(
            ReadBoolean(value, "formVisible"),
            ReadField(value, "projectName"),
            ReadField(value, "projectCode"),
            ReadField(value, "clientName"),
            ReadField(value, "periodStart"),
            ReadField(value, "periodEnd"),
            ReadBoolean(value, "submitVisible"),
            ReadDouble(value, "submitX"),
            ReadDouble(value, "submitY"),
            value.Clone());
    }

    private static FieldProbe ReadField(JsonElement value, string name)
    {
        if (value.ValueKind != JsonValueKind.Object
            || !value.TryGetProperty(name, out var field)
            || field.ValueKind != JsonValueKind.Object)
        {
            return new FieldProbe(false, string.Empty, double.NaN, double.NaN);
        }

        return new FieldProbe(
            ReadBoolean(field, "visible"),
            ReadString(field, "value"),
            ReadDouble(field, "x"),
            ReadDouble(field, "y"));
    }

    private static bool ReadBoolean(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object
        && value.TryGetProperty(name, out var property)
        && property.ValueKind == JsonValueKind.True;

    private static double ReadDouble(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object
        && value.TryGetProperty(name, out var property)
        && property.TryGetDouble(out var number)
            ? number
            : double.NaN;

    private static int ReadInt32(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object
        && value.TryGetProperty(name, out var property)
        && property.TryGetInt32(out var number)
            ? number
            : -1;

    private static string ReadString(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object
        && value.TryGetProperty(name, out var property)
        && property.ValueKind == JsonValueKind.String
            ? property.GetString() ?? string.Empty
            : string.Empty;

    private static string ReadRequiredDocumentString(JsonElement value, string name)
    {
        if (!value.TryGetProperty(name, out var property)
            || property.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(property.GetString()))
        {
            throw new GuiCheckException("synthetic_project_metadata_missing");
        }

        return property.GetString()!;
    }

    private static string ReadDocumentStringAllowingEmpty(JsonElement value, string name)
    {
        if (!value.TryGetProperty(name, out var property)
            || property.ValueKind != JsonValueKind.String)
        {
            throw new GuiCheckException("synthetic_project_metadata_missing");
        }

        return property.GetString() ?? string.Empty;
    }

    private static void EnsureEmptyVisibleField(FieldProbe field)
    {
        if (!field.IsReady || field.Value.Length != 0)
        {
            throw new GuiCheckException("create_field_not_empty");
        }
    }

    private static void ThrowIfExited(Process process, string code)
    {
        if (process.HasExited)
        {
            throw new GuiCheckException(code);
        }
    }

    private enum CreateField
    {
        ProjectName,
        ProjectCode,
        ClientName,
        PeriodStart,
        PeriodEnd
    }

    private sealed record FieldProbe(bool Visible, string Value, double X, double Y)
    {
        internal bool IsReady => Visible
            && double.IsFinite(X)
            && double.IsFinite(Y)
            && X > 0
            && Y > 0;
    }

    private sealed record CreateFormProbe(
        bool FormVisible,
        FieldProbe ProjectName,
        FieldProbe ProjectCode,
        FieldProbe ClientName,
        FieldProbe PeriodStart,
        FieldProbe PeriodEnd,
        bool SubmitVisible,
        double SubmitX,
        double SubmitY,
        JsonElement Diagnostics)
    {
        internal bool IsReady => FormVisible
            && ProjectName.IsReady
            && ProjectCode.IsReady
            && ClientName.IsReady
            && PeriodStart.IsReady
            && PeriodEnd.IsReady
            && SubmitVisible
            && double.IsFinite(SubmitX)
            && double.IsFinite(SubmitY)
            && SubmitX > 0
            && SubmitY > 0;

        internal FieldProbe Get(CreateField field) => field switch
        {
            CreateField.ProjectName => ProjectName,
            CreateField.ProjectCode => ProjectCode,
            CreateField.ClientName => ClientName,
            CreateField.PeriodStart => PeriodStart,
            CreateField.PeriodEnd => PeriodEnd,
            _ => throw new ArgumentOutOfRangeException(nameof(field), field, null)
        };
    }

    private sealed record CreatedProjectProbe(
        bool FormAbsent,
        bool CaseStepVisible,
        string CaseStepText,
        bool CaseIdVisible,
        string CaseIdText,
        bool ImportStepVisible,
        bool ExitButtonVisible,
        double ExitX,
        double ExitY);
}
