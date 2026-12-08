using System.Globalization;
using System.Text.Json;
using JET.Tests.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 完整性測試沒有容許誤差。同一個科目的試算表變動金額和總帳合計只差一個最小金額單位，就要列為差異科目，合計相同的科目不列。
/// 金額存成乘上案件金額存放倍率之後的整數，所以最小金額單位是倍率的倒數：倍率一萬時是 0.0001，倍率一百時是 0.01。
/// 畫面建立的案件倍率固定是一萬，倍率一百的案件由測試在匯入資料之前直接改案件設定。
/// </summary>
public sealed class CompletenessMinimumUnitDifferenceTests
{
    /// <summary>
    /// 七個科目裡有三個只差一個最小金額單位，分別是試算表多一個單位的借方科目 1101、試算表少一個單位的借方科目 1104，
    /// 以及試算表多貸一個單位的貸方科目 2101。其餘四個科目兩邊相同。
    /// 科目 1103 與 1104 的總帳各由四列加總而成，其中三列的金額就是一個最小金額單位，用來確認逐列加總之後仍然分得出一個單位的差額。
    /// 每個金額都直接寫在測試資料裡，預期的差額就是最小金額單位本身。
    /// </summary>
    [Theory]
    [InlineData(10_000, "0.0001", "499.9997", "699.9997", "1000.0001", "699.9999", "-300.0001")]
    [InlineData(100, "0.01", "499.97", "699.97", "1000.01", "699.99", "-300.01")]
    public async Task AccountsOneMinimumUnitApart_AreListedAsDifferences_AndEqualAccountsAreNot(
        int moneyScale,
        string unitText,
        string glRemainderFor1103Text,
        string glRemainderFor1104Text,
        string tbFor1101Text,
        string tbFor1104Text,
        string tbFor2101Text)
    {
        var unit = Amount(unitText);
        using var host = new HandlerTestHost();
        var validation = await ValidateAsync(
            host,
            moneyScale,
            gl =>
            {
                gl.AddRow("V1", "1", "2025-03-03", "1101", "現金", "合成", 1000m, 1);
                gl.AddRow("V1", "2", "2025-03-03", "4101", "銷貨收入", "合成", 1000m, 0);
                gl.AddRow("V2", "1", "2025-03-04", "1102", "銀行存款", "合成", 2000m, 1);
                gl.AddRow("V2", "2", "2025-03-04", "4101", "銷貨收入", "合成", 2000m, 0);
                // 1103 的總帳是三列最小金額單位加一列餘額，合計 500。
                gl.AddRow("V3", "1", "2025-03-05", "1103", "應收帳款", "合成", unit, 1);
                gl.AddRow("V3", "2", "2025-03-05", "1103", "應收帳款", "合成", unit, 1);
                gl.AddRow("V3", "3", "2025-03-05", "1103", "應收帳款", "合成", unit, 1);
                gl.AddRow("V3", "4", "2025-03-05", "1103", "應收帳款", "合成", Amount(glRemainderFor1103Text), 1);
                gl.AddRow("V3", "5", "2025-03-05", "4101", "銷貨收入", "合成", 500m, 0);
                // 1104 的總帳同樣是三列最小金額單位加一列餘額，合計 700。
                gl.AddRow("V4", "1", "2025-03-06", "1104", "存貨", "合成", unit, 1);
                gl.AddRow("V4", "2", "2025-03-06", "1104", "存貨", "合成", unit, 1);
                gl.AddRow("V4", "3", "2025-03-06", "1104", "存貨", "合成", unit, 1);
                gl.AddRow("V4", "4", "2025-03-06", "1104", "存貨", "合成", Amount(glRemainderFor1104Text), 1);
                gl.AddRow("V4", "5", "2025-03-06", "4101", "銷貨收入", "合成", 700m, 0);
                gl.AddRow("V5", "1", "2025-03-07", "6101", "薪資支出", "合成", 300m, 1);
                gl.AddRow("V5", "2", "2025-03-07", "2101", "應付薪資", "合成", 300m, 0);
            },
            tb =>
            {
                tb.AddRow("1101", "現金", Amount(tbFor1101Text));
                tb.AddRow("1102", "銀行存款", 2000m);
                tb.AddRow("1103", "應收帳款", 500m);
                tb.AddRow("1104", "存貨", Amount(tbFor1104Text));
                tb.AddRow("2101", "應付薪資", Amount(tbFor2101Text));
                // 4101 的總帳貸方是 1000、2000、500 與 700，合計 4200。
                tb.AddRow("4101", "銷貨收入", -4200m);
                tb.AddRow("6101", "薪資支出", 300m);
            });

        (string Account, decimal Tb, decimal Gl, decimal Difference)[] expected =
        [
            ("1101", Amount(tbFor1101Text), 1000m, unit),
            ("1104", Amount(tbFor1104Text), 700m, -unit),
            ("2101", Amount(tbFor2101Text), -300m, -unit)
        ];
        var completeness = validation.GetProperty("completenessTest");
        Assert.Equal(3, completeness.GetProperty("diffAccountCount").GetInt64());
        Assert.Equal(expected, Differences(completeness.GetProperty("diffAccounts")));

        var page = await host.DispatchAsync("query.completenessDiffPage", """{"pageSize":200}""");
        Assert.Equal(JsonValueKind.Null, page.GetProperty("nextCursor").ValueKind);
        Assert.Equal(expected, Differences(page.GetProperty("rows")));
    }

    /// <summary>
    /// 放大後的金額超過 9,007,199,254,740,992 時，倍精度浮點數已經分不出相鄰的兩個整數。
    /// 科目 1101 的總帳放大後是 10,000,000,000,000,000，試算表多一個最小金額單位，仍然要列為差異。
    /// 科目 4101 兩邊相同，不能列為差異。這麼大的金額寫成文字儲存格，不經過 Excel 的數值格式。
    /// </summary>
    [Theory]
    [InlineData(10_000, "1000000000000", "1000000000000.0001", "0.0001")]
    [InlineData(100, "100000000000000", "100000000000000.01", "0.01")]
    public async Task OneMinimumUnitApart_OnAmountsBeyondDoublePrecision_IsStillListed(
        int moneyScale,
        string glAmountText,
        string tbAmountText,
        string unitText)
    {
        using var host = new HandlerTestHost();
        var validation = await ValidateAsync(
            host,
            moneyScale,
            gl =>
            {
                gl.AddRow("V1", "1", "2025-03-03", "1101", "現金", "合成", glAmountText, 1);
                gl.AddRow("V1", "2", "2025-03-03", "4101", "銷貨收入", "合成", glAmountText, 0);
            },
            tb =>
            {
                tb.AddRow("1101", "現金", tbAmountText);
                tb.AddRow("4101", "銷貨收入", "-" + glAmountText);
            });

        (string Account, decimal Tb, decimal Gl, decimal Difference)[] expected =
        [
            ("1101", Amount(tbAmountText), Amount(glAmountText), Amount(unitText))
        ];
        var completeness = validation.GetProperty("completenessTest");
        Assert.Equal(1, completeness.GetProperty("diffAccountCount").GetInt64());
        Assert.Equal(expected, Differences(completeness.GetProperty("diffAccounts")));

        var page = await host.DispatchAsync("query.completenessDiffPage", """{"pageSize":200}""");
        Assert.Equal(expected, Differences(page.GetProperty("rows")));
    }

    private static decimal Amount(string text) => decimal.Parse(text, CultureInfo.InvariantCulture);

    private static (string Account, decimal Tb, decimal Gl, decimal Difference)[] Differences(JsonElement rows) =>
        rows.EnumerateArray()
            .Select(row => (
                row.GetProperty("accountNumber").GetString()!,
                row.GetProperty("tbAmount").GetDecimal(),
                row.GetProperty("glAmount").GetDecimal(),
                row.GetProperty("diff").GetDecimal()))
            .OrderBy(row => row.Item1, StringComparer.Ordinal)
            .ToArray();

    /// <summary>
    /// 建立案件並把金額存放倍率改成指定的值，重新開啟案件確認倍率已經生效，再匯入總帳與試算表、確認配對並執行資料驗證。
    /// 總帳的借貸方向用旗標欄表示，試算表的變動金額用正負號表示。
    /// </summary>
    private static async Task<JsonElement> ValidateAsync(
        HandlerTestHost host,
        int moneyScale,
        Action<InlineGlWorkbookBuilder> configureGl,
        Action<InlineTbWorkbookBuilder> configureTb)
    {
        var created = await host.DispatchAsync("project.create", JsonSerializer.Serialize(new
        {
            projectCode = "CMP-UNIT-001",
            clientName = "合成案件",
            operatorId = "tester",
            periodStart = "2025-01-01",
            periodEnd = "2025-12-31",
            databaseProvider = "sqlite"
        }));
        var projectId = created.GetProperty("projectId").GetString()!;
        await ProtectedSettingEdits.ApplyAsync(
            host.ProjectsRoot, projectId, document => document with { MoneyScale = moneyScale });
        await host.DispatchAsync("project.releaseLock");
        var loaded = await host.DispatchAsync("project.load", JsonSerializer.Serialize(new { projectId }));
        Assert.Equal(moneyScale, loaded.GetProperty("project").GetProperty("moneyScale").GetInt32());

        var gl = new InlineGlWorkbookBuilder()
            .WithColumns("傳票號碼", "傳票項次", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標");
        configureGl(gl);
        var tb = new InlineTbWorkbookBuilder();
        configureTb(tb);

        var glPath = gl.WriteWorkbook();
        try
        {
            await host.DispatchAsync("import.gl.fromFile", JsonSerializer.Serialize(new
            {
                filePath = glPath,
                fileName = "inline-gl.xlsx"
            }));
        }
        finally
        {
            TestWorkbookBuilder.Delete(glPath);
        }

        var tbPath = tb.WriteWorkbook();
        try
        {
            await host.DispatchAsync("import.tb.fromFile", JsonSerializer.Serialize(new
            {
                filePath = tbPath,
                fileName = "inline-tb.xlsx"
            }));
        }
        finally
        {
            TestWorkbookBuilder.Delete(tbPath);
        }

        await host.DispatchAsync("mapping.commit.gl", JsonSerializer.Serialize(new
        {
            mapping = gl.BuildFlagModeMapping(),
            amountMode = "flag",
            manualAutoPolicy = new
            {
                manualValues = new[] { "true", "1" },
                automaticValues = new[] { "false", "0" },
                blankValueKind = "reject"
            }
        }));
        await host.DispatchAsync("mapping.commit.tb", JsonSerializer.Serialize(new
        {
            mapping = InlineTbWorkbookBuilder.BuildDirectModeMapping(),
            changeMode = "direct"
        }));
        return await host.DispatchAsync("validate.run");
    }
}
