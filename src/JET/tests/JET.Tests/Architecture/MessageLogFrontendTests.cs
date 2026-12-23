using System.Text.RegularExpressions;
using Xunit;

namespace JET.Tests.Architecture;

/// <summary>
/// 檢查長作業的完成訊息：會寫完成句的工作流程長作業，都要明確選擇加入一則完成摘要。
/// 完成句與失敗句的寫法、耗時、最後進度、複製最近 100 則與取消時記下的進度，
/// 由前端測試核對。
/// </summary>
public sealed class MessageLogFrontendTests
{
    [Fact]
    public void WorkflowLongOperations_ExplicitlyOptIntoOneCompletionSummary()
    {
        var validation = ReadFrontend("js", "steps", "validate-step.js");
        var import = ReadFrontend("js", "steps", "import-step.js");
        var filter = ProductSources.FilterStepFrontend();
        var export = ReadFrontend("js", "steps", "export-step.js");
        var combined = validation + import + filter + export;

        foreach (var label in new[]
        {
            "匯入授權編製人員清單",
            // 兩份清單寫全名。
            "上傳國定假日清單",
            "上傳補班日清單",
            "匯入科目配對範本",
            "重建科目配對範本",
            "產生驗證階段報告",
            "產生預篩選報告",
            "執行驗證並產生報告",
            "執行預篩選",
            "查看符合的傳票",
            // 用語以「已儲存」為準，操作名稱寫「儲存」。
            "儲存篩選情境",
            // 按鈕與操作名稱是「產生條件篩選報告」，不重複「完成」。
            "產生條件篩選報告",
            "產生工作底稿",
            "產生工作底稿與預篩選報告"
        })
        {
            Assert.Contains($"Ui.run('{label}'", combined, StringComparison.Ordinal);
        }

        // 操作成功時只記一則訊息。操作有自己的完成訊息時由 completionMessage 提供，Ui.run 會在後面接上耗時再記下來。
        // 使用者取消選檔這類沒有實際執行的情形，completionMessage 傳回空字串，這次操作就不會記成成功。
        Assert.True(
            Regex.Matches(combined, @"logCompletion\s*:\s*true|completionMessage\s*:").Count >= 13,
            "關鍵長操作必須明示 opt-in；不得讓所有 Ui.run 無差別增加成功訊息。");
        Assert.True(
            Regex.Matches(combined, @"logCompletionWhen\s*:|completionMessage\s*:\s*function\s*\(data\)\s*\{\s*return data \?").Count >= 4,
            "含檔案選擇器的操作必須排除 resolved no-op，不能把取消選檔記成成功。");
    }

    private static string ReadFrontend(params string[] segments)
        => File.ReadAllText(
            Path.Combine(new[] { SolutionRoot(), "JET", "wwwroot" }.Concat(segments).ToArray()));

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
