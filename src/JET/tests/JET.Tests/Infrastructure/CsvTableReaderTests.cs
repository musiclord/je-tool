using System.Text;
using JET.Application;
using JET.Domain;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Infrastructure;

/// <summary>
/// CsvTableReader 測試。
/// 測試資料是手寫的位元組，編碼與內容都能直接人工核對。
/// 測試組合涵蓋不同的編碼來源（有 BOM 的 UTF-8 與 UTF-16、無 BOM 的 UTF-8 與 Big5）與各種引號寫法（含分隔符、含換行與 "" 跳脫），
/// 失敗的案例包含無法解碼的位元組與空檔案。
/// </summary>
public sealed class CsvTableReaderTests
{
    private const string ChineseContent =
        "傳票號碼,總帳日期,金額,摘要\n" +
        "V001,2025-01-31,\"1,234.50\",期初轉入\n" +
        "V002,2025-02-28,99,\"含逗號, 與「引號」的\"\"摘要\"\"\"\n";

    [Fact]
    public async Task Utf8WithBom_ReadsNormalizedColumnsAndRows()
    {
        var path = TestCsvBuilder.WriteFile(ChineseContent, TestCsvBuilder.Utf8Bom);
        try
        {
            var (columns, rows) = await ReadAllAsync(path);

            Assert.Equal(["傳票號碼", "總帳日期", "金額", "摘要"], columns);
            Assert.Equal(2, rows.Count);

            // 列號從標頭算起，標頭是第 1 列，資料列從第 2 列開始
            Assert.Equal(2, rows[0].SourceRowNumber);
            Assert.Equal("V001", rows[0].Values["傳票號碼"]);
            // 依 RFC 4180，引號內的千分位逗號不會切開欄位
            Assert.Equal("1,234.50", rows[0].Values["金額"]);

            Assert.Equal(3, rows[1].SourceRowNumber);
            // 依 RFC 4180，引號內的逗號保留，"" 還原成一個 "
            Assert.Equal("含逗號, 與「引號」的\"摘要\"", rows[1].Values["摘要"]);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    [Theory]
    [InlineData(".csv")]
    [InlineData(".txt")]
    public async Task Utf8NoBom_DetectionChainPicksUtf8_ForBothExtensions(string extension)
    {
        var path = TestCsvBuilder.WriteFile(ChineseContent, TestCsvBuilder.Utf8NoBom, extension);
        try
        {
            var (columns, rows) = await ReadAllAsync(path);

            Assert.Equal(["傳票號碼", "總帳日期", "金額", "摘要"], columns);
            Assert.Equal("期初轉入", rows[0].Values["摘要"]);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task Big5NoBom_DetectionChainFallsBackToBig5()
    {
        // Big5 編碼的中文標頭一定通不過嚴格的 UTF-8 驗證，偵測會改用 Big5 解碼，欄名要逐字還原
        var path = TestCsvBuilder.WriteFile(ChineseContent, TestCsvBuilder.Big5);
        try
        {
            var (columns, rows) = await ReadAllAsync(path);

            Assert.Equal(["傳票號碼", "總帳日期", "金額", "摘要"], columns);
            Assert.Equal("期初轉入", rows[0].Values["摘要"]);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task Utf16WithBom_DetectedByBom()
    {
        var path = TestCsvBuilder.WriteFile(ChineseContent, Encoding.Unicode);
        try
        {
            var (columns, _) = await ReadAllAsync(path);

            Assert.Equal(["傳票號碼", "總帳日期", "金額", "摘要"], columns);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task QuotedNewline_StaysInOneLogicalRow()
    {
        var path = TestCsvBuilder.WriteFile("a,b\n1,\"x\ny\"\n2,z\n", TestCsvBuilder.Utf8NoBom);
        try
        {
            var (_, rows) = await ReadAllAsync(path);

            Assert.Equal(2, rows.Count);
            Assert.Equal("x\ny", rows[0].Values["b"]);
            Assert.Equal("z", rows[1].Values["b"]);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task DelimiterOverride_BeatsDetection()
    {
        // 自動偵測會選每列都剛好 1 個的逗號。指定分號後，欄名會變成含逗號的整段字串
        var path = TestCsvBuilder.WriteFile("a,b;c\n1,2;3\n", TestCsvBuilder.Utf8NoBom);
        try
        {
            var reader = new CsvTableReader();
            var columns = await reader.ReadColumnsAsync(
                new TabularSourceRequest(path, Delimiter: ';'), CancellationToken.None);

            Assert.Equal(["a,b", "c"], columns);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task EncodingOverrideUtf8_OnBig5Bytes_ThrowsFileReadError()
    {
        var path = TestCsvBuilder.WriteFile(ChineseContent, TestCsvBuilder.Big5);
        try
        {
            var reader = new CsvTableReader();

            var ex = await Assert.ThrowsAsync<JetActionException>(
                () => reader.ReadColumnsAsync(
                    new TabularSourceRequest(path, EncodingName: "utf-8"), CancellationToken.None));

            Assert.Equal(JetErrorCodes.FileReadError, ex.Code);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task UndecodableBytes_ThrowFileReadError()
    {
        // 0x81 0x30 在 UTF-8 是不合法的孤立 continuation 位元組，在 Big5 也是不合法的尾位元組，因為 0x30 不在 0x40–0x7E 或 0xA1–0xFE 之內
        var bytes = "a,b\n"u8.ToArray().Concat(new byte[] { 0x81, 0x30, 0x2C, 0x31 }).ToArray();
        var path = TestCsvBuilder.WriteBytes(bytes);
        try
        {
            var reader = new CsvTableReader();

            var ex = await Assert.ThrowsAsync<JetActionException>(async () =>
            {
                await foreach (var _ in reader.ReadRowsAsync(new TabularSourceRequest(path), CancellationToken.None))
                {
                }
            });

            Assert.Equal(JetErrorCodes.FileReadError, ex.Code);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task EmptyFile_ThrowsEmptyWorkbook()
    {
        var path = TestCsvBuilder.WriteFile("", TestCsvBuilder.Utf8NoBom);
        try
        {
            var reader = new CsvTableReader();

            var ex = await Assert.ThrowsAsync<JetActionException>(
                () => reader.ReadColumnsAsync(new TabularSourceRequest(path), CancellationToken.None));

            Assert.Equal(JetErrorCodes.EmptyWorkbook, ex.Code);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task HeaderOnlyFile_ReturnsColumnsAndZeroRows()
    {
        var path = TestCsvBuilder.WriteFile("傳票號碼,金額\n", TestCsvBuilder.Utf8NoBom);
        try
        {
            var (columns, rows) = await ReadAllAsync(path);

            Assert.Equal(["傳票號碼", "金額"], columns);
            Assert.Empty(rows);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task DuplicateAndBlankHeaders_NormalizedSameAsXlsx()
    {
        // 標頭正規化與 xlsx 共用 TabularHeaderNormalizer
        var path = TestCsvBuilder.WriteFile("金額,,金額\n1,2,3\n", TestCsvBuilder.Utf8NoBom);
        try
        {
            var (columns, rows) = await ReadAllAsync(path);

            Assert.Equal(["金額", "COL_2", "金額_2"], columns);
            Assert.Equal("3", rows[0].Values["金額_2"]);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    [Fact]
    public void Supports_CsvAndTxtOnly()
    {
        var reader = new CsvTableReader();

        Assert.True(reader.Supports(@"C:\data\JE.csv"));
        Assert.True(reader.Supports(@"C:\data\JE.TXT"));
        Assert.False(reader.Supports(@"C:\data\journal-source.xlsx"));
    }


    [Fact]
    public async Task InspectAsync_WhitespaceOnlyFile_ThrowsEmptyWorkbook()
    {
        var path = TestCsvBuilder.WriteFile("   \r\n\t", TestCsvBuilder.Utf8NoBom);
        try
        {
            var reader = new CsvTableReader();

            var ex = await Assert.ThrowsAsync<JetActionException>(
                () => reader.InspectAsync(path, CancellationToken.None));

            Assert.Equal(JetErrorCodes.EmptyWorkbook, ex.Code);
            Assert.Contains(Path.GetFileName(path), ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }


    [Fact]
    public async Task ReadRowsAsync_AllEmptyDataRows_SkipsRowsAndPreservesSourceRowNumber()
    {
        var path = TestCsvBuilder.WriteFile("a,b\n,\n  , \n1,2\n", TestCsvBuilder.Utf8NoBom);
        try
        {
            var reader = new CsvTableReader();
            var rows = new List<StagingRow>();

            await foreach (var row in reader.ReadRowsAsync(new TabularSourceRequest(path), CancellationToken.None))
            {
                rows.Add(row);
            }

            var singleRow = Assert.Single(rows);
            Assert.Equal(4, singleRow.SourceRowNumber);
            Assert.Equal("1", singleRow.Values["a"]);
            Assert.Equal("2", singleRow.Values["b"]);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task ReadRowsAsync_DecoderFallbackAfterSample_ThrowsFileReadError()
    {
        var validRows = string.Concat(Enumerable.Repeat("1,2\n", 9000));
        var prefix = Encoding.ASCII.GetBytes("a,b\n" + validRows);
        var bytes = prefix.Concat(new byte[] { 0xFF, 0x0A }).ToArray();
        var path = TestCsvBuilder.WriteBytes(bytes);
        try
        {
            var reader = new CsvTableReader();
            var request = new TabularSourceRequest(path, EncodingName: "utf-8");

            var ex = await Assert.ThrowsAsync<JetActionException>(async () =>
            {
                await foreach (var _ in reader.ReadRowsAsync(request, CancellationToken.None))
                {
                }
            });

            Assert.Equal(JetErrorCodes.FileReadError, ex.Code);
            Assert.Contains(Path.GetFileName(path), ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    // ---- 文字檔讀法 ----

    [Fact]
    public async Task UnquotedFieldWithEmbeddedQuote_IsLiteralAndFollowingRowsStayIntact()
    {
        // 沒有用引號包住的欄位裡出現一個雙引號（例如英吋符號）時，後面的列不能被併進同一列。
        // Excel 與 Python csv 這類常見的 CSV 讀法都把它當一般字元，所以資料列數不能減少。
        var path = TestCsvBuilder.WriteFile("doc,desc,amount\nV1,3/4\" pipe,10\nV2,plain,20\nV3,\"quoted, ok\",30\n", TestCsvBuilder.Utf8NoBom);
        try
        {
            var (_, rows) = await ReadAllAsync(path);

            Assert.Equal(3, rows.Count);
            Assert.Equal("3/4\" pipe", rows[0].Values["desc"]);
            Assert.Equal("plain", rows[1].Values["desc"]);
            Assert.Equal("quoted, ok", rows[2].Values["desc"]);
            Assert.Equal("30", rows[2].Values["amount"]);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task QuotedFieldFollowedByText_KeepsTrailingTextLikeExcel()
    {
        var path = TestCsvBuilder.WriteFile("a,b\n1,\"x\"y\n", TestCsvBuilder.Utf8NoBom);
        try
        {
            var (_, rows) = await ReadAllAsync(path);
            Assert.Equal("xy", Assert.Single(rows).Values["b"]);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task UnterminatedQuote_FailsAndNamesTheRow()
    {
        // 引號沒有成對時分不出欄位的邊界，讀取直接失敗並在訊息寫出第幾列，後面的列不會被默默併進來。
        var path = TestCsvBuilder.WriteFile("a,b\n1,ok\n2,\"open\n3,z\n", TestCsvBuilder.Utf8NoBom);
        try
        {
            var reader = new CsvTableReader();
            var ex = await Assert.ThrowsAsync<JetActionException>(async () =>
            {
                await foreach (var _ in reader.ReadRowsAsync(new TabularSourceRequest(path), CancellationToken.None))
                {
                }
            });

            Assert.Equal(JetErrorCodes.FileReadError, ex.Code);
            Assert.Contains("第 3 列", ex.Message, StringComparison.Ordinal);
            Assert.Contains("引號", ex.Message, StringComparison.Ordinal);
            Assert.Contains(Path.GetFileName(path), ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task LeadingBlankLines_AreSkippedBeforeHeader_AndRowNumbersCountThem()
    {
        // 開頭是空白行時，和 Excel 檔一樣先略過這些空白行再找標頭，列號仍照檔案實際的列數計算。
        var path = TestCsvBuilder.WriteFile("\n   \n傳票號碼,金額\nV1,10\n", TestCsvBuilder.Utf8NoBom);
        try
        {
            var (columns, rows) = await ReadAllAsync(path);

            Assert.Equal(["傳票號碼", "金額"], columns);
            var row = Assert.Single(rows);
            Assert.Equal(4, row.SourceRowNumber);
            Assert.Equal("V1", row.Values["傳票號碼"]);

            var inspection = await new CsvTableReader().InspectAsync(path, CancellationToken.None);
            Assert.Equal(["傳票號碼", "金額"], inspection.Columns);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    // GL 與 TB 的一般匯入都可以指定「欄名在第幾列」，文字檔也一樣。
    // 文字檔和 Excel 讀取器用同一套規則：先略過指定的列數（以記錄計算，空白列也算），再取第一個有內容的列當欄名，列號照檔案實際的列數。
    [Fact]
    public async Task HeaderRowSkip_SkipsTitleRows_ThenFirstContentRowIsHeader_AndRowNumbersCountThem()
    {
        var path = TestCsvBuilder.WriteFile("合成公司 總帳明細\n\n傳票號碼,金額\nV1,10\n,20\n", TestCsvBuilder.Utf8NoBom);
        try
        {
            var reader = new CsvTableReader();
            foreach (var skip in new[] { 1, 2 })
            {
                // 略過 1 列時第 2 列是空白列，會繼續往下找到第 3 列當欄名。略過 2 列時正好落在欄名列。
                var request = new TabularSourceRequest(path, LeadingRowsToSkip: skip);
                Assert.Equal(["傳票號碼", "金額"], await reader.ReadColumnsAsync(request, CancellationToken.None));

                var rows = new List<StagingRow>();
                await foreach (var row in reader.ReadRowsAsync(request, CancellationToken.None))
                {
                    rows.Add(row);
                }

                Assert.Equal([4, 5], rows.Select(row => row.SourceRowNumber).ToArray());
                Assert.Equal("V1", rows[0].Values["傳票號碼"]);
                Assert.False(rows[1].Values.ContainsKey("傳票號碼"));
                Assert.Equal("20", rows[1].Values["金額"]);
            }

            // 略過的列數超過檔尾時找不到欄名列，錯誤代碼和整份檔案空白時相同。
            var tooFar = await Assert.ThrowsAsync<JetActionException>(() =>
                reader.ReadColumnsAsync(new TabularSourceRequest(path, LeadingRowsToSkip: 5), CancellationToken.None));
            Assert.Equal(JetErrorCodes.EmptyWorkbook, tooFar.Code);
            // 訊息要指出從第幾列起沒有內容，不能只籠統地說檔案找不到標頭列。
            Assert.Equal($"檔案「{Path.GetFileName(path)}」從第 6 列起沒有內容，找不到欄名。請確認欄名所在的列。", tooFar.Message);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    // 有 BOM 的 UTF-8 與 UTF-16 檔，StreamReader 認出 BOM 後會改用 .NET 預設的編碼，
    // 壞掉的位元組會被默默換成替代字元匯入。所以讀取時改用嚴格編碼，遇到壞位元組時和沒有 BOM 的 UTF-8 一樣回報讀檔錯誤。
    public static TheoryData<string, byte[]> BomFilesWithBadBytes() => new()
    {
        { "utf-8 bom, 0xFF", [0xEF, 0xBB, 0xBF, .. "a,b\n1,"u8, 0xFF, .. ",2\n"u8] },
        { "utf-16 le bom, lone high surrogate", [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("a,b\n1,"), 0x00, 0xD8, .. Encoding.Unicode.GetBytes("x\n")] },
        { "utf-16 be bom, lone high surrogate", [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes("a,b\n1,"), 0xD8, 0x00, .. Encoding.BigEndianUnicode.GetBytes("x\n")] }
    };

    [Theory]
    [MemberData(nameof(BomFilesWithBadBytes))]
    public async Task BomFile_WithUndecodableBytes_ThrowsFileReadError(string label, byte[] bytes)
    {
        var path = TestCsvBuilder.WriteBytes(bytes);
        try
        {
            var reader = new CsvTableReader();

            var ex = await Assert.ThrowsAsync<JetActionException>(async () =>
            {
                await foreach (var _ in reader.ReadRowsAsync(new TabularSourceRequest(path), CancellationToken.None))
                {
                }
            });

            Assert.True(ex.Code == JetErrorCodes.FileReadError, label + ": " + ex.Code);
            // 訊息裡的編碼名稱要和匯入清單的選項一樣寫成 UTF-8、Big5、UTF-16，程式內部用的小寫代號不能出現在訊息裡。
            Assert.Contains("改選編碼（UTF-8、Big5 或 UTF-16）", ex.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("utf-", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task Utf16Override_OnBigEndianFile_ReadsByTheBom()
    {
        // 指定「utf-16」時，依 BOM 判斷是 big-endian 還是 little-endian。
        var path = TestCsvBuilder.WriteFile(ChineseContent, new UnicodeEncoding(bigEndian: true, byteOrderMark: true));
        try
        {
            var reader = new CsvTableReader();
            var request = new TabularSourceRequest(path, EncodingName: "utf-16");
            var columns = await reader.ReadColumnsAsync(request, CancellationToken.None);

            Assert.Equal(["傳票號碼", "總帳日期", "金額", "摘要"], columns);
            var rows = new List<StagingRow>();
            await foreach (var row in reader.ReadRowsAsync(request, CancellationToken.None))
            {
                rows.Add(row);
            }

            Assert.Equal(2, rows.Count);
            Assert.Equal("期初轉入", rows[0].Values["摘要"]);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task LeadingWhitespaceLine_TabFileStillSplitsIntoColumns()
    {
        // 第一行只有空白字元時，分隔符偵測不能把它當成標頭。
        // 否則偵測會退回預設的逗號，整個 Tab 檔讀成一欄，沒辦法配對欄位。
        var path = TestCsvBuilder.WriteFile("   \r\n傳票號碼\t金額\r\nV1\t10\r\n", TestCsvBuilder.Utf8NoBom);
        try
        {
            var (columns, rows) = await ReadAllAsync(path);

            Assert.Equal(["傳票號碼", "金額"], columns);
            var row = Assert.Single(rows);
            Assert.Equal("V1", row.Values["傳票號碼"]);
            Assert.Equal("10", row.Values["金額"]);

            var inspection = await new CsvTableReader().InspectAsync(path, CancellationToken.None);
            Assert.Equal(["傳票號碼", "金額"], inspection.Columns);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task ExtraCellsBeyondHeader_BecomePlaceholderColumns_LikeXlsx()
    {
        // 有資料的欄位一律保留，超出標頭範圍的資料放進自動命名為 COL_n 的欄位。某一列的欄位不夠時，缺少的欄位當成空白。
        var path = TestCsvBuilder.WriteFile("a,b\n1,2,3\n4\n", TestCsvBuilder.Utf8NoBom);
        try
        {
            var (_, rows) = await ReadAllAsync(path);

            Assert.Equal(2, rows.Count);
            Assert.Equal("3", rows[0].Values["COL_3"]);
            Assert.Equal("4", rows[1].Values["a"]);
            Assert.False(rows[1].Values.ContainsKey("b"));
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task InspectAsync_SingleColumn_ReportsPossibleReportLayout()
    {
        // 報表格式的文字檔（上方有公司名稱或標題列）讀成單一欄時要提示。
        var path = TestCsvBuilder.WriteFile("合成公司 總帳明細表\n2025/01/01 V001 1000\n2025/01/02 V002 2000\n", TestCsvBuilder.Utf8NoBom);
        try
        {
            var inspection = await new CsvTableReader().InspectAsync(path, CancellationToken.None);

            Assert.Single(inspection.Columns!);
            var notice = Assert.Single(inspection.Notices ?? []);
            Assert.Contains("報表", notice, StringComparison.Ordinal);
            Assert.Contains("Excel", notice, StringComparison.Ordinal);
            // 待匯入清單有「欄名在第幾列」這一格。標題列在欄名前面時，提醒除了提到 Excel，也要指出「欄名在第幾列」那一格。
            Assert.Contains("欄名在第幾列", notice, StringComparison.Ordinal);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task InspectAsync_MultipleColumns_HasNoNotice()
    {
        var path = TestCsvBuilder.WriteFile(ChineseContent, TestCsvBuilder.Utf8NoBom);
        try
        {
            var inspection = await new CsvTableReader().InspectAsync(path, CancellationToken.None);
            Assert.True(inspection.Notices is null || inspection.Notices.Count == 0);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task FileOpenedByAnotherProgram_MessageAsksToCloseIt_WithoutPath()
    {
        // 檔案被 Excel 開著時，訊息請使用者先關閉檔案，訊息裡也不能出現英文例外與完整路徑。
        var path = TestCsvBuilder.WriteFile(ChineseContent, TestCsvBuilder.Utf8NoBom);
        using var locked = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        try
        {
            var reader = new CsvTableReader();
            var ex = await Assert.ThrowsAsync<JetActionException>(
                () => reader.InspectAsync(path, CancellationToken.None));

            Assert.Equal(JetErrorCodes.FileReadError, ex.Code);
            Assert.Contains(Path.GetFileName(path), ex.Message, StringComparison.Ordinal);
            Assert.Contains("關閉", ex.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(Path.GetDirectoryName(path)!, ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("process", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            locked.Dispose();
            TestCsvBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task DecodeFailure_MessageIsPlainChinese_AndPointsToEncodingChoice()
    {
        // 解碼失敗的訊息要用一般中文寫，並指向畫面上的編碼選項。
        // 訊息裡不能有 .NET 的英文例外文字，也不能出現「匯入參數」這種畫面上沒有的用詞。
        var path = TestCsvBuilder.WriteFile(ChineseContent, TestCsvBuilder.Big5);
        try
        {
            var reader = new CsvTableReader();
            var ex = await Assert.ThrowsAsync<JetActionException>(
                () => reader.ReadColumnsAsync(new TabularSourceRequest(path, EncodingName: "utf-8"), CancellationToken.None));

            Assert.Equal(JetErrorCodes.FileReadError, ex.Code);
            // 訊息裡的編碼要寫成使用者常見的 UTF-8，程式內部用的小寫代號不能出現在訊息裡。這裡也確認訊息有寫出讀取時用的編碼。
            Assert.Contains("UTF-8", ex.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("utf-8", ex.Message, StringComparison.Ordinal);
            Assert.Contains("改選編碼", ex.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("Unable", ex.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("translate", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("匯入參數", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task QuoteInsideUnquotedField_DoesNotConfuseDelimiterDetection()
    {
        // 分隔符偵測也要用同一套引號規則，否則一個英吋符號會讓後面的列都被當成引號內。
        var text = "doc;desc;amount\nV1;3/4\" pipe;10\nV2;x;20\nV3;y;30\nV4;z;40\n";
        var path = TestCsvBuilder.WriteFile(text, TestCsvBuilder.Utf8NoBom);
        try
        {
            var inspection = await new CsvTableReader().InspectAsync(path, CancellationToken.None);
            Assert.Equal(";", inspection.Delimiter);
            var (_, rows) = await ReadAllAsync(path);
            Assert.Equal(4, rows.Count);
        }
        finally
        {
            TestCsvBuilder.Delete(path);
        }
    }

    private static async Task<(IReadOnlyList<string> Columns, List<StagingRow> Rows)> ReadAllAsync(string path)
    {
        var reader = new CsvTableReader();
        var request = new TabularSourceRequest(path);

        var columns = await reader.ReadColumnsAsync(request, CancellationToken.None);

        var rows = new List<StagingRow>();
        await foreach (var row in reader.ReadRowsAsync(request, CancellationToken.None))
        {
            rows.Add(row);
        }

        return (columns, rows);
    }
}
