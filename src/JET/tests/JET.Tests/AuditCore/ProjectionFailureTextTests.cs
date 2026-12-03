using JET.AuditCore;
using JET.Domain;
using Xunit;

namespace JET.Tests.AuditCore;

/// <summary>
/// 欄位配對無法轉換時，同一欄同一種問題只寫一次處理方式，再依值列出列號；空白值寫成「空白」。
/// 預期文字都是手寫的固定答案，不從被測程式算出。
/// </summary>
public sealed class ProjectionFailureTextTests
{
    private const string Unlisted = "未歸類為人工或自動。請回到欄位配對把這些值歸類";
    private const string Blank = "是空白。請回到欄位配對，在「來源空白時」選擇處理方式";

    [Fact]
    public void SameFieldAndProblem_WritesInstructionOnceAndListsRowsPerValue()
    {
        var error = ProjectionFailureText.Create(new ProjectionResult(0,
        [
            new RowProjectionError(2, "人工註記", "調整", Unlisted),
            new RowProjectionError(3, "人工註記", "調整", Unlisted),
            new RowProjectionError(139, "人工註記", "補登", Unlisted),
            new RowProjectionError(327, "人工註記", "", Blank),
            new RowProjectionError(568, "人工註記", " 調整 ", Unlisted),
            new RowProjectionError(385, "人工註記", "  ", Blank)
        ]));

        Assert.Equal(JetErrorCodes.ProjectionFailed, error.Code);
        Assert.Collection(
            error.Details!,
            first => Assert.Equal(
                "來源欄「人工註記」有 4 列未歸類為人工或自動：「調整」在第 2、3、568 列　「補登」在第 139 列。請回到欄位配對把這些值歸類。",
                first.Message),
            second => Assert.Equal(
                "來源欄「人工註記」有 2 列是空白：第 327、385 列。請回到欄位配對，在「來源空白時」選擇處理方式。",
                second.Message));
        Assert.All(error.Details!, detail => Assert.Equal("人工註記", detail.SourceColumn));
        Assert.Equal(
            "有 6 列的值無法讀取，本次配對未儲存。" + error.Details![0].Message + error.Details[1].Message,
            error.Message);
        Assert.DoesNotContain("「」", error.Message, StringComparison.Ordinal);
    }

    // 文字欄長度有上限，超過上限的值可能很長，錯誤只顯示前 50 字加「…」，分組仍用完整值，
    // 避免誤把摘要欄配成科目名稱時，錯誤區被整段原文撐滿。
    [Fact]
    public void LongValue_ShowsFirstFiftyCharactersAndKeepsDistinctValues()
    {
        const string reason = "文字超過 400 個字。請縮短來源資料，或改選正確的欄位";
        var error = ProjectionFailureText.Create(new ProjectionResult(0,
        [
            new RowProjectionError(2, "科目名稱", new string('甲', 401), reason),
            new RowProjectionError(3, "科目名稱", new string('甲', 50) + new string('乙', 351), reason)
        ]));

        Assert.Equal(
            "來源欄「科目名稱」有 2 列文字超過 400 個字：「" + new string('甲', 50) + "…」在第 2 列　「"
            + new string('甲', 50) + "…」在第 3 列。請縮短來源資料，或改選正確的欄位。",
            Assert.Single(error.Details!).Message);
    }

    [Fact]
    public void MoreErrorsThanCollected_SaysWhichRowsWereSummarized()
    {
        var error = ProjectionFailureText.Create(new ProjectionResult(0,
            [new RowProjectionError(7, "金額", "abc", "不是有效金額。請確認來源資料的金額格式")])
        {
            TotalErrorCount = 573
        });

        Assert.Equal(
                        "有 573 列的值無法讀取，本次配對未儲存，僅列出部分的值與列號。" +
            "來源欄「金額」有 1 列不是有效金額：「abc」在第 7 列。請確認來源資料的金額格式。",
            error.Message);
    }

    [Fact]
    public void ManyRowsAndValues_ShowFirstTenAndTheRest()
    {
        var rows = Enumerable.Range(2, 12)
            .Select(row => new RowProjectionError(row, "代碼", "X", Unlisted))
            .Concat(Enumerable.Range(1, 11)
                .Select(index => new RowProjectionError(100 + index, "代碼", "V" + index, Unlisted)))
            .ToList();

        var detail = Assert.Single(ProjectionFailureText.Create(new ProjectionResult(0, rows)).Details!);

        Assert.StartsWith(
                        "來源欄「代碼」有 23 列未歸類為人工或自動：「X」在第 2、3、4、5、6、7、8、9、10、11 列，共 12 列　「V1」在第 101 列　",
            detail.Message,
            StringComparison.Ordinal);
        Assert.Contains("「V9」在第 109 列　另有 2 個值。", detail.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("V10", detail.Message, StringComparison.Ordinal);
    }

    // 掃描全部來源列後的分組摘要也一樣：同一欄的多個值之間用全形空白分開，列號本身已經用「、」與「，」，
    // 所以值與值之間不用逗號，也不用「；」。沒有列出的列數接在最後。
    [Fact]
    public void GroupSummaries_SeparateValuesWithFullWidthSpaces()
    {
        var error = ProjectionFailureText.Create(new ProjectionResult(0, [])
        {
            TotalErrorCount = 6,
            ErrorGroups =
            [
                new ProjectionErrorGroupSummary("人工註記", Unlisted, "manual_unlisted", 6,
                [
                    new ProjectionErrorValueSummary("調整", 2,
                        [new RowProjectionError(2, "人工註記", "調整", Unlisted), new RowProjectionError(3, "人工註記", "調整", Unlisted)]),
                    new ProjectionErrorValueSummary("補登", 1, [new RowProjectionError(139, "人工註記", "補登", Unlisted)])
                ], 3)
            ]
        });

        Assert.Equal(
            "來源欄「人工註記」有 6 列未歸類為人工或自動：「調整」在第 2、3 列　「補登」在第 139 列　另有 3 列的值未列出。請回到欄位配對把這些值歸類。",
            Assert.Single(error.Details!).Message);
    }

    [Fact]
    public void SingleValueWithManyRows_DoesNotRepeatTheCountAlreadyInTheSentence()
    {
        var rows = Enumerable.Range(2, 12)
            .Select(row => new RowProjectionError(row, "代碼", "轉入", Unlisted))
            .ToList();

        var detail = Assert.Single(ProjectionFailureText.Create(new ProjectionResult(0, rows)).Details!);

        Assert.Equal(
                        "來源欄「代碼」有 12 列未歸類為人工或自動：「轉入」在第 2、3、4、5、6、7、8、9、10、11 列等。請回到欄位配對把這些值歸類。",
            detail.Message);
    }

    [Fact]
    public void MultiSourceRows_KeepSourceNamesBeforeRowNumbers()
    {
        var detail = Assert.Single(ProjectionFailureText.Create(new ProjectionResult(0,
        [
            new RowProjectionError(7, "金額", "bad", "不是有效金額", "JE.csv"),
            new RowProjectionError(9, "金額", "bad", "不是有效金額", "JE.csv"),
            new RowProjectionError(5, "金額", "bad", "不是有效金額", "JE-q2.csv [Q2]")
        ])).Details!);

        Assert.Equal("來源欄「金額」有 3 列不是有效金額：「bad」在 JE.csv 第 7、9 列，JE-q2.csv [Q2] 第 5 列。", detail.Message);
    }

    [Fact]
    public void ManualAutoReasons_SplitIntoProblemAndInstruction()
    {
        Assert.Equal(1, ProjectionErrorReasons.ManualBlank.Count(character => character == '。'));
        Assert.Equal(1, ProjectionErrorReasons.ManualUnlisted.Count(character => character == '。'));
        Assert.StartsWith("是空白。", ProjectionErrorReasons.ManualBlank, StringComparison.Ordinal);
        Assert.StartsWith("未歸類為人工或自動。", ProjectionErrorReasons.ManualUnlisted, StringComparison.Ordinal);
    }
}
