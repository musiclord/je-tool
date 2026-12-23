using JET.AuditCore;
using JET.Domain;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Infrastructure;

/// <summary>
/// 工作底稿的 planning 只讀兩項「有沒有資料」的事實、有上限的情境計數，以及 GL 與 TB 的欄位定義。
/// 完整性差異與不平傳票各只讀第一頁的一筆，判斷有沒有資料。完整明細由 WorkingPaperWriter 另外讀取，兩種明細各用一個查詢從頭讀到尾。
/// </summary>
public sealed class WorkingPaperPlanningFactsPortTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ExecuteAsync_ReadsOnlyFirstRowPresenceAndPreservesBoundedScenarioCounts(
        bool hasCompletenessDifferences,
        bool hasUnbalancedVouchers)
    {
        var completeness = new RecordingCompletenessRepository(hasCompletenessDifferences);
        var unbalanced = new RecordingVoucherBalanceRepository(hasUnbalancedVouchers);
        IReadOnlyDictionary<int, (long VoucherHitCount, long RowHitCount)> counts =
            new Dictionary<int, (long VoucherHitCount, long RowHitCount)>
            {
                [1] = (7, 3),
                [2] = (0, 0)
        };
        var scenarioCounts = new RecordingScenarioCountsRepository(counts);
        var fieldInfos = new RecordingFieldInfoFactsPort();
        var port = new WorkingPaperPlanningFactsPort(
            completeness,
            unbalanced,
            scenarioCounts,
            fieldInfos);
        var plan = JetAuditProgram.Plan(Request());
        using var source = new CancellationTokenSource();

        var facts = await port.ExecuteAsync(plan, source.Token);

        Assert.Equal(hasCompletenessDifferences, facts.HasCompletenessDifferences);
        Assert.Equal(hasUnbalancedVouchers, facts.HasUnbalancedVouchers);
        Assert.Same(counts, facts.ScenarioHitCounts);

        Assert.Equal(1, completeness.Calls);
        Assert.Equal("project-1", completeness.ProjectId);
        Assert.Equal(10_000, completeness.MoneyScale);
        Assert.Equal("2025-01-01", completeness.PeriodStart);
        Assert.Equal("2025-12-31", completeness.PeriodEnd);
        Assert.Null(completeness.Request?.Cursor);
        Assert.Equal(1, completeness.Request?.PageSize);
        Assert.Equal(source.Token, completeness.CancellationToken);

        Assert.Equal(1, unbalanced.Calls);
        Assert.Equal("project-1", unbalanced.ProjectId);
        Assert.Equal(10_000, unbalanced.MoneyScale);
        Assert.Equal("2025-01-01", unbalanced.PeriodStart);
        Assert.Equal("2025-12-31", unbalanced.PeriodEnd);
        Assert.Null(unbalanced.Request?.Cursor);
        Assert.Equal(1, unbalanced.Request?.PageSize);
        Assert.Equal(source.Token, unbalanced.CancellationToken);

        Assert.Equal(1, scenarioCounts.Calls);
        Assert.Equal("project-1", scenarioCounts.ProjectId);
        Assert.Equal(source.Token, scenarioCounts.CancellationToken);

        Assert.Equal(
            new[] { DatasetKind.Tb, DatasetKind.Gl },
            fieldInfos.Kinds);
        Assert.All(
            fieldInfos.Scopes,
            scope => Assert.Equal(FieldInfoScope.Target, scope));
        Assert.Equal(fieldInfos.TbRows, facts.TargetTbDefinitions);
        Assert.Equal(fieldInfos.GlRows, facts.TargetGlDefinitions);
    }

    [Theory]
    [InlineData(true, false, JetErrorCodes.GlMappingNotConfirmed, "尚未確認 GL 欄位配對，請先到「欄位配對」按「確認配對」。")]
    [InlineData(false, true, JetErrorCodes.InvalidProjectSchema, "尚未確認 TB 欄位配對，請先到「欄位配對」按「確認配對」。")]
    public async Task ExecuteAsync_MissingTargetDefinitions_RequiresMappingCommit(
        bool missingGl,
        bool missingTb,
        string expectedCode,
        string expectedMessage)
    {
        var port = new WorkingPaperPlanningFactsPort(
            new RecordingCompletenessRepository(hasRows: false),
            new RecordingVoucherBalanceRepository(hasRows: false),
            new RecordingScenarioCountsRepository(
                new Dictionary<int, (long VoucherHitCount, long RowHitCount)>()),
            new RecordingFieldInfoFactsPort(missingGl, missingTb));

        var exception = await Assert.ThrowsAsync<JetActionException>(() =>
            port.ExecuteAsync(
                JetAuditProgram.Plan(Request()),
                CancellationToken.None));

        // 目前版本只會在尚未匯入或匯入後尚未重新確認欄位配對時缺少欄位定義。GL 的錯誤碼與訊息和其他需要 GL 配對的作業相同，
        // TB 沒有專用的錯誤碼。
        Assert.Equal(expectedCode, exception.Code);
        Assert.Equal(expectedMessage, exception.Message);
    }

    private static WorkingPaperRequest Request() => new(
        ProjectId: "project-1",
        PeriodStart: "2025-01-01",
        PeriodEnd: "2025-12-31",
        PrepStartDate: "2024-01-01",
        MoneyScale: 10_000,
        ValidationResultId: "validation-run",
        ScenarioRevision: "revision",
        Scenarios:
        [
            new WorkingPaperScenarioSelection(1, "情境一", "理由一"),
            new WorkingPaperScenarioSelection(2, "情境二", "理由二")
        ],
        PopulationScope: GlPopulationScope.AuditPeriod);

    private sealed class RecordingCompletenessRepository(bool hasRows)
        : ICompletenessDiffPageRepository
    {
        public int Calls { get; private set; }

        public string? ProjectId { get; private set; }

        public int MoneyScale { get; private set; }

        public string? PeriodStart { get; private set; }

        public string? PeriodEnd { get; private set; }

        public PageRequest? Request { get; private set; }

        public CancellationToken CancellationToken { get; private set; }

        public Task<PageResult<CompletenessDiffAccount>> GetPageAsync(
            string projectId,
            int moneyScale,
            string periodStart,
            string periodEnd,
            PageRequest request,
            CancellationToken cancellationToken)
        {
            Calls++;
            ProjectId = projectId;
            MoneyScale = moneyScale;
            PeriodStart = periodStart;
            PeriodEnd = periodEnd;
            Request = request;
            CancellationToken = cancellationToken;
            IReadOnlyList<CompletenessDiffAccount> rows = hasRows
                ? [new CompletenessDiffAccount("1101", "現金", 1, 0, 1, false)]
                : [];
            return Task.FromResult(new PageResult<CompletenessDiffAccount>(
                rows,
                hasRows ? "next-page-must-not-be-read" : null));
        }
    }

    private sealed class RecordingVoucherBalanceRepository(bool hasRows)
        : IVoucherBalancePageRepository
    {
        // 規劃事實只查是否有不平傳票，不讀 Step 1-1 明細。
        public IAsyncEnumerable<UnbalancedVoucherDateRow> StreamVoucherDateRowsAsync(
            string projectId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public int Calls { get; private set; }

        public string? ProjectId { get; private set; }

        public int MoneyScale { get; private set; }

        public string? PeriodStart { get; private set; }

        public string? PeriodEnd { get; private set; }

        public PageRequest? Request { get; private set; }

        public CancellationToken CancellationToken { get; private set; }

        public Task<PageResult<UnbalancedVoucher>> GetPageAsync(
            string projectId,
            int moneyScale,
            string periodStart,
            string periodEnd,
            PageRequest request,
            CancellationToken cancellationToken)
        {
            Calls++;
            ProjectId = projectId;
            MoneyScale = moneyScale;
            PeriodStart = periodStart;
            PeriodEnd = periodEnd;
            Request = request;
            CancellationToken = cancellationToken;
            IReadOnlyList<UnbalancedVoucher> rows = hasRows
                ? [new UnbalancedVoucher("JV-1", 2, 1, 1)]
                : [];
            return Task.FromResult(new PageResult<UnbalancedVoucher>(
                rows,
                hasRows ? "next-page-must-not-be-read" : null));
        }
    }

    private sealed class RecordingScenarioCountsRepository(
        IReadOnlyDictionary<int, (long VoucherHitCount, long RowHitCount)> result)
        : IHighRiskSummaryScenariosRepository
    {
        public int Calls { get; private set; }

        public string? ProjectId { get; private set; }

        public CancellationToken CancellationToken { get; private set; }

        public Task<IReadOnlyDictionary<int, (long VoucherHitCount, long RowHitCount)>>
            GetCountsAsync(
                string projectId,
                CancellationToken cancellationToken)
        {
            Calls++;
            ProjectId = projectId;
            CancellationToken = cancellationToken;
            return Task.FromResult(result);
        }

        // 底稿規劃不讀整張傳票的分錄數。寫出 step4-1 時，另外有一個查詢會依序讀出整張傳票的全部分錄。
        public Task<IReadOnlyDictionary<int, long>> GetWholeVoucherRowCountsAsync(
            string projectId, IReadOnlyList<int> scenarioPositions, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingFieldInfoFactsPort(
        bool missingGl = false,
        bool missingTb = false)
        : IFieldInfoFactsPort
    {
        public IReadOnlyList<FieldInfo> TbRows { get; } =
            missingTb
                ? []
                :
                [
                    new FieldInfo(
                        1,
                        "會計科目編號_TB",
                        "來源科目",
                        LegacyFieldKind.Text,
                        18,
                        null)
                ];

        public IReadOnlyList<FieldInfo> GlRows { get; } =
            missingGl
                ? []
                :
                [
                    new FieldInfo(
                        1,
                        "傳票金額_JE",
                        "來源金額",
                        LegacyFieldKind.Number,
                        null,
                        4)
                ];

        public List<DatasetKind> Kinds { get; } = [];

        public List<FieldInfoScope> Scopes { get; } = [];

        public Task<IReadOnlyList<FieldInfo>> ReadAsync(
            string projectId,
            DatasetKind kind,
            FieldInfoScope scope,
            CancellationToken cancellationToken)
        {
            Assert.Equal("project-1", projectId);
            Kinds.Add(kind);
            Scopes.Add(scope);
            return Task.FromResult(
                kind == DatasetKind.Tb ? TbRows : GlRows);
        }
    }
}
