using JET.AuditCore;
using Xunit;

namespace JET.Tests.AuditCore;

public sealed class CompletenessEligibilityTests
{
    [Fact]
    public void Evaluate_AllRequiredFactsPass_ReturnsEligible()
    {
        var decision = JetAuditProgram.EvaluateCompletenessEligibility(
            Facts(
                hasCurrentValidationResult: true,
                isCurrentLogicVersion: true,
                storedRowCountMatch: true,
                storedAmountMatch: true,
                accountComparisonApplicable: true,
                accountComparisonDifferenceAccountCount: 0));

        Assert.True(decision.IsEligible);
        Assert.Null(decision.Reason);
    }

    [Fact]
    public void Evaluate_WithoutCurrentValidationResult_FailsClosed()
    {
        var decision = JetAuditProgram.EvaluateCompletenessEligibility(
            Facts(hasCurrentValidationResult: false));

        Assert.False(decision.IsEligible);
        Assert.Contains("尚無資料驗證結果", decision.Reason, StringComparison.Ordinal);
        // 下一步寫出要按的按鈕，這是使用者定的寫法。
        Assert.Contains("請按「執行驗證」", decision.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Evaluate_WithStaleLogicVersion_FailsClosed()
    {
        var decision = JetAuditProgram.EvaluateCompletenessEligibility(
            Facts(isCurrentLogicVersion: false));

        Assert.False(decision.IsEligible);
        Assert.Contains("請按「重新執行驗證」", decision.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void Evaluate_WhenStoredTotalsDoesNotMatch_AllowsContinuationWithWarning(
        bool rowCountMatch,
        bool amountMatch)
    {
        var decision = JetAuditProgram.EvaluateCompletenessEligibility(
            Facts(
                storedRowCountMatch: rowCountMatch,
                storedAmountMatch: amountMatch));

        Assert.True(decision.IsEligible);
        Assert.Null(decision.Reason);
        // 提醒寫出存下的筆數或合計和來源不符，以及重新確認配對這個下一步。
        Assert.Contains("確認配對存下的筆數或合計和來源不符", decision.Warning, StringComparison.Ordinal);
        Assert.Contains("「重新確認配對」", decision.Warning, StringComparison.Ordinal);
    }

    [Fact]
    public void Evaluate_WhenAccountComparisonIsNotApplicable_AllowsContinuationWithWarning()
    {
        var decision = JetAuditProgram.EvaluateCompletenessEligibility(
            Facts(accountComparisonApplicable: false));

        Assert.True(decision.IsEligible);
        Assert.Null(decision.Reason);
        Assert.Contains("TB 欄位配對", decision.Warning, StringComparison.Ordinal);
    }

    [Fact]
    public void Evaluate_WhenAccountComparisonHasDifferences_AllowsContinuationWithWarning()
    {
        var decision = JetAuditProgram.EvaluateCompletenessEligibility(
            Facts(accountComparisonDifferenceAccountCount: 3));

        Assert.True(decision.IsEligible);
        Assert.Null(decision.Reason);
        Assert.Contains("3", decision.Warning, StringComparison.Ordinal);
    }

    [Fact]
    public void Evaluate_WhenRequiredFactsAreMissing_FailsClosed()
    {
        var decision = JetAuditProgram.EvaluateCompletenessEligibility(
            Facts(storedRowCountMatch: null));

        Assert.False(decision.IsEligible);
        Assert.Contains("結果不完整", decision.Reason, StringComparison.Ordinal);
    }

    private static CompletenessEligibilityFacts Facts(
        bool hasCurrentValidationResult = true,
        bool isCurrentLogicVersion = true,
        bool? storedRowCountMatch = true,
        bool? storedAmountMatch = true,
        bool? accountComparisonApplicable = true,
        long? accountComparisonDifferenceAccountCount = 0) =>
        new(
            hasCurrentValidationResult,
            isCurrentLogicVersion,
            storedRowCountMatch,
            storedAmountMatch,
            accountComparisonApplicable,
            accountComparisonDifferenceAccountCount);
}
