using System.Text.Json;
using JET.Application;
using JET.AuditCore;
using JET.Domain;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 正式工作底稿只有一個 constructor，一律走完整的 typed lifecycle，失敗時也不會改用其他寫法。
/// 底稿只從依計畫寫出的正式入口產生。這個測試也核對寫出前後惰性重判過期狀態（stale refresh）的順序。
/// </summary>
public sealed class ExportWorkingPaperTypedSeamTests
{
    [Fact]
    public Task SolePath_RunsTypedLifecycleAndWriterAfterLazyStaleRefresh() =>
        VerifyTypedLifecycleAsync(rejectUnusedPrepublicationCatalog: false);

    [Fact]
    public Task UnusedPrepublicationCatalogRead_CannotPreventWorkingPaperPublication() =>
        VerifyTypedLifecycleAsync(rejectUnusedPrepublicationCatalog: true);

    private static async Task VerifyTypedLifecycleAsync(bool rejectUnusedPrepublicationCatalog)
    {
        const string projectId = "typed-working-paper-export";
        const string validationResultId = "validation-current";
        const string prescreenResultId = "prescreen-current";
        var order = new List<string>();
        var savedUtc = new DateTimeOffset(2026, 7, 19, 3, 4, 5, TimeSpan.Zero);
        var scenario = Scenario(savedUtc);
        var scenarios = new RecordingScenarioStore([scenario]);
        var revision = FilterPopulationScopeParser
            .RequireCurrentRevision([scenario])
            .Revision;
        var runs = new CurrentRunStore(
            Run(validationResultId, ResultKind.Validation, RuleLogicVersions.Validation),
            Run(prescreenResultId, ResultKind.Prescreen, RuleLogicVersions.Prescreen));
        var project = Project(projectId);
        var projectStore = new FixedProjectStore(project);
        var materializer = new RecordingMaterializer(order);
        var materializeService = new FilterHitMaterializeService(
            materializer,
            projectStore,
            scenarios,
            new NullMappingStore(),
            new ActionExecutionGate(),
            accountMappingStore: new ReadyAccountMappingStore());
        var factsPort = new RecordingPlanningFactsPort(order);
        var writer = new RecordingPlanWriter(order);
        using var cancellation = new CancellationTokenSource();
        var reportStore = new ExecutingReportStore(
            projectId,
            CurrentCriteria(
                validationResultId,
                prescreenResultId,
                revision,
                savedUtc),
            StaleWorkingPaper(savedUtc),
            order,
            cancellation,
            rejectUnusedPrepublicationCatalog);
        // handler 從作用中案件的資料庫組取 writer 與 repository，
        // 替身放進資料庫組後再進入 session。
        var session = new ProjectSession();
        session.Enter(
            projectId,
            TestProjectRepositories.Unconfigured(ProjectDocument.DefaultDatabaseProvider) with
            {
                WorkingPaperPlanWriter = writer,
                WorkingPaperPlanningFacts = factsPort,
                FilterScenarios = scenarios,
                FilterHitMaterializeService = materializeService,
                Results = runs,
                ResultStaleStates = new FixedResultStaleStateStore(Filter: false),
                ReportStore = reportStore,
                MappingStates = new FixedMetadataMappingStore(),
                AccountCategories = new BuiltInAccountCategoryStore(),
            });
        var handler = new ExportWorkingPaperStreamHandler(projectStore, session, new NullEventPublisher());
        using var payload = JsonDocument.Parse(
            $$"""
            {
              "validationResultId": "{{validationResultId}}",
              "scenarioRevision": "{{revision}}",
              "scenarioPositions": [1]
            }
            """);

        var response = await handler.HandleAsync(payload.RootElement, cancellation.Token);
        Assert.True(cancellation.IsCancellationRequested);

        Assert.Equal(1, writer.TypedCalls);
        // 底稿只依計畫寫出。
        Assert.Equal(1, factsPort.Calls);
        Assert.False(factsPort.InitialPlan?.IsFinalized);
        Assert.True(writer.Plan?.IsFinalized);
        // 發布後須再重判全部索引。
        // 這裡斷言完整的順序與次數：writer 先完成，最後才重判過期狀態，發布前也不讀清單。
        // 每個條件組儲存時就存好結果、匯出直接讀，結果沒有過期就不重算，所以順序裡沒有 materialize。
        Assert.Equal(
            new[] { "stale-refresh", "facts", "typed-writer", "stale-refresh" },
            order);

        Assert.Equal(2, reportStore.MarkStaleCalls);
        Assert.False(reportStore.CriteriaWasMarkedStale);
        Assert.True(reportStore.OldWorkingPaperWasMarkedStale);
        // 寫底稿前不需要 Criteria 檔，發布前讀到的清單也沒有地方使用，所以只在發布後讀一次清單。
        Assert.Equal(1, reportStore.ListCalls);
        Assert.Equal(new[] { "published", "response-catalog" }, reportStore.CatalogOrder);
        Assert.Equal(new[] { "criteria-current", "working-paper-old", "working-paper-current" }, Assert.Single(reportStore.CatalogReportIds));
        var data = JsonSerializer.SerializeToElement(response, JetJsonStorage.Options);
        var catalog = data.GetProperty("reports");
        Assert.Equal(new[] { "criteria-current", "working-paper-old", "working-paper-current" }, catalog.EnumerateArray()
            .Select(report => report.GetProperty("reportId").GetString()));
        var old = Assert.Single(catalog.EnumerateArray(), report => report.GetProperty("reportId").GetString() == "working-paper-old");
        Assert.True(old.GetProperty("stale").GetBoolean());
        var published = Assert.Single(catalog.EnumerateArray(), report => report.GetProperty("reportId").GetString() == "working-paper-current");
        Assert.False(published.GetProperty("stale").GetBoolean());
        Assert.Equal(data.GetProperty("publishedReport").GetRawText(), published.GetRawText());

        Assert.Equal(projectId, writer.Context?.ProjectId);
        Assert.Equal(validationResultId, writer.Context?.ValidationResultId);
        Assert.Null(typeof(WorkingPaperContext).GetProperty("PrescreenResultId"));
        Assert.Equal(revision, writer.Context?.ScenarioRevision);
        Assert.Equal(new[] { 1 }, writer.Context?.ScenarioPositions);
        // WorkingPaperContext 不帶條件說明，條件說明在底稿計畫的情境裡。

        var plan = Assert.IsType<WorkingPaperPlan>(writer.Plan);
        Assert.Equal(validationResultId, plan.Request.ValidationResultId);
        Assert.Null(typeof(WorkingPaperRequest).GetProperty("PrescreenResultId"));
        Assert.Equal(revision, plan.Request.ScenarioRevision);
        Assert.NotNull(plan.Request.WorkbookMetadata);
        Assert.Empty(plan.Request.CustomFields ?? []);
        var selected = Assert.Single(plan.Scenarios);
        Assert.Equal(1, selected.Position);
        Assert.Equal("未預期借貸組合", selected.Name);
        Assert.Equal("驗證舊 IDEA 工作底稿標記範圍", selected.Rationale);
        Assert.Equal(WorkingPaperScenarioTagScope.HitVoucherRows, selected.TagScope);
        // 每條已儲存的條件都把完整說明帶進工作底稿，預篩選條件也一樣。
        Assert.Equal("預篩選：未預期借貸組合", selected.ConditionLogic);
        Assert.Equal(7, selected.VoucherHitCount);
        Assert.Equal(3, selected.RowHitCount);
        var fieldInfo = Assert.IsType<FieldInfoProjection>(plan.FieldInfo);
        Assert.Equal(
            // 改名欄位的「配對前欄位名稱」寫來源欄名本身，和來源檔的欄名一字不差。
            [new FieldInfoRow("來源科目", "文字型態", 18, null, "會計科目編號_TB")],
            fieldInfo.TbRows);
        Assert.Equal(
            [new FieldInfoRow("來源金額", "數字型態", null, 4, "傳票金額_JE")],
            fieldInfo.GlRows);
        Assert.Equal(
            new[] { 1 },
            Sheet(plan, WorkingPaperSheetCatalog.HighRiskVoucher).ScenarioPositions);
        Assert.Equal(
            new[] { 1 },
            Sheet(plan, WorkingPaperSheetCatalog.HighRiskVoucherDetail).ScenarioPositions);
        Assert.Equal(
            "基於上述程序，查核團隊對於JE測試母體之完整性，尚需於Step1-3說明以取得足夠的查核證據。",
            Sheet(plan, WorkingPaperSheetCatalog.Completeness).Conclusion);

        var source = Assert.IsType<ReportSourceRefs>(
            reportStore.WorkingPaperRequest?.SourceRef);
        Assert.Equal(validationResultId, source.ValidationResultId);
        Assert.Null(source.PrescreenResultId);
        Assert.Equal(revision, source.ScenarioRevision);
        Assert.Equal(new[] { 1 }, source.ScenarioPositions);
    }

    private static WorkingPaperSheetPlan Sheet(WorkingPaperPlan plan, string name) =>
        plan.Sheets.Single(sheet =>
            string.Equals(sheet.SheetName, name, StringComparison.Ordinal));

    private static ResultRecord Run(string id, ResultKind kind, string logicVersion) => new(
        id,
        kind,
        new DateTimeOffset(2026, 7, 19, 3, 0, 0, TimeSpan.Zero),
        kind == ResultKind.Validation
            ? CurrentValidationSummaryTestData.Create(
                id,
                new DateTimeOffset(2026, 7, 19, 3, 0, 0, TimeSpan.Zero),
                logicVersion)
            : $"{{\"resultRef\":{{\"logicVersion\":\"{logicVersion}\"}}}}");

    private static SavedFilterScenario Scenario(DateTimeOffset savedUtc) => new(
        Position: 1,
        Name: "未預期借貸組合",
        Rationale: "驗證舊 IDEA 工作底稿標記範圍",
        DefinitionJson:
            $$"""
            {
              "name": "未預期借貸組合",
              "rationale": "驗證舊 IDEA 工作底稿標記範圍",
              "groups": [
                {
                  "join": "AND",
                  "conditions": [
                    { "join": "AND", "type": "prescreen", "prescreenKey": "unexpectedAccountPair" }
                  ]
                }
              ],
              "populationScope": "auditPeriod",
              "logicVersion": "{{RuleLogicVersions.Filter}}"
            }
            """,
        SavedUtc: savedUtc);

    private static ProjectDocument Project(string projectId) => new(
        ProjectId: projectId,
        ProjectCode: "TYPED-WORKING_PAPER",
        ClientName: "Typed WorkingPaper Entity",
        OperatorId: "tester",
        PeriodStart: "2025-01-01",
        PeriodEnd: "2025-12-31",
        LastAccountingPeriodDate: "2024-12-31",
        MoneyScale: 10_000,
        CreatedUtc: DateTimeOffset.UnixEpoch,
        CurrentStep: 5,
        SchemaVersion: ProjectDocument.CurrentSchemaVersion);

    private static Report CurrentCriteria(
        string validationResultId,
        string prescreenResultId,
        string revision,
        DateTimeOffset generatedUtc) => new(
            "criteria-current",
            ReportKind.CriteriaSelectionReport,
            "criteria-current.xlsx",
            new ReportSourceRefs(
                validationResultId,
                prescreenResultId,
                revision,
                // 這份 fixture 刻意保持在最新狀態，明確寫出和 FixedResultStaleStateStore 相同的來源版本。舊報告缺少版本時判為過期，另有測試涵蓋。
                [1], FilterDataRevision: "synthetic-filter-data-revision"),
            generatedUtc,
            1,
            LastWriteUtc: null,
            Stale: false);

    private static Report StaleWorkingPaper(DateTimeOffset generatedUtc) => new(
        "working-paper-old",
        ReportKind.WorkingPaper,
        "working-paper-old.xlsx",
        new ReportSourceRefs(
            "validation-old",
            "prescreen-current",
            "old-revision",
            [1]),
        generatedUtc.AddMinutes(-1),
        1,
        LastWriteUtc: null,
        Stale: false);

    private sealed class RecordingPlanWriter(List<string> order) : IWorkingPaperPlanWriter
    {
        public int TypedCalls { get; private set; }

        public WorkingPaperContext? Context { get; private set; }

        public WorkingPaperPlan? Plan { get; private set; }

        public Task<ExportStats> WriteAsync(
            Stream output,
            WorkingPaperContext context,
            WorkingPaperPlan plan,
            CancellationToken cancellationToken,
            Action<WorkingPaperProgress>? progress = null)
        {
            order.Add("typed-writer");
            TypedCalls++;
            Context = context;
            Plan = plan;
            return Task.FromResult(new ExportStats(
                0,
                [new SheetStat(WorkingPaperSheetCatalog.Cover, 0)]));
        }
    }

    private sealed class RecordingPlanningFactsPort(List<string> order)
        : IWorkingPaperPlanningFactsPort
    {
        public int Calls { get; private set; }

        public WorkingPaperPlan? InitialPlan { get; private set; }

        public Task<WorkingPaperPlanningFacts> ExecuteAsync(
            WorkingPaperPlan plan,
            CancellationToken cancellationToken)
        {
            order.Add("facts");
            Calls++;
            InitialPlan = plan;
            return Task.FromResult(new WorkingPaperPlanningFacts(
                HasCompletenessDifferences: true,
                HasUnbalancedVouchers: true,
                ScenarioHitCounts: new Dictionary<
                    int,
                    (long VoucherHitCount, long RowHitCount)>
                {
                    [1] = (7, 3)
                },
                TargetTbDefinitions:
                [
                    // 欄位事實帶有來歷與對應的 JET 欄位，手工建的事實照投影器的寫法填入。
                    new FieldInfo(
                        1,
                        "會計科目編號_TB",
                        "來源科目",
                        LegacyFieldKind.Text,
                        18,
                        null,
                        FieldInfoOrigin.Renamed,
                        JetFieldCatalog.TbAccountNumber)
                ],
                TargetGlDefinitions:
                [
                    new FieldInfo(
                        1,
                        "傳票金額_JE",
                        "來源金額",
                        LegacyFieldKind.Number,
                        null,
                        4,
                        FieldInfoOrigin.Generated,
                        JetFieldCatalog.GlAmount)
                ]));
        }
    }

    private sealed class RecordingMaterializer(List<string> order)
        : IFilterHitMaterializer
    {
        public Task MaterializeAsync(
            string projectId,
            IReadOnlyList<MaterializableScenario> scenarios,
            FilterConditionContext context,
            CancellationToken cancellationToken,
            bool replaceAll = true)
        {
            order.Add("materialize");
            Assert.Equal("typed-working-paper-export", projectId);
            Assert.Single(scenarios);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingScenarioStore(IReadOnlyList<SavedFilterScenario> scenarios)
        : IFilterScenarioStore
    {
        public int ListCalls { get; private set; }

        public Task ReplaceAllAsync(
            string projectId,
            IReadOnlyList<SavedFilterScenario> replacement,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task RemoveAsync(
            string projectId,
            SavedFilterScenario scenario,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task RenameAsync(
            string projectId,
            SavedFilterScenario scenario,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SavedFilterScenario>> ListAsync(
            string projectId,
            CancellationToken cancellationToken)
        {
            ListCalls++;
            return Task.FromResult(scenarios);
        }
    }

    private sealed class CurrentRunStore(
        ResultRecord validation,
        ResultRecord prescreen) : IResultStore
    {
        public Task SaveAsync(
            string projectId,
            ResultRecord record,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ResultRecord?> FindLatestAsync(
            string projectId,
            ResultKind kind,
            CancellationToken cancellationToken) =>
            Task.FromResult<ResultRecord?>(
                kind == ResultKind.Validation ? validation : prescreen);
    }

    private sealed class FixedResultStaleStateStore(bool Filter) : IResultStaleStateStore
    {
        public Task InvalidateForPreparationDateChangeAsync(string projectId, string? preparationDate, Func<CancellationToken, Task> saveSettings, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<string> ReadFilterDataRevisionAsync(string projectId, CancellationToken cancellationToken) =>
            Task.FromResult("synthetic-filter-data-revision");
        public Task<AuditResultStaleState> ReadAsync(
            string projectId,
            CancellationToken cancellationToken) =>
            Task.FromResult(new AuditResultStaleState(
                Validation: false,
                Prescreen: false,
                Filter));
    }

    private sealed class FixedProjectStore(ProjectDocument document) : IProjectStore
    {
        public Task CreateAsync(
            ProjectDocument created,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        // 測試替身把 ListAsync 回傳的清單轉成項目。這個轉換只放在測試裡，IProjectStore 介面本身沒有預設實作。
        public Task<IReadOnlyList<ProjectStoreEntry>> ListEntriesAsync(CancellationToken cancellationToken) =>
            ProjectStoreTestEntries.FromAsync(ListAsync(cancellationToken));

        public Task<IReadOnlyList<ProjectDocument>> ListAsync(
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProjectDocument>>([document]);

        public Task<ProjectDocument?> FindAsync(
            string projectId,
            CancellationToken cancellationToken) =>
            Task.FromResult<ProjectDocument?>(document);

        public Task SaveAsync(
            ProjectDocument saved,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task DeleteAsync(
            string projectId,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class ExecutingReportStore(
        string expectedProjectId,
        Report criteria,
        Report oldWorkingPaper,
        List<string> order,
        CancellationTokenSource operationCancellation,
        bool rejectUnusedPrepublicationCatalog) : IReportStore
    {
        private Report[] _reports = [criteria, oldWorkingPaper];

        public int MarkStaleCalls { get; private set; }

        public int ListCalls { get; private set; }
        public List<string> CatalogOrder { get; } = [];
        public List<string[]> CatalogReportIds { get; } = [];
        private bool _published;

        public bool CriteriaWasMarkedStale { get; private set; }

        public bool OldWorkingPaperWasMarkedStale { get; private set; }

        public ReportWriteRequest? WorkingPaperRequest { get; private set; }

        public async Task<Report> WriteAsync(
            string projectId,
            ReportWriteRequest request,
            CancellationToken cancellationToken)
        {
            Assert.Equal(expectedProjectId, projectId);
            Assert.Equal(operationCancellation.Token, cancellationToken);
            Assert.Empty(CatalogOrder);
            WorkingPaperRequest = request;
            await using var output = new MemoryStream();
            await request.WriteContentAsync(output, cancellationToken);
            var report = new Report(
                "working-paper-current",
                request.Kind,
                "working-paper-current.xlsx",
                request.SourceRef,
                new DateTimeOffset(2026, 7, 19, 3, 10, 0, TimeSpan.Zero),
                output.Length,
                LastWriteUtc: null,
                Stale: false);
            _reports = [.. _reports, report];
            _published = true;
            CatalogOrder.Add("published");
            operationCancellation.Cancel();
            return report;
        }

        public Task<IReadOnlyList<Report>> WriteBatchAsync(
            string projectId,
            IReadOnlyList<ReportWriteRequest> requests,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Report>> ListAsync(
            string projectId,
            CancellationToken cancellationToken)
        {
            Assert.Equal(expectedProjectId, projectId);
            ListCalls++;
            if (!_published)
            {
                if (rejectUnusedPrepublicationCatalog)
                    throw new IOException("synthetic optional prepublication catalog read failed");
                Assert.Equal(1, ListCalls);
                Assert.Equal(operationCancellation.Token, cancellationToken);
                Assert.False(cancellationToken.IsCancellationRequested);
                Assert.Equal(new[] { "stale-refresh" }, order);
                CatalogOrder.Add("source-catalog");
            }
            else
            {
                Assert.Equal(1, ListCalls);
                Assert.True(operationCancellation.IsCancellationRequested);
                // 發布後讀清單有自己的短期限，使用者在發布後才送出的取消不能傳到這次讀取。
                Assert.True(cancellationToken.CanBeCanceled);
                Assert.False(cancellationToken.IsCancellationRequested);
                // 發布後讀清單要排在第二次重判過期狀態之後。
                // 結果沒有過期時匯出不重算，所以順序裡沒有 materialize。
                Assert.Equal(new[] { "stale-refresh", "facts", "typed-writer", "stale-refresh" }, order);
                Assert.Equal(new[] { "published" }, CatalogOrder);
                CatalogOrder.Add("response-catalog");
            }
            CatalogReportIds.Add(_reports.Select(report => report.ReportId).ToArray());
            return Task.FromResult<IReadOnlyList<Report>>(_reports.ToArray());
        }

        public Task<string> ResolvePathAsync(
            string projectId,
            string reportId,
            CancellationToken cancellationToken)
        {
            Assert.Equal(criteria.ReportId, reportId);
            return Task.FromResult(criteria.RelativeFileName);
        }

        public Task<int> MarkStaleAsync(
            string projectId,
            ReportKind kind,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<int> MarkStaleAsync(
            string projectId,
            Func<Report, bool> predicate,
            CancellationToken cancellationToken)
        {
            order.Add("stale-refresh");
            MarkStaleCalls++;
            CriteriaWasMarkedStale = predicate(criteria);
            OldWorkingPaperWasMarkedStale = predicate(oldWorkingPaper);
            _reports = _reports
                .Select(report =>
                    !report.Stale && predicate(report)
                        ? report with { Stale = true }
                        : report)
                .ToArray();
            return Task.FromResult(OldWorkingPaperWasMarkedStale ? 1 : 0);
        }

        public Task<IAsyncDisposable> AcquireProjectDeletionLeaseAsync(
            string projectId,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class NullMappingStore : IMappingStateStore
    {
        public Task SaveAsync(
            string projectId,
            CommittedMapping mapping,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<CommittedMapping?> FindAsync(
            string projectId,
            DatasetKind kind,
            CancellationToken cancellationToken) =>
            Task.FromResult<CommittedMapping?>(null);
    }

    private sealed class FixedMetadataMappingStore : IMappingStateStore
    {
        public Task SaveAsync(
            string projectId,
            CommittedMapping mapping,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<CommittedMapping?> FindAsync(
            string projectId,
            DatasetKind kind,
            CancellationToken cancellationToken) =>
            Task.FromResult<CommittedMapping?>(kind == DatasetKind.Gl
                ? new CommittedMapping(
                    DatasetKind.Gl,
                    new Dictionary<string, string>(StringComparer.Ordinal),
                    GlAmountModeNames.Signed,
                    "typed-working-paper-gl",
                    DateTimeOffset.UnixEpoch)
                : null);
    }

    private sealed class BuiltInAccountCategoryStore : IAccountCategoryStore
    {
        public Task<AccountCategorySnapshot> ReadAsync(
            string projectId,
            CancellationToken cancellationToken) =>
            Task.FromResult(AccountCategoryCatalog.BuiltInSnapshot);

        public Task<AccountCategorySnapshot> SaveAsync(
            string projectId,
            int expectedRevision,
            IReadOnlyList<AccountCategory> categories,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    // 補算已儲存的情境時也會檢查科目配對。這個替身明確回報案件已有必要的分類，讓產品的檢查照常執行，測試不必略過這項檢查。
    private sealed class ReadyAccountMappingStore : IAccountMappingStore
    {
        public Task<AccountMappingImportResult> ImportAsync(string projectId, ImportSourceDescriptor source,
            IReadOnlyList<string> columns, IAsyncEnumerable<StagingRow> rows, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<AccountMappingState?> FindStateAsync(string projectId, CancellationToken cancellationToken)
            => Task.FromResult<AccountMappingState?>(new("batch", 2, "synthetic.xlsx",
                DateTimeOffset.UnixEpoch, HasAnyCategory: true, HasRevenue: true, HasCounterpart: true));
    }
}
