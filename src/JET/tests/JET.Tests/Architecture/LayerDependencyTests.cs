using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NetArchTest.Rules;
using Xunit;

namespace JET.Tests.Architecture;

/// <summary>
/// 檢查各層的依賴方向：Bridge 與 Form1（Host）依賴 Application，Application 依賴 AuditCore，
/// AuditCore 依賴 Domain，Infrastructure 也依賴 Domain。
///
/// 正式程式全部型別同在單一組件 <c>JET.dll</c>，層級以命名空間區分：<c>JET.Application</c>、<c>JET.AuditCore</c>、
/// <c>JET.Domain</c>、<c>JET.Infrastructure</c> 與 <c>JET.Bridge</c>。
/// 合成根 <c>JET</c> 與 Host 不在受測範圍，可以看見全部。NetArchTest 以 Mono.Cecil 掃描 IL 依賴，
/// 因此連「在 handler 方法本體內 <c>new LocalXxxRepository()</c>」這種只在方法內部出現、
/// 型別簽章看不到的違規也抓得到。
///
/// 測試策略：以 <see cref="global::JET.Domain.JetActionException"/> 定位正式組件，避免誤載入測試組件本身。
/// 命名空間篩出的型別是空集合時，每條 ShouldNot 都會直接通過，所以另外用
/// <see cref="NetArchTest_DetectsRealDependencies_PositiveControl"/> 做正向對照，
/// 確認分析引擎真的讀到 IL 依賴。
/// </summary>
public class LayerDependencyTests
{
    /// <summary>正式組件 JET.dll。用 Domain 的公開型別取得組件，才不會誤載入測試組件。</summary>
    private static readonly System.Reflection.Assembly ProductionAssembly =
        typeof(global::JET.Domain.JetActionException).Assembly;

    private const string ApplicationNamespace = "JET.Application";
    private const string AuditCoreNamespace = "JET.AuditCore";
    private const string DomainNamespace = "JET.Domain";
    private const string InfrastructureNamespace = "JET.Infrastructure";
    private const string BridgeNamespace = "JET.Bridge";

    /// <summary>
    /// Application 可依賴 AuditCore 與既有 Domain 契約，不得依賴 Infrastructure
    /// （provider 分歧、SQL 執行與檔案 I/O 一律留在 Infrastructure）。
    /// </summary>
    [Fact]
    public void Application_ShouldNot_DependOn_Infrastructure()
    {
        var result = Types.InAssembly(ProductionAssembly)
            .That().ResideInNamespace(ApplicationNamespace)
            .ShouldNot().HaveDependencyOn(InfrastructureNamespace)
            .GetResult();

        Assert.True(
            result.IsSuccessful,
            Format("Application 依賴了 Infrastructure（違反依賴方向，provider/SQL/I-O 應留在 Infrastructure）", result));
    }

    /// <summary>
    /// Domain 是最內層純邏輯，不得反向依賴任何外層
    /// （Application、AuditCore、Infrastructure 與 Bridge）。
    /// </summary>
    [Fact]
    public void Domain_ShouldNot_DependOn_OuterLayers()
    {
        var result = Types.InAssembly(ProductionAssembly)
            .That().ResideInNamespace(DomainNamespace)
            .ShouldNot().HaveDependencyOnAny(
                ApplicationNamespace, AuditCoreNamespace, InfrastructureNamespace, BridgeNamespace)
            .GetResult();

        Assert.True(
            result.IsSuccessful,
            Format("Domain 反向依賴了外層（Application / AuditCore / Infrastructure / Bridge）", result));
    }

    [Fact]
    public void AuditCore_ShouldNot_DependOn_OuterLayers()
    {
        var result = Types.InAssembly(ProductionAssembly)
            .That().ResideInNamespace(AuditCoreNamespace)
            .ShouldNot().HaveDependencyOnAny(ApplicationNamespace, InfrastructureNamespace, BridgeNamespace)
            .GetResult();

        Assert.True(
            result.IsSuccessful,
            Format("AuditCore 依賴了外層（Application / Infrastructure / Bridge）", result));
    }

    [Fact]
    public void AuditCore_ShouldNot_DependOn_WebView2()
    {
        var result = Types.InAssembly(ProductionAssembly)
            .That().ResideInNamespace(AuditCoreNamespace)
            .ShouldNot().HaveDependencyOn("Microsoft.Web.WebView2")
            .GetResult();

        Assert.True(
            result.IsSuccessful,
            Format("AuditCore 依賴了 Microsoft.Web.WebView2", result));
    }

    [Fact]
    public void AuditCore_PublicTypes_MatchDocumentedWhitelist()
    {
        var expected = new[]
        {
            "JET.AuditCore.AuditProjectSnapshot",
            "JET.AuditCore.AuditExecutionPlan",
            "JET.AuditCore.AuditOutcome",
            "JET.AuditCore.AuditRunManifest",
            "JET.AuditCore.AuditUserParameters",
            "JET.AuditCore.ISqlDialect",
            "JET.AuditCore.JetAuditProgram",
            "JET.AuditCore.ProcedureDefinition",
            "JET.AuditCore.ProcedureVerdict",
            "JET.AuditCore.ValidationProcedures"
        };
        var actual = ProductionAssembly.GetExportedTypes()
            .Where(type => string.Equals(type.Namespace, AuditCoreNamespace, StringComparison.Ordinal)
                || (type.Namespace?.StartsWith(AuditCoreNamespace + ".", StringComparison.Ordinal) ?? false))
            .Select(type => type.FullName ?? type.Name)
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            expected.OrderBy(static name => name, StringComparer.Ordinal).SequenceEqual(actual),
            "JET.AuditCore 的 public 型別必須精確等於文件化白名單。" +
            "\n預期：\n  " + string.Join("\n  ", expected) +
            "\n實際：\n  " + string.Join("\n  ", actual) +
            "\n新增 public 型別前，先評估是否破壞 JetAuditProgram 唯一 facade。");
    }

    /// <summary>
    /// Bridge 只做 WebMessage 傳輸與 action 分派，依賴 Application 與 Domain，不得依賴 Infrastructure
    /// （wire 契約與 provider 實作之間不可短路）。合成根 <c>JET</c> 與 Host 不在這個命名空間，所以不受這條限制。
    /// </summary>
    [Fact]
    public void Bridge_ShouldNot_DependOn_Infrastructure()
    {
        var result = Types.InAssembly(ProductionAssembly)
            .That().ResideInNamespace(BridgeNamespace)
            .ShouldNot().HaveDependencyOn(InfrastructureNamespace)
            .GetResult();

        Assert.True(
            result.IsSuccessful,
            Format("Bridge 依賴了 Infrastructure（傳輸層不得短路到 provider 實作）", result));
    }

    /// <summary>
    /// Infrastructure 實作 Domain 與 AuditCore 定義的介面，不得依賴 Application。兩層共用的介面與資料型別放在 Domain。
    /// </summary>
    [Fact]
    public void Infrastructure_ShouldNot_DependOn_Application()
    {
        var result = Types.InAssembly(ProductionAssembly)
            .That().ResideInNamespace(InfrastructureNamespace)
            .ShouldNot().HaveDependencyOn(ApplicationNamespace)
            .GetResult();

        Assert.True(
            result.IsSuccessful,
            Format("Infrastructure 依賴了 Application（共用的介面與資料型別要放在 Domain）", result));
    }

    /// <summary>
    /// 只引用外層的常數或 <c>nameof</c> 時，編譯後不會留下引用紀錄，上面讀組件的檢查看不出來，所以再讀一次原始碼。
    /// </summary>
    [Theory]
    [InlineData("Domain", "AuditCore", "Application", "Infrastructure", "Bridge")]
    [InlineData("AuditCore", "Application", "Infrastructure", "Bridge")]
    [InlineData("Application", "Infrastructure")]
    [InlineData("Bridge", "Infrastructure")]
    [InlineData("Infrastructure", "Application")]
    public void LayerSources_DoNotNameForbiddenLayers(string layer, params string[] forbidden)
    {
        var name = new Regex(
            $@"\bJET\.(?:{string.Join('|', forbidden)})\b|(?<![\w.])(?:{string.Join('|', forbidden)})\.[A-Z]\w*",
            RegexOptions.CultureInvariant);
        var files = ProductSources.CSharpFiles()
            .Where(file => file.StartsWith(layer + "/", StringComparison.Ordinal))
            .ToArray();
        Assert.NotEmpty(files);

        Assert.Empty(files.SelectMany(file => CSharpSourceText.Statements(ProductSources.Product(file))
            .SelectMany(statement => name.Matches(statement.Text))
            .Select(match => $"{file}: {match.Value}")));
    }

    /// <summary>
    /// 正向對照，用來確認這組檢查本身有效：若分析引擎正常，Application 與 Infrastructure 內「依賴 Domain」的型別必為非空
    /// （大量 handler 都注入並使用 Domain 契約）。這條若失敗，代表 NetArchTest 根本沒讀到 IL 依賴，
    /// 上面各條 ShouldNot 不論程式怎麼寫都會直接通過，失去檢查作用。
    /// </summary>
    [Fact]
    public void NetArchTest_DetectsRealDependencies_PositiveControl()
    {
        var applicationTypesUsingDomain = Types.InAssembly(ProductionAssembly)
            .That().ResideInNamespace(ApplicationNamespace)
            .And().HaveDependencyOn(DomainNamespace)
            .GetTypes();

        Assert.NotEmpty(applicationTypesUsingDomain);

        var infrastructureTypesUsingDomain = Types.InAssembly(ProductionAssembly)
            .That().ResideInNamespace(InfrastructureNamespace)
            .And().HaveDependencyOn(DomainNamespace)
            .GetTypes();

        Assert.NotEmpty(infrastructureTypesUsingDomain);
    }

    private static string Format(string headline, NetArchTest.Rules.TestResult result)
    {
        IEnumerable<Type> failing = result.FailingTypes ?? Enumerable.Empty<Type>();
        var names = failing
            .Select(t => t.FullName ?? t.Name)
            .OrderBy(static n => n, StringComparer.Ordinal)
            .ToList();

        return names.Count == 0
            ? headline
            : headline + "：\n  " + string.Join("\n  ", names);
    }
}
