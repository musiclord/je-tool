using JET.Domain;

namespace JET.AuditCore;

/// <summary>
/// 判斷資料驗證結果能不能沿用時要看的資料。HasCurrentValidationResult 表示目前這份資料還有一筆
/// 沒有因為上游修改而失效的資料驗證結果。其他欄位是那一次結果存下來的存入筆數與合計核對，以及逐科目比對的結果。
/// </summary>
internal sealed record CompletenessEligibilityFacts(
    bool HasCurrentValidationResult,
    bool IsCurrentLogicVersion,
    bool? StoredRowCountMatch,
    bool? StoredAmountMatch,
    bool? AccountComparisonApplicable,
    long? AccountComparisonDifferenceAccountCount,
    string? AccountComparisonNaReason = null);

internal sealed record CompletenessEligibilityDecision(
    bool IsEligible,
    string? Reason,
    string? Warning = null);

/// <summary>
/// 驗證結果能不能沿用，和 GL 與 TB 有沒有差異分開判定，有差異時使用者仍可以繼續篩選。
/// 只有結果缺漏、過期或損壞時才禁止沿用。有差異時只附上提醒，並不表示完整性已經通過。
/// </summary>
internal static class CompletenessEligibility
{
    private const string MissingCurrentValidationReason =
        "目前資料尚無可用的資料驗證結果，請重新執行資料驗證。";

    private const string StaleValidationReason =
        "目前完整性驗證結果已過期，請重新執行資料驗證。";

    private const string IncompleteValidationReason =
        "目前完整性驗證結果不完整，請重新執行資料驗證。";

    // 提醒先寫哪一項沒通過，用字和卡片上的狀態一致，接著說明是 JET 存下的 GL 有誤，以及要回哪一步按哪個按鈕。
    // 畫面上不說明比對方式，也不要求使用者輸出支援日誌。
    private const string StoredTotalsMismatchReason =
        "存入筆數與合計核對未通過：JET 存下的 GL 分錄筆數或金額有誤。請回第三步「GL 欄位配對」按「重新確認配對」，再重新執行驗證。";

    // 這句只接在 GL 與 TB 逐科目比對的提醒後面。差異來自案件資料時使用者可以說明原因，但 JET 自己存錯時沒有原因可說明，
    // 所以存入筆數與合計核對的提醒後面不接這句。
    private const string ContinueWithExplanationSuffix = " 審計員可說明差異原因並繼續篩選與匯出。";

    internal static CompletenessEligibilityDecision Evaluate(CompletenessEligibilityFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        if (!facts.HasCurrentValidationResult)
        {
            return Ineligible(MissingCurrentValidationReason);
        }

        if ((facts.StoredRowCountMatch is null) != (facts.StoredAmountMatch is null)
            || facts.AccountComparisonApplicable is null
            || facts.AccountComparisonDifferenceAccountCount is null or < 0)
        {
            return Ineligible(IncompleteValidationReason);
        }

        if (!facts.IsCurrentLogicVersion)
        {
            return Ineligible(StaleValidationReason);
        }

        var warnings = new List<string>();
        // 確認 GL 欄位配對時一定會算出存入筆數與合計。萬一資料異常缺了這組數字，就顯示和核對未通過相同的提醒，
        // 請使用者重新確認 GL 欄位配對。
        if (facts.StoredRowCountMatch is not true || facts.StoredAmountMatch is not true)
        {
            warnings.Add(StoredTotalsMismatchReason);
        }

        var accountComparisonWarned = false;
        // 沒有 TB 時不擋後續步驟，提醒直接沿用逐科目比對無法執行的原因句。
        if (facts.AccountComparisonApplicable is not true)
        {
            warnings.Add(facts.AccountComparisonNaReason ?? AccountComparisonProcedure.MissingTbMappingReason);
            accountComparisonWarned = true;
        }

        if (facts.AccountComparisonDifferenceAccountCount is not 0)
        {
            warnings.Add(
                $"GL 與 TB 逐科目比對未通過：仍有 {CountText.Format(facts.AccountComparisonDifferenceAccountCount.Value)} 個科目金額不一致。");
            accountComparisonWarned = true;
        }

        return new CompletenessEligibilityDecision(IsEligible: true, Reason: null,
            Warning: warnings.Count == 0 ? null : string.Join(" ", warnings)
                + (accountComparisonWarned ? ContinueWithExplanationSuffix : string.Empty));
    }

    private static CompletenessEligibilityDecision Ineligible(string reason) =>
        new(IsEligible: false, reason);
}

public static partial class JetAuditProgram
{
    /// <summary>提供驗證結果可用性與差異提醒的共用判定入口。</summary>
    internal static CompletenessEligibilityDecision EvaluateCompletenessEligibility(
        CompletenessEligibilityFacts facts) =>
        CompletenessEligibility.Evaluate(facts);
}
