using JET.Domain;
using Xunit;

namespace JET.Tests.Domain;

/// <summary>
/// CsvDialectDetector 分隔符偵測規則測試。
/// 使用手工取樣文字（可人工計算各候選分隔符在引號外的出現次數），涵蓋候選字元、引號干擾、每列一致性與並列優先序。
/// </summary>
public sealed class CsvDialectDetectorTests
{
    [Theory]
    [InlineData("a,b,c\n1,2,3\n4,5,6", ',')]
    [InlineData("a\tb\tc\n1\t2\t3", '\t')]
    [InlineData("a;b;c\n1;2;3", ';')]
    [InlineData("a|b|c\n1|2|3", '|')]
    public void DetectDelimiter_ConsistentCandidate_Wins(string sample, char expected)
    {
        Assert.Equal(expected, CsvDialectDetector.DetectDelimiter(sample));
    }

    [Fact]
    public void DetectDelimiter_QuotedCommasDoNotCount()
    {
        // 真正的分隔符是分號，引號內千分位金額的逗號每列數量不一，不能勝出。
        var sample = "科目;金額;摘要\n1101;\"1,234,567.00\";期初\n1102;\"99.00\";\"調整, 沖銷\"";

        Assert.Equal(';', CsvDialectDetector.DetectDelimiter(sample));
    }

    [Fact]
    public void DetectDelimiter_QuotedNewlineKeepsLogicalLineTogether()
    {
        // 第二列的摘要含換行時仍屬於同一個邏輯列，每列都有 2 個 tab，應選出 tab。
        var sample = "a\tb\tc\n1\t\"x\ny\"\t3";

        Assert.Equal('\t', CsvDialectDetector.DetectDelimiter(sample));
    }

    [Fact]
    public void DetectDelimiter_TieBreaksByFixedPriority()
    {
        // 逗號與分號每列各 2 個且皆一致：依固定優先序 , > \t > ; > | 取逗號
        var sample = "a,b;c,d;e\n1,2;3,4;5";

        Assert.Equal(',', CsvDialectDetector.DetectDelimiter(sample));
    }

    [Fact]
    public void DetectDelimiter_InconsistentCounts_FallsBackToHeaderMax()
    {
        // 逗號每列數量不一致（分別為 2 與 1），一致性檢查不通過，退回取標頭列出現次數最多的逗號（2 次）。
        var sample = "a,b,c\n1,2";

        Assert.Equal(',', CsvDialectDetector.DetectDelimiter(sample));
    }

    [Fact]
    public void DetectDelimiter_SingleColumn_ReturnsNull()
    {
        Assert.Null(CsvDialectDetector.DetectDelimiter("日期\n2025-01-01\n2025-01-02"));
    }

    [Fact]
    public void DetectDelimiter_EmptySample_ReturnsNull()
    {
        Assert.Null(CsvDialectDetector.DetectDelimiter(""));
    }

    // 第一行只有空白字元或分隔符時，和讀取器一樣算空白列，不當成標頭。
    // 否則偵測不到分隔符，Tab 與分號檔會用預設的逗號，整個檔讀成一欄。
    [Theory]
    [InlineData("   \r\na\tb\r\n1\t2", '\t')]
    [InlineData("  \r\na;b\r\n1;2", ';')]
    [InlineData("\t\t\r\na\tb\tc\r\n1\t2\t3", '\t')]
    [InlineData(",,\na;b\n1;2", ';')]
    public void DetectDelimiter_LinesOfOnlySpacesOrDelimiters_AreSkippedLikeTheReader(string sample, char expected)
    {
        Assert.Equal(expected, CsvDialectDetector.DetectDelimiter(sample));
    }
}
