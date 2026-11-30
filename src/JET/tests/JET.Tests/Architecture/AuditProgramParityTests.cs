using JET.AuditCore;
using JET.Domain;
using JET.Tests.Application;
using Xunit;

namespace JET.Tests.Architecture;

/// <summary>
/// 檢查審計程序總表與程式定義是否一致：RuleCatalog 的 slug 與 dispatcher 的 action 都必須指向既有的單一事實來源。
/// </summary>
public sealed class AuditProgramParityTests
{
    [Fact]
    public void ValidationProcedureSlugs_EqualRuleCatalogValidationSlugs()
    {
        var expected = RuleCatalog.All
            .Where(rule => rule.Shape == RuleShape.Validation)
            .Select(rule => rule.Slug)
            .OrderBy(static slug => slug, StringComparer.Ordinal)
            .ToArray();
        var actual = JetAuditProgram.Procedures
            .Where(definition => definition.ActionName == "validate.run")
            .Select(definition => definition.Slug)
            .OrderBy(static slug => slug, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void PrescreenProcedureSlugs_EqualRuleCatalogPrescreenSlugs()
    {
        var expected = RuleCatalog.All
            .Where(rule => rule.Shape is RuleShape.RowTag or RuleShape.Aggregate)
            .Select(rule => rule.Slug)
            .OrderBy(static slug => slug, StringComparer.Ordinal)
            .ToArray();
        var actual = JetAuditProgram.Procedures
            .Where(definition => definition.ActionName == "prescreen.run")
            .Select(definition => definition.Slug)
            .OrderBy(static slug => slug, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ExecutableProgramActions_AreDispatcherRegisteredActions()
    {
        var actions = JetAuditProgram.Procedures
            .Select(definition => definition.ActionName)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        Assert.NotEmpty(actions);
        using var host = new HandlerTestHost(enableDevTools: true);
        Assert.All(actions, action => Assert.Contains(action, host.Dispatcher.RegisteredActions));
    }
}
