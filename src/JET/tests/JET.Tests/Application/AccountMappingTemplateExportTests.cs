using System.Text.Json;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Validation;
using JET.AuditCore;
using JET.Domain;
using JET.Infrastructure;
using JET.Tests.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 科目配對範本產生（export.accountMappingTemplate）的測試，涵蓋四件事：
/// - 範本列出的科目是 GL 與 TB 的聯集：repo 讀回的清單要包含只在 GL、只在 TB 與兩邊都有的科目，並依科目編號升冪排列。只在 GL 的科目不帶 GL 的名稱，B 欄寫「Not in TB」。
/// - 下拉選單：writer 寫出的檔案讀回後，C4 的 DataValidation 是 list 型、開啟 inCellDropdown，清單裡有五個內建分類。A、B 欄已填，C 欄留空。
/// - 往返：產生範本、填好 C 欄後，再經 import.accountMapping.fromFile 匯入，account_mapping 要寫入正確的分類。
/// - handler 端到端：GL 與 TB 已確認配對時寫出範本檔，rowCount 要等於完整性測試逐科目比對的 CTE 列出的科目數。
///
/// 預期結果用帶參數的 SQL 重新計算（DemoProjectPipeline.QueryScalarAsync）、用 ClosedXML 讀回檔案，或直接寫死預期值來核對。
/// 科目數的重算沿用產品的 ValidationProcedures.CompletenessDiffCte，範本查詢也建立在同一份 CTE 上，
/// 所以這裡確認的是範本列數和完整性測試的科目數一致，不是另寫一套條件。小型資料另用寫死的 3 個科目核對。
/// 測試資料用 InlineWorkbookProject 建的自含小型資料，或 DemoProjectPipeline 的固定示範資料。
/// </summary>
public sealed class AccountMappingTemplateExportTests
{
    private const string CodeHeader = "GL_Number";
    private const string NameHeader = "GL_Name";
    private const string CategoryHeader = "Standardized Account Name*";

    private static string NewTempXlsxPath() =>
        Path.Combine(Path.GetTempPath(), $"jet-amtpl-{Guid.NewGuid():N}.xlsx");

    private static IAccountMappingExportRepository SqliteRepo(HandlerTestHost host) =>
        new LocalAccountMappingExportRepository(new SqliteProjectDatabase(new JetProjectFolder(host.ProjectsRoot)));

    /// <summary>包含只在 GL 的「5101」、只在 TB 的「2101」與共有「1101」的小型測試資料：GL 有 1101 與 5101，TB 有 1101 與 2101。</summary>
    private static Task<string> SetupGlUnionTbProjectAsync(
        HandlerTestHost host,
        string databaseProvider = "sqlite") =>
        InlineWorkbookProject.SetupAsync(
            host,
            builder => builder
                .WithColumns("傳票號碼", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標")
                // 共有科目 1101：GL 的名稱刻意和 TB 不同，範本取 TB 的名稱。
                .AddRow("JV-001", "2025-03-05", "1101", "現金_GL", "借方", "300.00", 1)
                // 只在 GL 的科目 5101：範本不帶 GL 的名稱，B 欄寫「Not in TB」。
                .AddRow("JV-001", "2025-03-05", "5101", "薪資費用", "貸方", "300.00", 0),
            databaseProvider: databaseProvider,
            configureTb: tb => tb
                .AddRow("1101", "現金", 300)      // 共有
                .AddRow("2101", "應付帳款", 500)); // TB-only

    // ================= 範本列出的科目是 GL 與 TB 的聯集 =================

    [Fact]
    public async Task FetchTemplateRowsAsync_ReturnsGlUnionTb_AscendingByCode_WithTbNamesOnly()
    {
        using var host = new HandlerTestHost();
        var projectId = await SetupGlUnionTbProjectAsync(host);

        var rows = await SqliteRepo(host).FetchTemplateRowsAsync(
            projectId, "2025-01-01", "2025-12-31", CancellationToken.None);

        // 三個科目都列出（只在 GL 的 5101、只在 TB 的 2101、兩邊都有的 1101），依 account_number 升冪排列。
        Assert.Equal(new[] { "1101", "2101", "5101" }, rows.Select(r => r.AccountNumber).ToArray());

        // 只在 GL 的 5101 不帶 GL 的名稱「薪資費用」，B 欄寫「Not in TB」。
        var glOnly = rows.Single(r => r.AccountNumber == "5101");
        Assert.Null(glOnly.AccountName);
        Assert.Equal("Not in TB", glOnly.TemplateName);

        // 共有 1101 取 TB 的名稱「現金」，不取 GL 的「現金_GL」。
        Assert.Equal("現金", rows.Single(r => r.AccountNumber == "1101").AccountName);

        // 用完整性測試的 CTE 重算：diff 的列數是 3，等於 GL 與 TB 合起來不重複的 account_number 個數。
        var diffCount = await DemoProjectPipeline.QueryScalarAsync(
            host, projectId, ValidationProcedures.CompletenessDiffCte(SqliteDialect.Instance) + "\nSELECT COUNT(*) FROM diff;",
            ("@periodStart", "2025-01-01"), ("@periodEnd", "2025-12-31"));
        Assert.Equal(3, diffCount);
        Assert.Equal(diffCount, rows.Count);
    }

    // ================= writer：下拉選單、A 與 B 欄已填、C 欄留空與三個標頭 =================

    [Fact]
    public async Task Writer_WritesThreeHeaders_FillsAB_LeavesCEmpty_WithFiveCategoryDropdown()
    {
        var rows = new List<AccountMappingTemplateRow>
        {
            new("1101", "現金"),
            new("5101", "薪資費用"),
            new("9999", null), // 沒有科目名稱時，B 欄寫「Not in TB」
        };

        using var stream = new MemoryStream();
        await new AccountMappingTemplateWriter().WriteAsync(stream, rows, CancellationToken.None);

        stream.Position = 0;
        using var workbook = new XLWorkbook(stream);
        var ws = workbook.Worksheet("AccountMapping");

        Assert.Equal("Account Mapping Table", ws.Cell("B1").GetString());
        Assert.Equal(
            "請在 C 欄選擇標準科目分類；要新增分類，請在 List 工作表的清單最後加上名稱，原有的名稱不要更改；A、B 欄由系統產生，不應修改。",
            ws.Cell("A2").GetString());

        // 三個標頭沿用內嵌的舊版範本，每一個都仍能被 AccountMappingColumnResolver 用關鍵字對到。
        Assert.Equal(CodeHeader, ws.Cell("A3").GetString());
        Assert.Equal(NameHeader, ws.Cell("B3").GetString());
        Assert.Equal(CategoryHeader, ws.Cell("C3").GetString());

        // A、B 欄已填，C 欄留空給使用者填寫。
        Assert.Equal("1101", ws.Cell("A4").GetString());
        Assert.Equal("現金", ws.Cell("B4").GetString());
        Assert.True(ws.Cell("C4").IsEmpty());
        Assert.Equal("9999", ws.Cell("A6").GetString());
        Assert.Equal("Not in TB", ws.Cell("B6").GetString());
        Assert.True(ws.Cell("C6").IsEmpty());

        // C4 的 DataValidation 是 list 型並開啟 inCellDropdown。List!A1 保留範本原有的標題，
        // 清單來源是 A 欄第 2 列以下整欄，五個內建分類在 A2:A6，使用者加在清單最後的名稱也選得到。
        var dv = ws.DataValidations.GetAllInRange(ws.Cell("C4").AsRange().RangeAddress).Single();
        Assert.Equal(XLAllowedValues.List, dv.AllowedValues);
        Assert.True(dv.InCellDropdown);
        Assert.Equal("List!$A$2:$A$1048576", dv.Value);
        var list = workbook.Worksheet("List");
        Assert.Equal("Accounts", list.Cell("A1").GetString());
        Assert.Equal(
            new[] { "Revenue", "Receivables", "Cash", "Receipt in advance", "Others" },
            list.Column(1).Cells(2, 6).Select(cell => cell.GetString()));
        Assert.True(list.Cell("A7").IsEmpty());
        Assert.True(list.Cell("A8").IsEmpty());

        // 下拉選單套用到整個 C4:C{n}，所以最後一列 C6 也有，資料列以下的 C7 沒有。
        Assert.Single(ws.DataValidations.GetAllInRange(ws.Cell("C6").AsRange().RangeAddress));
        Assert.Empty(ws.DataValidations.GetAllInRange(ws.Cell("C7").AsRange().RangeAddress));
        using (var package = SpreadsheetDocument.Open(new MemoryStream(stream.ToArray()), false))
        {
            var workbookPart = Assert.IsType<WorkbookPart>(package.WorkbookPart);
            var sheets = Assert.IsType<Sheets>(workbookPart.RequiredWorkbook().Sheets);
            var listSheet = sheets.Elements<Sheet>()
                .Single(item => item.Name?.Value == "List");
            var listPart = Assert.IsType<WorksheetPart>(
                workbookPart.GetPartById(listSheet.Id!.Value!));
            var pageSetup = Assert.Single(listPart.RequiredWorksheet().Elements<PageSetup>());
            Assert.False(string.IsNullOrWhiteSpace(pageSetup.Id?.Value));
            Assert.Contains(
                "printerSettings",
                listPart.GetPartById(pageSetup.Id!.Value!).Uri.OriginalString,
                StringComparison.OrdinalIgnoreCase);
        }
        Assert.True(ws.Protection.IsProtected);
        Assert.True(ws.Cell("A4").Style.Protection.Locked);
        Assert.False(ws.Cell("C4").Style.Protection.Locked);
        Assert.True(ws.Cell("A6").Style.Protection.Locked);
        Assert.False(ws.Cell("C6").Style.Protection.Locked);
        Assert.True(ws.Cell("C7").Style.Protection.Locked);
    }

    [Fact]
    public async Task Writer_ProjectCategory_RoundTripsCustomLabelsIntoDynamicDropdown()
    {
        AccountCategory[] categories =
        [
            .. AccountCategoryBuiltIns.All,
            new AccountCategory(
                "custom.0123456789abcdef0123456789abcdef",
                "Contract assets",
                5,
                AccountCategoryBuiltIns.ReceivablesRole,
                false)
        ];
        using var stream = new MemoryStream();
        var writer = Assert.IsAssignableFrom<IAccountMappingCategoryTemplateWriter>(
            new AccountMappingTemplateWriter());

        await writer.WriteAsync(
            stream,
            [new AccountMappingTemplateRow("1101", "現金")],
            categories,
            CancellationToken.None);

        stream.Position = 0;
        using var workbook = new XLWorkbook(stream);
        Assert.Equal(
            categories.Select(item => item.Label),
            workbook.Worksheet("List").Column(1).Cells(2, 7).Select(cell => cell.GetString()));
        var validation = workbook.Worksheet("AccountMapping").DataValidations
            .GetAllInRange(workbook.Worksheet("AccountMapping").Cell("C4").AsRange().RangeAddress)
            .Single();
        Assert.Equal("List!$A$2:$A$1048576", validation.Value);
    }

    // 內建分類的名稱不能改，所以 List 工作表鎖住內建分類那幾格；自訂分類、清單最後的空白格與其他欄照樣可以填。
    // 保護不設密碼。
    [Fact]
    public async Task Writer_ListSheet_LocksOnlyBuiltInCategoryNames_WithoutPassword()
    {
        AccountCategory[] categories =
        [
            .. AccountCategoryBuiltIns.All,
            new AccountCategory(
                "custom.0123456789abcdef0123456789abcdef",
                "Contract assets",
                5,
                AccountCategoryBuiltIns.OthersRole,
                false)
        ];
        using var stream = new MemoryStream();
        await ((IAccountMappingCategoryTemplateWriter)new AccountMappingTemplateWriter()).WriteAsync(
            stream,
            [new AccountMappingTemplateRow("1101", "現金")],
            categories,
            CancellationToken.None);

        stream.Position = 0;
        using (var workbook = new XLWorkbook(stream))
        {
            var list = workbook.Worksheet("List");
            Assert.True(list.Protection.IsProtected);
            foreach (var row in Enumerable.Range(2, 5))
            {
                Assert.True(list.Cell(row, 1).Style.Protection.Locked, $"A{row} holds a built-in name");
            }
            Assert.False(list.Cell("A7").Style.Protection.Locked, "custom category stays editable");
            Assert.False(list.Cell("A8").Style.Protection.Locked, "the row after the list stays editable");
            Assert.False(list.Cell("A200").Style.Protection.Locked, "rows further down stay editable");
            Assert.False(list.Cell("B2").Style.Protection.Locked, "other columns stay editable");
        }

        using var package = SpreadsheetDocument.Open(new MemoryStream(stream.ToArray()), false);
        var workbookPart = Assert.IsType<WorkbookPart>(package.WorkbookPart);
        var listSheet = workbookPart.RequiredWorkbook().Sheets!.Elements<Sheet>()
            .Single(item => item.Name?.Value == "List");
        var listPart = Assert.IsType<WorksheetPart>(workbookPart.GetPartById(listSheet.Id!.Value!));
        var protection = Assert.Single(listPart.RequiredWorksheet().Elements<SheetProtection>());
        Assert.Null(protection.Password);
        Assert.Null(protection.HashValue);
    }

    [Fact]
    public async Task ProjectCategory_TemplateImportRoundTrip_PersistsCustomIdAndBlankAsOthers()
    {
        using var host = new HandlerTestHost();
        var projectId = await SetupGlUnionTbProjectAsync(host);
        var savePayload = JsonSerializer.Serialize(new
        {
            revision = 1,
            categories = AccountCategoryBuiltIns.All.Select(item => new
            {
                categoryId = (string?)item.CategoryId,
                label = item.Label,
                ordinal = item.Ordinal,
                semanticRole = item.SemanticRole
            }).Append(new
            {
                categoryId = (string?)null,
                label = "Contract assets",
                ordinal = 5,
                semanticRole = AccountCategoryBuiltIns.ReceivablesRole
            })
        });
        var saved = await host.DispatchAsync("accountCategory.save", savePayload);
        var custom = saved.GetProperty("categories").EnumerateArray()
            .Single(item => !item.GetProperty("isBuiltIn").GetBoolean());
        var customId = custom.GetProperty("categoryId").GetString()!;
        var categories = saved.GetProperty("categories").EnumerateArray()
            .Select(item => new AccountCategory(
                item.GetProperty("categoryId").GetString()!,
                item.GetProperty("label").GetString()!,
                item.GetProperty("ordinal").GetInt32(),
                item.GetProperty("semanticRole").GetString()!,
                item.GetProperty("isBuiltIn").GetBoolean()))
            .ToArray();
        var rows = await SqliteRepo(host).FetchTemplateRowsAsync(
            projectId, "2025-01-01", "2025-12-31", CancellationToken.None);
        var path = NewTempXlsxPath();
        try
        {
            await using (var output = File.Create(path))
            {
                await ((IAccountMappingCategoryTemplateWriter)new AccountMappingTemplateWriter())
                    .WriteAsync(output, rows, categories, CancellationToken.None);
            }
            using (var workbook = new XLWorkbook(path))
            {
                var sheet = workbook.Worksheet("AccountMapping");
                sheet.Cell("C4").Value = "Contract assets";
                sheet.Cell("C5").Value = string.Empty;
                sheet.Cell("C6").Value = AccountMappingCategories.Revenue;
                workbook.Save();
            }

            await host.DispatchAsync(
                "import.accountMapping.fromFile",
                JsonSerializer.Serialize(new { filePath = path, fileName = "category-roundtrip.xlsx" }));

            Assert.Equal(
                1,
                await DemoProjectPipeline.QueryScalarAsync(
                    host,
                    projectId,
                    "SELECT COUNT(*) FROM account_mapping WHERE category_id = @categoryId;",
                    ("@categoryId", customId)));
            Assert.Equal(
                1,
                await DemoProjectPipeline.QueryScalarAsync(
                    host,
                    projectId,
                    "SELECT COUNT(*) FROM account_mapping WHERE category_id = @categoryId;",
                    ("@categoryId", AccountCategoryBuiltIns.OthersId)));
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    // 使用者照舊版範本的做法，在 List 工作表的清單最後加上分類名稱，再回 C 欄選用。匯入後那個名稱會成為案件的自訂分類。
    [Fact]
    public async Task Template_CategoryAddedOnListSheet_IsCoveredByDropdownAndCreatedOnImport()
    {
        using var host = new HandlerTestHost();
        var projectId = await SetupGlUnionTbProjectAsync(host);
        var rows = await SqliteRepo(host).FetchTemplateRowsAsync(
            projectId, "2025-01-01", "2025-12-31", CancellationToken.None);
        var path = NewTempXlsxPath();
        try
        {
            await using (var output = File.Create(path))
            {
                await new AccountMappingTemplateWriter().WriteAsync(output, rows, CancellationToken.None);
            }
            using (var workbook = new XLWorkbook(path))
            {
                var sheet = workbook.Worksheet("AccountMapping");
                // 下拉清單的來源是 List 工作表 A 欄第 2 列以下整欄，清單最後加上的名稱才選得到。
                var dropdown = sheet.DataValidations.GetAllInRange(sheet.Cell("C4").AsRange().RangeAddress).Single();
                Assert.Equal("List!$A$2:$A$1048576", dropdown.Value);
                // List 工作表只鎖內建分類的名稱，清單最後的空白格照樣可以填。
                Assert.False(workbook.Worksheet("List").Cell("A7").Style.Protection.Locked);
                Assert.Equal(
                    "請在 C 欄選擇標準科目分類；要新增分類，請在 List 工作表的清單最後加上名稱，原有的名稱不要更改；A、B 欄由系統產生，不應修改。",
                    sheet.Cell("A2").GetString());

                workbook.Worksheet("List").Cell("A7").Value = "存貨";
                sheet.Cell("C4").Value = "存貨";
                sheet.Cell("C5").Value = AccountMappingCategories.Cash;
                workbook.Save();
            }

            var imported = await host.DispatchAsync(
                "import.accountMapping.fromFile",
                JsonSerializer.Serialize(new { filePath = path, fileName = "list-sheet-category.xlsx", sheetName = "AccountMapping" }));

            var added = imported.GetProperty("accountCategory").GetProperty("categories").EnumerateArray()
                .Single(item => item.GetProperty("label").GetString() == "存貨");
            Assert.False(added.GetProperty("isBuiltIn").GetBoolean());
            Assert.Equal(
                1,
                await DemoProjectPipeline.QueryScalarAsync(
                    host,
                    projectId,
                    "SELECT COUNT(*) FROM account_mapping WHERE category_id = @categoryId;",
                    ("@categoryId", added.GetProperty("categoryId").GetString()!)));
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public async Task Writer_AutoFitsFromLateRowsWithoutShrinkingTemplateAndKeepsCellsUnwrapped()
    {
        const int rowCount = 17;
        var longCode = new string('9', 40);
        var longName = new string('科', 40);
        var rows = Enumerable.Range(0, rowCount)
            .Select(index => new AccountMappingTemplateRow(
                index == rowCount - 1 ? longCode : $"A-{index + 1}",
                index == rowCount - 1 ? longName : $"科目-{index + 1}"))
            .ToArray();
        using var stream = new MemoryStream();

        await new AccountMappingTemplateWriter().WriteAsync(
            stream,
            rows,
            CancellationToken.None);

        stream.Position = 0;
        using var workbook = new XLWorkbook(stream);
        var sheet = workbook.Worksheet("AccountMapping");

        Assert.InRange(sheet.Column(1).Width, 46.5, 255);
        Assert.InRange(sheet.Column(2).Width, 92.5, 255);
        Assert.True(sheet.Column(3).Width >= 72.5D);
        foreach (var cell in new[]
                 {
                     sheet.Cell("A3"),
                     sheet.Cell("B3"),
                     sheet.Cell("C3"),
                     sheet.Cell("A4"),
                     sheet.Cell("B20"),
                     sheet.Cell("C20")
                 })
        {
            Assert.False(cell.Style.Alignment.WrapText);
            Assert.Equal(0, cell.Style.Alignment.Indent);
            Assert.False(cell.Style.Alignment.ShrinkToFit);
        }

        using var document = SpreadsheetDocument.Open(
            new MemoryStream(stream.ToArray(), writable: false),
            false);
        var workbookPart = Assert.IsType<WorkbookPart>(document.WorkbookPart);
        var mappingSheet = workbookPart.RequiredWorkbook().Sheets!.Elements<Sheet>()
            .Single(item => item.Name?.Value == "AccountMapping");
        var worksheet = Assert.IsType<WorksheetPart>(
            workbookPart.GetPartById(mappingSheet.Id!.Value!)).RequiredWorksheet();
        var columns = worksheet.GetFirstChild<Columns>();
        var missingAutoFitColumns = Enumerable.Range(1, 3)
            .Where(index =>
            {
                var column = columns?.Elements<Column>().SingleOrDefault(item =>
                    item.Min?.Value <= (uint)index
                    && item.Max?.Value >= (uint)index);
                return column is null
                    || column.Width is null
                    || column.BestFit?.Value != true
                    || column.CustomWidth?.Value != true;
            })
            .ToArray();
        Assert.True(
            missingAutoFitColumns.Length == 0,
            "AccountMapping consistency diff: AccountMapping!columns A-C "
            + "must retain width and carry BestFit/CustomWidth; missing columns "
            + string.Join(",", missingAutoFitColumns));
    }

    [Fact]
    public async Task Writer_WritesProvenLegacyLayoutAtRowsThreeAndFour()
    {
        using var stream = new MemoryStream();
        await new AccountMappingTemplateWriter().WriteAsync(
            stream,
            [new AccountMappingTemplateRow("1101", "現金")],
            CancellationToken.None);

        stream.Position = 0;
        using var document = SpreadsheetDocument.Open(stream, false);
        var workbookPart = Assert.IsType<WorkbookPart>(document.WorkbookPart);
        var sheet = workbookPart.RequiredWorkbook().Sheets!.Elements<Sheet>()
            .Single(item => item.Name?.Value == "AccountMapping");
        var worksheet = Assert.IsType<WorksheetPart>(workbookPart.GetPartById(sheet.Id!.Value!)).RequiredWorksheet();

        Assert.Equal(
            new[] { "B1:C1", "A2:C2" },
            worksheet.Descendants<MergeCell>().Select(item => item.Reference!.Value).ToArray());
        var rows = worksheet.GetFirstChild<SheetData>()!.Elements<Row>().ToDictionary(row => row.RowIndex!.Value);
        Assert.Equal(52.7, rows[1].Height?.Value);
        Assert.Equal(45.6, rows[2].Height?.Value);
        Assert.Equal(18, rows[3].Height?.Value);
        Assert.Equal(13.5, rows[4].Height?.Value);
        var columns = worksheet.GetFirstChild<Columns>()!.Elements<Column>().ToArray();
        Assert.Equal(21.85546875, columns.Single(column => column.Min?.Value == 1).Width!.Value, 6);
        Assert.Equal(36.85546875, columns.Single(column => column.Min?.Value == 2).Width!.Value, 6);
        Assert.Equal(74.28515625, columns.Single(column => column.Min?.Value == 3).Width!.Value, 6);
        Assert.Null(worksheet.Descendants<SheetView>().Single().ZoomScale);
        Assert.Equal(OrientationValues.Portrait, worksheet.GetFirstChild<PageSetup>()?.Orientation?.Value);
        Assert.NotNull(worksheet.GetFirstChild<PageMargins>());
        Assert.Empty(new OpenXmlValidator().Validate(document));
    }

    [Fact]
    public async Task Writer_TooManyRows_RejectsBeforeCreatingPartialWorkbook()
    {
        Assert.Equal(1_048_573, AccountMappingTemplateWriter.MaxDataRowsPerWorkbook);
        using var stream = new MemoryStream();
        var exception = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            new AccountMappingTemplateWriter().WriteAsync(
                stream,
                new OversizedAccountMappingRows(),
                CancellationToken.None));

        Assert.Contains(AccountMappingTemplateWriter.MaxDataRowsPerWorkbook.ToString("N0"), exception.Message);
        Assert.Equal(0, stream.Length);
    }

    [Fact]
    public async Task Writer_ExactMaximumRowCount_EntersWritePathInsteadOfRejecting()
    {
        using var cancellation = new CancellationTokenSource();
        using var stream = new MemoryStream();
        var rows = new MaximumRowsCancelingOnFirstAccess(cancellation);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new AccountMappingTemplateWriter().WriteAsync(
                stream,
                rows,
                cancellation.Token));

        Assert.True(rows.FirstRowRead, "合法最大列數不應在讀資料列之前被擋下；讀到資料列時才由測試 token 取消。");
    }

    // ================= 往返測試：產生範本、填寫 C 欄、匯入並寫入 account_mapping =================

    [Fact]
    public async Task RoundTrip_FilledTemplate_ImportsBackIntoAccountMapping()
    {
        using var host = new HandlerTestHost();
        var projectId = await SetupGlUnionTbProjectAsync(host);

        // 範本要產生在目前案件的資料夾裡。
        string? templatePath = null;
        var filledPath = NewTempXlsxPath();
        try
        {
            var validate = await host.DispatchAsync("validate.run");
            var resultId = validate.GetProperty("resultRef").GetProperty("resultId").GetString();
            var export = await host.DispatchAsync("export.accountMappingTemplate",
                JsonSerializer.Serialize(new { resultId }));
            Assert.True(export.GetProperty("ok").GetBoolean());
            Assert.Equal(3, export.GetProperty("rowCount").GetInt32());
            templatePath = export.GetProperty("filePath").GetString()!;
            Assert.Equal(
                Path.Combine(host.ProjectsRoot, projectId),
                Path.GetDirectoryName(templatePath),
                StringComparer.OrdinalIgnoreCase);

            // 使用者填寫 C 欄（1101 填 Cash、2101 填 Receivables、5101 填 Revenue），另存檔案後再匯入。
            var fill = new Dictionary<string, string>
            {
                ["1101"] = AccountMappingCategories.Cash,
                ["2101"] = AccountMappingCategories.Receivables,
                ["5101"] = AccountMappingCategories.Revenue,
            };
            using (var wb = new XLWorkbook(templatePath))
            {
                var ws = wb.Worksheet("AccountMapping");
                var last = ws.LastRowUsed()!.RowNumber();
                for (var row = 4; row <= last; row++)
                {
                    ws.Cell(row, 3).Value = fill[ws.Cell(row, 1).GetString()];
                }

                wb.SaveAs(filledPath);
            }

            // 直接匯入填好的檔案。三欄標頭能被 resolver 讀回，就表示範本可以原樣匯回。
            var import = await host.DispatchAsync("import.accountMapping.fromFile",
                JsonSerializer.Serialize(new { filePath = filledPath, fileName = "filled.xlsx" }));
            Assert.Equal(3, import.GetProperty("rowCount").GetInt32());

            // 獨立讀回資料庫的 account_mapping，確認每個科目寫入的分類都和檔案裡填的一致。
            var landed = await DemoProjectPipeline.QueryStringListAsync(
                host, projectId,
                "SELECT account_number || '=' || standardized_category FROM account_mapping ORDER BY account_number;");
            Assert.Equal(
                new[] { "1101=Cash", "2101=Receivables", "5101=Revenue" },
                landed.ToArray());
        }
        finally
        {
            if (templatePath is not null && File.Exists(templatePath)) { File.Delete(templatePath); }
            if (File.Exists(filledPath)) { File.Delete(filledPath); }
        }
    }

    [Theory]
    [InlineData("sqlite")]
    public async Task RoundTrip_UnchangedTemplate_ImportsWithoutInventingMappings(string databaseProvider)
    {
        using var host = new HandlerTestHost();
        var projectId = await SetupGlUnionTbProjectAsync(host, databaseProvider);
        var validate = await host.DispatchAsync("validate.run");
        var resultId = validate.GetProperty("resultRef").GetProperty("resultId").GetString();
        var export = await host.DispatchAsync(
            "export.accountMappingTemplate",
            JsonSerializer.Serialize(new { resultId }));
        var templatePath = export.GetProperty("filePath").GetString()!;
        var fileName = Path.GetFileName(templatePath);

        Assert.Equal(".xlsx", Path.GetExtension(fileName));

        var import = await host.DispatchAsync(
            "import.accountMapping.fromFile",
            JsonSerializer.Serialize(new { filePath = templatePath, fileName }));

        Assert.Equal(3, import.GetProperty("rowCount").GetInt32());
        var preview = await host.DispatchAsync(
            "query.dataPreview",
            JsonSerializer.Serialize(new { dataset = "accountMapping" }));
        Assert.Equal(3, preview.GetProperty("totalCount").GetInt64());
        Assert.Equal(
            new[] { "accountNumber", "accountName", "standardizedCategory" },
            preview.GetProperty("columns").EnumerateArray().Select(column => column.GetString()).ToArray());
        var firstPreviewRow = preview.GetProperty("rows")[0];
        Assert.Equal("1101", firstPreviewRow[0].GetString());
        Assert.Equal("現金", firstPreviewRow[1].GetString());
        Assert.Equal("Others", firstPreviewRow[2].GetString());

        var loaded = await host.DispatchAsync(
            "project.load",
            JsonSerializer.Serialize(new { projectId }));
        Assert.Equal(
            3,
            loaded.GetProperty("importState").GetProperty("accountMapping").GetProperty("rowCount").GetInt32());

    }

    /// <summary>
    /// 範本與差異清單、科目清單用的是同一份可配對的科目。總帳裡空白的科目編號由第四步資料缺漏輔助檢視的「空白科目編號」列出，
    /// 不能變成範本的一列，否則使用者填完再匯入時，整份會因為「科目編號空白」被拒收。
    /// </summary>
    [Theory]
    [InlineData("sqlite")]
    public async Task Template_ExcludesBlankGlAccountNumbers_AndFilledTemplateImportsBack(string databaseProvider)
    {
        using var host = new HandlerTestHost();
        await AssertTemplateExcludesBlankGlAccountNumbersAsync(host, databaseProvider, () =>
            new LocalAccountMappingExportRepository(new SqliteProjectDatabase(new JetProjectFolder(host.ProjectsRoot))));
    }

    private static async Task AssertTemplateExcludesBlankGlAccountNumbersAsync(
        HandlerTestHost host,
        string databaseProvider,
        Func<IAccountMappingExportRepository> createRepository)
    {
        var projectId = await InlineWorkbookProject.SetupAsync(
            host,
            builder => builder
                .WithColumns("傳票號碼", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標")
                .AddRow("JV-001", "2025-03-05", "", "空白科目", "借方", "300.00", 1)
                .AddRow("JV-001", "2025-03-05", "  ", "空白科目二", "借方", "200.00", 1)
                .AddRow("JV-001", "2025-03-05", "5101", "薪資費用", "貸方", "500.00", 0),
            databaseProvider: databaseProvider,
            configureTb: tb => tb.AddRow("1101", "現金", 300));
        // 範本只用 TB 的名稱。GL 有、TB 沒有的科目，查詢結果不帶 GL 的名稱「薪資費用」，另外標出它不在 TB。
        var expected = new (string Code, string Name)[] { ("1101", "現金"), ("5101", "") };

        // 範本裡 GL 有、TB 沒有的科目照舊版寫「Not in TB」。
        var expectedTemplate = new (string Code, string Name)[] { ("1101", "現金"), ("5101", "Not in TB") };

        var rows = await createRepository()
            .FetchTemplateRowsAsync(projectId, "2025-01-01", "2025-12-31", CancellationToken.None);
        Assert.Equal(new[] { "1101", "5101" }, rows.Select(r => r.AccountNumber).ToArray());
        Assert.Equal(expected, rows.Select(r => (r.AccountNumber, r.AccountName ?? string.Empty)));
        Assert.Equal(new[] { false, true }, rows.Select(r => r.NotInTb).ToArray());

        var population = await host.DispatchAsync("query.accountMappingDifferencePage", """{"kind":"unmapped"}""");
        Assert.Equal(
            population.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("accountNumber").GetString()).ToArray(),
            rows.Select(r => r.AccountNumber).ToArray());

        string? templatePath = null;
        var filledPath = NewTempXlsxPath();
        try
        {
            var validate = await host.DispatchAsync("validate.run");
            var resultId = validate.GetProperty("resultRef").GetProperty("resultId").GetString();
            var export = await host.DispatchAsync("export.accountMappingTemplate", JsonSerializer.Serialize(new { resultId }));
            Assert.Equal(2, export.GetProperty("rowCount").GetInt32());
            templatePath = export.GetProperty("filePath").GetString()!;
            Assert.Equal(expectedTemplate, ReadTemplateRows(templatePath));
            using (var wb = new XLWorkbook(templatePath))
            {
                var ws = wb.Worksheet("AccountMapping");
                for (var row = 4; row <= ws.LastRowUsed()!.RowNumber(); row++)
                {
                    Assert.False(string.IsNullOrWhiteSpace(ws.Cell(row, 1).GetString()), $"A{row} 不應是空白科目編號");
                    ws.Cell(row, 3).Value = AccountMappingCategories.Cash;
                }
                wb.SaveAs(filledPath);
            }

            var import = await host.DispatchAsync("import.accountMapping.fromFile",
                JsonSerializer.Serialize(new { filePath = filledPath, fileName = "filled.xlsx" }));
            Assert.Equal(2, import.GetProperty("rowCount").GetInt32());
            Assert.Equal(0, import.GetProperty("unmappedCount").GetInt64());
        }
        finally
        {
            if (templatePath is not null && File.Exists(templatePath)) { File.Delete(templatePath); }
            if (File.Exists(filledPath)) { File.Delete(filledPath); }
        }
    }

    // ================= handler 端到端：寫檔並確認 rowCount 等於完整性測試 CTE 的 diff 列數 =================

    [Fact]
    public async Task ExportAccountMappingTemplate_Demo_WritesFile_RowCountMatchesDiff()
    {
        using var host = new HandlerTestHost();
        var ctx = await DemoProjectPipeline.SetupAsync(host);

        var validate = await host.DispatchAsync("validate.run");
        var resultId = validate.GetProperty("resultRef").GetProperty("resultId").GetString();
        var data = await host.DispatchAsync("export.accountMappingTemplate",
            JsonSerializer.Serialize(new { resultId }));
        var outputPath = data.GetProperty("filePath").GetString()!;
        Assert.Equal(
            Path.Combine(host.ProjectsRoot, ctx.ProjectId),
            Path.GetDirectoryName(outputPath),
            StringComparer.OrdinalIgnoreCase);

        Assert.True(data.GetProperty("ok").GetBoolean());
        Assert.False(data.TryGetProperty("outputPath", out _));
        Assert.True(File.Exists(outputPath), "handler 應把報告寫到目前案件資料夾");

            // rowCount 要等於用完整性測試 CTE 重算的本期 diff 列數，也就是 GL 與 TB 合起來的科目數。
            var diffCount = await DemoProjectPipeline.QueryScalarAsync(
                host, ctx.ProjectId, ValidationProcedures.CompletenessDiffCte(SqliteDialect.Instance) + "\nSELECT COUNT(*) FROM diff;",
                ("@periodStart", "2025-01-01"), ("@periodEnd", "2025-12-31"));
            Assert.True(diffCount > 0, "demo 應有科目母體");
            Assert.Equal(diffCount, data.GetProperty("rowCount").GetInt64());

            // 讀回檔案後，扣掉標頭的資料列數要等於 diffCount，C 欄也要全部空白。
        using var wb = new XLWorkbook(outputPath);
        var ws = wb.Worksheet("AccountMapping");
        var dataRows = ws.LastRowUsed()!.RowNumber() - 3;
        Assert.Equal(diffCount, dataRows);
        for (var row = 4; row <= ws.LastRowUsed()!.RowNumber(); row++)
        {
            Assert.True(ws.Cell(row, 3).IsEmpty(), $"C{row} 應留空供審計員填");
        }
    }

    [Fact]
    public async Task ExportAccountMappingTemplate_WithoutGlMapping_RequiresMapping()
    {
        // 配對工作檔不讀驗證結果，但仍需要已確認的 GL 欄位用途。
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", JsonSerializer.Serialize(new
        {
            projectCode = "EMPTY-2025-001",
            clientName = "空母體案件",
            operatorId = "tester",
            periodStart = "2025-01-01",
            periodEnd = "2025-12-31",
        }));

        var ex = await Assert.ThrowsAsync<JetActionException>(() =>
            host.DispatchAsync("export.accountMappingTemplate", JsonSerializer.Serialize(new { resultId = new string('a', 32) })));
        Assert.Equal(JetErrorCodes.StaleResult, ex.Code);
        // 還沒有確認 GL 配對時要明確拒絕，訊息裡也不會提到驗證。
        Assert.Contains("尚未確認 GL 欄位配對", ex.Message);
        Assert.DoesNotContain("驗證", ex.Message);
    }

    private static List<(string Code, string Name)> ReadTemplateRows(string path)
    {
        using var wb = new XLWorkbook(path);
        var ws = wb.Worksheet("AccountMapping");
        var last = ws.LastRowUsed()!.RowNumber();
        var rows = new List<(string, string)>();
        for (var row = 4; row <= last; row++)
        {
            rows.Add((ws.Cell(row, 1).GetString(), ws.Cell(row, 2).GetString()));
        }

        return rows;
    }

    private sealed class OversizedAccountMappingRows : IReadOnlyList<AccountMappingTemplateRow>
    {
        public int Count => 1_048_574;

        public AccountMappingTemplateRow this[int index] => throw new IndexOutOfRangeException();

        public IEnumerator<AccountMappingTemplateRow> GetEnumerator() =>
            Enumerable.Empty<AccountMappingTemplateRow>().GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class MaximumRowsCancelingOnFirstAccess(CancellationTokenSource cancellation)
        : IReadOnlyList<AccountMappingTemplateRow>
    {
        public int Count => 1_048_573;

        public bool FirstRowRead { get; private set; }

        public AccountMappingTemplateRow this[int index]
        {
            get
            {
                FirstRowRead = true;
                cancellation.Cancel();
                return new AccountMappingTemplateRow(index.ToString(), null);
            }
        }

        public IEnumerator<AccountMappingTemplateRow> GetEnumerator()
        {
            for (var index = 0; index < Count; index++)
            {
                yield return this[index];
            }
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
