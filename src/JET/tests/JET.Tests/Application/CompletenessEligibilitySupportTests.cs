using System.Text.Json;
using System.Text.Json.Nodes;
using JET.Application;
using JET.Domain;
using JET.Infrastructure;
using JET.Tests.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

public sealed class CompletenessEligibilitySupportTests
{
    [Fact]
    public void EvaluateSummary_UsesRawPartFactsAndDoesNotTrustStoredEligibility()
    {
        var run = Run(CurrentValidationSummaryTestData.Create(
            storedEligibility: false,
            storedEligibilityReason: "spoofed"));

        var decision = CompletenessEligibilitySupport.EvaluateSummary(run);

        Assert.True(decision.IsEligible);
        Assert.Null(decision.Reason);
        Assert.Same(run, CompletenessEligibilitySupport.Require(run));
    }

    [Fact]
    public async Task RequireCurrentAsync_WithoutValidationResult_ThrowsDedicatedError()
    {
        var exception = await Assert.ThrowsAsync<JetActionException>(() =>
            CompletenessEligibilitySupport.RequireCurrentAsync(
                new FixedRunStore(null),
                "project-1",
                CancellationToken.None));

        Assert.Equal(JetErrorCodes.CompletenessPrerequisiteFailed, exception.Code);
        Assert.Contains("資料驗證", exception.Message, StringComparison.Ordinal);
    }

    // 篩選、情境的儲存與改名、預篩選與匯出都從這裡取驗證結果。存下的產生時間讀不出來時，
    // 訊息和畫面上驗證結果過期的那一句相同，沒有提到報告。
    [Fact]
    public async Task RequireCurrentAsync_StoredTimeUnreadable_AsksToRerunValidationWithoutMentioningAReport()
    {
        using var root = new TempProjectRoot();
        var database = new SqliteProjectDatabase(new JetProjectFolder(root.Path));
        const string projectId = "unreadable-validation-time";
        await database.EnsureCreatedAsync(projectId, CancellationToken.None);
        var store = new LocalResultStore(database);
        await store.SaveAsync(projectId, Run(CurrentValidationSummaryTestData.Create()), CancellationToken.None);
        await using (var connection = database.CreateConnection(projectId))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE validation_result SET generated_utc = 'synthetic-unreadable-time';";
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }

        var exception = await Assert.ThrowsAsync<JetActionException>(() =>
            CompletenessEligibilitySupport.RequireCurrentAsync(store, projectId, CancellationToken.None));

        Assert.Equal(JetErrorCodes.StaleResult, exception.Code);
        Assert.Equal("資料驗證結果已過期，請按「重新執行驗證」。", exception.Message);
        Assert.DoesNotContain("報告", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{ \"amountMatch\": true }")]
    [InlineData("{ \"rowCountMatch\": \"true\", \"amountMatch\": true }")]
    [InlineData("null")]
    public void Require_WithMalformedStoredTotals_FailsClosed(string storedTotalsJson)
    {
        var summary = CurrentSummaryNode();
        summary["completenessTest"]!["storedTotals"] = JsonNode.Parse(storedTotalsJson);
        var run = Run(summary.ToJsonString(JetJsonStorage.Options));

        var exception = Assert.Throws<JetActionException>(() =>
            CompletenessEligibilitySupport.Require(run));

        Assert.Equal(JetErrorCodes.CompletenessPrerequisiteFailed, exception.Code);
    }

    [Fact]
    public void Require_WithoutAccountComparisonApplicabilityFact_FailsClosed()
    {
        var summary = CurrentSummaryNode();
        summary["completenessTest"]!.AsObject().Remove("naReason");
        var run = Run(summary.ToJsonString(JetJsonStorage.Options));

        var exception = Assert.Throws<JetActionException>(() =>
            CompletenessEligibilitySupport.Require(run));

        Assert.Equal(JetErrorCodes.CompletenessPrerequisiteFailed, exception.Code);
    }

    [Fact]
    public void Require_WithInvalidAccountComparisonDifferenceCount_FailsClosed()
    {
        var run = Run(CurrentValidationSummaryTestData.Create(
            completenessDifferenceCount: -1,
            completenessStatus: "V"));

        var exception = Assert.Throws<JetActionException>(() =>
            CompletenessEligibilitySupport.Require(run));

        Assert.Equal(JetErrorCodes.CompletenessPrerequisiteFailed, exception.Code);
    }

    [Fact]
    public void Require_WithDifferences_PreservesFindingsAndReplacesOldBlockingEligibility()
    {
        var run = Run(CurrentValidationSummaryTestData.Create(
            completenessDifferenceCount: 4, completenessStatus: "V",
            storedEligibility: false, storedEligibilityReason: "previous blocking decision"));
        Assert.Same(run, CompletenessEligibilitySupport.Require(run));
        var completeness = CompletenessEligibilitySupport.ToWireSummary(run).GetProperty("completenessTest");
        Assert.Equal(4, completeness.GetProperty("diffAccountCount").GetInt64());
        Assert.Equal("V", completeness.GetProperty("status").GetString());
        Assert.True(completeness.GetProperty("eligibility").GetProperty("isEligible").GetBoolean());
        Assert.Contains("4", completeness.GetProperty("eligibility").GetProperty("warning").GetString());
    }

    [Fact]
    public void Require_WithStaleValidationLogic_FailsClosed()
    {
        var run = Run(CurrentValidationSummaryTestData.Create(
            logicVersion: "validation-old"));

        var exception = Assert.Throws<JetActionException>(() =>
            CompletenessEligibilitySupport.Require(run));

        Assert.Equal(JetErrorCodes.CompletenessPrerequisiteFailed, exception.Code);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"isEligible\":true,\"reason\":null,\"warning\":42}")]
    public void Require_WithMalformedEligibility_ReportsUnavailableResult(string eligibilityJson)
    {
        var summary = CurrentSummaryNode();
        summary["completenessTest"]!["eligibility"] = JsonNode.Parse(eligibilityJson);
        var exception = Assert.Throws<JetActionException>(() =>
            CompletenessEligibilitySupport.Require(Run(summary.ToJsonString(JetJsonStorage.Options))));
        Assert.Equal(JetErrorCodes.CompletenessPrerequisiteFailed, exception.Code);
    }

    [Fact]
    public void ToWireSummary_AddsBackendEligibilityAndPreservesOtherSummaryFields()
    {
        var run = Run(CurrentValidationSummaryTestData.Create(
            storedEligibility: false,
            storedEligibilityReason: "spoofed"));

        var summary = CompletenessEligibilitySupport.ToWireSummary(run);

        Assert.Equal(17L, summary.GetProperty("stats").GetProperty("glRowCount").GetInt64());
        var eligibility = summary.GetProperty("completenessTest").GetProperty("eligibility");
        Assert.True(eligibility.GetProperty("isEligible").GetBoolean());
        Assert.Equal(JsonValueKind.Null, eligibility.GetProperty("reason").ValueKind);
    }

    private static ResultRecord Run(string summaryJson) =>
        new(
            "validation-run",
            ResultKind.Validation,
            new DateTimeOffset(2025, 12, 31, 12, 0, 0, TimeSpan.Zero),
            summaryJson);

    [Fact]
    public void Require_CompletedValidationWithoutHistoricImportTotals_AllowsContinuationWithWarning()
    {
        // 沒有存入筆數與合計時，validate.run 會輸出這個完整的 null 形狀。這份摘要沒有壞掉，使用者仍可繼續。
        var summary = CurrentSummaryNode();
        summary["completenessTest"]!["storedTotals"] = JsonNode.Parse(
            """{"eligibleSource":null,"gl":null,"rowCountMatch":null,"amountMatch":null}""");
        var run = Run(summary.ToJsonString(JetJsonStorage.Options));
        Assert.Same(run, CompletenessEligibilitySupport.Require(run));
        var eligibility = CompletenessEligibilitySupport.ToWireSummary(run)
            .GetProperty("completenessTest").GetProperty("eligibility");
        Assert.True(eligibility.GetProperty("isEligible").GetBoolean());
        // 提醒的開頭寫出是哪一項檢查，不用「控制總數」這個術語。
        // 新案件確認 GL 欄位配對時一定會算出這組數字。
        // 萬一缺了，提醒和核對未通過時相同，請使用者重新確認 GL 欄位配對。
        Assert.StartsWith("確認配對存下的筆數或合計和來源不符，", eligibility.GetProperty("warning").GetString(), StringComparison.Ordinal);
    }

    private static JsonObject CurrentSummaryNode() =>
        JsonNode.Parse(CurrentValidationSummaryTestData.Create())!.AsObject();

    private sealed class FixedRunStore(ResultRecord? run) : IResultStore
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
            Task.FromResult(run);
    }
}
