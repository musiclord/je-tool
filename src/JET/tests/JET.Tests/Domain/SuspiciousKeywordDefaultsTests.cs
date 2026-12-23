using JET.Domain;
using Xunit;

namespace JET.Tests.Domain;

public sealed class SuspiciousKeywordDefaultsTests
{
    // 預設關鍵字是舊版 JET 的 R2 規則用的 24 個詞，裡面沒有「帳外」。
    [Fact]
    public void Defaults_RetainLegacySimplifiedVariants_WithoutOffBookKeyword()
    {
        // 這些簡體寫法直接列在清單裡，因為程式比對摘要時不會自己把繁體和簡體互相轉換。
        foreach (var keyword in new[] { "调整", "回转", "冲销", "重分类", "避险", "重编", "错误", "计画外", "预算外" })
            Assert.Contains(keyword, SuspiciousKeywordDefaults.Defaults);
        Assert.DoesNotContain("帳外", SuspiciousKeywordDefaults.Defaults);
    }

    [Fact]
    public void Defaults_CoverMethodologyMinimumSet()
    {
        // 預設清單至少要包含這四個關鍵字：調整、錯誤、迴轉、沖銷。
        foreach (var keyword in new[] { "調整", "錯誤", "迴轉", "沖銷" })
        {
            Assert.Contains(keyword, SuspiciousKeywordDefaults.Defaults);
        }
    }

    // 舊版 JET R2 的 24 個詞，順序也相同。
    [Fact]
    public void Defaults_MatchLegacySuspiciousKeywordsInOrder()
    {
        Assert.Equal(
            new[]
            {
                "ADJ", "REV", "RECLASS", "SUSPENSE", "ERROR", "WRONG",
                "調整", "迴轉", "沖銷", "重分類", "避險", "重編", "錯誤", "計畫外", "預算外",
                "调整", "回转", "冲销", "重分类", "避险", "重编", "错误", "计画外", "预算外"
            },
            SuspiciousKeywordDefaults.Defaults);
    }
}
