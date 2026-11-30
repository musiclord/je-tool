namespace JET.Domain;

/// <summary>
/// 檢查 GL 投影後的借方總額與貸方總額是不是都是 0，在金額模式選錯時攔下這批資料。
///
/// GL 金額投影成功，沒有列層級的錯誤，GL 也有分錄，但所有分錄的借方總額與貸方總額都是 0 時，
/// 幾乎一定是金額欄配錯了。最常見的是把借貸金額配到「傳票總額」欄，同一張傳票每一列都填一樣的
/// 總借與總貸，<see cref="GlAmountMode.DualAmount"/> 逐列算借減貸就一定是 0。另一種是把金額配到空欄。
/// 這時 GL 的借貸淨額全是 0，無法做完整性測試（逐科目的 GL 加總全是 0，和 TB 全部不符），後續所有規則也無法執行，
/// 而且問題要到兩步之後才會以「完整性全科目不符」這種看不出原因的樣子出現。
/// 所以這項檢查在 <c>mapping.commit.gl</c> 投影提交前就攔下，整批 rollback，並回傳使用者可以照著處理的錯誤訊息。
/// </summary>
public static class GlProjectionGuard
{
    /// <summary>
    /// GL 有分錄，但借方總額與貸方總額都是 0，表示金額欄很可能配錯。
    /// GL 沒有分錄（projectedRowCount == 0）時不在這個檢查的範圍，由 GL 投影另外回報 <see cref="EmptyGlMessage"/>。
    /// </summary>
    public static bool IsDegenerateAmountPopulation(
        long projectedRowCount,
        long totalDebitScaled,
        long totalCreditScaled) =>
        projectedRowCount > 0 && totalDebitScaled == 0 && totalCreditScaled == 0;

    public const string DegenerateAmountMessage =
        "GL 借方與貸方總額皆為 0，請確認所選金額欄是每列的分錄金額，而非傳票總額或空白欄。";

    /// <summary>
    /// 依查核期間與過帳狀態篩選後，GL 沒有任何分錄時的訊息。
    /// </summary>
    public const string EmptyGlMessage =
        "依查核期間與過帳狀態篩選後，GL 沒有可測試的分錄，本次配對未儲存。請確認查核期間或過帳狀態要納入的值。";
}
