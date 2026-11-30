using System.Globalization;
using System.Text.Json;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml;
using JET.Application;
using JET.AuditCore;
using JET.Domain;
using JET.Infrastructure;
using JET.Tests.Application;
using Xunit;
using static JET.Tests.Infrastructure.WorkingPaperWriterTestSupport;

namespace JET.Tests.Infrastructure;

/// <summary>底稿寫出器的 step1 系列工作表（完整性、借貸不平、編製人員、差異說明）與 step2 抽樣。</summary>
public sealed class WorkingPaperWriterValidationSheetsTests
{
    // ================= step2 可靠性（借貸代號、帶號金額、欄寬與樣本順序），最後一則核對 step1 表頭的 A3 =================

    [Fact]
    public async Task InfSampling_SampleRows_LegacyDirectionAndSignedAmount_MatchInfSampleRecount()
    {
        using var host = new HandlerTestHost();
        var ctx = await DemoProjectPipeline.SetupAsync(host);
        var validate = await host.DispatchAsync("validate.run");
        var sampleSize = validate.GetProperty("infSamplingTest").GetProperty("sampleSize").GetInt64();
        Assert.Equal(59, sampleSize);

        using var workbook = await WriteDemoAndReadAsync(host, ctx.ProjectId);
        var sheet = workbook.Worksheet(InfSamplingSheet);

        // 資料從第 53 列開始。A 欄的樣本序號就是列的順序 1 到 N，由寫出器自己累計。B 欄的傳票號碼一路連續，直到第一個空白格。
        var docs = ReadColumnFrom(sheet, "B", 53);
        Assert.Equal(sampleSize, docs.Count);
        Assert.Equal("1", sheet.Cell("A53").GetString()); // A 欄的樣本序號從 1 開始
        Assert.Equal(sampleSize, (long)sheet.Cell($"A{52 + (int)sampleSize}").GetDouble());
        Assert.True(sheet.Cell("A112").IsEmpty());
        Assert.Single(sheet.DataValidations.GetAllInRange(sheet.Cell("S111").AsRange().RangeAddress));
        Assert.Empty(sheet.DataValidations.GetAllInRange(sheet.Cell("S112").AsRange().RangeAddress));

        // 照範本，E 欄寫原始的借貸代號，F 欄寫帶號金額。這裡取第一筆樣本的分錄，另外從資料庫重新計算預期值。
        var firstEntryId = await DemoProjectPipeline.QueryScalarAsync(host, ctx.ProjectId,
            "SELECT g.entry_id FROM inf_sample s " +
            "JOIN gl g ON g.entry_id = s.entry_id " +
            "WHERE s.result_id = (SELECT result_id FROM validation_result " +
            "                  ORDER BY generated_utc DESC, result_id DESC LIMIT 1) " +
            "ORDER BY g.voucher_number, g.entry_id LIMIT 1;");
        var expectedDebit = await DemoProjectPipeline.QueryScalarAsync(host, ctx.ProjectId,
            "SELECT debit_amount_scaled FROM gl WHERE entry_id=@id;", ("@id", firstEntryId));
        var expectedCredit = await DemoProjectPipeline.QueryScalarAsync(host, ctx.ProjectId,
            "SELECT credit_amount_scaled FROM gl WHERE entry_id=@id;", ("@id", firstEntryId));

        // 首樣本在第 53 列。樣本照舊版依傳票號碼排序、同一張傳票照原本的列順序，上面取首樣本的查詢用同一個順序。
        Assert.Equal(expectedCredit > 0 ? "0" : "1", sheet.Cell("E53").GetString());
        Assert.Equal(
            (double)(expectedDebit - expectedCredit) / MoneyScale,
            sheet.Cell("F53").GetDouble());
        AssertSafeAmountColumn(sheet, 6);
        AssertSingleLine(sheet.Cell("F53"));

        // 示範資料沒有配對來源模組與傳票核准人員。T 欄的說明由使用者手填，寫出時留空。
        // 照舊版只在配對了傳票核准人員時把 L51 改成「傳票核准人員」，沒配對時保留範本原字，L 欄沒有資料。
        Assert.True(sheet.Cell("J53").IsEmpty());
        Assert.Equal("其他有用在高風險條件的RDE欄位\n(若有，請自行新增修改)", sheet.Cell("L51").GetString());
        Assert.True(sheet.Cell("L53").IsEmpty());
        Assert.True(sheet.Cell("T53").IsEmpty());
    }

    // step2 樣本上方的說明、測試程序、三則註與欄標，都是內嵌範本的原字，JET 不另外寫。
    // A4 只在範本原句後面接上這批樣本實際用的隨機種子序號。示範資料沒有配對傳票核准人員，所以 L51 也是範本原字。
    [Fact]
    public async Task InfSampling_TextAndMergesAboveTheSamples_MatchTheEmbeddedTemplate()
    {
        using var host = new HandlerTestHost();
        var ctx = await DemoProjectPipeline.SetupAsync(host);
        var validation = await host.DispatchAsync("validate.run");
        var seed = validation.GetProperty("infSamplingTest").GetProperty("seed").GetInt64();

        using var template = new XLWorkbook(
            Path.Combine(AppContext.BaseDirectory, "Templates", "WorkingPaper.xlsx"));
        using var workbook = await WriteDemoAndReadAsync(host, ctx.ProjectId);
        var expected = template.Worksheet(InfSamplingSheet);
        var actual = workbook.Worksheet(InfSamplingSheet);

        static string Text(IXLCell cell) => cell.GetString().Replace("\r\n", "\n", StringComparison.Ordinal);
        var different = new List<string>();
        for (var row = 3; row <= 52; row++)
        {
            for (var column = 1; column <= 20; column++)
            {
                var expectedText = Text(expected.Cell(row, column));
                if (row == 4 && column == 1)
                {
                    expectedText += "，本次抽樣所使用之隨機種子序號為:" + seed.ToString(CultureInfo.InvariantCulture);
                }

                if (expectedText != Text(actual.Cell(row, column)))
                {
                    different.Add(
                        $"{actual.Cell(row, column).Address}：範本「{expectedText}」，底稿「{Text(actual.Cell(row, column))}」");
                }
            }
        }
        Assert.Empty(different);

        // 說明標題、註 3 的位置與借貸代號、帶號金額兩欄的欄標，逐字寫出來核對。
        Assert.Equal("證實測試 - 會計分錄及其他調整", Text(actual.Cell("A3")));
        Assert.Equal("說明：", Text(actual.Cell("A6")));
        Assert.True(actual.Cell("C16").IsEmpty());
        Assert.Equal("註3:", Text(actual.Cell("B46")));
        Assert.True(actual.Cell("B47").IsEmpty());
        Assert.Equal("借貸方\n代號\n(若有)", Text(actual.Cell("E51")));
        Assert.Equal("金額 - 借(貸)", Text(actual.Cell("F51")));
        Assert.Equal("分錄來源或\n人工/自動分錄判斷", Text(actual.Cell("J51")));

        static string[] MergesAboveTheSamples(IXLWorksheet sheet) => sheet.MergedRanges
            .Where(range => range.RangeAddress.FirstAddress.RowNumber <= 52)
            .Select(range => range.RangeAddress.ToString()!)
            .OrderBy(address => address, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(MergesAboveTheSamples(expected), MergesAboveTheSamples(actual));

        // 借貸代號只有一個字，E 欄的寬度照範本。
        Assert.Equal(expected.Column(5).Width, actual.Column(5).Width, 6);
    }

    [Fact]
    public async Task InfSampling_LateSampleLongText_UsesFullDataWidthsAndSingleLineStyles()
    {
        using var host = new HandlerTestHost();
        var ctx = await DemoProjectPipeline.SetupAsync(host);
        var validate = await host.DispatchAsync("validate.run");
        Assert.Equal(
            59,
            validate.GetProperty("infSamplingTest").GetProperty("sampleSize").GetInt64());
        var context = await CurrentContextForAsync(host, ctx.ProjectId);
        var longVoucherNumber = "ZZZ-SAMPLE-" + new string('8', 68);
        var longAccountNumber = "ZZZ-ACCOUNT-" + new string('A', 56);
        var longAccountName = string.Concat(Enumerable.Repeat("晚頁樣本科目名稱", 9));
        var longPreparer = string.Concat(Enumerable.Repeat("晚頁編製人員", 8));
        var cappedDescription = new string('界', 140);
        var longApprover = "APPROVER-" + new string('Z', 58);

        await ExecuteProjectSqlAsync(
            host,
            ctx.ProjectId,
            """
            UPDATE gl
            SET voucher_number = @voucherNumber,
                account_number = @accountNumber,
                account_name = @accountName,
                created_by = @preparer,
                approved_by = @approver,
                description = @description
            WHERE entry_id = (
                SELECT MAX(entry_id)
                FROM inf_sample
                WHERE result_id = @resultId
            );
            """,
            ("@voucherNumber", longVoucherNumber),
            ("@accountNumber", longAccountNumber),
            ("@accountName", longAccountName),
            ("@preparer", longPreparer),
            ("@approver", longApprover),
            ("@description", cappedDescription),
            ("@resultId", context.ValidationResultId));

        using var workbook = await WriteDemoAndReadAsync(host, ctx.ProjectId);
        var sheet = workbook.Worksheet(InfSamplingSheet);
        var lateRow = FindRowByColumnValue(sheet, "B", longVoucherNumber, 53);
        Assert.Equal(111, lateRow);
        Assert.Equal(longAccountName, sheet.Cell(lateRow, 4).GetString());
        Assert.Equal(cappedDescription, sheet.Cell(lateRow, 11).GetString());
        AssertFullDataWidth(sheet, 2, longVoucherNumber);
        AssertFullDataWidth(sheet, 3, longAccountNumber);
        AssertFullDataWidth(sheet, 4, longAccountName);
        AssertFullDataWidth(sheet, 9, longPreparer);
        AssertFullDataWidth(sheet, 11, cappedDescription);
        AssertFullDataWidth(sheet, 12, longApprover);
        AssertSingleLine(sheet.Cell(lateRow, 2));
        AssertSingleLine(sheet.Cell(lateRow, 4));
        AssertSingleLine(sheet.Cell(lateRow, 11));
        AssertSingleLine(sheet.Cell(lateRow, 20));
    }

    // 資料可靠性樣本照舊版依傳票號碼排序，同一張傳票照原本的列順序。INF 報告與底稿 Step 2 都用這個順序。
    // 舊版在抽樣後依「傳票號碼_JE」升冪排序。
    // 依分錄順序第 k 筆（從 0 起）的樣本，傳票號碼改成 V(200 - k / 2)、摘要寫 k，所以傳票號碼的順序和分錄順序相反，
    // 而且每兩筆同一張傳票。兩份輸出都要依傳票號碼升冪，同一張傳票裡分錄順序在前的先列。
    // 傳票號碼空白的樣本照舊版排在最前面，所以第 10、30 筆改成沒有傳票號碼，第 20 筆只有空白字元，
    // 這三筆依分錄順序排在最前面。
    [Fact]
    public async Task InfReportAndInfSampling_ListSamplesByVoucherNumber_KeepingTheRowOrderWithinAVoucher()
    {
        using var host = new HandlerTestHost();
        var ctx = await DemoProjectPipeline.SetupAsync(host);
        var validate = await host.DispatchAsync("validate.run");
        var sampleSize = checked((int)validate.GetProperty("infSamplingTest").GetProperty("sampleSize").GetInt64());
        Assert.Equal(59, sampleSize);
        var resultId = validate.GetProperty("resultRef").GetProperty("resultId").GetString()!;
        var context = await CurrentContextForAsync(host, ctx.ProjectId);
        Assert.Equal(resultId, context.ValidationResultId);
        await ExecuteProjectSqlAsync(
            host,
            ctx.ProjectId,
            """
            UPDATE gl
            SET voucher_number = CASE ranked.position
                    WHEN 10 THEN NULL
                    WHEN 30 THEN NULL
                    WHEN 20 THEN '   '
                    ELSE printf('V%03d', 200 - ranked.position / 2)
                END,
                description = printf('ORDER-%02d', ranked.position)
            FROM (
                SELECT entry_id, ROW_NUMBER() OVER (ORDER BY entry_id) - 1 AS position
                FROM inf_sample
                WHERE result_id = @resultId
            ) AS ranked
            WHERE gl.entry_id = ranked.entry_id;
            """,
            ("@resultId", resultId));

        int[] blank = [10, 20, 30];
        string Key(int position) =>
            (blank.Contains(position) ? string.Empty : $"V{200 - position / 2:000}") + $"|ORDER-{position:00}";
        // 空白的三筆排在最前面。其餘樣本的 k / 2 越大，傳票號碼越小，所以依 k / 2 由大到小排，同一張傳票裡 k 由小到大。
        var expected = blank
            .Concat(Enumerable.Range(0, sampleSize)
                .Where(position => !blank.Contains(position))
                .OrderByDescending(position => position / 2)
                .ThenBy(position => position))
            .Select(Key)
            .ToArray();
        // 先確認傳票號碼的順序和分錄順序不同，這樣程式只依分錄順序排列時，這個測試才會失敗。
        Assert.NotEqual(Enumerable.Range(0, sampleSize).Select(Key).ToArray(), expected);

        using (var workbook = await WriteDemoAndReadAsync(host, ctx.ProjectId))
        {
            Assert.Equal(expected, SampleKeys(workbook.Worksheet(InfSamplingSheet), sampleSize));
        }

        var export = await host.DispatchAsync(
            "export.validationReports",
            JsonSerializer.Serialize(new { resultId }));
        var fileName = export.GetProperty("publishedReports").EnumerateArray()
            .Single(report => report.GetProperty("kind").GetString() == "infReport")
            .GetProperty("fileName").GetString()!;
        using var inf = new XLWorkbook(Path.Combine(host.ProjectsRoot, ctx.ProjectId, fileName));
        Assert.Equal(expected, SampleKeys(inf.Worksheet("INF Testing 可靠性測試"), sampleSize));

        // 兩份輸出的樣本都從第 53 列開始，B 欄是傳票號碼，K 欄是傳票摘要。傳票號碼空白的列，B 欄寫成空字串或空白字元都算空白。
        static string[] SampleKeys(IXLWorksheet sheet, int count) =>
            Enumerable.Range(53, count)
                .Select(row => sheet.Cell(row, 2).GetString() is var voucher && string.IsNullOrWhiteSpace(voucher)
                    ? "|" + sheet.Cell(row, 11).GetString()
                    : voucher + "|" + sheet.Cell(row, 11).GetString())
                .ToArray();
    }

    [Fact]
    public async Task CompletenessHeader_UsesLastAccountingPeriodStart_AndNeverSubstitutesPeriodEnd()
    {
        using var host = new HandlerTestHost();
        var projectId = await SetupBalancedAsync(host);

        await using var datedStream = new MemoryStream();
        await WriteWithCurrentPlanAsync(
            host,
            BuildWriter(host),
            datedStream,
            ContextFor(projectId) with { PrepStartDate = "2023-01-01" },
            CancellationToken.None);
        datedStream.Position = 0;
        using (var workbook = new XLWorkbook(datedStream))
        {
            var header = workbook.Worksheet(CompletenessSheet).Cell("A3").GetString();
            Assert.Contains("20230101", header, StringComparison.Ordinal);
            Assert.DoesNotContain("20251231", header, StringComparison.Ordinal);
        }

        await using var missingStream = new MemoryStream();
        await WriteWithCurrentPlanAsync(
            host,
            BuildWriter(host),
            missingStream,
            ContextFor(projectId) with { PrepStartDate = null },
            CancellationToken.None);
        missingStream.Position = 0;
        using var missingWorkbook = new XLWorkbook(missingStream);
        Assert.EndsWith(
            "N/A",
            missingWorkbook.Worksheet(CompletenessSheet).Cell("A3").GetString(),
            StringComparison.Ordinal);
    }

    // ================= step1 完整性（列出全部科目），中間一則核對 step1 系列各表的欄寬 =================

    [Fact]
    public async Task Completeness_ListsEveryAccount_IncludingZeroDiff()
    {
        using var host = new HandlerTestHost();
        var projectId = await SetupUnbalancedAsync(host);
        using var workbook = await WriteAndReadAsync(host, projectId);

        var sheet = workbook.Worksheet(CompletenessSheet);

        // 另外計算全部科目的數目，包括差異為 0 的科目。語意和 CompletenessDiffCte 相同，只是不加 tb_s<>gl_s 的過濾。
        var allAccounts = await DemoProjectPipeline.QueryScalarAsync(
            host, projectId,
            "WITH gl_by_account AS (SELECT account_number, SUM(amount_scaled) s FROM gl GROUP BY account_number), " +
            "tb_by_account AS (SELECT account_number, SUM(change_amount_scaled) s FROM tb GROUP BY account_number) " +
            "SELECT COUNT(*) FROM (" +
            " SELECT t.account_number FROM tb_by_account t LEFT JOIN gl_by_account g ON g.account_number=t.account_number " +
            " UNION ALL " +
            " SELECT g.account_number FROM gl_by_account g LEFT JOIN tb_by_account t ON t.account_number=g.account_number " +
            "   WHERE t.account_number IS NULL) x;");

        // 第 19 列是欄標，資料從第 20 列開始。逐列讀 B 欄的科目編號，直到空白為止。
        var codes = ReadColumnFrom(sheet, "B", 20);
        Assert.Equal(allAccounts, codes.Count);
        // 差異為 0 的 1101 和差異不為 0 的 2201 都在，表示這張表列出全部科目，有沒有差異都列。
        Assert.Contains("1101", codes);
        Assert.Contains("2201", codes);

        // 2201 那一列的 D 欄是 TB 變動，scaled 值換成顯示值是 500。E 欄是 GL 彙總，值為 0。F 欄是差異，tb_s 減 gl_s 等於 500。
        var row2201 = FindRowByColumnValue(sheet, "B", "2201", 20);
        Assert.Equal(500d, sheet.Cell($"D{row2201}").GetDouble());
        Assert.Equal(0d, sheet.Cell($"E{row2201}").GetDouble());
        Assert.Equal(500d, sheet.Cell($"F{row2201}").GetDouble());
        Assert.All(Enumerable.Range(4, 3), column => AssertSafeAmountColumn(sheet, column));
        AssertSingleLine(sheet.Cell(row2201, 6));
    }

    [Fact]
    public async Task CompletenessSheets_LateLongText_UsesFullDataWidthsAndSingleLineStyles()
    {
        using var host = new HandlerTestHost();
        var longAccountNumber = "ZZZ-" + new string('A', 72);
        var longAccountName = string.Concat(Enumerable.Repeat("晚頁長科目名稱", 10));
        var longVoucherNumber = "ZZZ-DOC-" + new string('9', 64);
        var longPreparer = "ZZZ-" + string.Concat(Enumerable.Repeat("晚頁編製人員", 8));
        var projectId = await InlineWorkbookProject.SetupAsync(
            host,
            gl =>
            {
                gl.WithColumns(
                    "傳票號碼",
                    "傳票日期",
                    "科目代號",
                    "科目名稱",
                    "摘要",
                    "建立人員",
                    "金額",
                    "借方旗標");
                gl.AddRow("A-BALANCED", "2025-03-01", "1000", "現金", "短值", "A-USER", 100m, 1);
                gl.AddRow("A-BALANCED", "2025-03-01", "1000", "現金", "短值", "A-USER", 100m, 0);
                gl.AddRow("B-UNBALANCED", "2025-03-02", "2000", "費用", "短值", "B-USER", 20m, 1);
                gl.AddRow("B-UNBALANCED", "2025-03-02", "2000", "費用", "短值", "B-USER", 10m, 0);
                gl.AddRow(
                    longVoucherNumber,
                    "2025-03-03",
                    longAccountNumber,
                    longAccountName,
                    "晚頁長值",
                    longPreparer,
                    300m,
                    1);
                gl.AddRow(
                    longVoucherNumber,
                    "2025-03-03",
                    longAccountNumber,
                    longAccountName,
                    "晚頁長值",
                    longPreparer,
                    100m,
                    0);
            },
            configureTb: tb =>
            {
                tb.AddRow("1000", "現金", 0m);
                tb.AddRow("2000", "費用", 10m);
                tb.AddRow(longAccountNumber, longAccountName, 700m);
            });

        using var workbook = await WriteAndReadAsync(host, projectId);

        var completeness = workbook.Worksheet(CompletenessSheet);
        var completenessRow = FindRowByColumnValue(completeness, "B", longAccountNumber, 20);
        Assert.True(completenessRow > 20, "晚頁長科目必須位於短值之後。");
        Assert.Equal(longAccountName, completeness.Cell(completenessRow, 3).GetString());
        AssertFullDataWidth(completeness, 2, longAccountNumber);
        AssertFullDataWidth(completeness, 3, longAccountName);
        AssertSingleLine(completeness.Cell(completenessRow, 2));
        AssertSingleLine(completeness.Cell(completenessRow, 3));

        var voucherBalance = workbook.Worksheet(VoucherBalanceSheet);
        var voucherBalanceRow = FindRowByColumnValue(voucherBalance, "B", longVoucherNumber, 15);
        Assert.True(voucherBalanceRow > 15, "晚頁長傳票必須位於較短的不平傳票之後。");
        AssertFullDataWidth(voucherBalance, 2, longVoucherNumber);
        AssertSingleLine(voucherBalance.Cell(voucherBalanceRow, 2));

        var preparerSummary = workbook.Worksheet(PreparerSummarySheet);
        var preparerSummaryRow = FindRowByColumnValue(preparerSummary, "B", longPreparer, 12);
        Assert.True(preparerSummaryRow > 12, "晚頁長編製者必須位於短值之後。");
        AssertFullDataWidth(preparerSummary, 2, longPreparer);
        AssertSingleLine(preparerSummary.Cell(preparerSummaryRow, 2));
        AssertSingleLine(preparerSummary.Cell(preparerSummaryRow, 8));

        var completenessDifference = workbook.Worksheet(CompletenessDifferenceSheet);
        var completenessDifferenceRow = FindRowByColumnValue(completenessDifference, "B", longAccountNumber, 17);
        Assert.True(completenessDifferenceRow >= 17);
        Assert.Equal(longAccountName, completenessDifference.Cell(completenessDifferenceRow, 3).GetString());
        AssertFullDataWidth(completenessDifference, 2, longAccountNumber);
        AssertFullDataWidth(completenessDifference, 3, longAccountName);
        AssertSingleLine(completenessDifference.Cell(completenessDifferenceRow, 2));
        AssertSingleLine(completenessDifference.Cell(completenessDifferenceRow, 3));
        AssertSingleLine(completenessDifference.Cell(completenessDifferenceRow, 5));
    }

    [Fact]
    public async Task Completeness_AccountDiff_MatchesIndependentRecount()
    {
        using var host = new HandlerTestHost();
        var projectId = await SetupUnbalancedAsync(host);
        using var workbook = await WriteAndReadAsync(host, projectId);

        var sheet = workbook.Worksheet(CompletenessSheet);
        var row2201 = FindRowByColumnValue(sheet, "B", "2201", 20);

        // 另外計算 2201 的 tb_s 減 gl_s，得到 scaled 值，再除以 MoneyScale 換回顯示值。
        var diffScaled = await DemoProjectPipeline.QueryScalarAsync(
            host, projectId,
            "SELECT COALESCE((SELECT SUM(change_amount_scaled) FROM tb WHERE account_number='2201'),0) " +
            "     - COALESCE((SELECT SUM(amount_scaled) FROM gl WHERE account_number='2201'),0);");

        Assert.Equal((double)diffScaled / MoneyScale, sheet.Cell($"F{row2201}").GetDouble());
    }

    // ================= step1-1 借貸不平（有不平傳票才列明細），另外核對 step1 與 step1-1 的結論文字和 step1-3 的表頭說明 =================

    [Fact]
    public async Task VoucherBalance_UnbalancedPopulation_EmitsExceptionRow()
    {
        using var host = new HandlerTestHost();
        var projectId = await SetupUnbalancedAsync(host);
        using var workbook = await WriteAndReadAsync(host, projectId);

        var sheet = workbook.Worksheet(VoucherBalanceSheet);

        // 照舊版 JET 的版面：B12 寫有不平的結論、B14 寫說明，
        // 第 16 列是五欄表頭，明細依傳票號碼與總帳日期彙總，貸方合計為負數，最後一欄留給使用者填理由。
        Assert.Equal(
            "基於上述程序，查核團隊發現有部分傳票借貸不平，但已取得足夠的查核證據，確認其理由尚屬合理。",
            sheet.Cell("B12").GetString());
        Assert.Equal("出現借貸不平之個別傳票說明：", sheet.Cell("B14").GetString());
        Assert.Equal(
            new[] { "傳票號碼", "總帳日期", "借方金額", "貸方金額", "借貸不平的理由" },
            Enumerable.Range(2, 5).Select(column => sheet.Cell(16, column).GetString()).ToArray());

        var jv3Row = FindRowByColumnValue(sheet, "B", "JV3", 17);
        Assert.Equal(17, jv3Row);
        Assert.Equal("2025-03-03", sheet.Cell(jv3Row, 3).GetString());
        Assert.Equal(300d, sheet.Cell(jv3Row, 4).GetDouble());
        Assert.Equal(-100d, sheet.Cell(jv3Row, 5).GetDouble());
        Assert.True(sheet.Cell(jv3Row, 6).IsEmpty());
        Assert.True(sheet.Cell(jv3Row + 1, 2).IsEmpty());
        Assert.All(new[] { 4, 5 }, column => AssertSafeAmountColumn(sheet, column));
        AssertSingleLine(sheet.Cell(jv3Row, 5));
    }

    [Fact]
    public async Task VoucherBalance_UnbalancedVoucherAcrossGlDates_ListsOneRowPerVoucherAndGlDate()
    {
        // 舊版 JET 先以傳票號碼判定不平，再依傳票號碼與總帳日期彙總借方與貸方。
        using var host = new HandlerTestHost();
        var projectId = await InlineWorkbookProject.SetupAsync(
            host,
            gl =>
            {
                gl.WithColumns("傳票號碼", "傳票日期", "科目代號", "科目名稱", "摘要", "建立人員", "金額", "借方旗標");
                gl.AddRow("JV1", "2025-03-01", "1101", "現金", "說明", "甲", "100.00", 1);
                gl.AddRow("JV1", "2025-03-01", "6101", "費用", "說明", "甲", "100.00", 0);
                gl.AddRow("JV9", "2025-03-03", "1101", "現金", "說明", "甲", "300.00", 1);
                gl.AddRow("JV9", "2025-03-03", "6101", "費用", "說明", "甲", "40.00", 0);
                gl.AddRow("JV9", "2025-03-04", "6101", "費用", "說明", "甲", "100.00", 0);
            },
            configureTb: tb =>
            {
                tb.AddRow("1101", "現金", 400);
                tb.AddRow("6101", "費用", -240);
            });
        using var workbook = await WriteAndReadAsync(host, projectId);
        var sheet = workbook.Worksheet(VoucherBalanceSheet);

        Assert.Equal(new[] { "JV9", "JV9" }, ReadColumnFrom(sheet, "B", 17));
        Assert.Equal("2025-03-03", sheet.Cell(17, 3).GetString());
        Assert.Equal(300d, sheet.Cell(17, 4).GetDouble());
        Assert.Equal(-40d, sheet.Cell(17, 5).GetDouble());
        Assert.Equal("2025-03-04", sheet.Cell(18, 3).GetString());
        Assert.Equal(0d, sheet.Cell(18, 4).GetDouble());
        Assert.Equal(-100d, sheet.Cell(18, 5).GetDouble());
    }

    [Fact]
    public async Task CompletenessAndVoucherBalance_Conclusions_FollowLegacyResultTexts()
    {
        // 舊版只在有差異科目時改寫 Step 1 的 B15 與 B17，只在有不平傳票時改寫 Step 1-1 的 B12。
        using var balancedHost = new HandlerTestHost();
        var balancedProject = await SetupBalancedAsync(balancedHost);
        using (var balanced = await WriteAndReadAsync(balancedHost, balancedProject))
        {
            Assert.Equal(
                "基於上述程序，查核團隊對於JE測試母體之完整性，已取得足夠的查核證據。",
                balanced.Worksheet(CompletenessSheet).Cell("B15").GetString());
            Assert.Equal(
                "#針對試算表科目金額本期異動與會計分錄(JE)進行推滾比對之清單列示如下：(已確認差異數均為0，可確認其完整性)",
                balanced.Worksheet(CompletenessSheet).Cell("B17").GetString());
            Assert.Equal(
                "基於上述程序，查核團隊已取得足夠的查核證據，確認無借貸不平之情形。",
                balanced.Worksheet(VoucherBalanceSheet).Cell("B12").GetString());
            Assert.True(balanced.Worksheet(VoucherBalanceSheet).Cell("B14").IsEmpty());
            Assert.True(balanced.Worksheet(VoucherBalanceSheet).Cell("B16").IsEmpty());
        }

        using var unbalancedHost = new HandlerTestHost();
        var unbalancedProject = await SetupUnbalancedAsync(unbalancedHost);
        using var unbalanced = await WriteAndReadAsync(unbalancedHost, unbalancedProject);
        Assert.Equal(
            "基於上述程序，查核團隊對於JE測試母體之完整性，尚需於Step1-3說明以取得足夠的查核證據。",
            unbalanced.Worksheet(CompletenessSheet).Cell("B15").GetString());
        Assert.Equal(
            "#針對試算表科目金額本期異動與會計分錄(JE)進行推滾比對之清單列示如下：(有部分科目之差異數不為0，請於step1-3說明其理由，以確認JE母體的完整性)",
            unbalanced.Worksheet(CompletenessSheet).Cell("B17").GetString());
    }

    [Fact]
    public async Task CompletenessDifference_Header_KeepsTemplateReconciliationGuidanceLine()
    {
        // 範本 F16 有兩行。舊版與資料驗證報告都保留第二行說明，資料驗證報告的部分由 ReportExportTests 檢查。
        using var host = new HandlerTestHost();
        var projectId = await SetupUnbalancedAsync(host);
        using var workbook = await WriteAndReadAsync(host, projectId);

        Assert.Equal(
            "說明如何進行調節以降低該差異\n"
            + "(可參考Validation Report中的指引，於IDEA篩選JE測試母體檔之相關科目傳票明細來確認調節內容。)",
            workbook.Worksheet(CompletenessDifferenceSheet).Cell("F16").GetString());
    }

    [Fact]
    public async Task VoucherBalance_UnbalancedPopulation_UsesLegacyRow16HeaderStylesAndPlainDataRows()
    {
        // 舊版 JET 的表頭在第 16 列，套藍底白字。
        // 資料從第 17 列開始，這些列不能套成表頭樣式。工作表受保護時，使用者仍要能填寫理由欄。
        using var host = new HandlerTestHost();
        var projectId = await SetupUnbalancedAsync(host);
        var outputBytes = await WriteToBytesAsync(host, projectId);
        var templatePath = Path.Combine(
            AppContext.BaseDirectory,
            "Templates",
            "WorkingPaper.xlsx");

        using var template = SpreadsheetDocument.Open(templatePath, false);
        using var output = SpreadsheetDocument.Open(
            new MemoryStream(outputBytes, writable: false),
            false);
        var templateSheet = WorksheetFor(template, VoucherBalanceSheet);
        var outputSheet = WorksheetFor(output, VoucherBalanceSheet);

        foreach (var reference in new[] { "B16", "C16", "D16", "E16", "F16" })
        {
            var templateFormat = ResolveCellFormat(
                template.WorkbookPart!,
                CellFor(templateSheet, reference));
            var outputFormat = ResolveCellFormat(
                output.WorkbookPart!,
                CellFor(outputSheet, reference));
            Assert.Equal(
                templateFormat.NumberFormatId?.Value,
                outputFormat.NumberFormatId?.Value);
            Assert.Equal(
                templateFormat.ApplyNumberFormat?.Value,
                outputFormat.ApplyNumberFormat?.Value);
            Assert.Equal(templateFormat.BorderId?.Value, outputFormat.BorderId?.Value);
            Assert.Equal(templateFormat.ApplyBorder?.Value, outputFormat.ApplyBorder?.Value);
            Assert.Equal(templateFormat.Alignment?.OuterXml, outputFormat.Alignment?.OuterXml);
            Assert.Equal(
                templateFormat.ApplyAlignment?.Value,
                outputFormat.ApplyAlignment?.Value);
            // 照舊版 JET，只鎖 B12 到資料最後一列的 E 欄。
            // 表頭的 B16 到 E16 鎖定，F16 可以填。
            Assert.Equal(reference != "F16", outputFormat.Protection?.Locked?.Value ?? true);
            Assert.Equal("FF0066FF", FillArgb(output.WorkbookPart!, outputFormat));
        }

        foreach (var reference in new[] { "B17", "C17", "D17", "E17" })
        {
            var format = ResolveCellFormat(
                output.WorkbookPart!,
                CellFor(outputSheet, reference));
            Assert.True(format.Protection?.Locked?.Value ?? true);
            Assert.False(format.Alignment?.WrapText?.Value ?? false);
            Assert.Equal(0U, format.Alignment?.Indent?.Value ?? 0U);
            Assert.False(format.Alignment?.ShrinkToFit?.Value ?? false);
            Assert.NotEqual("FF0066FF", FillArgb(output.WorkbookPart!, format));
        }

        AssertEditableCells(output.WorkbookPart!, VoucherBalanceSheet, ["F17"]);
        // 可以填的格子不加淡黃色底色。
        Assert.Null(FillArgb(output.WorkbookPart!, ResolveCellFormat(output.WorkbookPart!, CellFor(outputSheet, "F17"))));
    }

    [Fact]
    public async Task VoucherBalance_BalancedPopulation_NoExceptionRows_OnlyConclusion()
    {
        using var host = new HandlerTestHost();
        var projectId = await SetupBalancedAsync(host);
        using var workbook = await WriteAndReadAsync(host, projectId);

        var sheet = workbook.Worksheet(VoucherBalanceSheet);

        // 全部平衡的資料有結論文字，但沒有任何例外傳票列，條件表不會出現。
        Assert.Contains("結論", sheet.Cell("A12").GetString());
        var unbalanced = await DemoProjectPipeline.QueryScalarAsync(
            host, projectId,
            "SELECT COUNT(*) FROM (SELECT voucher_number FROM gl " +
            "GROUP BY voucher_number HAVING SUM(amount_scaled) <> 0) x;");
        Assert.Equal(0, unbalanced); // 先確認資料裡真的沒有不平的傳票
        Assert.Equal(0, CountColumnFrom(sheet, "B", 13)); // 例外表欄標之後沒有資料列
    }

    // ================= step1-2 編製人員（完整名單）=================

    [Fact]
    public async Task PreparerSummary_ListsEveryPreparer_WithCountsAndAmounts_ManualColumnsBlank()
    {
        using var host = new HandlerTestHost();
        var projectId = await SetupUnbalancedAsync(host);
        using var workbook = await WriteAndReadAsync(host, projectId);

        var sheet = workbook.Worksheet(PreparerSummarySheet);
        Assert.Equal("此處底稿係記錄分錄編製人員資訊", sheet.Cell("A4").GetString());

        // 名單筆數要等於另外計算的 created_by 相異值數目。第 11 列是欄標，資料從第 12 列開始。
        var distinct = await DemoProjectPipeline.QueryScalarAsync(
            host, projectId, "SELECT COUNT(DISTINCT created_by) FROM gl;");
        var preparers = ReadColumnFrom(sheet, "B", 12);
        Assert.Equal(distinct, preparers.Count);
        Assert.Contains("甲", preparers);
        Assert.Contains("乙", preparers);

        // 甲那一列的 D 欄是分錄筆數，E 欄是借方金額合計，由 scaled 值換成顯示值。兩欄都另外從資料庫重新計算後比對。
        var jiaRow = FindRowByColumnValue(sheet, "B", "甲", 12);
        var jiaCount = await DemoProjectPipeline.QueryScalarAsync(
            host, projectId, "SELECT COUNT(*) FROM gl WHERE created_by='甲';");
        var jiaDebit = await DemoProjectPipeline.QueryScalarAsync(
            host, projectId,
            "SELECT COALESCE(SUM(debit_amount_scaled),0) FROM gl WHERE created_by='甲';");
        Assert.Equal(jiaCount, (long)sheet.Cell($"D{jiaRow}").GetDouble());
        Assert.Equal((double)jiaDebit / MoneyScale, sheet.Cell($"E{jiaRow}").GetDouble());
        AssertSafeCountColumn(sheet, 4);
        AssertSafeAmountColumn(sheet, 5);
        AssertSingleLine(sheet.Cell(jiaRow, 5));

        // 手填欄一律空白，包括 C 欄的自動或人工、F 欄的部門、G 欄的職稱與 H 欄的說明。
        Assert.True(sheet.Cell($"C{jiaRow}").IsEmpty());
        Assert.True(sheet.Cell($"F{jiaRow}").IsEmpty());
        Assert.True(sheet.Cell($"G{jiaRow}").IsEmpty());
        Assert.True(sheet.Cell($"H{jiaRow}").IsEmpty());
    }

    // 沒有配對傳票建立人員時照舊版不列名單，也不寫「（空白）」那一列，只在 B13 寫提示句。
    [Fact]
    public async Task PreparerSummary_MissingCreatedByMapping_WritesLegacyNoticeInsteadOfBlankPreparerRow()
    {
        using var host = new HandlerTestHost();
        var projectId = await SetupMissingPreparerMappingAsync(host);
        using var workbook = await WriteAndReadAsync(host, projectId);

        var sheet = workbook.Worksheet(PreparerSummarySheet);
        Assert.True(sheet.Cell("B12").IsEmpty());
        Assert.Equal(
            "請注意，該測試作業於總帳資料欄位配對作業程序並挑選編制人員欄位。",
            sheet.Cell("B13").GetString());
        Assert.True(sheet.Cell("B13").Style.Font.Bold);
        Assert.DoesNotContain(
            Enumerable.Range(12, 30).Select(row => sheet.Cell(row, 2).GetString()),
            value => value == "（空白）");
    }

    // 配對了人工傳票欄位時，Step 1-2 照舊版依人工旗標分列，C 欄寫「人工建立分錄」或「自動拋轉分錄」。
    // 人員依分錄總數由多到少，同一位人員先列自動、再列人工。
    [Fact]
    public async Task PreparerSummary_ManualFlagMapped_SplitsEachPreparerByFlagAndNamesTheEntryType()
    {
        using var host = new HandlerTestHost();
        var projectId = await InlineWorkbookProject.SetupAsync(
            host,
            gl =>
            {
                gl.WithColumns(
                    "傳票號碼", "傳票日期", "科目代號", "科目名稱", "摘要", "建立人員", "人工傳票", "金額", "借方旗標");
                gl.AddRow("SYN-1", "2025-03-01", "SYN-D", "Synthetic debit", "Synthetic", "甲", "1", 100m, 1);
                gl.AddRow("SYN-1", "2025-03-01", "SYN-C", "Synthetic credit", "Synthetic", "甲", "1", 100m, 0);
                gl.AddRow("SYN-2", "2025-03-02", "SYN-D", "Synthetic debit", "Synthetic", "甲", "0", 50m, 1);
                gl.AddRow("SYN-2", "2025-03-02", "SYN-C", "Synthetic credit", "Synthetic", "甲", "0", 50m, 0);
                gl.AddRow("SYN-3", "2025-03-03", "SYN-D", "Synthetic debit", "Synthetic", "乙", "0", 20m, 1);
                gl.AddRow("SYN-3", "2025-03-03", "SYN-C", "Synthetic credit", "Synthetic", "乙", "0", 20m, 0);
            },
            validateForDownstream: true);
        using var workbook = await WriteAndReadAsync(host, projectId);

        var sheet = workbook.Worksheet(PreparerSummarySheet);
        Assert.Equal(
            new[] { "甲", "甲", "乙" },
            Enumerable.Range(12, 3).Select(row => sheet.Cell(row, "B").GetString()).ToArray());
        Assert.Equal(
            new[] { "自動拋轉分錄", "人工建立分錄", "自動拋轉分錄" },
            Enumerable.Range(12, 3).Select(row => sheet.Cell(row, "C").GetString()).ToArray());
        Assert.Equal(
            new[] { 2d, 2d, 2d },
            Enumerable.Range(12, 3).Select(row => sheet.Cell(row, "D").GetDouble()).ToArray());
        Assert.Equal(
            new[] { 50d, 100d, 20d },
            Enumerable.Range(12, 3).Select(row => sheet.Cell(row, "E").GetDouble()).ToArray());
        Assert.True(sheet.Cell("B15").IsEmpty());
    }

    // 受保護的 step1-2 只鎖到最後一位編製人員。舊版 JET 多鎖下面那一列，JET 留給使用者填。
    [Fact]
    public async Task PreparerSummary_LocksThroughTheLastPreparer_AndLeavesTheNextRowEditable()
    {
        using var host = new HandlerTestHost();
        var projectId = await SetupUnbalancedAsync(host);
        var bytes = await WriteToBytesAsync(host, projectId);
        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        using var document = OpenWorkingPaper(bytes);
        var workbookPart = Assert.IsType<WorkbookPart>(document.WorkbookPart);
        var worksheet = WorksheetFor(document, PreparerSummarySheet);
        Assert.NotNull(worksheet.Elements<SheetProtection>().SingleOrDefault());

        // 甲、乙寫在第 12、13 列。第 14 列在範本裡沒有格子，能不能填由欄的預設樣式決定。
        var lastRow = 11 + ReadColumnFrom(workbook.Worksheet(PreparerSummarySheet), "B", 12).Count;
        Assert.Equal(13, lastRow);
        Assert.All(
            new[] { "B", "C", "D", "E" },
            column => Assert.True(
                IsCellLocked(workbookPart, worksheet, $"{column}{lastRow}"),
                $"{column}{lastRow} 應鎖定。"));
        Assert.All(
            new[] { "B", "C", "D", "E" },
            column => Assert.False(
                IsCellLocked(workbookPart, worksheet, $"{column}{lastRow + 1}"),
                $"{column}{lastRow + 1} 應可填。"));
    }

    // ================= step1-3 差異說明（只列差異不為 0 的科目）=================

    [Fact]
    public async Task CompletenessDifference_ContainsOnlyNonZeroDiffAccounts_ManualColumnsBlank()
    {
        using var host = new HandlerTestHost();
        var projectId = await SetupUnbalancedAsync(host);
        using var workbook = await WriteAndReadAsync(host, projectId);

        var sheet = workbook.Worksheet(CompletenessDifferenceSheet);

        // 只列差異不為 0 的科目，所以 2201 在，差異為 0 的 1101 與 3301 不在。第 16 列是欄標，資料從第 17 列開始。
        var codes = ReadColumnFrom(sheet, "B", 17);
        var diffCount = await DemoProjectPipeline.QueryScalarAsync(
            host, projectId,
            "WITH gl_by_account AS (SELECT account_number, SUM(amount_scaled) s FROM gl GROUP BY account_number), " +
            "tb_by_account AS (SELECT account_number, SUM(change_amount_scaled) s FROM tb GROUP BY account_number) " +
            "SELECT COUNT(*) FROM (" +
            " SELECT t.account_number FROM tb_by_account t LEFT JOIN gl_by_account g ON g.account_number=t.account_number " +
            "   WHERE COALESCE(g.s,0) <> t.s " +
            " UNION ALL " +
            " SELECT g.account_number FROM gl_by_account g LEFT JOIN tb_by_account t ON t.account_number=g.account_number " +
            "   WHERE t.account_number IS NULL AND g.s <> 0) x;");

        Assert.Equal(diffCount, codes.Count);
        Assert.Contains("2201", codes);
        Assert.DoesNotContain("1101", codes);
        Assert.DoesNotContain("3301", codes);

        // D 欄的差異金額由 JET 寫入。E 欄的原因、F 欄的調節與 G 欄的調節後差異由使用者手填，寫出時空白。
        var row2201 = FindRowByColumnValue(sheet, "B", "2201", 17);
        Assert.Equal(500d, sheet.Cell($"D{row2201}").GetDouble());
        AssertSafeAmountColumn(sheet, 4);
        AssertSingleLine(sheet.Cell(row2201, 4));
        Assert.True(sheet.Cell($"E{row2201}").IsEmpty());
        Assert.True(sheet.Cell($"F{row2201}").IsEmpty());
        Assert.True(sheet.Cell($"G{row2201}").IsEmpty());
    }

    // ================= step1-3 只在有差異科目時產生，以及鎖定範圍 =================

    [Fact]
    public async Task CompletenessDifference_ExistsWhenDiffPresent_WithoutTheRemovedReconciliationSheet()
    {
        using var host = new HandlerTestHost();
        var projectId = await SetupUnbalancedAsync(host);
        using var workbook = await WriteAndReadAsync(host, projectId);

        var sheetNames = workbook.Worksheets.Select(ws => ws.Name).ToList();
        Assert.Contains(CompletenessDifferenceSheet, sheetNames);
        Assert.DoesNotContain(RemovedCompletenessReconciliationSheet, sheetNames);

        var diffCount = await DemoProjectPipeline.QueryScalarAsync(
            host, projectId,
            "WITH gl_by_account AS (SELECT account_number, SUM(amount_scaled) s FROM gl GROUP BY account_number), " +
            "tb_by_account AS (SELECT account_number, SUM(change_amount_scaled) s FROM tb GROUP BY account_number) " +
            "SELECT COUNT(*) FROM (" +
            " SELECT t.account_number FROM tb_by_account t LEFT JOIN gl_by_account g ON g.account_number=t.account_number " +
            "   WHERE COALESCE(g.s,0) <> t.s " +
            " UNION ALL " +
            " SELECT g.account_number FROM gl_by_account g LEFT JOIN tb_by_account t ON t.account_number=g.account_number " +
            "   WHERE t.account_number IS NULL AND g.s <> 0) x;");

        Assert.Equal(diffCount, ReadColumnFrom(workbook.Worksheet(CompletenessDifferenceSheet), "B", 17).Count);

    }

    [Fact]
    public async Task CompletenessDifferenceSheets_OmittedWhenNoDiff()
    {
        using var host = new HandlerTestHost();
        var projectId = await SetupBalancedAsync(host);
        using var workbook = await WriteAndReadAsync(host, projectId);

        // 全部平衡的資料沒有差異不為 0 的科目，所以不出現 step1-3，JET 不寫的 step1-3-1 也不出現。
        Assert.DoesNotContain(CompletenessDifferenceSheet, workbook.Worksheets.Select(ws => ws.Name));
        Assert.DoesNotContain(RemovedCompletenessReconciliationSheet, workbook.Worksheets.Select(ws => ws.Name));
    }

    // 受保護的 step1-3 只鎖到最後一個差異科目。舊版 JET 多鎖下面那一列，JET 留給使用者填。
    [Fact]
    public async Task CompletenessDifference_LocksThroughTheLastDiffAccount_AndLeavesTheNextRowEditable()
    {
        using var host = new HandlerTestHost();
        var projectId = await SetupUnbalancedAsync(host);
        var bytes = await WriteToBytesAsync(host, projectId);
        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        using var document = OpenWorkingPaper(bytes);
        var workbookPart = Assert.IsType<WorkbookPart>(document.WorkbookPart);
        var worksheet = WorksheetFor(document, CompletenessDifferenceSheet);
        Assert.NotNull(worksheet.Elements<SheetProtection>().SingleOrDefault());

        // 唯一的差異科目 2201 寫在第 17 列。第 18 列在範本裡沒有格子，能不能填由欄的預設樣式決定。
        var lastRow = 16 + ReadColumnFrom(workbook.Worksheet(CompletenessDifferenceSheet), "B", 17).Count;
        Assert.Equal(17, lastRow);
        Assert.All(
            new[] { "B", "C", "D" },
            column => Assert.True(
                IsCellLocked(workbookPart, worksheet, $"{column}{lastRow}"),
                $"{column}{lastRow} 應鎖定。"));
        Assert.All(
            new[] { "B", "C", "D" },
            column => Assert.False(
                IsCellLocked(workbookPart, worksheet, $"{column}{lastRow + 1}"),
                $"{column}{lastRow + 1} 應可填。"));
    }
}
