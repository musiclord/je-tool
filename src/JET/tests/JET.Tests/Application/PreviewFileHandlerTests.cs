using System.Text.Json;
using JET.Application;
using JET.Domain;
using JET.Tests.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// import.previewFile 的契約測試。預覽不需要作用中案件，所以刻意不呼叫 project.create。
/// </summary>
public sealed class PreviewFileHandlerTests
{
    [Fact]
    public async Task PreviewFile_Xlsx_ReturnsHeaderAndBoundedSampleRows()
    {
        using var host = new HandlerTestHost();

        var path = TestWorkbookBuilder.WriteWorkbook(ws =>
        {
            ws.Name = "Q1";
            ws.Cell(1, 1).Value = "傳票號碼";
            ws.Cell(1, 2).Value = "金額";
            for (var r = 2; r <= 15; r++)
            {
                ws.Cell(r, 1).Value = "D" + r;
                ws.Cell(r, 2).Value = r * 100;
            }
        });

        try
        {
            var data = await host.DispatchAsync(
                "import.previewFile",
                JsonSerializer.Serialize(new { filePath = path, sheetName = "Q1", limit = 10 }));

            Assert.Equal("傳票號碼", data.GetProperty("columns")[0].GetString());
            Assert.Equal("金額", data.GetProperty("columns")[1].GetString());

            var rows = data.GetProperty("sampleRows").EnumerateArray().ToList();
            Assert.Equal(10, rows.Count); // limit 是 10，所以 14 列資料只回前 10 列
            Assert.Equal("D2", rows[0][0].GetString());
        }
        finally
        {
            TestWorkbookBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task PreviewFile_HeaderlessLookingFile_ExposesFirstRowAsHeader()
    {
        // 無標頭檔的第一列其實是資料，預覽會把它當成 columns，讓使用者一眼看出檔案沒有標頭列。
        using var host = new HandlerTestHost();
        var path = TestCsvBuilder.WriteFile("1001,現金,5000\n1002,銀行,8000\n", TestCsvBuilder.Utf8NoBom, ".csv");

        try
        {
            var data = await host.DispatchAsync(
                "import.previewFile", JsonSerializer.Serialize(new { filePath = path }));

            // 第一列被當成標頭
            Assert.Equal("1001", data.GetProperty("columns")[0].GetString());
            // 其餘列為 sampleRows
            var rows = data.GetProperty("sampleRows").EnumerateArray().ToList();
            Assert.Equal("1002", rows[0][0].GetString());
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task PreviewFile_SparseRow_FillsMissingCellsWithNull()
    {
        using var host = new HandlerTestHost();
        var path = TestCsvBuilder.WriteFile("代號,名稱,金額\nA,,100\n", TestCsvBuilder.Utf8NoBom, ".csv");

        try
        {
            var data = await host.DispatchAsync(
                "import.previewFile", JsonSerializer.Serialize(new { filePath = path }));

            var firstRow = data.GetProperty("sampleRows")[0];
            Assert.Equal("A", firstRow[0].GetString());
            Assert.Equal(JsonValueKind.Null, firstRow[1].ValueKind); // 空白儲存格會轉為 null
            Assert.Equal("100", firstRow[2].GetString());
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task PreviewFile_EmptyCsv_ThrowsEmptyWorkbook()
    {
        // 空白或沒有標頭列的 CSV，讀取鏈找不到標頭列，會回傳 empty_workbook。
        using var host = new HandlerTestHost();
        var path = TestCsvBuilder.WriteFile("   \n", TestCsvBuilder.Utf8NoBom, ".csv");

        try
        {
            var ex = await Assert.ThrowsAsync<JetActionException>(
                () => host.DispatchAsync("import.previewFile", JsonSerializer.Serialize(new { filePath = path })));

            Assert.Equal(JetErrorCodes.EmptyWorkbook, ex.Code);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task PreviewFile_MissingFile_ThrowsFileNotFound()
    {
        using var host = new HandlerTestHost();

        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync("import.previewFile", """{ "filePath": "C:\\nope.xlsx" }"""));

        Assert.Equal(JetErrorCodes.FileNotFound, ex.Code);
    }

    [Fact]
    public async Task PreviewFile_EncodingOnXlsx_ThrowsInvalidPayload()
    {
        using var host = new HandlerTestHost();
        var path = TestWorkbookBuilder.WriteWorkbook(ws => { ws.Cell(1, 1).Value = "A"; ws.Cell(2, 1).Value = "1"; });

        try
        {
            var ex = await Assert.ThrowsAsync<JetActionException>(
                () => host.DispatchAsync(
                    "import.previewFile",
                    JsonSerializer.Serialize(new { filePath = path, encoding = "big5" })));

            Assert.Equal(JetErrorCodes.InvalidPayload, ex.Code);
        }
        finally
        {
            TestWorkbookBuilder.Delete(path);
        }
    }

    // 「欄名在第幾列」適用 GL 與 TB 的一般匯入，Excel 與文字檔都適用。
    // 預覽帶 headerRow 時，從那一列起找第一個有內容的列當欄名，前面的標題列與空白列都不算資料。
    [Fact]
    public async Task PreviewFile_HeaderRow_UsesThatRowAsHeader_ForXlsxAndCsv()
    {
        using var host = new HandlerTestHost();
        var xlsxPath = TestWorkbookBuilder.WriteWorkbook(ws =>
        {
            ws.Cell(1, 1).Value = "合成公司 總帳明細";
            ws.Cell(3, 1).Value = "傳票號碼";
            ws.Cell(3, 2).Value = "金額";
            ws.Cell(4, 1).Value = "V1";
            ws.Cell(4, 2).Value = 10;
            ws.Cell(5, 1).Value = "V2";
            ws.Cell(5, 2).Value = 20;
        });
        var csvPath = TestCsvBuilder.WriteFile("合成公司 總帳明細\n\n傳票號碼,金額\nV1,10\n", TestCsvBuilder.Utf8NoBom);

        try
        {
            var xlsx = await host.DispatchAsync(
                "import.previewFile",
                JsonSerializer.Serialize(new { filePath = xlsxPath, sheetName = "Sheet1", headerRow = 3 }));
            Assert.Equal(["傳票號碼", "金額"], xlsx.GetProperty("columns").EnumerateArray().Select(c => c.GetString()).ToArray());
            var xlsxRows = xlsx.GetProperty("sampleRows").EnumerateArray().ToList();
            Assert.Equal(2, xlsxRows.Count);
            Assert.Equal("V1", xlsxRows[0][0].GetString());

            var csv = await host.DispatchAsync(
                "import.previewFile",
                JsonSerializer.Serialize(new { filePath = csvPath, headerRow = 3 }));
            Assert.Equal(["傳票號碼", "金額"], csv.GetProperty("columns").EnumerateArray().Select(c => c.GetString()).ToArray());
            Assert.Equal("V1", Assert.Single(csv.GetProperty("sampleRows").EnumerateArray())[0].GetString());

            // 不帶 headerRow 時，第一個有內容的列是欄名，所以標題列會被當成欄名。
            var plain = await host.DispatchAsync("import.previewFile", JsonSerializer.Serialize(new { filePath = csvPath }));
            Assert.Equal(["合成公司 總帳明細"], plain.GetProperty("columns").EnumerateArray().Select(c => c.GetString()).ToArray());
        }
        finally
        {
            TestWorkbookBuilder.Delete(xlsxPath);
            TestCsvBuilder.Delete(csvPath);
        }
    }

    // Access 的資料表沒有列的概念，所以不能指定欄名在第幾列。小於 1 的列號在畫面上正常操作時送不出來。這兩種情況都當成畫面送錯資料而拒絕。
    [Theory]
    [InlineData(".accdb", 2, "header_row_not_applicable")]
    [InlineData(".csv", 0, "header_row_invalid")]
    [InlineData(".xlsx", -1, "header_row_invalid")]
    public async Task PreviewFile_HeaderRowNotApplicableOrInvalid_ThrowsInvalidPayload(string extension, int headerRow, string check)
    {
        using var host = new HandlerTestHost();
        // 檢查在開檔之前，Access 讀取器也只看副檔名，所以空檔就夠了。
        var path = Path.Combine(Path.GetTempPath(), $"jet-header-row-{Guid.NewGuid():N}{extension}");
        await File.WriteAllBytesAsync(path, []);

        try
        {
            var ex = await Assert.ThrowsAsync<JetActionException>(
                () => host.DispatchAsync(
                    "import.previewFile",
                    JsonSerializer.Serialize(new { filePath = path, headerRow })));

            Assert.Equal(JetErrorCodes.InvalidPayload, ex.Code);
            Assert.Equal(check, JetPayloadRejection.CheckOf(ex));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
