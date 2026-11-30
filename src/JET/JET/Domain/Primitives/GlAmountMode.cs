namespace JET.Domain;

/// <summary>
/// GL 金額的表示方式，四種模式擇一。
/// 舊版用同一個模式，依欄位型別同時涵蓋
/// AmountWithSide 與 AmountWithFlag 兩種情況；這裡拆成兩個明確的模式，比較邏輯仍然共用。
/// </summary>
public enum GlAmountMode
{
    SignedAmount,
    AmountWithSide,
    AmountWithFlag,
    DualAmount
}

public static class GlAmountModeNames
{
    public const string Signed = "signed";
    public const string Side = "side";
    public const string Flag = "flag";
    public const string Dual = "dual";

    public static bool TryParse(string? name, out GlAmountMode mode)
    {
        switch (name?.Trim().ToLowerInvariant())
        {
            case Signed:
                mode = GlAmountMode.SignedAmount;
                return true;
            case Side:
                mode = GlAmountMode.AmountWithSide;
                return true;
            case Flag:
                mode = GlAmountMode.AmountWithFlag;
                return true;
            case Dual:
                mode = GlAmountMode.DualAmount;
                return true;
            default:
                mode = default;
                return false;
        }
    }

    public static string ToWireName(GlAmountMode mode) => mode switch
    {
        GlAmountMode.SignedAmount => Signed,
        GlAmountMode.AmountWithSide => Side,
        GlAmountMode.AmountWithFlag => Flag,
        GlAmountMode.DualAmount => Dual,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null)
    };
}
