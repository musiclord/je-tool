using System.Text.Json;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using JET.Domain;
using Xunit;
using static JET.Tests.Application.TaiwanSmeScenarioSupport;

namespace JET.Tests.Application;

/// <summary>
/// 測試傳票層條件（任一、全部、不存在，以及借方、貸方或整張）、巢狀括號混用「且」「或」、同一傳票佐證、
/// 多組以「或」相連，以及同時儲存多個情境後匯出工作底稿。資料是一組七月份的費用與零用金傳票，
/// 預期值依規則手算。
/// </summary>
public sealed class TaiwanSmeVoucherConditionAndWorkingPaperTests
{
    // N1 是租金，N2 是調整租金，N3 是調整加修繕，N4 是零用金，另有一筆沒有傳票號碼、摘要為「調整」的借方分錄 X1。
    private static Task<string> SetupAsync(HandlerTestHost host, string provider) =>
        InlineWorkbookProject.SetupAsync(host, b => b
            .WithColumns("傳票號碼", "傳票項次", "傳票日期", "科目代號", "科目名稱", "摘要", "建立人員", "金額", "借方旗標")
            .AddRow("N1", "1", "2025-07-01", "6112", "租金支出", "七月租金", "陳會計", 1000, 1)
            .AddRow("N1", "2", "2025-07-01", "1102", "銀行存款", "七月租金", "陳會計", 1000, 0)
            .AddRow("N2", "1", "2025-07-02", "6112", "租金支出", "調整租金", "陳會計", 2000, 1)
            .AddRow("N2", "2", "2025-07-02", "1102", "銀行存款", "調整租金", "陳會計", 2000, 0)
            .AddRow("N3", "1", "2025-07-03", "6112", "租金支出", "調整", "林經理", 3000, 1)
            .AddRow("N3", "2", "2025-07-03", "6125", "修繕費", "修繕", "林經理", 500, 1)
            .AddRow("N3", "3", "2025-07-03", "1102", "銀行存款", "付款", "林經理", 3500, 0)
            .AddRow("N4", "1", "2025-07-04", "1101", "現金", "零用金", "陳會計", 400, 1)
            .AddRow("N4", "2", "2025-07-04", "1102", "銀行存款", "零用金", "陳會計", 400, 0)
            .AddRow(null, "X1", "2025-07-05", "6112", "租金支出", "調整", "陳會計", 100, 1),
            databaseProvider: provider, validateForDownstream: true);

    // 「借方全部是費用」寫成「至少有一列借方」且「沒有一列借方的科目不是費用」，所以有一條存在條件。
    private static JsonObject AllDebitsAreExpenses() => OneRule("借方全部是費用", """
        {"type":"group","conditions":[
          {"type":"voucher","quantifier":"any","conditions":[{"type":"drCrOnly","drCr":"debit"}]},
          {"type":"voucher","quantifier":"none","conditions":[{"type":"drCrOnly","drCr":"debit"},
            {"type":"fieldValue","field":"accountNumber","operator":"notIn","values":["6112","6125"],"includeBlank":true}]}]}
        """);

    private static JsonObject NoAdjustingLine() => OneRule("整張傳票沒有調整字樣",
        """{"type":"voucher","quantifier":"none","conditions":[{"type":"fieldValue","field":"description","operator":"contains","values":["調整"]}]}""");

    // 租金科目，且（摘要含調整 或 金額至少 3,000），括號內的「或」先算。
    private static JsonObject NestedRentAdjustment() => Scenario("租金且調整或大額", """
        [{"join":"AND","matchScope":"row","conditions":[
          {"type":"fieldValue","field":"accountNumber","operator":"equals","value":"6112"},
          {"type":"group","join":"AND","conditions":[
            {"type":"fieldValue","field":"description","operator":"contains","values":["調整"]},
            {"type":"fieldValue","field":"amount","operator":"greaterThanOrEqual","value":"3000","amountBasis":"absolute","join":"OR"}]}]}]
        """);

    [Theory]
    [InlineData("sqlite")]
    public async Task VoucherQuantifiersNestedGroupsSameVoucherAndOrGroups(string provider)
    {
        using var host = new HandlerTestHost();
        await SetupAsync(host, provider);
        await host.DispatchAsync("validate.run");

        var flatLeftFold = Scenario("不加括號依序合併", """
            [{"join":"AND","matchScope":"row","conditions":[
              {"type":"fieldValue","field":"accountNumber","operator":"equals","value":"6112"},
              {"type":"fieldValue","field":"description","operator":"contains","values":["調整"],"join":"AND"},
              {"type":"fieldValue","field":"amount","operator":"greaterThanOrEqual","value":"3000","amountBasis":"absolute","join":"OR"}]}]
            """);
        var creditBankLarge = OneRule("貸方有大額銀行存款", """
            {"type":"voucher","quantifier":"any","conditions":[{"type":"drCrOnly","drCr":"credit"},{"type":"group","conditions":[
              {"type":"fieldValue","field":"accountNumber","operator":"equals","value":"1102"},
              {"type":"fieldValue","field":"amount","operator":"greaterThanOrEqual","value":"3000","amountBasis":"absolute","join":"AND"}]}]}
            """);
        var sameVoucher = Scenario("租金借方且同張有修繕費", """
            [{"join":"AND","matchScope":"row","conditions":[
              {"type":"group","conditions":[{"type":"drCrOnly","drCr":"debit"},{"type":"fieldValue","field":"accountNumber","operator":"equals","value":"6112"}]},
              {"type":"voucher","quantifier":"any","conditions":[{"type":"fieldValue","field":"accountNumber","operator":"equals","value":"6125","join":"AND"}]}]}]
            """);
        var orGroups = Scenario("零用金或修繕費", """
            [{"join":"AND","matchScope":"row","conditions":[{"type":"fieldValue","field":"description","operator":"contains","values":["零用金"]}]},
             {"join":"OR","matchScope":"row","conditions":[{"type":"fieldValue","field":"accountNumber","operator":"equals","value":"6125"}]}]
            """);
        var everyLineRent = OneRule("每一列摘要都含租金",
            """{"type":"voucher","quantifier":"all","conditions":[{"type":"fieldValue","field":"description","operator":"contains","values":["租金"]}]}""");

        // 加括號的版本命中 N2 第 1 列、N3 第 1 列與 X1。具名傳票只有 N2、N3 兩張，空白號碼不算一張傳票。
        Assert.Equal((3L, 2L), await PreviewAsync(host, NestedRentAdjustment()));
        var hits = await CommitAndReadHitsAsync(host, AllDebitsAreExpenses(), NoAdjustingLine(), NestedRentAdjustment(),
            flatLeftFold, creditBankLarge, sameVoucher, orGroups, everyLineRent);
        // 借方全部是 6112 或 6125：N1、N2、N3 成立，列出整張傳票。N4 的借方是現金，所以不成立。X1 沒有號碼，不屬於任何傳票。
        Assert.Equal(Keys("N1:1,2;N2:1,2;N3:1,2,3"), hits[0]);
        // 整張傳票沒有任何一列摘要含「調整」：N1、N4。
        Assert.Equal(Keys("N1:1,2;N4:1,2"), hits[1]);
        // 6112 且（調整 或 >= 3,000）：命中 N2 第 1 列、N3 第 1 列與 X1。N1 第 1 列沒有調整，金額也不到 3,000。
        Assert.Equal(Keys("N2:1;N3:1;-:X1"), hits[2]);
        // 不加括號時由左到右：(6112 且 調整) 或 >= 3,000，多出 N3 第 3 列的 3,500 貸方。
        Assert.Equal(Keys("N2:1;N3:1,3;-:X1"), hits[3]);
        // 貸方至少一列「1102 且 >= 3,000」（同一列）：只有 N3 的 3,500，列出 N3 整張。
        Assert.Equal(Keys("N3:1,2,3"), hits[4]);
        // 同一傳票佐證：第一條決定命中列（借方 6112），第二條要求同一張傳票有 6125，所以只有 N3 第 1 列命中。
        Assert.Equal(Keys("N3:1"), hits[5]);
        // 第一組「摘要含零用金」或第二組「科目 6125」：N4 兩列與 N3 第 2 列。
        Assert.Equal(Keys("N3:2;N4:1,2"), hits[6]);
        // 整張每一列都含「租金」的是 N1（七月租金）與 N2（調整租金）。N3 有「修繕」「付款」，所以不成立。
        Assert.Equal(Keys("N1:1,2;N2:1,2"), hits[7]);
    }

    [Theory]
    [InlineData("sqlite")]
    public async Task SeveralSavedScenarios_WorkingPaperSheetsMatchHandCountedHits(string provider)
    {
        using var host = new HandlerTestHost();
        await SetupAsync(host, provider);
        var validation = await host.DispatchAsync("validate.run");
        var committed = await CommitAsync(host, AllDebitsAreExpenses(), NoAdjustingLine(), NestedRentAdjustment());
        var exported = await host.DispatchAsync("export.workingPaperStream", JsonSerializer.Serialize(new
        {
            validationResultId = validation.GetProperty("resultRef").GetProperty("resultId").GetString(),
            scenarioRevision = committed.GetProperty("resultRef").GetProperty("revision").GetString(),
            scenarioPositions = new[] { 1, 2, 3 }
        }));
        var stats = exported.GetProperty("sheetStats").EnumerateArray()
            .ToDictionary(item => item.GetProperty("sheetName").GetString()!, item => item.GetProperty("rowsWritten").GetInt64());
        // Step 4：C1 = {N1, N2, N3}、C2 = {N1, N4}、C3 = {N2, N3} 加上空白號碼 X1。
        // 具名傳票聯集 N1 到 N4 共 4 列，空白號碼的直接命中 X1 另列 1 列，合計 5 列。
        Assert.Equal(5, stats[WorkingPaperSheetCatalog.HighRiskVoucher]);
        // Step 4-1：具名傳票展開整張 N1 2 列、N2 2 列、N3 3 列、N4 2 列，加上 X1 1 列，共 10 列。
        Assert.Equal(10, stats[WorkingPaperSheetCatalog.HighRiskVoucherDetail]);

        using var workbook = new XLWorkbook(exported.GetProperty("publishedReport").GetProperty("fullPath").GetString()!);
        var highRiskSummary = workbook.Worksheet(WorkingPaperSheetCatalog.HighRiskSummary);
        int VoucherCount(string code) => highRiskSummary.RowsUsed().Single(row => row.Cell(2).GetString() == code).Cell(5).GetValue<int>();
        // Step 3 命中傳票數：C1 三張、C2 兩張、C3 只算具名的 N2、N3 兩張。
        Assert.Equal(3, VoucherCount("C1"));
        Assert.Equal(2, VoucherCount("C2"));
        Assert.Equal(2, VoucherCount("C3"));

        var highRiskVoucher = workbook.Worksheet(WorkingPaperSheetCatalog.HighRiskVoucher);
        int TagColumn(string code) => highRiskVoucher.Row(11).CellsUsed().Single(cell => cell.GetString() == code).Address.ColumnNumber;
        var tagColumns = new[] { TagColumn("C1"), TagColumn("C2"), TagColumn("C3") };
        var lastRow = highRiskVoucher.LastRowUsed()!.RowNumber();
        var rows = Enumerable.Range(13, lastRow - 12)
            .Select(row => highRiskVoucher.Row(row))
            .Where(row => !row.Cell(1).IsEmpty())
            .ToDictionary(
                row => row.Cell(2).IsEmpty() ? BlankVoucherNumber : row.Cell(2).GetString(),
                row => (Total: row.Cell(5).GetDouble(),
                    Tags: string.Concat(tagColumns.Select(column => row.Cell(column).IsEmpty() ? "-" : "Y"))));
        // 每張傳票標記它符合的情境，傳票總金額是借方合計。空白號碼那一列的金額是那筆分錄的借方金額。
        Assert.Equal(5, rows.Count);
        Assert.Equal((1000D, "YY-"), rows["N1"]);
        Assert.Equal((2000D, "Y-Y"), rows["N2"]);
        Assert.Equal((3500D, "Y-Y"), rows["N3"]);
        Assert.Equal((400D, "-Y-"), rows["N4"]);
        Assert.Equal((100D, "--Y"), rows[BlankVoucherNumber]);
    }

    /// <summary>
    /// 移除中間的情境之後，後面的情境往前補位。底稿的情境欄照清單上的位置標記，不照情境建立時的編號。
    /// 存三個情境再移除第二個，原本的第三個變成 C2，底稿 Step 4 與 Step 4-1 的 C2 欄標的要是它的命中。
    /// </summary>
    [Theory]
    [InlineData("sqlite")]
    public async Task RemovingAMiddleScenario_WorkingPaperTagsFollowTheListPosition(string provider)
    {
        using var host = new HandlerTestHost();
        await SetupAsync(host, provider);
        var validation = await host.DispatchAsync("validate.run");
        await CommitAsync(host, AllDebitsAreExpenses(), NoAdjustingLine(), NestedRentAdjustment());
        var removed = await host.DispatchAsync("filter.scenario.remove", JsonSerializer.Serialize(new
        {
            populationScope = "auditPeriod",
            position = 2,
            expectedName = "整張傳票沒有調整字樣"
        }));
        Assert.Equal(2, removed.GetProperty("scenarios").GetArrayLength());

        var exported = await host.DispatchAsync("export.workingPaperStream", JsonSerializer.Serialize(new
        {
            validationResultId = validation.GetProperty("resultRef").GetProperty("resultId").GetString(),
            scenarioRevision = removed.GetProperty("resultRef").GetProperty("revision").GetString(),
            scenarioPositions = new[] { 1, 2 }
        }));

        using var workbook = new XLWorkbook(exported.GetProperty("publishedReport").GetProperty("fullPath").GetString()!);
        // Step 4：C1 = {N1, N2, N3}，C2 是原本的第三個情境 = {N2, N3} 加上空白號碼 X1。N4 只符合被移除的情境，不再列出。
        var highRiskVoucher = workbook.Worksheet(WorkingPaperSheetCatalog.HighRiskVoucher);
        int TagColumn(string code) => highRiskVoucher.Row(11).CellsUsed().Single(cell => cell.GetString() == code).Address.ColumnNumber;
        var tagColumns = new[] { TagColumn("C1"), TagColumn("C2") };
        var vouchers = Enumerable.Range(13, highRiskVoucher.LastRowUsed()!.RowNumber() - 12)
            .Select(row => highRiskVoucher.Row(row))
            .Where(row => !row.Cell(1).IsEmpty())
            .ToDictionary(
                row => row.Cell(2).IsEmpty() ? BlankVoucherNumber : row.Cell(2).GetString(),
                row => string.Concat(tagColumns.Select(column => row.Cell(column).IsEmpty() ? "-" : "Y")));
        Assert.Equal(4, vouchers.Count);
        Assert.Equal("Y-", vouchers["N1"]);
        Assert.Equal("YY", vouchers["N2"]);
        Assert.Equal("YY", vouchers["N3"]);
        Assert.Equal("-Y", vouchers[BlankVoucherNumber]);

        // Step 4-1 逐筆分錄：C1 標整張 N1、N2、N3，C2 只標直接命中的 N2 第 1 列、N3 第 1 列與 X1。
        var detail = workbook.Worksheet(WorkingPaperSheetCatalog.HighRiskVoucherDetail);
        var header = detail.RowsUsed().First(row => row.CellsUsed().Any(cell => cell.GetString() == "C1_TAG"));
        int DetailColumn(string text) => header.CellsUsed().Single(cell => cell.GetString() == text).Address.ColumnNumber;
        var detailTags = new[] { DetailColumn("C1_TAG"), DetailColumn("C2_TAG") };
        var voucherColumn = DetailColumn("傳票號碼_JE");
        var lineColumn = DetailColumn("傳票文件項次_JE_S");
        var entries = Enumerable.Range(header.RowNumber() + 1, detail.LastRowUsed()!.RowNumber() - header.RowNumber())
            .Select(row => detail.Row(row))
            .Where(row => !row.Cell(lineColumn).IsEmpty())
            .ToDictionary(
                row => (row.Cell(voucherColumn).IsEmpty() ? BlankVoucherNumber : row.Cell(voucherColumn).GetString())
                    + ":" + row.Cell(lineColumn).GetString(),
                row => string.Concat(detailTags.Select(column => row.Cell(column).IsEmpty() ? "-" : "Y")));
        var expectedEntries = new Dictionary<string, string>
        {
            ["N1:1"] = "Y-", ["N1:2"] = "Y-",
            ["N2:1"] = "YY", ["N2:2"] = "Y-",
            ["N3:1"] = "YY", ["N3:2"] = "Y-", ["N3:3"] = "Y-",
            [BlankVoucherNumber + ":X1"] = "-Y"
        };
        Assert.Equal(
            expectedEntries.OrderBy(item => item.Key, StringComparer.Ordinal).Select(item => item.Key + "=" + item.Value),
            entries.OrderBy(item => item.Key, StringComparer.Ordinal).Select(item => item.Key + "=" + item.Value));
    }
}
