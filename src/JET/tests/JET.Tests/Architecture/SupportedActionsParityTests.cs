using System.Text.RegularExpressions;
using JET.Domain;
using JET.Tests.Application;
using Xunit;

namespace JET.Tests.Architecture;

/// <summary>
/// 檢查前後端 action 清單是否一致：前端 <c>jet-api.js</c> 的
/// <c>SUPPORTED_ACTIONS</c> 必須涵蓋後端 dispatcher 的 <c>RegisteredActions</c>。
/// action 改名或新增只改一邊時，前端會拿到 unknown action 的 bridge_error。
/// 這個測試比對兩邊的清單，讓不一致在測試時就失敗。
/// 這裡以 enableDevTools:true 組裝後端，所以 dev.* 一律註冊。桌面程式只在 Debug 組建打開這個開關。前端清單仍包含 dev.*，
/// Release 組建由 system.ping 的 devToolsEnabled 把面板藏起來，不從清單移除。
/// 載入示範案件與匯出示範檔的五個 action（project.loadDemo 與四個 demo.export*）也留在前端清單，
/// 但後端只在 Debug 組建註冊它們的 handler。所以 Release 組建時，只出現在前端清單的 action 必須剛好是這五個。
/// </summary>
public sealed class SupportedActionsParityTests
{
    [Fact]
    public void FrontendSupportedActions_MatchDispatcherForBuildConfiguration()
    {
        var frontendActions = ReadFrontendSupportedActions();
        Assert.NotEmpty(frontendActions); // 解析結果不得是空集合，避免解析失敗時比對照樣通過。

        using var host = new HandlerTestHost(enableDevTools: true);
        var backendActions = host.Dispatcher.RegisteredActions
            .OrderBy(a => a, StringComparer.Ordinal)
            .ToList();

#if DEBUG
        Assert.Equal(frontendActions, backendActions);
#else
        string[] buildConditionalDemoActions =
        [
            "project.loadDemo",
            "demo.exportGlFile",
            "demo.exportTbFile",
            "demo.exportAccountMappingFile",
            "demo.exportAuthorizedPreparerFile"
        ];
        var frontendOnly = frontendActions
            .Except(backendActions, StringComparer.Ordinal)
            .OrderBy(static action => action, StringComparer.Ordinal)
            .ToArray();
        var backendOnly = backendActions
            .Except(frontendActions, StringComparer.Ordinal)
            .OrderBy(static action => action, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            buildConditionalDemoActions
                .OrderBy(static action => action, StringComparer.Ordinal)
                .ToArray(),
            frontendOnly);
        Assert.Empty(backendOnly);
#endif
    }

    [Fact]
    public void FrontendCancellableActions_AreRegisteredAndClassified()
    {
        var appPath = Path.Combine(SolutionRoot(), "JET", "wwwroot", "js", "app.js");
        var source = File.ReadAllText(appPath);
        var objectMatch = Regex.Match(
            source, @"CANCELLABLE_ACTIONS\s*=\s*\{(?<body>[^}]*)\}", RegexOptions.Singleline);
        Assert.True(objectMatch.Success, "app.js 內找不到 CANCELLABLE_ACTIONS 物件。");

        var cancellable = Regex.Matches(objectMatch.Groups["body"].Value, @"'(?<action>[^']+)'\s*:\s*true")
            .Select(match => match.Groups["action"].Value)
            .ToArray();
        Assert.NotEmpty(cancellable);

        var formalExports = new[]
        {
            "export.validationReports",
            "export.accountMappingTemplate",
            "export.prescreenReport",
            "export.criteriaSelectionReport",
            "export.workingPaperStream"
        };
        Assert.All(formalExports, action => Assert.Contains(action, cancellable));

        using var host = new HandlerTestHost(enableDevTools: true);
        foreach (var action in cancellable)
        {
            Assert.Contains(action, host.Dispatcher.RegisteredActions);
            Assert.True(ActionExecutionPolicy.IsClassified(action), $"取消鈕 action 未受 execution policy 管理：{action}");
            Assert.NotEqual("operation.cancel", action);
        }
    }

    /// <summary>從 wwwroot/js/jet-api.js 解析 SUPPORTED_ACTIONS 陣列的字串常值（排序後回傳）。</summary>
    private static List<string> ReadFrontendSupportedActions()
    {
        var jetApiPath = Path.Combine(SolutionRoot(), "JET", "wwwroot", "js", "jet-api.js");
        Assert.True(File.Exists(jetApiPath), $"找不到前端 API 檔：{jetApiPath}");

        var source = File.ReadAllText(jetApiPath);
        var arrayMatch = Regex.Match(
            source, @"SUPPORTED_ACTIONS\s*=\s*\[(?<body>[^\]]*)\]", RegexOptions.Singleline);
        Assert.True(arrayMatch.Success, "jet-api.js 內找不到 SUPPORTED_ACTIONS 陣列（宣告形狀改了就同步更新本守衛）。");

        return Regex.Matches(arrayMatch.Groups["body"].Value, @"'(?<action>[^']+)'")
            .Select(m => m.Groups["action"].Value)
            .OrderBy(a => a, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>從測試程式所在的資料夾往上找 <c>JET.slnx</c>，回傳方案檔所在的資料夾。</summary>
    private static string SolutionRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "JET.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName
            ?? throw new InvalidOperationException("向上尋不到 JET.slnx。");
    }
}
