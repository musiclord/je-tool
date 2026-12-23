using System.Reflection;
using System.Text.RegularExpressions;
using Xunit;

namespace JET.Tests.Application;

public sealed class WebViewSecurityPolicyTests
{
    [Theory]
    [InlineData("https://app.jet.local/", true)]
    [InlineData("https://APP.JET.LOCAL/index.html?tab=1#summary", true)]
    [InlineData("https://app.jet.local:443/index.html", true)]
    [InlineData("http://app.jet.local/index.html", false)]
    [InlineData("https://app.jet.local.evil.example/index.html", false)]
    [InlineData("https://evil.example/", false)]
    [InlineData("file:///C:/temp/index.html", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("not a uri", false)]
    public void NavigationAllowlist_OnlyAcceptsAppVirtualHost(string uri, bool expected)
    {
        var policy = typeof(Form1).GetMethod(
            "IsAppNavigationAllowed",
            BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(policy);

        var actual = Assert.IsType<bool>(policy.Invoke(null, [uri]));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void WebViewInitialization_InstallsNavigationPopupAndSettingsFences()
    {
        var source = ReadProductionSource("Form1.cs");

        Assert.Contains("NavigationStarting +=", source, StringComparison.Ordinal);
        Assert.Contains("NewWindowRequested +=", source, StringComparison.Ordinal);
        Assert.Contains("args.Handled = true;", source, StringComparison.Ordinal);
        Assert.Contains("settings.AreHostObjectsAllowed = false;", source, StringComparison.Ordinal);
        Assert.Matches(
            new Regex(
                @"#if DEBUG\s+settings\.AreDevToolsEnabled = true;(?s:.*?)settings\.AreDefaultContextMenusEnabled = true;(?s:.*?)#else(?s:.*?)settings\.AreDevToolsEnabled = false;(?s:.*?)settings\.AreDefaultContextMenusEnabled = false;(?s:.*?)#endif",
                RegexOptions.CultureInvariant),
            source);
    }

    /// <summary>頁面只能執行和載入 JET 附帶的檔案，也不能連線到其他地方。瀏覽器只管這行宣告之後的內容，所以它要排在樣式與程式前面。</summary>
    [Fact]
    public void Frontend_DeclaresContentSecurityPolicy_BeforeLoadingAnyResource()
    {
        var html = ReadProductionSource("wwwroot", "index.html");
        var policy = Assert.Single(Regex.Matches(
            html, @"<meta http-equiv=""Content-Security-Policy"" content=""(?<content>[^""]*)"">", RegexOptions.CultureInvariant));

        Assert.True(policy.Index > html.IndexOf("<meta charset", StringComparison.Ordinal));
        Assert.True(policy.Index < html.IndexOf("<link", StringComparison.Ordinal));
        Assert.True(policy.Index < html.IndexOf("<script", StringComparison.Ordinal));
        Assert.Equal(
            new Dictionary<string, string>
            {
                ["default-src"] = "'none'",
                ["script-src"] = "'self'",
                ["style-src"] = "'self'",
                // 進度條寬度與分類縮排寫在元素的 style 屬性裡，只對 style 屬性開放。
                ["style-src-attr"] = "'unsafe-inline'",
                ["img-src"] = "'self'",
                ["font-src"] = "'self'",
                ["connect-src"] = "'none'",
                ["base-uri"] = "'none'",
                ["form-action"] = "'none'",
            },
            policy.Groups["content"].Value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(directive => directive.Split(' ', 2))
                .ToDictionary(parts => parts[0], parts => parts[1]));
    }

    /// <summary>被內容安全原則擋下的寫法，畫面上不會顯示錯誤，只會少一塊，原因寫在瀏覽器的主控台。這裡先找出常見的寫法。</summary>
    [Fact]
    public void Frontend_UsesNothingThatTheContentSecurityPolicyBlocks()
    {
        var root = Path.Combine(SolutionRoot(), "JET", "wwwroot");
        var blocked = new Regex(
            @"<script(?![^>]*\ssrc=)[^>]*>|<style\b|<iframe\b|<object\b|<embed\b|<[^>]+\son[a-z]+\s*=\s*[\\]?[""']|javascript:"
                + @"|\beval\(|new Function\b|XMLHttpRequest|\bWebSocket\b|EventSource|sendBeacon|\b(?:window|global|globalThis)\.fetch\b"
                + @"|data:image|blob:|createObjectURL|\bset(?:Timeout|Interval)\(\s*[""']"
                + @"|createElement\(\s*[""'](?:style|script|iframe|object|embed|link)[""']|setAttribute\(\s*[""']on[a-z]+[""']",
            RegexOptions.CultureInvariant);

        var violations = Directory.EnumerateFiles(Path.Combine(root, "js"), "*.js", SearchOption.AllDirectories)
            .Append(Path.Combine(root, "index.html"))
            .SelectMany(file => blocked.Matches(Regex.Replace(File.ReadAllText(file), "<!--.*?-->", "", RegexOptions.Singleline))
                .Select(match => $"{Path.GetRelativePath(root, file)}: {match.Value}"))
            .Concat(Regex.Matches(File.ReadAllText(Path.Combine(root, "css", "app.css")), @"url\(\s*[""']?(?<target>[^""')]+)")
                .Where(match => !match.Groups["target"].Value.StartsWith("../assets/", StringComparison.Ordinal))
                .Select(match => $"app.css: {match.Value}"));

        Assert.Empty(violations);

        // ui-core.js 的分頁表格有一個同名的區域函式 fetch，不是瀏覽器的連線功能，所以只檢查其他檔案。
        var fetchCallers = Directory.EnumerateFiles(Path.Combine(root, "js"), "*.js", SearchOption.AllDirectories)
            .Where(file => Path.GetFileName(file) != "ui-core.js")
            .Where(file => Regex.IsMatch(File.ReadAllText(file), @"\bfetch\(", RegexOptions.CultureInvariant));

        Assert.Empty(fetchCallers);
    }

    private static string ReadProductionSource(params string[] segments)
        => File.ReadAllText(Path.Combine(new[] { SolutionRoot(), "JET" }.Concat(segments).ToArray()));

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
