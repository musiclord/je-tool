using System.Text.Json;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Validation;
using JET.Infrastructure;
using JET.Tests.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 資料可靠性抽樣清單的主表「INF Testing 可靠性測試」，在 L 欄後面依配對時勾選的順序，每個攸關資料元素多一欄。
/// 測試結果 A 到 G 與說明欄跟著往右移，表格上方的說明區不動。沒有攸關資料元素時和範本相同，
/// 由 <see cref="InfDirectTemplatePackageTests"/> 核對。預期值只來自本測試宣告的合成資料與固定範本。
/// </summary>
public sealed class InfReportRdeColumnsTests
{
    private const string MainSheet = "INF Testing 可靠性測試";
    private const string MoneyLabel = "RDE 金額";
    private const string TextLabel = "RDE 文字";
    private const string DateLabel = "RDE 日期";

    // 範本的 M 到 T 欄是測試結果 A 到 G 與說明欄，U 欄是表格右邊的空白欄。
    private const int TemplateFirstMovedColumn = 13;
    private const int TemplateLastTableColumn = 20;

    [Fact]
    public async Task MainSheet_AddsEachMappedRdeAfterColumnL_AndMovesTheTestResultColumnsRight()
    {
        using var host = new HandlerTestHost();
        var outputPath = await ExportInfWithThreeRdeAsync(host);
        const int added = 3;

        using (var template = new XLWorkbook(TemplatePath()))
        using (var output = new XLWorkbook(outputPath))
        {
            var before = template.Worksheet(MainSheet);
            var after = output.Worksheet(MainSheet);

            // 新欄的欄名照「可靠性樣本_所有欄位」，是配對時的顯示名稱加 _JE。
            Assert.Equal("RDE 金額_JE", after.Cell("M51").GetString());
            Assert.Equal("RDE 文字_JE", after.Cell("N51").GetString());
            Assert.Equal("RDE 日期_JE", after.Cell("O51").GetString());
            Assert.Equal(before.Cell("L51").GetString(), after.Cell("L51").GetString());

            // 表頭的測試結果與說明欄整段往右移三欄，文字不變。
            for (var row = 49; row <= 52; row++)
            {
                for (var column = TemplateFirstMovedColumn; column <= TemplateLastTableColumn; column++)
                {
                    Assert.Equal(
                        before.Cell(row, column).GetString(),
                        after.Cell(row, column + added).GetString());
                }
            }

            // 第 48 列以上的說明區不受影響。A1、A2 與 A4 本來就由 JET 寫入，不在比較範圍。
            for (var row = 1; row <= 48; row++)
            {
                for (var column = 2; column <= 22; column++)
                {
                    Assert.Equal(before.Cell(row, column).GetString(), after.Cell(row, column).GetString());
                }
            }

            var valued = FindSampleRow(after, "RDE-001");
            var money = after.Cell(valued, 13);
            Assert.Equal(XLDataType.Number, money.DataType);
            Assert.Equal(12.34D, money.GetDouble(), 6);
            Assert.Equal("alpha", after.Cell(valued, 14).GetString());
            var date = after.Cell(valued, 15);
            Assert.Equal(XLDataType.Text, date.DataType);
            Assert.Equal("2025-04-02", date.GetString());

            var blank = FindSampleRow(after, "RDE-002");
            foreach (var column in new[] { 13, 14, 15 })
            {
                Assert.True(after.Cell(blank, column).IsEmpty());
            }

            // 只有兩筆樣本，其餘樣本列的新欄與移過去的測試結果欄都是空白。
            Assert.All(after.Range("M55:W111").Cells(), cell => Assert.True(cell.IsEmpty()));
        }

        using var templateDocument = SpreadsheetDocument.Open(TemplatePath(), false);
        using var outputDocument = SpreadsheetDocument.Open(outputPath, false);
        Assert.Empty(new OpenXmlValidator().Validate(outputDocument));
        var templateMain = WorksheetFor(templateDocument, MainSheet);
        var outputMain = WorksheetFor(outputDocument, MainSheet);

        Assert.Equal("A1:W111", outputMain.GetFirstChild<SheetDimension>()?.Reference?.Value);

        // 「攸關資料元素」與「非財務類型RDE」兩個表頭延伸到最後一個新欄。新欄的第 51、52 列各自合併，
        // 和 L 欄一樣。測試結果與說明欄的合併範圍跟著右移。
        var replaced = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["C49:L49"] = "C49:O49",
            ["G50:L50"] = "G50:O50",
            ["M49:S50"] = "P49:V50",
            ["T49:T50"] = "W49:W50",
            ["N51:S51"] = "Q51:V51",
            ["T51:T52"] = "W51:W52"
        };
        var expectedMerges = MergeReferences(templateMain)
            .Select(reference => replaced.GetValueOrDefault(reference, reference))
            .Concat(["M51:M52", "N51:N52", "O51:O52"])
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(expectedMerges, MergeReferences(outputMain).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(
            (uint)expectedMerges.Length,
            outputMain.GetFirstChild<MergeCells>()?.Count?.Value);

        // 測試結果的下拉選單跟著移到 P 到 V 欄，上方說明區 B 欄的選單不動。
        Assert.Equal(
            new (string?, string?)[]
            {
                ("B40:B42 B20:B25 B27:B32 B36:B38 B15", "\"V,NA\""),
                ("P53:V111", "\"相符,不符合,N/A\"")
            },
            outputMain.Descendants<DataValidation>()
                .Select(item => (item.SequenceOfReferences?.InnerText, item.Formula1?.Text)));

        // 欄寬跟著欄位走：測試結果欄用範本 M 到 S 的寬度，說明欄照舊放寬到 M 欄的寬度。
        for (var column = TemplateFirstMovedColumn; column < TemplateLastTableColumn; column++)
        {
            Assert.Equal(
                ColumnLayout(ColumnFor(templateMain, (uint)column)),
                ColumnLayout(ColumnFor(outputMain, (uint)(column + added))));
        }
        Assert.Equal(22.453125D, ColumnFor(outputMain, 23).Width!.Value, 6);
        Assert.Equal(
            ColumnLayout(ColumnFor(templateMain, 21)),
            ColumnLayout(ColumnFor(outputMain, 24)));
        var templateLWidth = ColumnFor(templateMain, 12).Width!.Value;
        foreach (var column in new uint[] { 13, 14, 15 })
        {
            Assert.True(ColumnFor(outputMain, column).Width!.Value >= templateLWidth);
        }

        // 新欄表頭的框線與底色照 L 欄，資料格則是金額照 F 欄、日期照 G 欄、文字照 L 欄的樣式。
        // 移過去的測試結果與說明欄保留範本原本的樣式。
        foreach (var row in new uint[] { 49, 50, 51, 52 })
        {
            foreach (var column in new uint[] { 13, 14, 15 })
            {
                Assert.Equal(StyleOf(templateMain, 12, row), StyleOf(outputMain, column, row));
            }
        }
        for (var row = 53U; row <= 111U; row++)
        {
            Assert.Equal(StyleOf(templateMain, 6, row), StyleOf(outputMain, 13, row));
            Assert.Equal(StyleOf(templateMain, 12, row), StyleOf(outputMain, 14, row));
            Assert.Equal(StyleOf(templateMain, 7, row), StyleOf(outputMain, 15, row));
        }
        foreach (var row in new uint[] { 49, 50, 51, 52, 53, 111 })
        {
            for (var column = TemplateFirstMovedColumn; column <= TemplateLastTableColumn; column++)
            {
                Assert.Equal(
                    StyleOf(templateMain, (uint)column, row),
                    StyleOf(outputMain, (uint)(column + added), row));
            }
        }
        Assert.All(
            outputMain.GetFirstChild<SheetData>()!.Elements<Row>()
                .Where(row => row.RowIndex!.Value >= 49),
            row => Assert.Equal("1:23", row.Spans?.InnerText));
    }

    // 樣本超過範本的 59 列時，加出來的列也有新欄，測試結果的下拉選單在右移之後照樣延伸到最後一個樣本。
    [Fact]
    public async Task MainSheet_RdeColumnsAndDropdownsFollowSamplesBeyondTheTemplateRows()
    {
        const int sampleSize = 65;
        const int lastRow = 52 + sampleSize;
        using var host = new HandlerTestHost();
        InlineGlWorkbookBuilder? builder = null;
        var projectId = await InlineWorkbookProject.SetupAsync(
            host,
            configured =>
            {
                builder = configured.WithColumns(
                    "傳票號碼", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標", "RDE 文字來源");
                for (var index = 1; index <= 40; index++)
                {
                    builder
                        .AddRow($"JV-{index:000}", "2025-04-01", "1100", "Synthetic debit", "debit", 100m, "1", $"text {index}")
                        .AddRow($"JV-{index:000}", "2025-04-01", "2100", "Synthetic credit", "credit", 100m, "0", $"text {index}");
                }
            },
            validateForDownstream: true);
        await host.DispatchAsync(
            "mapping.commit.gl",
            JsonSerializer.Serialize(new
            {
                mapping = builder!.BuildFlagModeMapping(),
                amountMode = "flag",
                manualAutoPolicy = new
                {
                    manualValues = new[] { "true", "1" },
                    automaticValues = new[] { "false", "0" }
                },
                rdeFields = new object[]
                {
                    new { sourceColumn = "RDE 文字來源", label = TextLabel, valueType = "text" }
                }
            }));
        var validation = await host.DispatchAsync("validate.run", JsonSerializer.Serialize(new { sampleSize }));
        Assert.Equal(sampleSize, validation.GetProperty("infSamplingTest").GetProperty("sampleSize").GetInt32());
        var outputPath = await InfReportPathAsync(host, projectId, validation);

        using (var output = new XLWorkbook(outputPath))
        {
            var main = output.Worksheet(MainSheet);
            Assert.Equal("RDE 文字_JE", main.Cell("M51").GetString());
            Assert.All(
                Enumerable.Range(53, sampleSize),
                row => Assert.Matches("^text [0-9]+$", main.Cell(row, 13).GetString()));
        }

        using var templateDocument = SpreadsheetDocument.Open(TemplatePath(), false);
        using var outputDocument = SpreadsheetDocument.Open(outputPath, false);
        Assert.Empty(new OpenXmlValidator().Validate(outputDocument));
        var templateMain = WorksheetFor(templateDocument, MainSheet);
        var outputMain = WorksheetFor(outputDocument, MainSheet);
        Assert.Equal($"A1:U{lastRow}", outputMain.GetFirstChild<SheetDimension>()?.Reference?.Value);
        Assert.Equal(
            new (string?, string?)[]
            {
                ("B40:B42 B20:B25 B27:B32 B36:B38 B15", "\"V,NA\""),
                ($"N53:T{lastRow}", "\"相符,不符合,N/A\"")
            },
            outputMain.Descendants<DataValidation>()
                .Select(item => (item.SequenceOfReferences?.InnerText, item.Formula1?.Text)));
        foreach (var row in new uint[] { 112, lastRow })
        {
            Assert.Equal(StyleOf(templateMain, 12, 111), StyleOf(outputMain, 13, row));
            for (var column = TemplateFirstMovedColumn; column <= TemplateLastTableColumn; column++)
            {
                Assert.Equal(
                    StyleOf(templateMain, (uint)column, 111),
                    StyleOf(outputMain, (uint)(column + 1), row));
            }
        }
    }

    private static async Task<string> ExportInfWithThreeRdeAsync(HandlerTestHost host)
    {
        InlineGlWorkbookBuilder? builder = null;
        var projectId = await InlineWorkbookProject.SetupAsync(
            host,
            configured =>
            {
                builder = configured
                    .WithColumns(
                        "傳票號碼", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標",
                        "RDE 金額來源", "RDE 文字來源", "RDE 日期來源")
                    .AddRow(
                        "RDE-001", "2025-04-01", "1100", "Synthetic debit", "valued row", 100m, "1",
                        12.34m, "alpha", "2025-04-02")
                    .AddRow(
                        "RDE-002", "2025-04-03", "2100", "Synthetic credit", "blank row", 100m, "0",
                        null, null, null);
            },
            validateForDownstream: true);
        await host.DispatchAsync(
            "mapping.commit.gl",
            JsonSerializer.Serialize(new
            {
                mapping = builder!.BuildFlagModeMapping(),
                amountMode = "flag",
                manualAutoPolicy = new
                {
                    manualValues = new[] { "true", "1" },
                    automaticValues = new[] { "false", "0" }
                },
                rdeFields = new object[]
                {
                    new { sourceColumn = "RDE 金額來源", label = MoneyLabel, valueType = "amount" },
                    new { sourceColumn = "RDE 文字來源", label = TextLabel, valueType = "text" },
                    new { sourceColumn = "RDE 日期來源", label = DateLabel, valueType = "date" }
                }
            }));
        var validation = await host.DispatchAsync("validate.run");
        return await InfReportPathAsync(host, projectId, validation);
    }

    private static async Task<string> InfReportPathAsync(HandlerTestHost host, string projectId, JsonElement validation)
    {
        var resultId = validation.GetProperty("resultRef").GetProperty("resultId").GetString();
        var exports = await host.DispatchAsync(
            "export.validationReports",
            JsonSerializer.Serialize(new { resultId }));
        var report = exports.GetProperty("publishedReports").EnumerateArray()
            .Single(item => item.GetProperty("kind").GetString() == "infReport");
        return Path.Combine(host.ProjectsRoot, projectId, report.GetProperty("fileName").GetString()!);
    }

    private static string TemplatePath() => Path.Combine(
        TestRepositoryPaths.SolutionRoot,
        "JET",
        "Templates",
        "INFReport.xlsx");

    private static int FindSampleRow(IXLWorksheet sheet, string voucherNumber) =>
        Assert.Single(
            Enumerable.Range(53, 59),
            row => string.Equals(sheet.Cell(row, 2).GetString(), voucherNumber, StringComparison.Ordinal));

    private static Worksheet WorksheetFor(SpreadsheetDocument document, string name)
    {
        var workbookPart = document.WorkbookPart
            ?? throw new InvalidDataException("Workbook part is missing.");
        var sheet = workbookPart.RequiredWorkbook().Sheets!.Elements<Sheet>()
            .Single(item => item.Name?.Value == name);
        return ((WorksheetPart)workbookPart.GetPartById(sheet.Id!.Value!)).RequiredWorksheet();
    }

    private static string[] MergeReferences(Worksheet worksheet) =>
        worksheet.Elements<MergeCells>().Single().Elements<MergeCell>()
            .Select(merge => merge.Reference!.Value!)
            .ToArray();

    private static uint? StyleOf(Worksheet worksheet, uint column, uint row)
    {
        var reference = ReportSheetWriter.Reference(column, row);
        return worksheet.Descendants<Cell>()
            .Single(cell => cell.CellReference?.Value == reference)
            .StyleIndex?.Value;
    }

    private static Column ColumnFor(Worksheet worksheet, uint index) =>
        worksheet.GetFirstChild<Columns>()!.Elements<Column>().Single(column =>
            column.Min?.Value <= index && column.Max?.Value >= index);

    private static (double? Width, uint? Style, bool? Hidden, bool? BestFit, bool? CustomWidth)
        ColumnLayout(Column column) =>
        (
            column.Width?.Value,
            column.Style?.Value,
            column.Hidden?.Value,
            column.BestFit?.Value,
            column.CustomWidth?.Value
        );
}
