using JET.Domain;
using Xunit;

namespace JET.Tests.Architecture;

/// <summary>
/// 建立案件與修改案件畫面輸入時就近顯示的準備日提醒，以及建立案件的畫面送出前檢查名稱與查核期間的四句訊息，
/// 都是後端 <see cref="ProjectMetadataRules"/> 與 <see cref="ProjectNameRules"/> 的副本，這裡逐句比對。
/// 判斷邊界兩邊各有固定答案：後端在 <c>ProjectCreationValidationTests</c>，前端在前端測試。
/// </summary>
public sealed class ProjectMetadataRuleMirrorFrontendTests
{
    [Fact]
    public void PreparationDateWarning_FrontendCopyMatchesBackendWordForWord()
    {
        var create = ReadFrontend("js", "steps", "create-step.js");

        Assert.Contains(
            "warning.textContent = '" + ProjectMetadataRules.PreparationDateWarning + "';",
            create,
            StringComparison.Ordinal);
    }

    [Fact]
    public void PeriodYearMessages_FrontendCopiesMatchBackendWordForWord()
    {
        var create = ReadFrontend("js", "steps", "create-step.js");

        Assert.Contains(
            "periodStart: '" + ProjectMetadataRules.PeriodStartYearOutOfRange + "'",
            create,
            StringComparison.Ordinal);
        Assert.Contains(
            "periodEnd: '" + ProjectMetadataRules.PeriodEndYearOutOfRange + "'",
            create,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// 建立案件的畫面送出前擋下空白名稱與起訖日顛倒，這兩句照抄後端。後端的這兩句各只寫在一個常數，處理器與檢查都引用它。
    /// </summary>
    [Fact]
    public void BlankNameAndReversedPeriodMessages_FrontendCopiesMatchBackendWordForWord()
    {
        var create = ReadFrontend("js", "steps", "create-step.js");

        Assert.Contains(
            "showProblem({ field: 'projectName', message: '" + ProjectNameRules.BlankNameMessage + "' });",
            create,
            StringComparison.Ordinal);
        Assert.Contains(
            "showProblem({ field: 'periodStart', message: '" + ProjectMetadataRules.PeriodStartAfterEnd + "' });",
            create,
            StringComparison.Ordinal);

        // 後端的句子只出現在常數宣告，其他地方引用常數。
        Assert.Equal(1, CountOccurrences(ReadProduct("Domain", "Primitives", "ProjectNameRules.cs"), "\"" + ProjectNameRules.BlankNameMessage + "\""));
        Assert.Equal(1, CountOccurrences(ReadProduct("Domain", "Primitives", "ProjectMetadataRules.cs"), "\"" + ProjectMetadataRules.PeriodStartAfterEnd + "\""));
        var handler = ReadProduct("Application", "Handlers", "Project", "ProjectCreateHandler.cs");
        Assert.DoesNotContain("\"" + ProjectNameRules.BlankNameMessage + "\"", handler, StringComparison.Ordinal);
        Assert.Contains("ProjectNameRules.BlankNameMessage", handler, StringComparison.Ordinal);
    }

    private static int CountOccurrences(string source, string text)
    {
        var count = 0;
        for (var index = source.IndexOf(text, StringComparison.Ordinal); index >= 0;
             index = source.IndexOf(text, index + text.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private static string ReadProduct(params string[] segments)
        => File.ReadAllText(Path.Combine(new[] { SolutionRoot(), "JET" }.Concat(segments).ToArray()));

    private static string ReadFrontend(params string[] segments)
        => File.ReadAllText(Path.Combine(new[] { SolutionRoot(), "JET", "wwwroot" }.Concat(segments).ToArray()));

    private static string SolutionRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "JET.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("向上尋不到 JET.slnx。");
    }
}
