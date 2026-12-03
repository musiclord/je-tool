using System.Text.Json;
using System.Text.Json.Nodes;
using JET.Application;
using JET.Domain;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 報告的 stale 旗標只表示報告用的來源結果已經失效，和報告有沒有被後來的匯出取代無關。
/// </summary>
public sealed class ReportExportSupportTests
{
    private static readonly ResultRecord CurrentValidation = new(
        "11111111111111111111111111111111",
        ResultKind.Validation,
        new DateTimeOffset(2026, 7, 10, 1, 0, 0, TimeSpan.Zero),
        "{}");
    private static readonly ResultRecord CurrentPrescreen = new(
        "33333333333333333333333333333333",
        ResultKind.Prescreen,
        new DateTimeOffset(2026, 7, 10, 1, 1, 0, TimeSpan.Zero),
        "{}");

    [Fact]
    public void RequireRequestedValidationResult_MatchingResultId_ReturnsNormally()
    {
        ReportExportSupport.RequireRequestedValidationResult(
            CurrentValidation,
            CurrentValidation.ResultId);
    }

    [Fact]
    public void RequireRequestedValidationResult_DifferentResultId_PreservesStaleContract()
    {
        var exception = Assert.Throws<JetActionException>(() =>
            ReportExportSupport.RequireRequestedValidationResult(
                CurrentValidation,
                "22222222222222222222222222222222"));

        Assert.Equal(JetErrorCodes.StaleResult, exception.Code);
        Assert.Equal(ResultMessages.ReportSourceStale(ResultKind.Validation), exception.Message);
    }

    [Theory]
    [InlineData(ResultKind.Validation, "重新執行驗證")]
    [InlineData(ResultKind.Prescreen, "重新執行預篩選")]
    public async Task RequireCurrentRun_SameResultIdButOldLogicVersion_ThrowsStaleResult(
        ResultKind kind,
        string button)
    {
        // 兩次呼叫的結果編號相同，只差摘要記下的規則版本。版本是目前的才回傳這一筆，舊版本要請使用者重新執行。
        var current = new ResultRecord(
            "44444444444444444444444444444444",
            kind,
            new DateTimeOffset(2026, 7, 10, 1, 3, 0, TimeSpan.Zero),
            LogicVersionSummary(kind, RuleLogicVersions.ExpectedFor(kind)!));

        var returned = await ReportExportSupport.RequireCurrentRunAsync(
            new FixedResultStore(current),
            "project-1",
            kind,
            current.ResultId,
            CancellationToken.None);
        Assert.Same(current, returned);

        var outdated = current with { SummaryJson = LogicVersionSummary(kind, "obsolete-synthetic-version") };
        var exception = await Assert.ThrowsAsync<JetActionException>(() =>
            ReportExportSupport.RequireCurrentRunAsync(
                new FixedResultStore(outdated),
                "project-1",
                kind,
                outdated.ResultId,
                CancellationToken.None));

        Assert.Equal(JetErrorCodes.StaleResult, exception.Code);
        Assert.Contains("資料驗證與測試", exception.Message, StringComparison.Ordinal);
        Assert.Contains(button, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RequireRevision_OldFilterLogicVersion_ThrowsStaleResult()
    {
        var savedUtc = new DateTimeOffset(2026, 7, 10, 1, 2, 3, TimeSpan.Zero);
        var scenarios = new[]
        {
            new SavedFilterScenario(
                1,
                "old",
                "old",
                "{\"name\":\"old\",\"groups\":[]}",
                savedUtc)
        };

        var exception = Assert.Throws<JetActionException>(() =>
            ReportExportSupport.RequireRevisionState(scenarios, savedUtc.ToString("O")));

        Assert.Equal(JetErrorCodes.StaleResult, exception.Code);
    }

    [Fact]
    public void IsSourceStale_LegacyCriteriaHasRevisionOnly_ReturnsTrueWithoutRejectingReport()
    {
        var report = Report(
            ReportKind.CriteriaSelectionReport,
            new ReportSourceRefs(ScenarioRevision: "revision-1"));

        var stale = ReportExportSupport.IsSourceStale(
            report,
            CurrentValidation,
            CurrentPrescreen,
            "revision-1",
            [1, 2]);

        Assert.True(stale);
    }

    [Theory]
    [InlineData(ReportKind.CriteriaSelectionReport)]
    [InlineData(ReportKind.WorkingPaper)]
    public void IsSourceStale_ScenarioReportIgnoresLegacyPrescreenReference(
        ReportKind kind)
    {
        // Criteria 報告必須是同一個資料版本，所以這裡明確帶上來源版本，讓這則測試只確認舊的 prescreen 參照不會影響判定。
        var report = Report(
            kind,
            new ReportSourceRefs(
                CurrentValidation.ResultId,
                "legacy-prescreen-run",
                "revision-1",
                kind == ReportKind.CriteriaSelectionReport ? [1, 2] : [2], FilterDataRevision: "9"));

        var stale = ReportExportSupport.IsSourceStale(
            report,
            CurrentValidation,
            latestPrescreen: null,
            filterRevision: "revision-1",
            currentScenarioPositions: [1, 2], currentFilterDataRevision: "9");

        Assert.False(stale);
    }

    [Theory]
    [InlineData("8", "8", true, false)]
    [InlineData("8", "9", false, true)]
    [InlineData("8", null, false, true)]
    [InlineData(null, "8", true, true)]
    // 缺來源版本的底稿一律過期，和 CriteriaSelection 報告的判斷相同。
    [InlineData(null, "8", false, true)]
    public void IsSourceStale_SelectedWorkingPaperUsesItsDataRevision_AndIsStaleWithoutOne(
        string? reportRevision, string? currentRevision, bool allScenarioResultsStale, bool expected)
    {
        var report = Report(ReportKind.WorkingPaper, new ReportSourceRefs(
            ValidationResultId: CurrentValidation.ResultId, ScenarioRevision: "revision-1",
            ScenarioPositions: [1], FilterDataRevision: reportRevision));
        Assert.Equal(expected, ReportExportSupport.IsSourceStale(report, CurrentValidation, null,
            allScenarioResultsStale, "revision-1", [1, 2], currentRevision));
    }

    [Fact]
    public void IsSourceStale_SelectedWorkingPaperDataRevisionDoesNotOverrideValidationOrDefinitionChanges()
    {
        var source = new ReportSourceRefs(ValidationResultId: CurrentValidation.ResultId,
            ScenarioRevision: "revision-1", ScenarioPositions: [2], FilterDataRevision: "8");
        var report = Report(ReportKind.WorkingPaper, source);
        Assert.True(ReportExportSupport.IsSourceStale(report, null, null, false, "revision-1", [1, 2], "8"));
        Assert.True(ReportExportSupport.IsSourceStale(report, CurrentValidation, null, false, "revision-2", [1, 2], "8"));
        Assert.True(ReportExportSupport.IsSourceStale(report, CurrentValidation, null, false, "revision-1", [1], "8"));
    }

    private static Report Report(
        ReportKind kind,
        ReportSourceRefs source)
        => new(
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            kind,
            "placeholder.xlsx",
            source,
            new DateTimeOffset(2026, 7, 10, 1, 2, 0, TimeSpan.Zero),
            0,
            LastWriteUtc: null,
            Stale: false);

    // 目前的結果除了規則版本，摘要的形狀也要正確，所以照正式結果的完整形狀寫，只換掉規則版本。
    private static string LogicVersionSummary(ResultKind kind, string logicVersion)
    {
        var summary = JsonNode.Parse(kind == ResultKind.Validation
            ? CurrentValidationSummaryTestData.Create()
            : ReportWriterTestSupport.PrescreenSummaryJson())!;
        summary["resultRef"]!["logicVersion"] = logicVersion;
        return summary.ToJsonString();
    }

    // 不開案件資料庫，只回傳建構時給的那一筆結果。
    private sealed class FixedResultStore(ResultRecord run) : IResultStore
    {
        public Task SaveAsync(
            string projectId,
            ResultRecord record,
            CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<ResultRecord?> FindLatestAsync(
            string projectId,
            ResultKind kind,
            CancellationToken cancellationToken) =>
            Task.FromResult<ResultRecord?>(run);
    }
}
