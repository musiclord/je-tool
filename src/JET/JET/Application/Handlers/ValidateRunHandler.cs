using System.Text.Json;
using JET.AuditCore;
using JET.Domain;
using Microsoft.Extensions.Logging;

namespace JET.Application;

/// <summary>
/// validate.run：用集合式 SQL 執行四項資料驗證。回應裡四項的 JSON 欄位名稱是 completenessTest、voucherBalanceTest、
/// infSamplingTest 與 blankRecordsTest。整份回應用 JetJsonStorage 的設定序列化後存進 validation_result。
/// project.load 讀回存下的原始結果，再由後端共用的程式補上推算出來的欄位。
/// 每一項的狀態：V 是有結果。na 是需要的資料不齊（naReason 寫原因），或執行後命中 0 筆。
/// </summary>
public sealed class ValidateRunHandler : IApplicationActionHandler
{
    private readonly IProjectStore _projectStore;
    private readonly ProjectSession _session;
    private readonly ILogger? _logger;

    internal ValidateRunHandler(
        IProjectStore projectStore,
        ProjectSession session, ILogger? logger = null)
    {
        this._projectStore = projectStore;
        this._session = session;
        this._logger = logger;
    }

    public string Action => "validate.run";

    /// <summary>驗證跑完後，案件至少推進到進階條件篩選這一步。</summary>
    internal const WorkflowStep AdvancesTo = WorkflowStep.Filter;

    public async Task<object?> HandleAsync(JsonElement payload, CancellationToken cancellationToken)
    {
        var (projectId, repositories) = _session.RequireActive();
        var sampleSize = InfSampling.DefaultSampleSize;
        if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("sampleSize", out var size))
        {
            if (size.ValueKind != JsonValueKind.Number || !size.TryGetInt32(out sampleSize)
                || sampleSize < 1 || sampleSize > InfSampling.MaximumSampleSize)
            {
                throw new JetActionException("invalid_payload",
                    $"抽樣筆數請填入 1 到 {InfSampling.MaximumSampleSize} 的整數。", "sampleSize");
            }
        }

        SupportOperationStage.Enter("state_read");
        var glMapping = await repositories.MappingStates.FindAsync(
            projectId,
            DatasetKind.Gl,
            cancellationToken);
        JetAuditProgram.RequireGlMapping(glMapping is not null);

        var tbMapping = await repositories.MappingStates.FindAsync(projectId, DatasetKind.Tb, cancellationToken);
        var tbBatch = await repositories.Imports.GetLatestBatchAsync(projectId, DatasetKind.Tb, cancellationToken);

        var document = await _projectStore.FindAsync(projectId, cancellationToken)
            ?? throw new JetActionException(JetErrorCodes.ProjectNotFound, ProjectFolderMessages.ActiveProjectMissing);

        var resultId = Guid.NewGuid().ToString("N");
        var generatedUtc = DateTimeOffset.UtcNow;

        // 每個案件有自己的抽樣種子與抽樣演算法版本，只接受目前的版本。兩者讀得出來、但組合不合法時直接回錯誤，
        // 不會自己重新產生種子，也不會改抽別的樣本。
        var sampleSeedResolution = JetAuditProgram.ResolveInfSamplingSeed(
            document.SampleSeed,
            document.SampleSeedVersion);
        if (!sampleSeedResolution.IsValid)
        {
            // 開啟案件時已擋下抽樣設定損壞的案件，畫面照正常操作走不到這裡。
            throw JetPayloadRejection.Create(JetErrorCodes.FileReadError, "inf_seed_corrupt_after_load");
        }
        var sampleSeed = sampleSeedResolution.Seed;

        // 「核准日不在期間」能不能檢查，和第四步預篩選、第五步讀同一份欄位目錄的答案。
        var availableGlFields = JetFieldCatalog.AvailableGlFields(glMapping.Mapping, glMapping.GlOptions);
        var plan = JetAuditProgram.Plan(
            new ValidationRequest(
                projectId,
                HasGlMapping: glMapping is not null,
                HasTbMapping: tbMapping is not null,
                document.PeriodStart,
                document.PeriodEnd,
                document.MoneyScale,
                sampleSeed,
                resultId,
                generatedUtc,
                sampleSize,
                sampleSeedResolution.AlgorithmVersion,
                availableGlFields,
                HasTbImport: tbBatch is not null));
        SupportOperationStage.Enter("validation_facts");
        var record = await repositories.ValidationFacts.ExecuteAsync(
            plan, facts => CreateRecord(plan, facts, document), cancellationToken);
        SupportOperationStage.Enter("after_commit");
        await MappingCommitShared.AdvanceStepAsync(_projectStore, document,
            AdvancesTo, CancellationToken.None, _logger);
        using var parsed = JsonDocument.Parse(record.SummaryJson);
        return parsed.RootElement.Clone();
    }

    private static ResultRecord CreateRecord(ValidationPlan plan, ValidationFacts facts, ProjectDocument document)
    {
        var resultId = plan.Request.ResultId;
        var generatedUtc = plan.Request.GeneratedUtc;
        var sampleSeed = plan.Request.SampleSeed;
        var validation = JetAuditProgram.Finalize(plan, facts);
        var runManifest = validation.Manifest;
        var result = validation.Data;
        var voucherNumberAcrossGlDates = result.VoucherNumberAcrossGlDates
            ?? throw new InvalidOperationException("資料驗證未回傳跨入帳日傳票號碼的計數。");
        var sourceQualityRows = facts.SourceQualitySampleRows
            ?? throw new InvalidOperationException("資料驗證未回傳總帳日期空白的有界樣本。");
        var completenessVerdict = Verdict(runManifest, "completeness_test");
        var completenessEligibility = JetAuditProgram.EvaluateCompletenessEligibility(
            new CompletenessEligibilityFacts(
                HasCurrentValidationResult: true,
                IsCurrentLogicVersion: true,
                StoredRowCountMatch: result.StoredTotals?.RowCountMatch,
                StoredAmountMatch: result.StoredTotals?.AmountMatch,
                AccountComparisonApplicable: completenessVerdict.IsApplicable,
                AccountComparisonDifferenceAccountCount: result.CompletenessDiffAccountCount,
                AccountComparisonNaReason: completenessVerdict.NaReason));
        var completenessEligibilityDto = CompletenessEligibilitySupport.ToWire(completenessEligibility);

        var scale = document.MoneyScale;

        // 存入筆數與合計核對沒有數字時，回應仍保留同樣的巢狀欄位，但每個值都是 null，rowCountMatch 與 amountMatch 也是。
        object storedTotalsDto = result.StoredTotals is { } pa
            ? new
            {
                eligibleSource = new
                {
                    rowCount = (long?)pa.EligibleSource.RowCount,
                    totalDebit = (decimal?)ToDisplay(pa.EligibleSource.TotalDebitScaled, scale),
                    totalCredit = (decimal?)ToDisplay(pa.EligibleSource.TotalCreditScaled, scale)
                },
                gl = new
                {
                    rowCount = (long?)pa.Gl.RowCount,
                    totalDebit = (decimal?)ToDisplay(pa.Gl.TotalDebitScaled, scale),
                    totalCredit = (decimal?)ToDisplay(pa.Gl.TotalCreditScaled, scale)
                },
                rowCountMatch = (bool?)pa.RowCountMatch,
                amountMatch = (bool?)pa.AmountMatch
            }
            : new
            {
                eligibleSource = (object?)null,
                gl = (object?)null,
                rowCountMatch = (bool?)null,
                amountMatch = (bool?)null
            };

        object completenessDto = !completenessVerdict.IsApplicable
            ? new
            {
                status = completenessVerdict.Status!,
                naReason = completenessVerdict.NaReason,
                diffAccountCount = 0L,
                diffAccounts = Array.Empty<object>(),
                storedTotals = storedTotalsDto,
                eligibility = completenessEligibilityDto
            }
            : new
            {
                status = completenessVerdict.Status!,
                naReason = completenessVerdict.NaReason,
                diffAccountCount = result.CompletenessDiffAccountCount,
                diffAccounts = result.CompletenessDiffAccounts.Select(d => (object)new
                {
                    accountNumber = d.AccountNumber,
                    accountName = d.AccountName,
                    tbAmount = ToDisplay(d.TbAmountScaled, scale),
                    glAmount = ToDisplay(d.GlAmountScaled, scale),
                    diff = ToDisplay(d.DiffScaled, scale),
                    notInTb = d.NotInTb
                }).ToArray(),
                storedTotals = storedTotalsDto,
                eligibility = completenessEligibilityDto
            };

        var dto = new
        {
            stats = new
            {
                glRowCount = result.Stats.GlRowCount,
                voucherCount = result.Stats.VoucherCount,
                totalDebit = ToDisplay(result.Stats.TotalDebitScaled, scale),
                totalCredit = ToDisplay(result.Stats.TotalCreditScaled, scale),
                net = ToDisplay(result.Stats.NetScaled, scale),
                periodStart = document.PeriodStart,
                periodEnd = document.PeriodEnd
            },
            populationSummary = new
            {
                raw = new
                {
                    rowCount = result.PopulationSummary.Raw.RowCount,
                    totalDebit = ToDisplay(result.PopulationSummary.Raw.TotalDebitScaled, scale),
                    totalCredit = ToDisplay(result.PopulationSummary.Raw.TotalCreditScaled, scale)
                },
                gl = new
                {
                    rowCount = result.PopulationSummary.Gl.RowCount,
                    voucherCount = result.PopulationSummary.Gl.VoucherCount,
                    totalDebit = ToDisplay(result.PopulationSummary.Gl.TotalDebitScaled, scale),
                    totalCredit = ToDisplay(result.PopulationSummary.Gl.TotalCreditScaled, scale),
                    net = ToDisplay(result.PopulationSummary.Gl.NetScaled, scale)
                },
                excluded = new
                {
                    rowCount = result.PopulationSummary.Excluded.RowCount,
                    byPeriodCount = result.PopulationSummary.Excluded.ByPeriodCount,
                    byPostingStatusCount = result.PopulationSummary.Excluded.ByPostingStatusCount
                }
            },
            amountDistribution = new
            {
                bins = validation.AmountDistribution.Bins.Select(bin => new
                {
                    key = bin.Key,
                    count = bin.Count,
                    ecdfPct = bin.EcdfPct
                }).ToArray()
            },
            completenessTest = completenessDto,
            voucherBalanceTest = new
            {
                status = Verdict(runManifest, "voucher_balance_test").Status!,
                unbalancedVoucherCount = result.UnbalancedVoucherCount,
                unbalancedVouchers = result.UnbalancedVouchers.Select(d => (object)new
                {
                    voucherNumber = d.VoucherNumber,
                    debit = ToDisplay(d.DebitScaled, scale),
                    credit = ToDisplay(d.CreditScaled, scale),
                    diff = ToDisplay(d.DiffScaled, scale)
                }).ToArray()
            },
            infSamplingTest = new
            {
                status = Verdict(runManifest, "inf_sampling_test").Status!,
                sampleSize = result.InfSampleCount,
                requestedSampleSize = plan.Request.SampleSize,
                seed = sampleSeed
            },
            blankRecordsTest = new
            {
                status = Verdict(runManifest, "blank_records_test").Status!,
                blankAccountNumberCount = result.BlankAccountNumberCount,
                blankVoucherNumberCount = result.BlankVoucherNumberCount,
                blankDescriptionCount = result.BlankDescriptionCount,
                // 傳票核准日不可用時筆數是 null，原因寫缺什麼、到哪裡補，畫面只顯示這一句。
                approvalDateNotInPeriodCount = result.ApprovalDateNotInPeriodCount,
                approvalDateNotInPeriodNaReason = plan.OutOfPeriodApprovalNaReason,
                blankRows = result.BlankRecordRows.Select(r => (object)new
                {
                    voucherNumber = r.VoucherNumber,
                    accountNumber = r.AccountNumber,
                    glDate = r.GlDate,
                    approvalDate = r.ApprovalDate,
                    description = r.Description,
                    issues = BlankRowIssues(r)
                }).ToArray()
            },
            sourceQuality = new
            {
                findingCount = result.SourceQualityFindingCount,
                sampleRows = sourceQualityRows.Select(row => (object)new
                {
                    category = row.Category,
                    sourceRowNumber = row.SourceRowNumber,
                    sourceLabel = row.SourceLabel,
                    voucherNumber = row.VoucherNumber,
                    accountNumber = row.AccountNumber,
                    glDate = row.GlDate,
                    description = row.Description
                }).ToArray()
            },
            voucherNumberAcrossGlDates = new
            {
                voucherNumberCount = voucherNumberAcrossGlDates.VoucherNumberCount,
                entryCount = voucherNumberAcrossGlDates.EntryCount
            },
            resultRef = new { resultId, generatedUtc, logicVersion = RuleLogicVersions.Validation }
        };

        // 存進資料庫的和回給前端的是同一份 JSON。重新載入案件時，仍然從這份原始結果重新推算「可否繼續後續步驟」。
        var summaryJson = JsonSerializer.Serialize(dto, JetJsonStorage.Options);
        return new ResultRecord(resultId, ResultKind.Validation, generatedUtc, summaryJson);
    }
    private static ProcedureVerdict Verdict(AuditRunManifest manifest, string slug) =>
        manifest.Procedures.Single(verdict =>
            string.Equals(verdict.Definition.Slug, slug, StringComparison.Ordinal));

    private static decimal ToDisplay(long scaled, int moneyScale) => MoneyScaling.FromScaled(scaled, moneyScale);

    private static string[] BlankRowIssues(BlankRecordRow r)
    {
        var issues = new List<string>(4);
        if (r.BlankAccountNumber) { issues.Add("accountNumber"); }
        if (r.BlankVoucherNumber) { issues.Add("voucherNumber"); }
        if (r.BlankDescription) { issues.Add("description"); }
        if (r.ApprovalDateNotInPeriod) { issues.Add("approvalDate"); }
        return issues.ToArray();
    }
}
