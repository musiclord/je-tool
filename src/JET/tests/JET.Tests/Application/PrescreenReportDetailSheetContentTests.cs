using System.Text.Json;
using ClosedXML.Excel;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 預篩選報告的摘要頁寫每一條規則符合的傳票張數與分錄筆數，使用者再打開對應的明細工作表看是哪幾筆分錄。
/// 這裡核對摘要頁每一條規則的筆數等於明細工作表的列數，而且每張明細工作表列的就是那條規則挑中的分錄。
/// 另外核對「較少使用之科目」工作表每個科目的分錄筆數、借貸合計與列的順序。預期值都依合成資料手算。
/// </summary>
public sealed class PrescreenReportDetailSheetContentTests
{
    // 查核期間是 2025 全年，期末財報準備日是 2025-12-01。合成總帳多一欄沒有配對的「合成標記」，寫這一列應該被哪條規則挑中。
    // 標記是 R 開頭的列只該被那一條規則挑中，OK 開頭的列哪一條規則都不該挑中。
    // MULTI 這張傳票的兩列各符合三條規則：核准日期都在準備日之後，金額都是 40,000，借方沒有填摘要，貸方的摘要含「調整」。
    // 所以 MULTI-1 符合 R1、R4、R7，MULTI-2 符合 R1、R2、R4，同一列要出現在每一張符合的明細工作表。
    // 財報準備日起核准（R1）：PREP-A 的核准日期就是準備日當天，PREP-B 在準備日之後，加上 MULTI，共 3 張傳票 6 列。
    //     NEAR 的核准日期是準備日前一天，所以不算。
    // 特定摘要（R2）：KEY-A 的借方摘要含「調整」，KEY-B 的貸方摘要含「迴轉」，加上 MULTI-2，共 3 張傳票 3 列，
    //     同一張傳票的另一列不算。
    // 金額尾數連續 0（R4）：0 的個數由總帳算出。借方合計是
    //     123 + 55 + 50,000 + 8 + 10 + 20,000 + 66 + 40,000 + 77 + 30,000 + 9 + 1,200 = 141,548，除以 25 列得到平均 5,661，
    //     是 4 位數，所以是 3 個 0。50,000、20,000、40,000 與 30,000 符合，共 4 張傳票 7 列。
    //     12,345、7,655 不符合，PLAIN 的 1,200 只有 2 個 0 也不符合。
    // 空白摘要（R7）：BLANK-A 的借方沒有填摘要，BLANK-B 的借方只有空白字元、貸方是空字串，加上 MULTI-1，共 3 張傳票 4 列。
    private static readonly object?[][] RuleRows =
    [
        ["PREP-A", "2025-11-28", "2025-12-01", "1101", "現金", "一般", "123", 1, "R1-1"],
        ["PREP-A", "2025-11-28", "2025-12-01", "4101", "收入", "一般", "123", 0, "R1-2"],
        ["KEY-A", "2025-06-02", "2025-06-02", "1101", "現金", "調整存貨", "55", 1, "R2-1"],
        ["KEY-A", "2025-06-02", "2025-06-02", "4101", "收入", "一般", "55", 0, "OK-1"],
        ["ZERO-A", "2025-06-03", "2025-06-03", "1101", "現金", "一般", "50000", 1, "R4-1"],
        ["ZERO-A", "2025-06-03", "2025-06-03", "4101", "收入", "一般", "50000", 0, "R4-2"],
        ["BLANK-A", "2025-06-04", "2025-06-04", "1101", "現金", null, "8", 1, "R7-1"],
        ["BLANK-A", "2025-06-04", "2025-06-04", "4101", "收入", "一般", "8", 0, "OK-2"],
        ["NEAR", "2025-11-27", "2025-11-30", "1101", "現金", "一般", "10", 1, "OK-3"],
        ["NEAR", "2025-11-27", "2025-11-30", "4101", "收入", "一般", "10", 0, "OK-4"],
        ["ZERO-B", "2025-06-05", "2025-06-05", "1101", "現金", "一般", "20000", 1, "R4-3"],
        ["ZERO-B", "2025-06-05", "2025-06-05", "4101", "收入", "一般", "12345", 0, "OK-5"],
        ["ZERO-B", "2025-06-05", "2025-06-05", "4101", "收入", "一般", "7655", 0, "OK-6"],
        ["KEY-B", "2025-06-06", "2025-06-06", "1101", "現金", "一般", "66", 1, "OK-7"],
        ["KEY-B", "2025-06-06", "2025-06-06", "4101", "收入", "迴轉費用", "66", 0, "R2-2"],
        ["MULTI", "2025-12-19", "2025-12-20", "1101", "現金", null, "40000", 1, "MULTI-1"],
        ["MULTI", "2025-12-19", "2025-12-20", "4101", "收入", "調整", "40000", 0, "MULTI-2"],
        ["PREP-B", "2025-12-10", "2025-12-15", "1101", "現金", "一般", "77", 1, "R1-3"],
        ["PREP-B", "2025-12-10", "2025-12-15", "4101", "收入", "一般", "77", 0, "R1-4"],
        ["ZERO-C", "2025-06-09", "2025-06-09", "1101", "現金", "一般", "30000", 1, "R4-4"],
        ["ZERO-C", "2025-06-09", "2025-06-09", "4101", "收入", "一般", "30000", 0, "R4-5"],
        ["BLANK-B", "2025-06-10", "2025-06-10", "1101", "現金", "   ", "9", 1, "R7-2"],
        ["BLANK-B", "2025-06-10", "2025-06-10", "4101", "收入", "", "9", 0, "R7-3"],
        ["PLAIN", "2025-06-11", "2025-06-11", "1101", "現金", "一般", "1200", 1, "OK-8"],
        ["PLAIN", "2025-06-11", "2025-06-11", "4101", "收入", "一般", "1200", 0, "OK-9"]
    ];

    [Fact]
    public async Task EachRuleDetailSheet_ListsExactlyTheEntriesTheRulePicked_AndItsRowCountEqualsTheSummaryCount()
    {
        using var host = new HandlerTestHost();
        await InlineWorkbookProject.SetupAsync(
            host,
            builder =>
            {
                builder.WithColumns("傳票號碼", "傳票日期", "核准日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標", "合成標記");
                foreach (var row in RuleRows)
                {
                    builder.AddRow(row);
                }
            },
            prepStartDate: "2025-12-01",
            validateForDownstream: true);

        using var workbook = await ExportPrescreenReportAsync(host);
        var summary = workbook.Worksheet("Pre-screening_Report");

        // 摘要頁第 8、9、11、14 列依序是 R1、R2、R4、R7，E 欄是傳票張數，F 欄是分錄筆數。
        Assert.Equal((3, 6), (summary.Cell("E8").GetValue<long>(), summary.Cell("F8").GetValue<long>()));
        Assert.Equal((3, 3), (summary.Cell("E9").GetValue<long>(), summary.Cell("F9").GetValue<long>()));
        Assert.Equal((4, 7), (summary.Cell("E11").GetValue<long>(), summary.Cell("F11").GetValue<long>()));
        Assert.Equal((3, 4), (summary.Cell("E14").GetValue<long>(), summary.Cell("F14").GetValue<long>()));
        // 第 11 列的說明寫這次由總帳算出的 0 的個數。
        Assert.EndsWith("3", summary.Cell("C11").GetString(), StringComparison.Ordinal);

        // 每張明細工作表照來源檔的順序列出那條規則挑中的分錄，列數就是摘要頁同一列的分錄筆數。
        Assert.Equal(
            ["R1-1", "R1-2", "MULTI-1", "MULTI-2", "R1-3", "R1-4"],
            ColumnValues(workbook.Worksheet("R1"), "合成標記"));
        Assert.Equal(["R2-1", "R2-2", "MULTI-2"], ColumnValues(workbook.Worksheet("R2"), "合成標記"));
        Assert.Equal(
            ["R4-1", "R4-2", "R4-3", "MULTI-1", "MULTI-2", "R4-4", "R4-5"],
            ColumnValues(workbook.Worksheet("R4"), "合成標記"));
        Assert.Equal(["R7-1", "MULTI-1", "R7-2", "R7-3"], ColumnValues(workbook.Worksheet("R7"), "合成標記"));
    }

    [Fact]
    public async Task AccountUsageSheet_ListsEveryAccountWithItsEntryCountAndTotals_FewestEntriesFirst()
    {
        using var host = new HandlerTestHost();
        // 一張借貸平衡的傳票共 8 列，四個科目的分錄筆數是 1、2、2、3。
        // 9001 只有 1 列，借方 700。
        // 2001 有 2 列，都是貸方，300 + 400 = 700。
        // 1001 有 2 列，借方 1,000.50、貸方 250.25。
        // 5001 有 3 列，借方 10 + 20 = 30、貸方 780.25。
        // 工作表照分錄筆數由少到多排，筆數相同時照科目代號由小到大排，所以順序是 9001、1001、2001、5001。
        // 來源檔的列順序和這個順序不同，筆數相同的 2001 排在 1001 前面。
        await InlineWorkbookProject.SetupAsync(
            host,
            builder => builder
                .WithColumns("傳票號碼", "傳票日期", "核准日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標")
                .AddRow("JV-1", "2025-05-05", "2025-05-05", "5001", "丁科目", "一般", "10.00", 1)
                .AddRow("JV-1", "2025-05-05", "2025-05-05", "2001", "乙科目", "一般", "300.00", 0)
                .AddRow("JV-1", "2025-05-05", "2025-05-05", "5001", "丁科目", "一般", "20.00", 1)
                .AddRow("JV-1", "2025-05-05", "2025-05-05", "1001", "甲科目", "一般", "1000.50", 1)
                .AddRow("JV-1", "2025-05-05", "2025-05-05", "2001", "乙科目", "一般", "400.00", 0)
                .AddRow("JV-1", "2025-05-05", "2025-05-05", "9001", "丙科目", "一般", "700.00", 1)
                .AddRow("JV-1", "2025-05-05", "2025-05-05", "1001", "甲科目", "一般", "250.25", 0)
                .AddRow("JV-1", "2025-05-05", "2025-05-05", "5001", "丁科目", "一般", "780.25", 0),
            validateForDownstream: true);

        using var workbook = await ExportPrescreenReportAsync(host);
        var sheet = workbook.Worksheet("R6");

        // 科目代號與科目名稱兩欄的表頭是來源檔的欄名，後面三欄是固定的欄名。
        Assert.Equal(
            ["科目代號", "科目名稱", "ENTRY_COUNT", "DEBIT_TOTAL", "CREDIT_TOTAL"],
            Enumerable.Range(1, 5).Select(column => sheet.Cell(1, column).GetString()).ToArray());
        Assert.Equal(5, sheet.LastRowUsed()!.RowNumber());
        Assert.Equal(("9001", "丙科目", 1, 700m, 0m), AccountUsageRow(sheet, 2));
        Assert.Equal(("1001", "甲科目", 2, 1000.50m, 250.25m), AccountUsageRow(sheet, 3));
        Assert.Equal(("2001", "乙科目", 2, 0m, 700m), AccountUsageRow(sheet, 4));
        Assert.Equal(("5001", "丁科目", 3, 30m, 780.25m), AccountUsageRow(sheet, 5));
    }

    /// <summary>執行預篩選並匯出預篩選報告，回傳打開的活頁簿。</summary>
    private static async Task<XLWorkbook> ExportPrescreenReportAsync(HandlerTestHost host)
    {
        var prescreen = await host.DispatchAsync("prescreen.run");
        var resultId = prescreen.GetProperty("resultRef").GetProperty("resultId").GetString();
        var exported = await host.DispatchAsync("export.prescreenReport", JsonSerializer.Serialize(new { resultId }));
        return new XLWorkbook(exported.GetProperty("publishedReport").GetProperty("fullPath").GetString()!);
    }

    /// <summary>讀明細工作表第 2 列起每一列在指定表頭那一欄的文字，照工作表上的列順序回傳。</summary>
    private static string[] ColumnValues(IXLWorksheet sheet, string header)
    {
        var column = sheet.Row(1).CellsUsed().Single(cell => cell.GetString() == header).Address.ColumnNumber;
        var lastRow = sheet.LastRowUsed()!.RowNumber();
        return Enumerable.Range(2, lastRow - 1).Select(row => sheet.Cell(row, column).GetString()).ToArray();
    }

    private static (string AccountNumber, string AccountName, long EntryCount, decimal DebitTotal, decimal CreditTotal)
        AccountUsageRow(IXLWorksheet sheet, int row) =>
        (
            sheet.Cell(row, 1).GetString(),
            sheet.Cell(row, 2).GetString(),
            sheet.Cell(row, 3).GetValue<long>(),
            sheet.Cell(row, 4).GetValue<decimal>(),
            sheet.Cell(row, 5).GetValue<decimal>());
}
