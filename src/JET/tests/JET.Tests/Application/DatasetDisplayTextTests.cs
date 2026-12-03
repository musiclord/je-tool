using System.Text.Json;
using JET.Application;
using JET.AuditCore;
using JET.Domain;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 資料集與欄位在示範資料、INF 抽樣結果、資料預覽頁籤，以及 GL 金額全為 0 的錯誤訊息裡顯示的名稱。
/// </summary>
public sealed class DatasetDisplayTextTests
{
    [Fact]
    public async Task DemoDateColumns_DescribeTheSameTwoDatesInMetadataAndExportedWorkbook()
    {
        var demo = DemoDataFactory.Create();
        Assert.Equal("總帳日期", demo.GlMapping[GlMappingKeys.GlDate]);
        // 示範資料沒有傳票日期，只有總帳日期與傳票核准日。
        Assert.DoesNotContain("voucherDate", demo.GlMapping.Keys);
        Assert.Equal("傳票核准日", demo.GlMapping[GlMappingKeys.ApprovalDate]);
        string[] expected = ["總帳日期", "傳票號碼", "傳票項次", "科目代號", "科目名稱", "摘要", "金額", "借方旗標", "建立人員", "傳票核准日", "人工傳票"];
        Assert.Equal(expected, demo.GlColumns);
        var exported = await DemoProjectPipeline.DispatchDemoFixtureAsync("demo.exportGlFile");
        var path = exported.GetProperty("filePath").GetString()!;
        var columns = await new OpenXmlSaxTableReader().ReadColumnsAsync(new TabularSourceRequest(path), CancellationToken.None);
        Assert.Equal(expected, columns);
    }

    [Fact]
    public void InfHeaders_KeepKeysTypesAndOrderWhileUsingFullFieldNames()
    {
        var plan = ResultPageColumnRegistry.ForInf(null);
        Assert.Equal(new[]
        {
            ("voucherNumber", "傳票號碼_JE", "text"), ("accountNumber", "會計科目編號_JE", "text"),
            ("accountName", "會計科目名稱_JE", "text"), ("debit", "借方金額", "amount"),
            ("credit", "貸方金額", "amount"), ("glDate", "總帳日期_JE", "date"),
            ("approvalDate", "傳票核准日_JE", "date"), ("createdBy", "傳票建立人員_JE", "text"),
            ("approvedBy", "傳票核准人員_JE", "text"), ("description", "傳票摘要_JE", "text")
        }, plan.Columns.Select(column => (column.Key, column.Label, column.ValueType)).ToArray());
        Assert.All(plan.Columns, column => Assert.False(column.IsCustom));
    }

    [Fact]
    public void ConfirmedTbPreview_UsesUnifiedTbNameAndKey()
    {
        // 已確認配對的試算表在全系統都叫 TB，資料集的鍵是 tb。
        Assert.Equal("TB", DataPreviewDatasetLabels.MainTabs.Single(tab => tab.Dataset == "tb").Label);
    }

    [Theory]
    [InlineData("sqlite")]
    public async Task AllZeroEffectiveAmounts_ExplainTheAffectedEntriesWithoutAuditJargon(string provider)
    {
        using var host = new HandlerTestHost();
        var error = await Assert.ThrowsAsync<JetActionException>(() => InlineWorkbookProject.SetupAsync(host, builder => builder
            .WithColumns("傳票號碼", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標")
            .AddRow("ZERO", "2025-06-30", "1101", "合成", "期內零", "0.0000", 1)
            .AddRow("OUT", "2024-12-31", "4101", "合成", "期外非零", "1.0000", 0), databaseProvider: provider));
        Assert.Equal(JetErrorCodes.GlAmountsAllZero, error.Code);
        Assert.DoesNotContain("母體", error.Message, StringComparison.Ordinal);
        // 納入測試的分錄在全系統都叫 GL。
        Assert.Contains("GL 借方與貸方總額皆為 0", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("納入測試的分錄", error.Message, StringComparison.Ordinal);
        Assert.Contains("借方與貸方總額皆為 0", error.Message, StringComparison.Ordinal);
        Assert.Contains("請確認所選金額欄是每列的分錄金額", error.Message, StringComparison.Ordinal);
        var store = new JsonFileProjectStore(new JetProjectFolder(host.ProjectsRoot));
        var project = Assert.Single(await store.ListAsync(CancellationToken.None));
        var loaded = await host.DispatchAsync("project.load", JsonSerializer.Serialize(new { projectId = project.ProjectId }));
        Assert.Equal(JsonValueKind.Null, loaded.GetProperty("mapping").GetProperty("gl").ValueKind);
    }
}
