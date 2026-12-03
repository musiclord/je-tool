using JET.Application;
using JET.Domain;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 匯出報表前讀出藏在活頁簿裡的案件設定與配對。資料和報表需要的不一致時，訊息要指出使用者能去按的那個按鈕。
/// </summary>
public sealed class ReportWorkbookMetadataFactoryTests
{
    // 能走到這個檢查時一定已有確認過的 GL 配對，這時「欄位配對」的按鈕顯示「重新確認配對」。
    [Theory]
    [InlineData("blankSourceBatch")]
    [InlineData("unsupportedApprovalDateMode")]
    public async Task LoadAsync_GlMappingInconsistentWithReport_PointsToReconfirmMapping(string inconsistency)
    {
        var gl = new CommittedMapping(
            DatasetKind.Gl,
            new Dictionary<string, string> { [JetFieldCatalog.GlAmount] = "金額" },
            "flag",
            inconsistency == "blankSourceBatch" ? string.Empty : "batch-1",
            new DateTimeOffset(2026, 7, 14, 0, 0, 0, TimeSpan.Zero),
            GlOptions: inconsistency == "unsupportedApprovalDateMode"
                ? new GlMappingOptions("synthetic-unknown-mode", null, new GlManualAutoPolicy(["1"], ["0"]), [])
                : null);

        var exception = await Assert.ThrowsAsync<JetActionException>(() => ReportWorkbookMetadataFactory.LoadAsync(
            "project-1",
            Document(),
            new FixedMappingStore(gl),
            new FixedCategoryStore(),
            CancellationToken.None));

        Assert.Equal(JetErrorCodes.StaleResult, exception.Code);
        Assert.Contains("欄位配對", exception.Message, StringComparison.Ordinal);
        Assert.Contains("重新確認配對", exception.Message, StringComparison.Ordinal);
    }

    private static ProjectDocument Document() => new(
        ProjectId: "project-1",
        ProjectCode: "P-1",
        ClientName: "報表中繼資料測試",
        OperatorId: "tester",
        PeriodStart: "2025-01-01",
        PeriodEnd: "2025-12-31",
        LastAccountingPeriodDate: "2024-12-31",
        MoneyScale: ProjectDocument.DefaultMoneyScale,
        CreatedUtc: new DateTimeOffset(2026, 7, 14, 0, 0, 0, TimeSpan.Zero),
        CurrentStep: 5,
        SchemaVersion: ProjectDocument.CurrentSchemaVersion);

    private sealed class FixedMappingStore(CommittedMapping gl) : IMappingStateStore
    {
        public Task SaveAsync(string projectId, CommittedMapping mapping, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<CommittedMapping?> FindAsync(string projectId, DatasetKind kind, CancellationToken cancellationToken) =>
            Task.FromResult<CommittedMapping?>(kind == DatasetKind.Gl ? gl : null);
    }

    private sealed class FixedCategoryStore : IAccountCategoryStore
    {
        public Task<AccountCategorySnapshot> ReadAsync(string projectId, CancellationToken cancellationToken) =>
            Task.FromResult(new AccountCategorySnapshot(1, AccountCategoryBuiltIns.All));

        public Task<AccountCategorySnapshot> SaveAsync(
            string projectId,
            int expectedRevision,
            IReadOnlyList<AccountCategory> categories,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
