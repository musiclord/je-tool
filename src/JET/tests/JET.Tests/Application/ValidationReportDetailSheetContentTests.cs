using System.Text.Json;
using ClosedXML.Excel;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 資料驗證報告的摘要頁寫每一類的筆數，使用者再打開對應的明細工作表看是哪幾筆分錄。
/// 這裡核對摘要頁每一類的筆數等於明細工作表的列數，而且每張明細工作表列的就是那一類的分錄。
/// 合成總帳多一欄沒有配對的「合成標記」，每一列寫上自己屬於哪一類，預期值依每一列的內容手算。
/// </summary>
public sealed class ValidationReportDetailSheetContentTests
{
    // 查核期間是 2025 全年。下面 22 列裡有 21 列的傳票日期在期間內，照來源檔的順序列出：
    // 科目代號空白的有 1 列（ACC-1）。
    // 傳票號碼空白的有 2 列（VOU-1 沒有填，VOU-2 只有空白字元）。
    // 摘要空白的有 3 列（DESC-1 是空字串，DESC-2 只有空白字元，DESC-3 沒有填）。
    // 核准日期不在查核期間的有 4 列（APR-1 是期間前一天，APR-2 是期間後一天，APR-3 沒有填，APR-4 在期間之後）。
    // 借貸不平的傳票有 6 張，每張只有一列借方 1 元（UNB-1 到 UNB-6）。
    // 其餘 OK 開頭的 5 列哪一類都不屬於，其中 OK-1、OK-2 的核准日期是期間第一天，OK-4、OK-5 是期間最後一天。
    // OUT-1 的傳票日期在期間之後，不納入測試，所以它的摘要空白與核准日期在期間之後都不算進任何一類。
    // 納入測試的 21 列借方合計是 100 + 600 + 500 + 400 + 300 + 700 + 200 + 6 = 2,806，貸方合計是 2,800。
    private static readonly object?[][] GlRows =
    [
        ["JV-OK1", "2025-03-03", "2025-01-01", "1101", "現金", "一般", "100", 1, "OK-1"],
        ["JV-OK1", "2025-03-03", "2025-01-01", "4101", "收入", "一般", "100", 0, "OK-2"],
        ["JV-APR1", "2025-03-04", "2024-12-31", "1101", "現金", "一般", "600", 1, "APR-1"],
        ["JV-DESC", "2025-03-05", "2025-03-05", "1101", "現金", "", "500", 1, "DESC-1"],
        [null, "2025-03-06", "2025-03-06", "1101", "現金", "一般", "400", 1, "VOU-1"],
        ["JV-ACC", "2025-03-07", "2025-03-07", null, null, "一般", "300", 1, "ACC-1"],
        ["JV-ACC", "2025-03-07", "2025-03-07", "4101", "收入", "一般", "300", 0, "OK-3"],
        ["JV-APR1", "2025-03-04", "2026-01-01", "4101", "收入", "一般", "600", 0, "APR-2"],
        ["JV-DESC", "2025-03-05", "2025-03-05", "4101", "收入", "   ", "300", 0, "DESC-2"],
        ["  ", "2025-03-06", "2025-03-06", "4101", "收入", "一般", "400", 0, "VOU-2"],
        ["JV-APR2", "2025-03-10", null, "1101", "現金", "一般", "700", 1, "APR-3"],
        ["JV-DESC", "2025-03-05", "2025-03-05", "4101", "收入", null, "200", 0, "DESC-3"],
        ["JV-APR2", "2025-03-10", "2026-03-15", "4101", "收入", "一般", "700", 0, "APR-4"],
        ["JV-OK2", "2025-12-31", "2025-12-31", "1101", "現金", "一般", "200", 1, "OK-4"],
        ["JV-OK2", "2025-12-31", "2025-12-31", "4101", "收入", "一般", "200", 0, "OK-5"],
        ["JV-OUT", "2026-01-05", "2026-01-05", "1101", "現金", null, "5", 1, "OUT-1"],
        ["JV-U1", "2025-04-01", "2025-04-01", "1101", "現金", "一般", "1", 1, "UNB-1"],
        ["JV-U2", "2025-04-02", "2025-04-02", "1101", "現金", "一般", "1", 1, "UNB-2"],
        ["JV-U3", "2025-04-03", "2025-04-03", "1101", "現金", "一般", "1", 1, "UNB-3"],
        ["JV-U4", "2025-04-04", "2025-04-04", "1101", "現金", "一般", "1", 1, "UNB-4"],
        ["JV-U5", "2025-04-07", "2025-04-07", "1101", "現金", "一般", "1", 1, "UNB-5"],
        ["JV-U6", "2025-04-08", "2025-04-08", "1101", "現金", "一般", "1", 1, "UNB-6"]
    ];

    [Fact]
    public async Task EachDetailSheet_ListsExactlyTheEntriesOfItsCategory_AndItsRowCountEqualsTheSummaryCount()
    {
        using var host = new HandlerTestHost();
        // 納入測試的分錄裡，1101 的借方合計是 100 + 600 + 500 + 400 + 700 + 200 + 6 = 2,506，
        // 4101 的貸方合計是 100 + 300 + 600 + 300 + 400 + 200 + 700 + 200 = 2,800，科目代號空白的借方是 300。
        // 試算表的 1101 和總帳相同。4101 少 100，另有三個總帳沒有的科目，加上只在總帳出現的空白科目，有差異的科目共 5 個。
        await InlineWorkbookProject.SetupAsync(
            host,
            builder =>
            {
                builder.WithColumns("傳票號碼", "傳票日期", "核准日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標", "合成標記");
                foreach (var row in GlRows)
                {
                    builder.AddRow(row);
                }
            },
            configureTb: tb => tb
                .AddRow("1101", "現金", 2506)
                .AddRow("4101", "收入", -2700)
                .AddRow("2101", "應付帳款", 50)
                .AddRow("3101", "股本", -150)
                .AddRow("5101", "費用", 25));

        var validation = await host.DispatchAsync("validate.run");
        var resultId = validation.GetProperty("resultRef").GetProperty("resultId").GetString();
        var exported = await host.DispatchAsync("export.validationReports", JsonSerializer.Serialize(new { resultId }));
        var reportPath = exported.GetProperty("publishedReports").EnumerateArray()
            .Single(report => report.GetProperty("kind").GetString() == "validationReport")
            .GetProperty("fullPath").GetString()!;

        using var workbook = new XLWorkbook(reportPath);
        var summary = workbook.Worksheet("ValidationReport");

        // 摘要頁第 20 到 25 列依序是科目代號空白、傳票號碼空白、摘要空白、核准日期不在期間、有差異的科目數與借貸不平的傳票張數。
        Assert.Equal(1, summary.Cell("D20").GetValue<long>());
        Assert.Equal(2, summary.Cell("D21").GetValue<long>());
        Assert.Equal(3, summary.Cell("D22").GetValue<long>());
        Assert.Equal(4, summary.Cell("D23").GetValue<long>());
        Assert.Equal(5, summary.Cell("D24").GetValue<long>());
        Assert.Equal(6, summary.Cell("D25").GetValue<long>());

        // 每張明細工作表照來源檔的順序列出那一類的分錄，列數就是摘要頁同一類的筆數。
        Assert.Equal(["ACC-1"], Tags(workbook.Worksheet("V_Report 1")));
        Assert.Equal(["VOU-1", "VOU-2"], Tags(workbook.Worksheet("V_Report 2")));
        Assert.Equal(["DESC-1", "DESC-2", "DESC-3"], Tags(workbook.Worksheet("V_Report 3")));
        Assert.Equal(["APR-1", "APR-2", "APR-3", "APR-4"], Tags(workbook.Worksheet("V_Report 4")));
        Assert.Equal(["UNB-1", "UNB-2", "UNB-3", "UNB-4", "UNB-5", "UNB-6"], Tags(workbook.Worksheet("V_Report 6")));

        // 摘要頁上半部的來源檔名、借貸合計與筆數。總帳與試算表的檔名和列數都不同，寫反了看得出來。
        Assert.Equal("inline-gl.xlsx", summary.Cell("E9").GetString());
        Assert.Equal(6m, summary.Cell("E10").GetValue<decimal>());
        Assert.Equal(2806m, summary.Cell("E11").GetValue<decimal>());
        Assert.Equal(2800m, summary.Cell("E12").GetValue<decimal>());
        Assert.Equal(21, summary.Cell("E13").GetValue<long>());
        Assert.Equal("inline-tb.xlsx", summary.Cell("E14").GetString());
        Assert.Equal(5, summary.Cell("E15").GetValue<long>());
    }

    /// <summary>
    /// 明細工作表的分錄是每 200 筆一批讀出來寫的。四類的筆數分別是 199、200、201 與 401，
    /// 剛好比一批少一筆、等於一批、比一批多一筆，以及比兩批多一筆，每一類都不能漏掉最後一筆。
    /// </summary>
    [Fact]
    public async Task DetailSheetsAroundTheReadBatchSize_ListEveryEntry()
    {
        // 四類的每一列自己是一張傳票，金額是 0，所以沒有借貸不平的傳票。四類輪流各放一列，放完的類別跳過，
        // 同一類的分錄在來源檔裡不相鄰。最後再放一張借貸各 5 元的傳票，這 2 列哪一類都不屬於。
        var remaining = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["ACC"] = 199, ["VOU"] = 200, ["DESC"] = 201, ["APR"] = 401
        };
        var expected = remaining.Keys.ToDictionary(key => key, _ => new List<string>(), StringComparer.Ordinal);
        var rows = new List<object?[]>();
        while (remaining.Values.Any(count => count > 0))
        {
            foreach (var category in new[] { "ACC", "VOU", "DESC", "APR" })
            {
                if (remaining[category] == 0)
                {
                    continue;
                }

                remaining[category]--;
                var tag = $"{category}-{expected[category].Count + 1:000}";
                expected[category].Add(tag);
                rows.Add(
                [
                    category == "VOU" ? null : "JV-" + tag,
                    "2025-03-03",
                    category == "APR" ? "2026-01-15" : "2025-03-03",
                    category == "ACC" ? null : "1101",
                    category == "ACC" ? null : "現金",
                    category == "DESC" ? null : "一般",
                    "0",
                    1,
                    tag
                ]);
            }
        }

        rows.Add(["JV-OK", "2025-03-03", "2025-03-03", "1101", "現金", "一般", "5", 1, "OK-1"]);
        rows.Add(["JV-OK", "2025-03-03", "2025-03-03", "4101", "收入", "一般", "5", 0, "OK-2"]);

        using var host = new HandlerTestHost();
        await InlineWorkbookProject.SetupAsync(host, builder =>
        {
            builder.WithColumns("傳票號碼", "傳票日期", "核准日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標", "合成標記");
            foreach (var row in rows)
            {
                builder.AddRow(row);
            }
        });

        var validation = await host.DispatchAsync("validate.run");
        var resultId = validation.GetProperty("resultRef").GetProperty("resultId").GetString();
        var exported = await host.DispatchAsync("export.validationReports", JsonSerializer.Serialize(new { resultId }));
        var reportPath = exported.GetProperty("publishedReports").EnumerateArray()
            .Single(report => report.GetProperty("kind").GetString() == "validationReport")
            .GetProperty("fullPath").GetString()!;

        using var workbook = new XLWorkbook(reportPath);
        var summary = workbook.Worksheet("ValidationReport");
        Assert.Equal(199, summary.Cell("D20").GetValue<long>());
        Assert.Equal(200, summary.Cell("D21").GetValue<long>());
        Assert.Equal(201, summary.Cell("D22").GetValue<long>());
        Assert.Equal(401, summary.Cell("D23").GetValue<long>());
        Assert.Equal(expected["ACC"], Tags(workbook.Worksheet("V_Report 1")));
        Assert.Equal(expected["VOU"], Tags(workbook.Worksheet("V_Report 2")));
        Assert.Equal(expected["DESC"], Tags(workbook.Worksheet("V_Report 3")));
        Assert.Equal(expected["APR"], Tags(workbook.Worksheet("V_Report 4")));
    }

    /// <summary>
    /// 一筆分錄可以同時屬於好幾類。MIX-1 沒有傳票號碼、沒有摘要，核准日期又在查核期間之後，
    /// 三類的筆數都要算到它，三張明細工作表也都要列出它。沒有任何一筆的科目代號空白，所以不產生 V_Report 1。
    /// </summary>
    [Fact]
    public async Task EntryInSeveralCategories_IsCountedAndListedInEachOfThem()
    {
        using var host = new HandlerTestHost();
        await InlineWorkbookProject.SetupAsync(host, builder => builder
            .WithColumns("傳票號碼", "傳票日期", "核准日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標", "合成標記")
            .AddRow("JV-OK", "2025-03-03", "2025-03-03", "1101", "現金", "一般", "100", 1, "OK-1")
            .AddRow(null, "2025-03-04", "2026-02-01", "1101", "現金", null, "10", 1, "MIX-1")
            .AddRow("JV-OK", "2025-03-03", "2025-03-03", "4101", "收入", "一般", "100", 0, "OK-2"));

        var validation = await host.DispatchAsync("validate.run");
        var resultId = validation.GetProperty("resultRef").GetProperty("resultId").GetString();
        var exported = await host.DispatchAsync("export.validationReports", JsonSerializer.Serialize(new { resultId }));
        var reportPath = exported.GetProperty("publishedReports").EnumerateArray()
            .Single(report => report.GetProperty("kind").GetString() == "validationReport")
            .GetProperty("fullPath").GetString()!;

        using var workbook = new XLWorkbook(reportPath);
        var summary = workbook.Worksheet("ValidationReport");
        Assert.Equal(0, summary.Cell("D20").GetValue<long>());
        Assert.Equal(1, summary.Cell("D21").GetValue<long>());
        Assert.Equal(1, summary.Cell("D22").GetValue<long>());
        Assert.Equal(1, summary.Cell("D23").GetValue<long>());
        Assert.False(workbook.Worksheets.Contains("V_Report 1"));
        Assert.Equal(["MIX-1"], Tags(workbook.Worksheet("V_Report 2")));
        Assert.Equal(["MIX-1"], Tags(workbook.Worksheet("V_Report 3")));
        Assert.Equal(["MIX-1"], Tags(workbook.Worksheet("V_Report 4")));
    }

    /// <summary>讀明細工作表第 2 列起每一列的「合成標記」，照工作表上的列順序回傳。</summary>
    private static string[] Tags(IXLWorksheet sheet)
    {
        var column = sheet.Row(1).CellsUsed().Single(cell => cell.GetString() == "合成標記").Address.ColumnNumber;
        var lastRow = sheet.LastRowUsed()!.RowNumber();
        return Enumerable.Range(2, lastRow - 1).Select(row => sheet.Cell(row, column).GetString()).ToArray();
    }
}
