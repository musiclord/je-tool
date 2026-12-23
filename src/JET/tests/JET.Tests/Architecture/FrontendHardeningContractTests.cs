using System.Text.RegularExpressions;
using Xunit;

namespace JET.Tests.Architecture;

/// <summary>
/// 用原始碼檢查前端與視窗的防護做法有沒有接上。這些測試只核對用到的基本函式、呼叫位置與先後順序，
/// 實際遇到慢回應時的表現與畫面上看不看得到，不在這裡核對。
/// </summary>
public sealed class FrontendHardeningContractTests
{
    [Fact]
    public void NativeWindowClose_RoutesThroughFrontendDepartureAndSharedGateFallback()
    {
        var form = File.ReadAllText(Path.Combine(SolutionRoot(), "JET", "Form1.cs"));
        var closing = ExtractCSharpMethod(form, "OnFormClosing");
        var frontendExit = ExtractCSharpMethod(form, "RequestFrontendExitAsync");
        var busyFallback = ExtractCSharpMethod(form, "NotifyBusyNativeExitAsync");

        AssertOrder(
            closing,
            "CloseReason.UserClosing",
            "e.Cancel = true",
            "RequestFrontendExitAsync()");
        Assert.Contains("window.JetUi.exitApp()", frontendExit, StringComparison.Ordinal);
        AssertOrder(
            closing,
            "TryAcquireShutdownExecutionLease",
            "_runtime.Dispose()");
        Assert.Contains("NotifyBusyNativeExitAsync", closing, StringComparison.Ordinal);
        // 作業還在進行時的提示交給前端畫面上離開案件用的同一個函式。句子與選句條件只寫在前端，
        // 由 NativeBusyExit_UsesTheFrontendDepartureGuidance_WithoutItsOwnSentences 與 BusyExitMessage_IsTheFrontendSentenceForWaitingUntilTheOperationEnds 核對。
        Assert.Contains("window.JetUi.showBusyDepartureGuidance(", busyFallback, StringComparison.Ordinal);
    }

    [Fact]
    public void NativeBusyExit_UsesTheFrontendDepartureGuidance_WithoutItsOwnSentences()
    {
        var form = File.ReadAllText(Path.Combine(SolutionRoot(), "JET", "Form1.cs"));
        var busyFallback = ExtractCSharpMethod(form, "NotifyBusyNativeExitAsync");

        // 作業還在進行時關閉視窗，提示和畫面上的「退出」「回首頁」用同一個前端函式，Form1 不另寫句子與選句條件。
        Assert.DoesNotContain("作業還在進行，請先按「取消作業」。", busyFallback, StringComparison.Ordinal);
        Assert.DoesNotContain("state.activeRequestId", busyFallback, StringComparison.Ordinal);
        Assert.Contains("window.JetUi.showBusyDepartureGuidance(", busyFallback, StringComparison.Ordinal);
        // 前端沒有這個函式時，才改跳出寫著 BusyExitMessage 的對話框。
        AssertOrder(busyFallback, "typeof window.JetUi.showBusyDepartureGuidance === 'function'", "MessageBox.Show(");
        Assert.Contains(
            "showBusyDepartureGuidance: showBusyDepartureGuidance",
            ReadFrontend("js", "ui-core.js"),
            StringComparison.Ordinal);
    }

    [Fact]
    public void BusyExitMessage_IsTheFrontendSentenceForWaitingUntilTheOperationEnds()
    {
        var form = File.ReadAllText(Path.Combine(SolutionRoot(), "JET", "Form1.cs"));
        var busyExit = Regex.Match(form, @"const string BusyExitMessage = ""(?<text>[^""]*)"";", RegexOptions.CultureInvariant);
        Assert.True(busyExit.Success, "Form1.cs 找不到 BusyExitMessage。");

        // 前端在沒有可以取消的作業時說的那一句，就是對話框與 Windows 關機畫面上的那一句。
        var core = ReadFrontend("js", "ui-core.js");
        var start = core.IndexOf("function departureRetryMessage(state)", StringComparison.Ordinal);
        Assert.True(start >= 0, "ui-core.js 找不到 departureRetryMessage。");
        var body = core[start..core.IndexOf("\n  }\n", start, StringComparison.Ordinal)];
        var waiting = Regex.Match(body, @":\s*'(?<text>[^']*)'", RegexOptions.CultureInvariant);
        Assert.True(waiting.Success, "departureRetryMessage 找不到沒有可以取消的作業時的那一句。");
        Assert.Equal(waiting.Groups["text"].Value, busyExit.Groups["text"].Value);
    }

    [Fact]
    public void NativeShutdown_WhileAnOperationRuns_RegistersTheReasonWithWindowsWithoutADialog()
    {
        var form = File.ReadAllText(Path.Combine(SolutionRoot(), "JET", "Form1.cs"));
        // 先用斷言確認方法存在，方法不見時測試會停在這個斷言，不會等到擷取方法時才丟出例外。
        Assert.Contains("void WndProc(", form, StringComparison.Ordinal);
        var closing = ExtractCSharpMethod(form, "OnFormClosing");
        var windowMessages = ExtractCSharpMethod(form, "WndProc");

        // Windows 問能不能關機時作業還在進行：先把原因登記給 Windows 再回覆，不跳對話框，也不改走畫面上的提示。
        AssertOrder(
            closing,
            "TryAcquireShutdownExecutionLease",
            "CloseReason.WindowsShutDown",
            "ShutdownBlockReasonCreate(Handle, BusyExitMessage)",
            "MessageBox.Show(",
            "NotifyBusyNativeExitAsync()");
        // 可以關閉時先撤回原因，再釋放 runtime。
        AssertOrder(closing, "ShutdownBlockReasonDestroy(", "_runtime.Dispose()");
        // 關機被取消時撤回原因，其他訊息照常交給 WinForms。
        AssertOrder(windowMessages, "WmEndSession", "m.WParam == IntPtr.Zero", "ShutdownBlockReasonDestroy(", "base.WndProc(ref m)");
        // 登記的原因沿用作業還在進行時的同一句。
        Assert.Contains("BusyExitMessage = \"作業還在進行，請等它完成後再試一次。\"", form, StringComparison.Ordinal);
    }

    [Fact]
    public void PressingCloseAgainWhileTheFrontendIsStuck_ClosesThroughTheSharedGate()
    {
        var form = File.ReadAllText(Path.Combine(SolutionRoot(), "JET", "Form1.cs"));
        var frontendExit = ExtractCSharpMethod(form, "RequestFrontendExitAsync");

        // 先前的離開要求還沒回覆時，先判斷前端是不是卡住，才直接關閉。直接關閉走 RequestExit，
        // 由 OnFormClosing 先取共用的閘，不在這裡釋放 runtime。判斷本身由 Form1CloseTests 核對。
        AssertOrder(frontendExit, "CanCloseWithoutFrontendReply(", "RequestExit()", "ExecuteScriptAsync(");
        Assert.DoesNotContain("_runtime", frontendExit, StringComparison.Ordinal);

        // 前端回覆離開要求或送出訊息，代表先前的卡住已經結束，那一次顯示過的提示不能沿用到下一次。
        AssertOrder(frontendExit, "ExecuteScriptAsync(", "_webViewUnresponsiveNoticeShown = false");
        Assert.Matches(@"WebMessageReceived \+= \(_, _\) => _webViewUnresponsiveNoticeShown = false;", form);
    }

    [Fact]
    public void BusyNoticeWhileTheFrontendIsStuck_UsesTheDialogAndStaysSilentOnceTheWindowIsClosing()
    {
        var form = File.ReadAllText(Path.Combine(SolutionRoot(), "JET", "Form1.cs"));
        var busyFallback = ExtractCSharpMethod(form, "NotifyBusyNativeExitAsync");
        var requestExit = ExtractCSharpMethod(form, "RequestExit");

        // 離開要求還沒回覆，代表前端也顯示不了作業進行中的提示，要直接改用對話框，不再送腳本去等。
        AssertOrder(busyFallback, "_frontendExitRequestedAt is not null", "ExecuteScriptAsync(");
        // 視窗拆除時，WebView2 才結束等候中的腳本。這時不能再跳出作業進行中的對話框，也不能再排一次關閉。
        AssertOrder(busyFallback, "catch (Exception)", "IsDisposed || Disposing", "MessageBox.Show(");
        AssertOrder(requestExit, "IsDisposed || Disposing", "BeginInvoke(");
    }

    [Fact]
    public void RuntimeFrontend_DoesNotExposeTestCaseLoadersInAnyConfiguration()
    {
        var frontendRoot = Path.Combine(SolutionRoot(), "JET", "wwwroot");
        var runtime = string.Join('\n',
            Directory.EnumerateFiles(frontendRoot, "*", SearchOption.AllDirectories)
                .Where(path => Path.GetExtension(path) is ".html" or ".css" or ".js")
                .Select(File.ReadAllText));

        Assert.DoesNotContain("套用測試案件", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain("data-action=\"mock-load\"", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain("btn--mock", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain("mockButtonHtml", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain("bindMockButton", runtime, StringComparison.Ordinal);
        Assert.DoesNotContain("registerMockLoader", runtime, StringComparison.Ordinal);
    }

    [Fact]
    public void ReleaseUiStrings_UseAuditorVocabulary()
    {
        var frontendRoot = Path.Combine(SolutionRoot(), "JET", "wwwroot");
        var releaseSources = Directory.EnumerateFiles(frontendRoot, "*.js", SearchOption.AllDirectories)
            .Where(path => !path.EndsWith("dev-panel.js", StringComparison.OrdinalIgnoreCase))
            .Where(path => !path.EndsWith("dev-log-panel.js", StringComparison.OrdinalIgnoreCase))
            .Where(path => !path.EndsWith("jet-api.js", StringComparison.OrdinalIgnoreCase))
            .Select(File.ReadAllText);
        var uiLiterals = string.Join('\n', releaseSources.Select(ExtractJavaScriptStringLiterals));

        var forbiddenDisplayPhrases = new[]
        {
            "標準化",
            "審計角色",
            "傳票量詞",
            "已投影",
            "後端權威",
            "Report ID",
            "kind 未提供",
            "目前 catalog",
            "wire 或前端 state",
            "資料庫 Provider",
            "操作使用者 ID",
            "WebView2 host",
            "Bridge 連線",
            "Host 未連線",
            "請 DBA",
            "逐行 tag",
            "step4：",
            "step4-1：",
            "AUTHORIZED_PREPARER（",
            "DATE_DIMENSION（",
            "（stale）",
            "（retention）"
        };

        Assert.All(forbiddenDisplayPhrases, phrase =>
            Assert.DoesNotContain(phrase, uiLiterals, StringComparison.Ordinal));

        foreach (var requiredDisplayPhrase in new[]
        {
            // 畫面一定要出現的用字。
            "已確認配對",
            "分類用途",
            "金額",
            "符合條件的分錄",
            "應用程式連線",
        })
        {
            Assert.Contains(requiredDisplayPhrase, uiLiterals, StringComparison.Ordinal);
        }

        var index = ReadFrontend("index.html");
        Assert.DoesNotContain("system.whoAmI", VisibleHtml(index), StringComparison.Ordinal);
        var mapping = ReadFrontend("js", "steps", "mapping-step.js");
        Assert.DoesNotContain(">key<", ExtractJavaScriptStringLiterals(mapping), StringComparison.Ordinal);
    }

    private static string ExtractJavaScriptStringLiterals(string source)
    {
        var withoutComments = Regex.Replace(
            source,
            @"/\*[\s\S]*?\*/|(?m)^\s*//.*$",
            string.Empty,
            RegexOptions.CultureInvariant);
        return string.Join('\n', Regex.Matches(
                withoutComments,
                @"(['""])(?:\\.|(?!\1).)*\1",
                RegexOptions.Singleline | RegexOptions.CultureInvariant)
            .Cast<Match>()
            .Select(match => match.Value));
    }

    private static string VisibleHtml(string source)
        => Regex.Replace(
            source,
            @"<!--[\s\S]*?-->",
            string.Empty,
            RegexOptions.CultureInvariant);

    private static void AssertOrder(string source, params string[] markers)
    {
        var previous = -1;
        foreach (var marker in markers)
        {
            var current = source.IndexOf(marker, StringComparison.Ordinal);
            Assert.True(current > previous, $"預期 '{marker}' 位於前一個離場步驟之後。\n{source}");
            previous = current;
        }
    }

    private static string ExtractCSharpMethod(string source, string name)
    {
        var start = source.IndexOf("void " + name + "(", StringComparison.Ordinal);
        Assert.True(start >= 0, $"找不到 {name} 方法。");

        var bodyStart = source.IndexOf('{', start);
        Assert.True(bodyStart >= 0, $"找不到 {name} 方法本體。");
        var depth = 0;
        for (var i = bodyStart; i < source.Length; i++)
        {
            if (source[i] == '{')
            {
                depth++;
            }
            else if (source[i] == '}' && --depth == 0)
            {
                return source[start..(i + 1)];
            }
        }

        throw new InvalidOperationException($"找不到 {name} 方法結尾。");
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

        return directory?.FullName
            ?? throw new InvalidOperationException("向上尋不到 JET.slnx。");
    }
}
