using JET.Domain;

namespace JET.AuditCore;

/// <summary>
/// Application 交來規劃工作底稿的輸入。引用的驗證結果與情境版本是否仍然有效，要先由 ReportExportSupport 檢查，
/// 這裡不會再判斷一次。
/// <see cref="ScenarioRevision"/> 是 null，表示案件還沒有儲存任何篩選情境。
/// <see cref="CompletenessNaReason"/> 有值，表示這次驗證無法執行 GL 與 TB 的逐科目比對。
/// </summary>
internal sealed record WorkingPaperRequest(
    string ProjectId,
    string PeriodStart,
    string PeriodEnd,
    string? PrepStartDate,
    int MoneyScale,
    string ValidationResultId,
    string? ScenarioRevision,
    IReadOnlyList<WorkingPaperScenarioSelection> Scenarios,
    GlPopulationScope PopulationScope,
    ReportWorkbookMetadata? WorkbookMetadata = null,
    IReadOnlyList<GlRdeFieldMetadata>? CustomFields = null,
    string? CompletenessNaReason = null);

/// <summary>
/// 工作底稿逐列標記的範圍。DirectHitRows 只標篩選結果實際命中的列。
/// HitVoucherRows 只用在舊版明確以整張傳票呈現的情境。
/// </summary>
internal enum WorkingPaperScenarioTagScope
{
    DirectHitRows,
    HitVoucherRows
}

/// <summary>Application 已驗證並選入底稿的情境 metadata。它取自案件已儲存的情境，個數與順序也和已儲存情境相同。</summary>
internal sealed record WorkingPaperScenarioSelection(
    int Position,
    string Name,
    string Rationale,
    WorkingPaperScenarioTagScope TagScope = WorkingPaperScenarioTagScope.DirectHitRows,
    string? ConditionLogic = null);

/// <summary>
/// 規劃工作底稿時 Infrastructure 查回的結果：完整性差異與不平傳票各自有沒有資料、每個情境的命中數，
/// 以及 TB 與 GL 配對後的欄位定義。GL 的資料列、分頁讀到的列與 OpenXML 版面都不會進入 AuditCore。
/// 字典裡沒有的情境，命中數視為 0。
/// </summary>
internal sealed record WorkingPaperPlanningFacts(
    bool HasCompletenessDifferences,
    bool HasUnbalancedVouchers,
    IReadOnlyDictionary<int, (long VoucherHitCount, long RowHitCount)> ScenarioHitCounts,
    IReadOnlyList<FieldInfo> TargetTbDefinitions,
    IReadOnlyList<FieldInfo> TargetGlDefinitions);

/// <summary>一個情境在底稿裡的計畫，含命中的傳票數與分錄數。step3 的情境列，以及 step4 與 step4-1 依情境產生的欄位，都用這一份。</summary>
internal sealed record WorkingPaperScenarioPlan(
    int Position,
    string Name,
    string Rationale,
    long VoucherHitCount,
    long RowHitCount,
    WorkingPaperScenarioTagScope TagScope,
    string? ConditionLogic = null)
{
    /// <summary>這個情境有命中的分錄，而且以整張命中傳票標記：命中傳票的每一筆分錄都標上這個情境。</summary>
    internal bool TagsWholeHitVouchers =>
        RowHitCount > 0 && TagScope == WorkingPaperScenarioTagScope.HitVoucherRows;
}

/// <summary>
/// 一張工作表的計畫：要不要產生、要不要附例外表、用哪些情境，以及表上的說明文字。
/// 工作表的名稱與順序取自 Domain 的 <see cref="WorkingPaperSheetCatalog"/>。
/// 欄標、儲存格位置、版面、樣式、串流寫出與續頁工作表仍由寫出程式負責。
/// </summary>
internal sealed record WorkingPaperSheetPlan(
    string SheetName,
    bool Emit,
    bool IncludeExceptionTable,
    IReadOnlyList<int> ScenarioPositions,
    string? AuditCondition,
    IReadOnlyList<string> Methodology,
    string? Conclusion,
    string? NaText);

/// <summary>
/// 底稿計畫與寫出程式共用的固定文字。Step 1 與 Step 1-1 依結果二選一的結論文字照舊版 JET：有差異科目或不平傳票時才改寫範本原文。
/// 範本原文就是「沒有差異」「沒有不平」的版本。
/// </summary>
internal static class WorkingPaperResultTexts
{
    // Step 3 的 B7「測試範圍」與 B9「選擇該測試範圍的理由」照舊版原文寫
    // （B9 句中的空白也照原文），JET 另外寫的查核期間與排除範圍另起一行接在後面。
    internal static string HighRiskSummaryTestScope(string periodStart, string periodEnd) =>
        "期末財務報表準備期間與整個財務報導期間之會計分錄\n"
        + $"查核期間內（{periodStart} ~ {periodEnd}）之會計分錄";

    internal const string HighRiskSummaryScopeRationale =
        "查核團隊考量舞弊風險相關之分錄，除了會於期末財務報表準備期間發生外，某些與舞弊風險因子相關之分錄類型(例如：收入)"
        + "亦會在整個財務報導期間中被記錄。這些都將會對財務報表的正確性造成影響。因此，除測試期末財務報表準備期間之分錄外，"
        + " 亦將對整個財務報表期間之會計分錄母體，篩選與舞弊風險類型相關之分錄。\n"
        + "本次高風險條件以查核期間內的會計分錄為母體；查核期間外與總帳日期空白的分錄，不列入本版各情境的結果與彙總。";

    internal static string CompletenessConclusion(bool hasCompletenessDifferences) =>
        hasCompletenessDifferences
            ? "基於上述程序，查核團隊對於JE測試母體之完整性，尚需於Step1-3說明以取得足夠的查核證據。"
            : "基於上述程序，查核團隊對於JE測試母體之完整性，已取得足夠的查核證據。";

    internal static string CompletenessListNote(bool hasCompletenessDifferences) =>
        "#針對試算表科目金額本期異動與會計分錄(JE)進行推滾比對之清單列示如下："
        + (hasCompletenessDifferences
            ? "(有部分科目之差異數不為0，請於step1-3說明其理由，以確認JE母體的完整性)"
            : "(已確認差異數均為0，可確認其完整性)");

    internal static string VoucherBalanceConclusion(bool hasUnbalancedVouchers) =>
        hasUnbalancedVouchers
            ? "基於上述程序，查核團隊發現有部分傳票借貸不平，但已取得足夠的查核證據，確認其理由尚屬合理。"
            : "基於上述程序，查核團隊已取得足夠的查核證據，確認無借貸不平之情形。";

    internal const string VoucherBalanceExceptionTableTitle = "出現借貸不平之個別傳票說明：";

    // 沒有 TB 時照常產出底稿：Step 1 寫無法比對的說明，科目清單留空，也不產生 Step1-3。
    internal const string CompletenessNotApplicableConclusion =
        "基於上述程序，查核團隊對於JE測試母體之完整性，尚需另行說明以取得足夠的查核證據。";

    internal static string CompletenessNotApplicableListNote(string naReason) =>
        string.Equals(naReason, AccountComparisonProcedure.MissingTbImportReason, StringComparison.Ordinal)
            ? "#本案件未匯入試算表，無法執行試算表科目金額本期異動與會計分錄(JE)之推滾比對。"
            : "#本案件試算表欄位配對尚未確認，無法執行試算表科目金額本期異動與會計分錄(JE)之推滾比對。";
}

/// <summary>step4-1 每一欄的值從哪裡來。只有 RawField 讀來源檔的原始列 row_json，其他都讀整理後的分錄。</summary>
internal enum WorkingPaperHighRiskVoucherDetailValueSource
{
    RawField,
    VoucherNumber,
    LineItem,
    ApprovalDate,
    GlDate,
    CreatedBy,
    ApprovedBy,
    AccountNumber,
    AccountName,
    SignedAmount,
    Description,
    SourceModule,
    IsManual,
    PostingStatus,
    RdeField
}

/// <summary>
/// step4-1 實際輸出的一欄。<c>Header</c> 與欄位順序由 GL 配對後的欄位定義決定。
/// <c>RawFieldName</c> 只在值取自來源檔原始列時使用，程式用它從原始列取值。
/// </summary>
internal sealed record WorkingPaperHighRiskVoucherDetailColumn(
    string Header,
    string? RawFieldName,
    LegacyFieldKind Kind,
    int? DecimalPlaces,
    WorkingPaperHighRiskVoucherDetailValueSource ValueSource,
    string? RdeFieldId = null);

/// <summary>
/// 工作底稿的計畫，只留在記憶體裡。Plan 先記下輸入，
/// Finalize 再依 Infrastructure 查回的結果，照固定順序定出每張工作表的計畫。
/// </summary>
internal sealed record WorkingPaperPlan(
    WorkingPaperRequest Request,
    IReadOnlyList<WorkingPaperSheetPlan> Sheets,
    IReadOnlyList<WorkingPaperScenarioPlan> Scenarios,
    IReadOnlyList<int> AllScenarioPositions,
    IReadOnlyList<int> RowHitScenarioPositions,
    string PrepStartDateDisplay,
    string PopulationScopeDisplay,
    FieldInfoProjection? FieldInfo,
    IReadOnlyList<WorkingPaperHighRiskVoucherDetailColumn> HighRiskVoucherDetailColumns,
    bool IsFinalized);

/// <summary>
/// 規劃工作底稿時查詢用的介面，由 Infrastructure 實作。實作只讀筆數這類大小有上限的結果。
/// 寫出程式分頁讀取的資料列、交易、檔案與 OpenXML 都不經過這個介面。
/// </summary>
internal interface IWorkingPaperPlanningFactsPort
{
    Task<WorkingPaperPlanningFacts> ExecuteAsync(
        WorkingPaperPlan plan,
        CancellationToken cancellationToken);
}

/// <summary>
/// 底稿寫出程式的唯一入口：依已 Finalize 的計畫，把整份底稿以串流方式寫進輸出。
/// 版面、樣式、串流寫出、分頁讀取、取消與進度回報由實作負責。
/// </summary>
internal interface IWorkingPaperPlanWriter
{
    Task<ExportStats> WriteAsync(
        Stream output,
        WorkingPaperContext context,
        WorkingPaperPlan plan,
        CancellationToken cancellationToken,
        Action<WorkingPaperProgress>? progress = null);
}

/// <summary>標記正式匯出用的底稿寫出程式。測試用或其他的寫出程式不實作它，也就不必處理活頁簿的 metadata。</summary>
internal interface IFormalWorkingPaperPlanWriter : IWorkingPaperPlanWriter
{
}

public static partial class JetAuditProgram
{
    private const string WorkingPaperNaText = "N/A";

    private static readonly IReadOnlyList<string> NoWorkingPaperMethodology =
        Array.AsReadOnly(Array.Empty<string>());

    private static readonly IReadOnlyList<int> NoScenarioPositions =
        Array.AsReadOnly(Array.Empty<int>());

    private static readonly IReadOnlyList<WorkingPaperHighRiskVoucherDetailColumn> NoHighRiskVoucherDetailColumns =
        Array.AsReadOnly(Array.Empty<WorkingPaperHighRiskVoucherDetailColumn>());

    // 舊版 step4-1 的固定欄序：前十二個是標準欄，第十三個是過帳碼_JE，其餘 JET 欄位照欄位序號排在後面。
    private static readonly IReadOnlyList<string> HighRiskVoucherDetailPriorityFields =
        Array.AsReadOnly(new[]
        {
            JetFieldCatalog.GlVoucherNumber,
            JetFieldCatalog.GlLineItem,
            JetFieldCatalog.GlApprovalDate,
            JetFieldCatalog.GlDate,
            JetFieldCatalog.GlCreatedBy,
            JetFieldCatalog.GlApprovedBy,
            JetFieldCatalog.GlAccountNumber,
            JetFieldCatalog.GlAccountName,
            JetFieldCatalog.GlAmount,
            JetFieldCatalog.GlDescription,
            JetFieldCatalog.GlSourceModule,
            JetFieldCatalog.GlManual,
            JetFieldCatalog.GlPostingStatus
        });


    private static readonly IReadOnlyList<string> IntroMethodology = Texts(
        "此JE測試的WorkingPaper係透過JE Testing Tool產生之工作底稿，並依下列步驟分別記錄會計分錄測試" +
        "(JE Testing)所需之程序。\n(有關高風險JE測試的篩選判斷由查核團隊在該工具執行過程中完成定義。)");

    private static readonly IReadOnlyList<string> HighRiskVoucherMethodology = Texts(
        "測試目的",
        "取得查核證據，以測試會計分錄及其他調整：\ni)  不存在因舞弊所導致的重大不實表達；\nii) 有適當的支持性文件；\niii) 反映了相關的事項、情況和交易，並且\niv) 按照財務報導架構，記錄在正確的會計期間。",
        "測試程序",
        "A.核至相關傳票之複核紀錄，以確認該分錄之過帳係經適當核准。\nB.核至相關傳票附件，以確認該分錄所載內容與附件一致，分錄係記錄於正確的\n    會計期間，並確認依附件所登錄的科目係屬適當及相關。\nC.詢問負責人員編製分錄之細節，以確認該分錄編製無存在不合理之情形。",
        "決定進行測試之高風險範圍條件",
        "查核程序",
        "有無舞弊\n或不實表達\n(Yes/No)",
        // 範本 A12 整句寫著空白傳票號碼的列法，這裡和範本相同。
        "因為設定高風險範圍條件，從母體#2挑選之分錄傳票(執行重大性或其他固定金額不應作為挑選的門檻)" +
        "；空白傳票號碼的命中分錄逐筆列出，不計傳票張數，金額為該筆借方金額。");

    private const string PostClosingEntriesAuditCondition =
        "若查核團隊發現受查客戶在財務報表關帳後，尚有入帳之調整分錄(Post-closing entries)，" +
        "或未入帳直接對財務報表之調整(Other adjustments)，\n則可將此類調整記錄於此處，或說明無此類情形。\n";

    /// <summary>
    /// 記下 Application 已確認仍然有效的驗證結果與情境版本。這一步不會重新檢查報告檔是否過期，也不讀資料列。
    /// </summary>
    internal static WorkingPaperPlan Plan(WorkingPaperRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Scenarios);
        if (request.WorkbookMetadata is not null)
        {
            ReportWorkbookMetadataInvariant.ValidateCustomFields(
                request.WorkbookMetadata,
                request.CustomFields);
        }
        else if (request.CustomFields is { Count: > 0 })
        {
            throw new InvalidOperationException(
                "WorkingPaper custom fields require canonical workbook metadata.");
        }

        var populationScopeDisplay = GlPopulationScopeValues.DisplayName(request.PopulationScope);

        return new WorkingPaperPlan(
            request,
            Array.AsReadOnly(Array.Empty<WorkingPaperSheetPlan>()),
            Array.AsReadOnly(Array.Empty<WorkingPaperScenarioPlan>()),
            NoScenarioPositions,
            NoScenarioPositions,
            DisplayPrepStartDate(request.PrepStartDate),
            populationScopeDisplay,
            FieldInfo: null,
            HighRiskVoucherDetailColumns: NoHighRiskVoucherDetailColumns,
            IsFinalized: false);
    }

    /// <summary>
    /// 情境只有一組、這組只有一條預篩選條件，而且規則定義標明單獨使用時列整張命中傳票，就以整張命中傳票呈現。
    /// 目前只有「未預期借貸組合」照舊版這樣呈現，標示寫在
    /// <see cref="PrescreenRuleDefinition.ListsWholeHitVouchersWhenAlone"/>。條件篩選報告摘要的列數算法
    /// 和工作底稿的逐列標記都用這個判斷，篩選結果本身仍只記錄直接命中的收入貸方列。
    /// 複合情境仍照同列條件判斷，以免擴大其他規則的結果。
    /// </summary>
    internal static bool UsesLegacyWholeVoucherRows(
        FilterScenarioSpec scenario)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        if (scenario.Groups.Count != 1)
        {
            return false;
        }

        var group = scenario.Groups[0];
        if (group.Conditions.Count != 1)
        {
            return false;
        }

        var rule = group.Conditions[0];
        return rule.Type == FilterConditionType.Prescreen
            && rule.PrescreenKey is { } key
            && PrescreenRuleDefinitions.ByKey.TryGetValue(key, out var definition)
            && definition.ListsWholeHitVouchersWhenAlone;
    }

    internal static WorkingPaperScenarioTagScope ResolveWorkingPaperTagScope(
        FilterScenarioSpec scenario) =>
        UsesLegacyWholeVoucherRows(scenario)
            ? WorkingPaperScenarioTagScope.HitVoucherRows
            : WorkingPaperScenarioTagScope.DirectHitRows;

    /// <summary>
    /// 決定每張工作表要不要產生、用哪些情境。沒有完整性差異時不產生 step1-3。
    /// step1-1 一定產生，但只有存在不平傳票時才附例外表。step4 用所選的全部情境，
    /// step4-1 只用命中分錄數大於 0 的情境。
    /// </summary>
    internal static WorkingPaperPlan Finalize(
        WorkingPaperPlan plan,
        WorkingPaperPlanningFacts facts)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(facts.ScenarioHitCounts);
        ArgumentNullException.ThrowIfNull(facts.TargetTbDefinitions);
        ArgumentNullException.ThrowIfNull(facts.TargetGlDefinitions);

        if (plan.IsFinalized)
        {
            throw new InvalidOperationException("WorkingPaperPlan 已 Finalize。");
        }

        var request = plan.Request;
        var scenarios = request.Scenarios
            .OrderBy(scenario => scenario.Position)
            .Select(scenario =>
            {
                var counts = facts.ScenarioHitCounts.GetValueOrDefault(scenario.Position);
                return new WorkingPaperScenarioPlan(
                    scenario.Position,
                    scenario.Name,
                    scenario.Rationale,
                    counts.VoucherHitCount,
                    counts.RowHitCount,
                    scenario.TagScope,
                    scenario.ConditionLogic);
            })
            .ToArray();
        var selected = scenarios.Select(scenario => scenario.Position).ToArray();
        var rowHitPositions = scenarios
            .Where(scenario => scenario.RowHitCount > 0)
            .Select(scenario => scenario.Position)
            .ToArray();
        // 逐科目比對無法執行時，只出現在 GL 的科目不算差異，也不產生 Step1-3。
        var accountComparisonNaReason = request.CompletenessNaReason;
        var hasCompletenessDifferences = accountComparisonNaReason is null && facts.HasCompletenessDifferences;
        var naText = string.Equals(
                plan.PrepStartDateDisplay,
                WorkingPaperNaText,
                StringComparison.Ordinal)
            ? WorkingPaperNaText
            : null;
        var sheets = new[]
        {
            Sheet(
                WorkingPaperSheetCatalog.Cover,
                auditCondition: plan.PopulationScopeDisplay),
            Sheet(
                WorkingPaperSheetCatalog.Intro,
                methodology: IntroMethodology),
            accountComparisonNaReason is null
                ? Sheet(
                    WorkingPaperSheetCatalog.Completeness,
                    includeExceptionTable: true,
                    auditCondition: "評估母體完整性：",
                    methodology: Texts(WorkingPaperResultTexts.CompletenessListNote(hasCompletenessDifferences)),
                    conclusion: WorkingPaperResultTexts.CompletenessConclusion(hasCompletenessDifferences),
                    naText: naText)
                : Sheet(
                    WorkingPaperSheetCatalog.Completeness,
                    includeExceptionTable: false,
                    auditCondition: "評估母體完整性：",
                    methodology: Texts(WorkingPaperResultTexts.CompletenessNotApplicableListNote(accountComparisonNaReason)),
                    conclusion: WorkingPaperResultTexts.CompletenessNotApplicableConclusion,
                    naText: naText),
            Sheet(
                WorkingPaperSheetCatalog.VoucherBalance,
                includeExceptionTable: facts.HasUnbalancedVouchers,
                auditCondition: "評估個別傳票是否借貸不平：",
                conclusion: WorkingPaperResultTexts.VoucherBalanceConclusion(facts.HasUnbalancedVouchers),
                naText: naText),
            Sheet(
                WorkingPaperSheetCatalog.PreparerSummary,
                auditCondition: "評估是否有不適合的分錄編製人員：",
                naText: naText),
            Sheet(
                WorkingPaperSheetCatalog.CompletenessDifference,
                emit: hasCompletenessDifferences,
                auditCondition: "評估於Step1完整性測試中有部分科目出現差異的原因：",
                conclusion:
                    "基於上述程序，查核團隊對出現差異之科目均已取得足夠的查核證據，已確認其原因尚屬合理或進行調節使其無差異，" +
                    "因此可確認JE測試母體之完整性。",
                naText: naText),
            // step2 的說明、測試程序與欄標都照範本原文，底稿計畫不帶這張表的文字。
            Sheet(WorkingPaperSheetCatalog.InfSampling),
            Sheet(
                WorkingPaperSheetCatalog.HighRiskSummary,
                scenarioPositions: selected,
                auditCondition: WorkingPaperResultTexts.HighRiskSummaryTestScope(request.PeriodStart, request.PeriodEnd),
                methodology: HighRiskSummaryMethodology(request)),
            Sheet(
                WorkingPaperSheetCatalog.HighRiskVoucher,
                scenarioPositions: selected,
                methodology: HighRiskVoucherMethodology),
            Sheet(WorkingPaperSheetCatalog.HighRiskVoucherDetail, scenarioPositions: rowHitPositions),
            Sheet(
                WorkingPaperSheetCatalog.PostClosingEntries,
                auditCondition: PostClosingEntriesAuditCondition),
            Sheet(WorkingPaperSheetCatalog.FieldInfo),
            Sheet(WorkingPaperSheetCatalog.CalendarInfo),
            Sheet(WorkingPaperSheetCatalog.AccountMapping)
        };

        return plan with
        {
            Sheets = Array.AsReadOnly(sheets),
            Scenarios = Array.AsReadOnly(scenarios),
            AllScenarioPositions = Array.AsReadOnly(selected),
            RowHitScenarioPositions = Array.AsReadOnly(rowHitPositions),
            FieldInfo = ProjectFieldInfo(
                facts.TargetTbDefinitions,
                facts.TargetGlDefinitions),
            HighRiskVoucherDetailColumns = ProjectHighRiskVoucherDetailColumns(
                facts.TargetGlDefinitions,
                request.CustomFields ?? [],
                request.WorkbookMetadata?.GlMapping.GlOptions?.RdeFields,
                request.WorkbookMetadata?.GlMapping.GlOptions?.FillDownFields ?? [],
                request.MoneyScale),
            IsFinalized = true
        };
    }

    private static WorkingPaperSheetPlan Sheet(
        string sheetName,
        bool emit = true,
        bool includeExceptionTable = false,
        IReadOnlyList<int>? scenarioPositions = null,
        string? auditCondition = null,
        IReadOnlyList<string>? methodology = null,
        string? conclusion = null,
        string? naText = null) =>
        new(
            sheetName,
            emit,
            includeExceptionTable,
            scenarioPositions ?? NoScenarioPositions,
            auditCondition,
            methodology ?? NoWorkingPaperMethodology,
            conclusion,
            naText);

    private static IReadOnlyList<string> Texts(params string[] values) =>
        Array.AsReadOnly(values);

    /// <summary>
    /// step4-1 依欄位資訊記錄的來歷挑出 JET 欄位，而不是看欄名的結尾。
    /// 標準欄依舊版的固定順序排在前面，其餘 JET 欄位照欄位序號排在後面。
    /// 攸關資料元素只列所選情境用到的，表頭照舊版加上 _JE。
    /// </summary>
    private static IReadOnlyList<WorkingPaperHighRiskVoucherDetailColumn> ProjectHighRiskVoucherDetailColumns(
        IReadOnlyList<FieldInfo> definitions,
        IReadOnlyList<GlRdeFieldMetadata> customFields,
        IReadOnlyList<GlRdeFieldMetadata>? registryFields,
        IReadOnlyList<string> fillDownFields,
        int moneyScale)
    {
        var eligible = definitions
            .Where(definition => definition.IsJetField
                && definition.JetField is not null
                && JetFieldCatalog.FindGlFieldBySemanticIdentity(definition.JetField) is not null)
            .OrderBy(definition => definition.Ordinal)
            .ToArray();
        var duplicate = eligible
            .GroupBy(definition => definition.FieldName, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new InvalidOperationException(
                $"step4-1 post-mapping 欄位名稱 '{duplicate.Key}' 重複。");
        }

        var ordered = new List<FieldInfo>(eligible.Length);
        foreach (var priority in HighRiskVoucherDetailPriorityFields)
        {
            ordered.AddRange(eligible.Where(definition =>
                string.Equals(definition.JetField, priority, StringComparison.Ordinal)));
        }

        var priorityFields = HighRiskVoucherDetailPriorityFields.ToHashSet(StringComparer.Ordinal);
        ordered.AddRange(eligible.Where(definition => !priorityFields.Contains(definition.JetField!)));
        var fillDown = fillDownFields.ToHashSet(StringComparer.Ordinal);
        var rdeHeaders = GlRdeOutputNames.For(customFields, registryFields);
        return Array.AsReadOnly(
            ordered.Select(definition => ToHighRiskVoucherDetailColumn(definition, fillDown))
                .Concat(customFields.Select((field, index) => ToHighRiskVoucherDetailRdeColumn(field, rdeHeaders[index], moneyScale)))
                .ToArray());
    }

    private static WorkingPaperHighRiskVoucherDetailColumn ToHighRiskVoucherDetailRdeColumn(
        GlRdeFieldMetadata field,
        string header,
        int moneyScale) => field.ValueType switch
        {
            RdeFieldValueTypeNames.Text => new WorkingPaperHighRiskVoucherDetailColumn(
                header,
                RawFieldName: null,
                LegacyFieldKind.Text,
                DecimalPlaces: null,
                WorkingPaperHighRiskVoucherDetailValueSource.RdeField,
                field.FieldId),
            RdeFieldValueTypeNames.Date => new WorkingPaperHighRiskVoucherDetailColumn(
                header,
                RawFieldName: null,
                LegacyFieldKind.Date,
                DecimalPlaces: null,
                WorkingPaperHighRiskVoucherDetailValueSource.RdeField,
                field.FieldId),
            RdeFieldValueTypeNames.Amount => new WorkingPaperHighRiskVoucherDetailColumn(
                header,
                RawFieldName: null,
                LegacyFieldKind.Number,
                DecimalPlacesForMoneyScale(moneyScale),
                WorkingPaperHighRiskVoucherDetailValueSource.RdeField,
                field.FieldId),
            _ => throw new InvalidOperationException(
                $"WorkingPaper RDE field '{field.FieldId}' has unsupported value type '{field.ValueType}'.")
        };

    private static int DecimalPlacesForMoneyScale(int moneyScale)
    {
        if (moneyScale <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(moneyScale));
        }

        var remainder = moneyScale;
        var decimals = 0;
        while (remainder > 1 && remainder % 10 == 0)
        {
            remainder /= 10;
            decimals++;
        }
        if (remainder != 1 || decimals > WorkingPaperStylesMaximumDecimalPlaces)
        {
            throw new ArgumentOutOfRangeException(
                nameof(moneyScale),
                "WorkingPaper RDE money requires a power-of-ten MoneyScale with at most four decimals.");
        }
        return decimals;
    }

    private const int WorkingPaperStylesMaximumDecimalPlaces = 4;

    /// <summary>
    /// 每一欄的值從哪裡讀，依對應的 JET 欄位決定。系統產生的欄讀整理後的值，所以傳票核准日選「與總帳日期相同」時，
    /// 寫的是總帳日期的值。配對後改名的欄讀原始資料列，只有勾選往下填補的欄位讀填補後的值。
    /// 「人工/自動分錄」欄寫「人工」或「自動」，空白時留白。
    /// </summary>
    private static WorkingPaperHighRiskVoucherDetailColumn ToHighRiskVoucherDetailColumn(
        FieldInfo definition,
        IReadOnlySet<string> fillDownFields)
    {
        var field = JetFieldCatalog.FindGlFieldBySemanticIdentity(definition.JetField!)
            ?? throw new InvalidOperationException($"step4-1 欄位 '{definition.FieldName}' 對應的 JET 欄位 '{definition.JetField}' 不在欄位目錄。");
        if (field.SemanticIdentity == JetFieldCatalog.GlManual)
        {
            return new WorkingPaperHighRiskVoucherDetailColumn(
                definition.FieldName,
                definition.Description ?? definition.FieldName,
                LegacyFieldKind.Text,
                DecimalPlaces: 0,
                WorkingPaperHighRiskVoucherDetailValueSource.IsManual);
        }

        var normalized = field.SemanticIdentity switch
        {
            JetFieldCatalog.GlVoucherNumber => WorkingPaperHighRiskVoucherDetailValueSource.VoucherNumber,
            JetFieldCatalog.GlLineItem => WorkingPaperHighRiskVoucherDetailValueSource.LineItem,
            JetFieldCatalog.GlApprovalDate => WorkingPaperHighRiskVoucherDetailValueSource.ApprovalDate,
            JetFieldCatalog.GlDate => WorkingPaperHighRiskVoucherDetailValueSource.GlDate,
            JetFieldCatalog.GlCreatedBy => WorkingPaperHighRiskVoucherDetailValueSource.CreatedBy,
            JetFieldCatalog.GlApprovedBy => WorkingPaperHighRiskVoucherDetailValueSource.ApprovedBy,
            JetFieldCatalog.GlAccountNumber => WorkingPaperHighRiskVoucherDetailValueSource.AccountNumber,
            JetFieldCatalog.GlAccountName => WorkingPaperHighRiskVoucherDetailValueSource.AccountName,
            JetFieldCatalog.GlDescription => WorkingPaperHighRiskVoucherDetailValueSource.Description,
            JetFieldCatalog.GlSourceModule => WorkingPaperHighRiskVoucherDetailValueSource.SourceModule,
            JetFieldCatalog.GlPostingStatus => WorkingPaperHighRiskVoucherDetailValueSource.PostingStatus,
            JetFieldCatalog.GlAmount => WorkingPaperHighRiskVoucherDetailValueSource.SignedAmount,
            _ => WorkingPaperHighRiskVoucherDetailValueSource.RawField
        };
        // 投影器一定會記下來源欄名。沒有來源欄名的改名欄位，只會出現在直接組出來的欄位定義裡，例如測試。
        // 這時讀不到原始資料列，只能讀整理後的值。
        var readsNormalized = definition.Origin == FieldInfoOrigin.Generated
            || string.IsNullOrEmpty(definition.Description)
            || field.MappingSlots.Any(slot => fillDownFields.Contains(slot.Key));
        return new WorkingPaperHighRiskVoucherDetailColumn(
            definition.FieldName,
            definition.Description ?? definition.FieldName,
            definition.Kind,
            definition.DecimalPlaces,
            readsNormalized ? normalized : WorkingPaperHighRiskVoucherDetailValueSource.RawField);
    }

    private static IReadOnlyList<string> HighRiskSummaryMethodology(WorkingPaperRequest request) =>
        Texts(
            "測試目的",
            "取得查核證據，以測試會計分錄及其他調整：\ni)  不存在因舞弊所導致的重大不實表達；\nii) 有適當的支持性文件；\niii) 反映了相關的事項、情況和交易，並且\niv) 按照財務報導架構，記錄在正確的會計期間。",
            "測試範圍",
            WorkingPaperResultTexts.HighRiskSummaryTestScope(request.PeriodStart, request.PeriodEnd),
            "選擇該測試範圍的理由",
            WorkingPaperResultTexts.HighRiskSummaryScopeRationale,
            "Step 3",
            "辨認高風險條件",
            "風險評估及查核程序：",
            "查核團隊基於下列程序來辨識JE測試之攸關母體及高風險範圍條件：\n•在風險評估與查核團隊討論及計畫討論管理階層踰越控制風險，包含分錄及其他調整\n•了解分錄及其他調整步驟\n•特別詢問處理分錄的會計人員，以及詢問管理階層或其他人員\n•了解交易模式\n•辨認舞弊風險及舞弊因子\n•蒐集查核與特別矛盾之發現，以及辨認舞弊可能已經發生情況之證據\n\n根據上述程序，查核團隊已將所辨認出高風險範圍條件記錄於下方表格。",
            "辨認出高風險範圍條件，並篩選符合條件之分錄進行測試(相關之傳票分錄明細將列在step4)");

    private static string DisplayPrepStartDate(string? prepStartDate) =>
        string.IsNullOrWhiteSpace(prepStartDate)
            ? WorkingPaperNaText
            : string.Concat(prepStartDate.Where(char.IsDigit));
}
