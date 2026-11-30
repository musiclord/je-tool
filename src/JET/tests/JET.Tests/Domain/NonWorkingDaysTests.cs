using JET.Domain;
using Xunit;

namespace JET.Tests.Domain;

/// <summary>
/// NonWorkingDays 的讀取解析（Resolve）與寫入驗證（Validate）測試。
/// 採用 .NET DayOfWeek 編碼（週日為 0 到週六為 6），預設每週休息日為週六（6）與週日（0）。
/// </summary>
public sealed class NonWorkingDaysTests
{
    // 未設定（null）時回傳預設的週六與週日。
    [Fact]
    public void Resolve_Null_ReturnsDefaultSatSun()
    {
        Assert.Equal(new[] { 0, 6 }, NonWorkingDays.Resolve(null));
    }

    // 明確傳入空集合不同於 null，代表整週皆為工作日，Resolve 應保留空集合。
    [Fact]
    public void Resolve_Empty_ReturnsEmpty()
    {
        Assert.Empty(NonWorkingDays.Resolve(System.Array.Empty<int>()));
    }

    // 移除重複、排序並過濾越界值（寫入端已先驗證，這裡作為防禦性保護）：{5, 1, 3, 1, 9, -2} 應整理為 {1, 3, 5}。
    [Fact]
    public void Resolve_UnsortedDuplicatesOutOfRange_NormalizesAndDropsInvalid()
    {
        Assert.Equal(new[] { 1, 3, 5 }, NonWorkingDays.Resolve(new[] { 5, 1, 3, 1, 9, -2 }));
    }

    // 合法的 0 到 6 全部保留，並移除重複且排序。
    [Fact]
    public void Validate_FullWeekUnsorted_KeepsAllSortedDistinct()
    {
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 6 }, NonWorkingDays.Validate(new[] { 6, 5, 4, 3, 2, 1, 0 }));
    }

    // 低於下界的 -1 應拒絕。
    [Fact]
    public void Validate_BelowMin_ThrowsInvalidPayload()
    {
        var ex = Assert.Throws<JetActionException>(() => NonWorkingDays.Validate(new[] { -1 }));
        Assert.Equal(JetErrorCodes.InvalidPayload, ex.Code);
    }

    // 超過上界的 7 應拒絕。
    [Fact]
    public void Validate_AboveMax_ThrowsInvalidPayload()
    {
        var ex = Assert.Throws<JetActionException>(() => NonWorkingDays.Validate(new[] { 0, 7 }));
        Assert.Equal(JetErrorCodes.InvalidPayload, ex.Code);
    }

    // 空集合屬於合法寫入，代表整週都是工作日。
    [Fact]
    public void Validate_Empty_ReturnsEmpty()
    {
        Assert.Empty(NonWorkingDays.Validate(System.Array.Empty<int>()));
    }
}
