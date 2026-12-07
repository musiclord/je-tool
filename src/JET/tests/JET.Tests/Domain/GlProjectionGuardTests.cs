using JET.Domain;
using Xunit;

namespace JET.Tests.Domain;

/// <summary>
/// GL 借貸總額全為 0 的判定（Domain 純函式）。GL 沒有分錄時不在檢查範圍，有分錄且借方與貸方總額都是 0 才算退化，
/// 任一側不是 0 就算正常。對應的情境是借貸金額欄誤配到傳票總額，逐列淨額一定是 0。
/// </summary>
public sealed class GlProjectionGuardTests
{
    [Theory]
    [InlineData(0, 0, 0, false)]      // 空 GL 不在檢查範圍內
    [InlineData(1, 0, 0, true)]       // 邊界案例：1 列且借貸皆 0，判定為退化
    [InlineData(121121, 0, 0, true)]  // 大量列且借貸皆 0 的退化情境
    [InlineData(5, 100, 0, false)]    // 僅有借方金額，判定正常
    [InlineData(5, 0, 100, false)]    // 僅有貸方金額，判定正常
    [InlineData(5, 100, 100, false)]  // 借貸雙方都有金額，判定正常
    [InlineData(5, -100, 0, false)]   // 借方為負彙總（scaled 累計）仍屬非 0，判定正常
    public void IsDegenerateAmountPopulation_FlagsOnlyNonEmptyAllZero(
        long projectedRowCount, long totalDebitScaled, long totalCreditScaled, bool expected)
    {
        Assert.Equal(
            expected,
            GlProjectionGuard.IsDegenerateAmountPopulation(projectedRowCount, totalDebitScaled, totalCreditScaled));
    }
}
