using System.Text.Json;
using JET.AuditCore;
using JET.Domain;
using Microsoft.Extensions.Logging;

namespace JET.Application;

/// <summary>
/// prescreen.run：用集合式 SQL 執行預篩選規則；回應裡每條規則的 JSON 欄位名稱見 <see cref="PrescreenRuleKeys"/>。
/// 規則需要的資料不齊時狀態是 na，由 AuditCore 規劃時決定，naReason 寫原因。
/// 命中 0 筆時狀態也是 na，count 照樣回 0，這時沒有 naReason。
/// 整份回應存進 prescreen_result，重新載入案件時讀回。
/// </summary>
public sealed class PrescreenRunHandler : IApplicationActionHandler
{
    private readonly IProjectStore _projectStore;
    private readonly ProjectSession _session;
    private readonly ILogger? _logger;

    internal PrescreenRunHandler(
        IProjectStore projectStore,
        ProjectSession session, ILogger? logger = null)
    {
        this._projectStore = projectStore;
        this._session = session;
        this._logger = logger;
    }

    public string Action => "prescreen.run";

    /// <summary>預篩選跑完後，案件至少推進到進階條件篩選這一步。</summary>
    internal const WorkflowStep AdvancesTo = WorkflowStep.Filter;

    public async Task<object?> HandleAsync(JsonElement payload, CancellationToken cancellationToken)
    {
        var (projectId, repositories) = _session.RequireActive();
        SupportOperationStage.Enter("state_read");
        await CompletenessEligibilitySupport.RequireCurrentAsync(
            repositories.Results,
            projectId,
            cancellationToken);

        var glMapping = await repositories.MappingStates.FindAsync(projectId, DatasetKind.Gl, cancellationToken);
        JetAuditProgram.RequireGlMapping(glMapping is not null);

        var document = await _projectStore.FindAsync(projectId, cancellationToken)
            ?? throw new JetActionException(JetErrorCodes.ProjectNotFound, ProjectFolderMessages.ActiveProjectMissing);

        // 能使用的欄位和第五步、前端停用說明讀同一份欄位目錄的答案。
        var availableGlFields = JetFieldCatalog.AvailableGlFields(glMapping.Mapping, glMapping.GlOptions);
        var hasHolidays = await repositories.Calendar.CountAsync(projectId, CalendarDayType.Holiday, cancellationToken) > 0;
        var prepStartDate = document.LastAccountingPeriodDate;

        var accountMappingState = await repositories.AccountMappings.FindStateAsync(projectId, cancellationToken);
        var hasAuthorizedPreparers = await repositories.AuthorizedPreparers.CountAsync(projectId, cancellationToken) > 0;
        var categorySnapshot = await repositories.AccountCategories.ReadAsync(projectId, cancellationToken);

        var resultId = Guid.NewGuid().ToString("N");
        var generatedUtc = DateTimeOffset.UtcNow;
        var plan = JetAuditProgram.Plan(
            new PrescreenRequest(
                projectId,
                HasGlMapping: true,
                document.PeriodStart,
                document.PeriodEnd,
                document.MoneyScale,
                document.SampleSeed.GetValueOrDefault(),
                resultId,
                generatedUtc,
                PrepStartDate: prepStartDate,
                AvailableGlFields: availableGlFields,
                HasHolidays: hasHolidays,
                HasAccountMapping: accountMappingState is not null,
                HasRevenue: accountMappingState?.HasRevenue ?? false,
                HasCounterpart: accountMappingState?.HasCounterpart ?? false,
                HasAuthorizedPreparers: hasAuthorizedPreparers,
                NonWorkingDays: document.NonWorkingDays,
                CategoryLabels: AccountCategoryLabels.From(categorySnapshot))
            {
                // 照舊版 R4 由 GL 的借方平均決定 0 的個數。
                // 確認 GL 配對時，控制總數和配對在同一個交易寫下，所以讀不到就表示資料庫不完整，直接丟出例外。
                ZerosThreshold = TrailingZeroThreshold.FromCommittedGl(glMapping, document.MoneyScale)
                    ?? throw new InvalidOperationException("已確認的 GL 配對讀不到控制總數，無法決定尾數 0 的個數。")
            });
        SupportOperationStage.Enter("prescreen_facts");
        var facts = await repositories.PrescreenFacts.ExecuteAsync(plan, cancellationToken);
        SupportOperationStage.Enter("summary");
        var prescreen = JetAuditProgram.Finalize(plan, facts);
        var positioning = JetAuditProgram.RenderPrescreenPositioning();
        var runManifest = prescreen.Manifest;
        var result = prescreen.Data;
        var scale = document.MoneyScale;

        var prepPeriodApproval = Verdict(runManifest, "prep_period_approval");
        var unexpectedAccountPair = Verdict(runManifest, "unexpected_account_pair");
        var preparerSummary = Verdict(runManifest, "preparer_summary");
        var weekendPosting = Verdict(runManifest, "weekend_posting");
        var weekendApproval = Verdict(runManifest, "weekend_approval");
        var holidayPosting = Verdict(runManifest, "holiday_posting");
        var holidayApproval = Verdict(runManifest, "holiday_approval");
        var nonAuthorizedPreparer = Verdict(runManifest, "non_authorized_preparer");

        var dto = new
        {
            prepPeriodApproval = RuleStatus(result.PrepPeriodApprovalCount, prepPeriodApproval),
            suspiciousKeywords = new
            {
                status = Verdict(runManifest, "suspicious_keywords").Status!,
                count = result.SuspiciousKeywordsCount
            },
            unexpectedAccountPair = RuleStatus(result.UnexpectedAccountPairCount, unexpectedAccountPair),
            trailingZeros = new
            {
                status = Verdict(runManifest, "trailing_zeros").Status!,
                count = result.TrailingZerosCount,
                zerosThreshold = result.ZerosThreshold
            },
            preparerSummary = new
            {
                status = preparerSummary.Status!,
                naReason = preparerSummary.NaReason,
                // preparers 最多 50 列。人數是查核期間的完整人數，空白人員算一組；不適用時是 null，以免看起來像是 0 人。
                totalPreparerCount = preparerSummary.NaReason is null ? facts.TotalPreparerCount : (long?)null,
                preparers = result.Preparers.Select(c => new
                {
                    createdBy = c.CreatedBy,
                    entryCount = c.EntryCount,
                    debitTotal = ToDisplay(c.DebitTotalScaled, scale),
                    creditTotal = ToDisplay(c.CreditTotalScaled, scale),
                    manualCount = c.ManualCount
                }).ToArray()
            },
            rareAccounts = new
            {
                status = Verdict(runManifest, "rare_accounts").Status!,
                distinctAccountCount = result.DistinctAccountCount,
                accounts = result.Accounts.Select(a => new
                {
                    accountNumber = a.AccountNumber,
                    accountName = a.AccountName,
                    entryCount = a.EntryCount,
                    debitTotal = ToDisplay(a.DebitTotalScaled, scale),
                    creditTotal = ToDisplay(a.CreditTotalScaled, scale)
                }).ToArray()
            },
            weekendActivity = new
            {
                status = CombinedStatus(weekendPosting, weekendApproval),
                naReason = prescreen.WeekendActivity.NaReason,
                approvalNaReason = prescreen.WeekendActivity.ApprovalNaReason,
                postingCount = result.WeekendPostingCount,
                approvalCount = result.WeekendApprovalCount
            },
            holidayActivity = new
            {
                status = CombinedStatus(holidayPosting, holidayApproval),
                naReason = prescreen.HolidayActivity.NaReason,
                approvalNaReason = prescreen.HolidayActivity.ApprovalNaReason,
                postingCount = result.HolidayPostingCount,
                approvalCount = result.HolidayApprovalCount
            },
            blankDescription = new
            {
                status = Verdict(runManifest, "blank_description").Status!,
                count = result.BlankDescriptionCount
            },
            nonAuthorizedPreparer = RuleStatus(result.NonAuthorizedPreparerCount, nonAuthorizedPreparer),
            concentration = ConcentrationWire(prescreen.Concentration),
            rulePeriod = RulePeriodWire(prescreen.RulePeriod),
            positioning = PositioningWire(positioning),
            resultRef = new { resultId, generatedUtc, logicVersion = RuleLogicVersions.Prescreen }
        };

        var summaryJson = JsonSerializer.Serialize(dto, JetJsonStorage.Options);
        SupportOperationStage.Enter("run_save");
        await repositories.Results.SaveAsync(
            projectId,
            new ResultRecord(resultId, ResultKind.Prescreen, generatedUtc, summaryJson),
            CancellationToken.None);

        SupportOperationStage.Enter("after_commit");
        await MappingCommitShared.AdvanceStepAsync(
            _projectStore,
            document,
            AdvancesTo,
            CancellationToken.None, _logger);

        using var parsed = JsonDocument.Parse(summaryJson);
        return parsed.RootElement.Clone();
    }

    /// <summary>
    /// 集中度分析。顯示用的彙總都已經由 AuditCore 算好，這裡只換成回應的欄位名稱。
    /// 不適用時 preparers、rareAccounts 與 distinctAccountCount 都是 null，不用 0 代替。
    /// </summary>
    private static object ConcentrationWire(PrescreenConcentration concentration) => new
    {
        status = concentration.Status,
        naReason = concentration.NaReason,
        preparers = concentration.Preparers is not { } preparers ? null : (object)new
        {
            top = preparers.Top.Select(row => new
            {
                createdBy = row.CreatedBy,
                entryCount = row.EntryCount,
                manualCount = row.ManualCount,
                cumulativePct = row.CumulativePct
            }).ToArray(),
            othersEntryCount = preparers.OthersEntryCount,
            totalPreparerCount = preparers.TotalPreparerCount,
            totalEntryCount = preparers.TotalEntryCount,
            top5SharePct = preparers.Top5SharePct
        },
        rareAccounts = concentration.RareAccounts?.Select(account => new
        {
            accountNumber = account.AccountNumber,
            accountName = account.AccountName,
            entryCount = account.EntryCount
        }).ToArray(),
        distinctAccountCount = concentration.DistinctAccountCount
    };

    /// <summary>
    /// 逐筆標記的預篩選規則在整個查核期間各命中多少。規則適不適用、分母與占比都已經由 AuditCore 算好；
    /// 這裡只換成 camelCase 的回應欄位。不適用的規則，hitLines、hitVouchers 與 ratePct 三個數值都是 null。
    /// </summary>
    private static object RulePeriodWire(PrescreenRulePeriod rulePeriod) => new
    {
        population = rulePeriod.Population,
        rules = rulePeriod.Rules.Select(rule => new
        {
            key = rule.Key,
            naReason = rule.NaReason,
            hitLines = rule.HitLines,
            hitVouchers = rule.HitVouchers,
            ratePct = rule.RatePct
        }).ToArray()
    };

    /// <summary>AuditCore 寫好的預篩選定位說明，這裡只換成 camelCase 的回應欄位，不改文字的意思。</summary>
    private static object PositioningWire(PrescreenPositioning positioning) => new
    {
        aggregateGuidance = positioning.AggregateGuidance,
        signalGuidance = positioning.SignalGuidance,
        reportGuidance = positioning.ReportGuidance,
        overviewGuidance = positioning.OverviewGuidance,
        exportDefaultGuidance = positioning.ExportDefaultGuidance,
        exportPendingRunGuidance = positioning.ExportPendingRunGuidance
    };

    private static object RuleStatus(long count, ProcedureVerdict verdict)
    {
        return new
        {
            status = verdict.Status!,
            naReason = verdict.NaReason,
            count
        };
    }

    private static string CombinedStatus(ProcedureVerdict first, ProcedureVerdict second) =>
        string.Equals(first.Status, "V", StringComparison.Ordinal)
        || string.Equals(second.Status, "V", StringComparison.Ordinal)
            ? "V"
            : "na";

    private static ProcedureVerdict Verdict(AuditRunManifest manifest, string slug) =>
        manifest.Procedures.Single(verdict =>
            string.Equals(verdict.Definition.Slug, slug, StringComparison.Ordinal));

    private static decimal ToDisplay(long scaled, int moneyScale) => MoneyScaling.FromScaled(scaled, moneyScale);
}
