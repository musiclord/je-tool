using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using JET.Infrastructure;
using JET.Tests.Application;
using Xunit;
using static JET.Tests.Infrastructure.WorkingPaperWriterTestSupport;

namespace JET.Tests.Infrastructure;

/// <summary>
/// 底稿續頁的檢視與列印設定：續頁照第一頁的顯示比例、頁面邊界與紙張，
/// 使用者換到續頁時畫面大小不變，列印時用的紙張也相同。
/// </summary>
public sealed class WorkingPaperWriterContinuationPageLayoutTests
{
    // 範本裡各工作表的顯示比例。「自動化工具」的兩張沒有設定，Excel 用 100%。
    private static readonly (string Sheet, uint? ZoomScale)[] FirstPages =
    [
        (CompletenessSheet, 90U),
        (VoucherBalanceSheet, 90U),
        (PreparerSummarySheet, 90U),
        (CompletenessDifferenceSheet, 90U),
        (HighRiskVoucherSheet, 90U),
        (HighRiskVoucherDetailSheet, 85U),
        (CalendarInfoSheet, null),
        (AccountMappingSheet, null)
    ];

    [Fact]
    public async Task ContinuationPages_UseTheFirstPageZoom()
    {
        using var host = new HandlerTestHost();
        using var document = await WorkingPaperWriterContinuationProtectionTests.WriteContinuationWorkingPaperAsync(host);

        foreach (var (baseName, zoomScale) in FirstPages)
        {
            var firstView = Assert.Single(WorksheetFor(document, baseName).SheetViews!.Elements<SheetView>());
            Assert.Equal(zoomScale, firstView.ZoomScale?.Value);

            var name = ExcelWorksheetConstraints.ContinuationSheetName(baseName, 2);
            var views = WorksheetFor(document, name).SheetViews;
            Assert.True(views is not null, $"{name} 應寫出檢視設定。");
            var view = Assert.Single(views.Elements<SheetView>());
            Assert.Equal(zoomScale, view.ZoomScale?.Value);
            Assert.Equal(firstView.ZoomScaleNormal?.Value, view.ZoomScaleNormal?.Value);
            Assert.Equal(firstView.ShowGridLines?.Value, view.ShowGridLines?.Value);

            // 選取位置與捲動位置是範本存檔時留下的狀態，續頁從左上角開始，也不和別的工作表一起被選取。
            Assert.Null(view.TabSelected);
            Assert.Null(view.TopLeftCell);
            Assert.False(view.HasChildren, $"{name} 的檢視設定不應帶選取位置或窗格。");

            // 檢視設定要寫在預設列高、欄寬與資料列前面，前面只能有工作表範圍，順序不對時 Excel 會要求修復。
            Assert.All(views.ElementsBefore(), element => Assert.IsType<SheetDimension>(element));
        }
    }

    [Fact]
    public async Task ContinuationPages_UseTheFirstPagePaperAndMargins()
    {
        using var host = new HandlerTestHost();
        using var document = await WorkingPaperWriterContinuationProtectionTests.WriteContinuationWorkingPaperAsync(host);

        foreach (var (baseName, _) in FirstPages)
        {
            var firstPage = WorksheetFor(document, baseName);
            var firstSetup = Assert.Single(firstPage.Elements<PageSetup>());
            var firstMargins = Assert.Single(firstPage.Elements<PageMargins>());
            Assert.Equal(9U, firstSetup.PaperSize?.Value);
            Assert.Equal(OrientationValues.Portrait, firstSetup.Orientation?.Value);

            var name = ExcelWorksheetConstraints.ContinuationSheetName(baseName, 2);
            var continuation = WorksheetFor(document, name);
            var setup = continuation.Elements<PageSetup>().SingleOrDefault();
            Assert.True(setup is not null, $"{name} 應寫出紙張設定。");
            Assert.Equal(9U, setup.PaperSize?.Value);
            Assert.Equal(OrientationValues.Portrait, setup.Orientation?.Value);
            // 印表機設定是第一頁那個工作表自己的檔案，續頁只寫紙張與方向，不引用它。
            Assert.Null(setup.Id);

            var margins = continuation.Elements<PageMargins>().SingleOrDefault();
            Assert.True(margins is not null, $"{name} 應寫出頁面邊界。");
            Assert.Equal(
                new[] { firstMargins.Left!.Value, firstMargins.Right!.Value, firstMargins.Top!.Value, firstMargins.Bottom!.Value, firstMargins.Header!.Value, firstMargins.Footer!.Value },
                new[] { margins.Left!.Value, margins.Right!.Value, margins.Top!.Value, margins.Bottom!.Value, margins.Header!.Value, margins.Footer!.Value });

            // 邊界與紙張依序寫在工作表的最後，順序不對時 Excel 會要求修復。
            Assert.Equal(
                new[] { "pageMargins", "pageSetup" },
                continuation.ChildElements.TakeLast(2).Select(element => element.LocalName));
        }
    }
}
