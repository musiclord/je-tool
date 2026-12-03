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
    // 資料驗證結果沒有、過期或不完整時，下一步寫出資料驗證那一步要按的按鈕。從未執行時按鈕叫「執行驗證」，
    // 已有結果時叫「重新執行驗證」。存下的結果讀不出產生時間時也回過期的那一句，所以那一句定義在 ResultMessages。
    // 產生報告前解析驗證結果失敗時，也回不完整的那一句。
    private const string MissingCurrentValidationReason =
        "尚無資料驗證結果，請按「執行驗證」。";

    private const string StaleValidationReason = ResultMessages.ValidationStale;

    internal const string IncompleteValidationReason =
        "資料驗證結果不完整，請按「重新執行驗證」。";

    // 提醒先寫存下的分錄和來源哪裡不符，接著寫要到哪一步按哪個按鈕。重新確認配對會清掉資料驗證結果，
    // 所以最後寫「重新執行驗證」這件事，不寫成按鈕名稱。畫面上不說明比對方式，也不要求使用者輸出支援日誌。
    private const string StoredTotalsMismatchReason =
        "確認配對存下的筆數或合計和來源不符，請到「欄位配對」按「重新確認配對」後重新執行驗證。";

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
