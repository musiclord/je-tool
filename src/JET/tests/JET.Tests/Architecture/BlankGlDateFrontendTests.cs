using Xunit;

namespace JET.Tests.Architecture;

/// <summary>
/// 檢查前端怎麼歸類空白過帳日。它只算在總帳日期空白底下，不列為資料缺漏輔助檢視的子項，
/// 和後端的歸類相同。
/// </summary>
public sealed class BlankGlDateFrontendTests
{
    [Fact]
    public void ValidationUi_DoesNotReadBlankGlDateFromBlankRecords()
    {
        var source = ReadFrontend("js", "steps", "validate-step.js");

        // 畫面不得用 count、category 與 issue 鍵讀取空白過帳日。留下任何一個，都會讓畫面
        // 讀到不存在的欄位，或把總帳日期空白重新算進資料缺漏輔助檢視的異常項次合計。
        Assert.DoesNotContain("blankGlDateCount", source, StringComparison.Ordinal);
        Assert.DoesNotContain("nullLoadMoreSpec('blankGlDate'", source, StringComparison.Ordinal);
        // 這個函式以前叫 nullLoadMoreSpec，上一行用舊名稱檢查。函式目前的名稱 blankPageSpec 同樣不得登記空白過帳日。
        Assert.DoesNotContain("blankPageSpec('blankGlDate'", source, StringComparison.Ordinal);
        Assert.DoesNotContain("['blankGlDate']", source, StringComparison.Ordinal);
        Assert.DoesNotContain("glDate: '空白總帳日期'", source, StringComparison.Ordinal);
    }

    private static string ReadFrontend(params string[] segments)
        => File.ReadAllText(Path.Combine(new[] { SolutionRoot(), "JET", "wwwroot" }.Concat(segments).ToArray()));

    private static string SolutionRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "JET.slnx")))
        {
            directory = directory.Parent;
        }
        return directory?.FullName ?? throw new InvalidOperationException("向上尋不到 JET.slnx。");
    }
}
