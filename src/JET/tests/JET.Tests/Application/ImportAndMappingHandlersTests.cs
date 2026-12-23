using System.Text.Json;
using JET.Application;
using JET.Domain;
using JET.Infrastructure;
using JET.Tests.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

public sealed class ImportAndMappingHandlersTests
{
    private const string CreatePayload =
        """
        {
          "projectCode": "ENG-2024-001",
          "clientName": "範例股份有限公司",
          "operatorId": "auditor01",
          "periodStart": "2024-01-01",
          "periodEnd": "2024-12-31"
        }
        """;

    /// <summary>5 列借貸平衡的 GL 活頁簿：借貸欄每列只填一側，其中一筆金額寫成文字，日期寫成日期儲存格。</summary>
    private static string WriteGlWorkbook()
    {
        return TestWorkbookBuilder.WriteWorkbook(ws =>
        {
            string[] headers = ["日期", "傳票號碼", "會計項目", "項目名稱", "摘要", "借方金額", "貸方金額"];
            for (var i = 0; i < headers.Length; i++)
            {
                ws.Cell(1, i + 1).Value = headers[i];
            }

            void Row(int r, string doc, string acc, string name, string desc, object? debit, object? credit)
            {
                ws.Cell(r, 1).Value = new DateTime(2024, 1, r - 1);
                ws.Cell(r, 2).Value = doc;
                ws.Cell(r, 3).Value = acc;
                ws.Cell(r, 4).Value = name;
                ws.Cell(r, 5).Value = desc;
                if (debit is string ds) { ws.Cell(r, 6).Value = ds; }
                else if (debit is double dn) { ws.Cell(r, 6).Value = dn; }
                if (credit is string cs) { ws.Cell(r, 7).Value = cs; }
                else if (credit is double cn) { ws.Cell(r, 7).Value = cn; }
            }

            Row(2, "D001", "5100", "進貨", "期初轉入", "100.50", null);   // 文字金額
            Row(3, "D001", "1101", "現金", "期初轉入", null, 100.50);     // 數字金額
            Row(4, "D002", "5100", "進貨", "採購", 250.00, null);
            Row(5, "D002", "2101", "應付帳款", "採購", null, 200.00);
            Row(6, "D002", "1101", "現金", "採購", null, 50.00);
        });
    }

    private static string WriteTbWorkbook()
    {
        return TestWorkbookBuilder.WriteWorkbook(ws =>
        {
            string[] headers = ["會計科目編號", "會計科目名稱", "借方金額", "貸方金額"];
            for (var i = 0; i < headers.Length; i++)
            {
                ws.Cell(1, i + 1).Value = headers[i];
            }

            ws.Cell(2, 1).Value = "110201";
            ws.Cell(2, 2).Value = "現金-台幣";
            ws.Cell(2, 3).Value = 418509;
            ws.Cell(2, 4).Value = 418509;

            ws.Cell(3, 1).Value = "110202";
            ws.Cell(3, 2).Value = "現金-美元";
            ws.Cell(3, 3).Value = 107228;
            ws.Cell(3, 4).Value = 108719;
        });
    }

    private const string GlCommitPayload =
        """
        {
          "mapping": {
            "voucherNumber": "傳票號碼",
            "glDate": "日期",
            "accountNumber": "會計項目",
            "accountName": "項目名稱",
            "description": "摘要",
            "debitAmount": "借方金額",
            "creditAmount": "貸方金額"
          },
          "amountMode": "dual"
        }
        """;

    [Fact]
    public async Task Import_WithoutActiveProject_ThrowsNoActiveProject()
    {
        using var host = new HandlerTestHost();

        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync("import.gl.fromFile", """{ "filePath": "C:\\nope.xlsx" }"""));

        Assert.Equal(JetErrorCodes.NoActiveProject, ex.Code);
    }

    [Fact]
    public async Task Import_MissingFile_ThrowsFileNotFound()
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);

        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync("import.gl.fromFile", """{ "filePath": "C:\\definitely-not-here.xlsx" }"""));

        Assert.Equal(JetErrorCodes.FileNotFound, ex.Code);
    }

    [Fact]
    public async Task Import_UnsupportedExtension_ThrowsUnsupportedFileType()
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);

        // 支援 .xls，但不支援 .xlsb，所以 .xlsb 要被拒絕。多檔匯入時還要指出是哪個檔案出錯，這部分由 Import_BatchPayload_UnsupportedLaterSource_NamesFailingFile 核對。
        var xlsPath = Path.Combine(Path.GetTempPath(), $"jet-{Guid.NewGuid():N}.xlsb");
        await File.WriteAllTextAsync(xlsPath, "not a real xls");
        try
        {
            var ex = await Assert.ThrowsAsync<JetActionException>(
                () => host.DispatchAsync("import.gl.fromFile", JsonSerializer.Serialize(new { filePath = xlsPath })));

            Assert.Equal(JetErrorCodes.UnsupportedFileType, ex.Code);
        }
        finally
        {
            File.Delete(xlsPath);
        }
    }

    [Fact]
    public async Task Import_InvalidMode_ThrowsUnsupportedMode()
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);

        // mode 只接受 replace 與 append，其他值回錯誤碼 unsupported_mode。
        var glPath = WriteGlWorkbook();
        try
        {
            var ex = await Assert.ThrowsAsync<JetActionException>(
                () => host.DispatchAsync(
                    "import.gl.fromFile",
                    JsonSerializer.Serialize(new { filePath = glPath, mode = "merge" })));

            Assert.Equal(JetErrorCodes.UnsupportedMode, ex.Code);
        }
        finally
        {
            TestWorkbookBuilder.Delete(glPath);
        }
    }

    [Fact]
    public async Task Import_Append_WithoutBatch_ThrowsNoImportBatch()
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);

        // 第一個來源一定要用 replace，還沒有批次就用 append 會被拒絕。
        var glPath = WriteGlWorkbook();
        try
        {
            var ex = await Assert.ThrowsAsync<JetActionException>(
                () => host.DispatchAsync(
                    "import.gl.fromFile",
                    JsonSerializer.Serialize(new { filePath = glPath, mode = "append" })));

            Assert.Equal(JetErrorCodes.NoImportBatch, ex.Code);
        }
        finally
        {
            TestWorkbookBuilder.Delete(glPath);
        }
    }

    [Fact]
    public async Task MappingCommit_BeforeImport_SaysWhichDataIsMissing()
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);

        var noGl = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync(
                "mapping.commit.gl",
                """{ "mapping": { "accountNumber": "x" }, "amountMode": "dual" }"""));
        var noTb = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync(
                "mapping.commit.tb",
                """{ "mapping": { "accountNumber": "x", "accountName": "y", "debitAmount": "d", "creditAmount": "c" }, "changeMode": "debitCredit" }"""));

        Assert.Equal(JetErrorCodes.NoImportBatch, noGl.Code);
        Assert.Equal("尚未匯入 GL", noGl.Message);
        Assert.Equal(JetErrorCodes.NoImportBatch, noTb.Code);
        Assert.Equal("尚未匯入 TB", noTb.Message);
    }

    [Fact]
    public async Task Import_Append_ColumnMismatch_ReportsBothDirections()
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);

        var firstPath = TestCsvBuilder.WriteFile("a,b\n1,2\n", TestCsvBuilder.Utf8NoBom);
        var mismatchPath = TestCsvBuilder.WriteFile("a,c\n1,2\n", TestCsvBuilder.Utf8NoBom);
        try
        {
            await host.DispatchAsync(
                "import.gl.fromFile", JsonSerializer.Serialize(new { filePath = firstPath }));

            var ex = await Assert.ThrowsAsync<JetActionException>(
                () => host.DispatchAsync(
                    "import.gl.fromFile",
                    JsonSerializer.Serialize(new { filePath = mismatchPath, mode = "append" })));

            // 兩個方向的差異都要指名：來源多出 c、來源缺少 b，錯誤碼是 column_mismatch。
            Assert.Equal(JetErrorCodes.ColumnMismatch, ex.Code);
            Assert.Contains("c", ex.Message);
            Assert.Contains("b", ex.Message);
        }
        finally
        {
            TestCsvBuilder.Delete(firstPath);
            TestCsvBuilder.Delete(mismatchPath);
        }
    }

    [Fact]
    public async Task Import_BatchPayload_UsesOneActionAndReturnsOrderedSources()
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);

        var firstPath = TestCsvBuilder.WriteFile("a,b\nfirst-1,1\nfirst-2,2\n", TestCsvBuilder.Utf8NoBom);
        var secondPath = TestCsvBuilder.WriteFile("a,b\nsecond-1,3\nsecond-2,4\n", TestCsvBuilder.Utf8NoBom);
        try
        {
            var response = await host.DispatchAsync(
                "import.gl.fromFile",
                JsonSerializer.Serialize(new
                {
                    mode = "replace",
                    sources = new object[]
                    {
                        new { filePath = firstPath, fileName = "first.csv" },
                        new { filePath = secondPath, fileName = "second.csv" }
                    }
                }));

            Assert.Equal(4, response.GetProperty("rowCount").GetInt32());
            Assert.Equal(4, response.GetProperty("addedRowCount").GetInt32());
            var sources = response.GetProperty("sources").EnumerateArray().ToArray();
            Assert.Equal(["first.csv", "second.csv"],
                sources.Select(source => source.GetProperty("fileName").GetString()
                    ?? throw new InvalidOperationException("Expected source fileName.")).ToArray());
            Assert.Equal([1, 2],
                sources.Select(source => source.GetProperty("sourceNo").GetInt32()).ToArray());
            Assert.All(sources, source => Assert.Equal(2, source.GetProperty("rowCount").GetInt32()));
        }
        finally
        {
            TestCsvBuilder.Delete(firstPath);
            TestCsvBuilder.Delete(secondPath);
        }
    }

    [Theory]
    [InlineData("""{"filePath":"C:\\missing.csv","sources":[{"filePath":"C:\\other.csv"}]}""")]
    [InlineData("""{"sources":[]}""")]
    [InlineData("""{"encoding":"utf-8","sources":[{"filePath":"C:\\missing.csv"}]}""")]
    // 欄名在第幾列是每個來源自己的選項，和編碼、分隔符一樣不能放在整批的外層。
    [InlineData("""{"headerRow":3,"sources":[{"filePath":"C:\\missing.csv"}]}""")]
    public async Task Import_BatchPayload_InvalidShape_ThrowsInvalidPayload(string payload)
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);

        var exception = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync("import.gl.fromFile", payload));

        Assert.Equal(JetErrorCodes.InvalidPayload, exception.Code);
    }

    [Fact]
    public async Task Import_BatchPayload_UnsupportedLaterSource_NamesFailingFile()
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);

        var firstPath = TestCsvBuilder.WriteFile("a,b\n1,2\n", TestCsvBuilder.Utf8NoBom);
        var unsupportedPath = Path.Combine(Path.GetTempPath(), $"later-{Guid.NewGuid():N}.xlsb");
        await File.WriteAllTextAsync(unsupportedPath, "unsupported later source");
        try
        {
            var exception = await Assert.ThrowsAsync<JetActionException>(() =>
                host.DispatchAsync(
                    "import.gl.fromFile",
                    JsonSerializer.Serialize(new
                    {
                        sources = new object[]
                        {
                            new { filePath = firstPath },
                            new { filePath = unsupportedPath }
                        }
                    })));

            Assert.Equal(JetErrorCodes.UnsupportedFileType, exception.Code);
            Assert.Contains(Path.GetFileName(unsupportedPath), exception.Message, StringComparison.Ordinal);
            Assert.Contains(".xlsb", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            TestCsvBuilder.Delete(firstPath);
            File.Delete(unsupportedPath);
        }
    }

    /// <summary>有 Q1（5 列）與 Q2（4 列）兩個工作表、欄名相同的活頁簿，是多來源精靈的典型輸入。</summary>
    private static string WriteQuarterWorkbook()
    {
        return TestWorkbookBuilder.WriteWorkbook(ws =>
        {
            string[] headers = ["日期", "傳票號碼", "會計項目", "項目名稱", "摘要", "借方金額", "貸方金額"];

            void Header(ClosedXML.Excel.IXLWorksheet sheet)
            {
                for (var i = 0; i < headers.Length; i++)
                {
                    sheet.Cell(1, i + 1).Value = headers[i];
                }
            }

            void Row(ClosedXML.Excel.IXLWorksheet sheet, int r, string doc, double? debit, double? credit)
            {
                sheet.Cell(r, 1).Value = new DateTime(2024, 1, 1);
                sheet.Cell(r, 2).Value = doc;
                sheet.Cell(r, 3).Value = "1101";
                sheet.Cell(r, 4).Value = "現金";
                sheet.Cell(r, 5).Value = "季別資料";
                if (debit is not null) { sheet.Cell(r, 6).Value = debit.Value; }
                if (credit is not null) { sheet.Cell(r, 7).Value = credit.Value; }
            }

            ws.Name = "Q1";
            Header(ws);
            Row(ws, 2, "D001", 100, null);
            Row(ws, 3, "D001", null, 100);
            Row(ws, 4, "D002", 250, null);
            Row(ws, 5, "D002", null, 200);
            Row(ws, 6, "D002", null, 50);

            var q2 = ws.Workbook.Worksheets.Add("Q2");
            Header(q2);
            Row(q2, 2, "D101", 100, null);
            Row(q2, 3, "D101", null, 100);
            Row(q2, 4, "D102", 250, null);
            Row(q2, 5, "D102", null, 250);
        });
    }

    // 完整流程測試：多工作表合併匯入的整段操作。先用 replace 匯入 Q1 並確認配對，再用 append 追加 Q2，原配對隨之失效，
    // 接著重開案件，最後重新確認配對。各階段的斷言屬於同一條操作流程。
    [Fact]
    public async Task Append_TwoWorksheets_FullPipeline()
    {
        using var host = new HandlerTestHost();
        var path = WriteQuarterWorkbook();

        try
        {
            var created = await host.DispatchAsync("project.create", CreatePayload);
            var projectId = created.GetProperty("projectId").GetString()!;

            // 步驟 1：第一個工作表以 replace 建立批次（rowCount 等於 addedRowCount）
            var first = await host.DispatchAsync(
                "import.gl.fromFile",
                JsonSerializer.Serialize(new { filePath = path, sheetName = "Q1" }));
            Assert.Equal(5, first.GetProperty("rowCount").GetInt32());
            Assert.Equal(5, first.GetProperty("addedRowCount").GetInt32());
            var firstSource = Assert.Single(first.GetProperty("sources").EnumerateArray());
            Assert.Equal("Q1", firstSource.GetProperty("sheetName").GetString());

            // 步驟 2：確認配對（之後會因追加匯入而失效）
            var commit = await host.DispatchAsync("mapping.commit.gl", GlCommitPayload);
            Assert.Equal(5, commit.GetProperty("projectedRowCount").GetInt32());

            // 步驟 3：以 append 追加第二個工作表（批次總列數累計，批次 ID 與欄位順序不變）
            var second = await host.DispatchAsync(
                "import.gl.fromFile",
                JsonSerializer.Serialize(new { filePath = path, sheetName = "Q2", mode = "append" }));
            Assert.Equal(first.GetProperty("batchId").GetString(), second.GetProperty("batchId").GetString());
            Assert.Equal(9, second.GetProperty("rowCount").GetInt32());
            Assert.Equal(4, second.GetProperty("addedRowCount").GetInt32());
            Assert.Equal(7, second.GetProperty("columns").GetArrayLength());

            var sources = second.GetProperty("sources").EnumerateArray().ToList();
            Assert.Equal(2, sources.Count);
            Assert.Equal("Q2", sources[1].GetProperty("sheetName").GetString());
            Assert.Equal(4, sources[1].GetProperty("rowCount").GetInt32());

            // 步驟 4：追加匯入讓配對失效，project.load 的 mapping.gl 是 null，重開案件後來源清單照樣讀得回來
            var loaded = await host.DispatchAsync("project.load", JsonSerializer.Serialize(new { projectId }));
            Assert.Equal(JsonValueKind.Null, loaded.GetProperty("mapping").GetProperty("gl").ValueKind);
            var glState = loaded.GetProperty("importState").GetProperty("gl");
            Assert.Equal(9, glState.GetProperty("rowCount").GetInt32());
            Assert.Equal(2, glState.GetProperty("sources").GetArrayLength());

            // 步驟 5：重新確認配對後，投影應涵蓋全部 9 列（兩個來源合併為同一份 GL）
            var recommit = await host.DispatchAsync("mapping.commit.gl", GlCommitPayload);
            Assert.Equal(9, recommit.GetProperty("projectedRowCount").GetInt32());
        }
        finally
        {
            TestWorkbookBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task FullPipeline_CreateImportSuggestCommitLoad()
    {
        using var host = new HandlerTestHost();
        var glPath = WriteGlWorkbook();
        var tbPath = WriteTbWorkbook();

        try
        {
            var created = await host.DispatchAsync("project.create", CreatePayload);
            var projectId = created.GetProperty("projectId").GetString()!;

            // import GL
            var glImport = await host.DispatchAsync(
                "import.gl.fromFile",
                JsonSerializer.Serialize(new { filePath = glPath }));
            Assert.Equal(5, glImport.GetProperty("rowCount").GetInt32());
            Assert.Equal(7, glImport.GetProperty("columns").GetArrayLength());

            // 尚未匯入 TB 就先確認 TB 配對時，應回報 no_import_batch
            var noBatch = await Assert.ThrowsAsync<JetActionException>(
                () => host.DispatchAsync(
                    "mapping.commit.tb",
                    """{ "mapping": { "accountNumber": "x", "accountName": "y", "debitAmount": "d", "creditAmount": "c" }, "changeMode": "debitCredit" }"""));
            Assert.Equal(JetErrorCodes.NoImportBatch, noBatch.Code);

            // import TB
            var tbImport = await host.DispatchAsync(
                "import.tb.fromFile",
                JsonSerializer.Serialize(new { filePath = tbPath }));
            Assert.Equal(2, tbImport.GetProperty("rowCount").GetInt32());

            // 沒有自動建議的 action，必須明確手動配對才能繼續。
            await Assert.ThrowsAsync<KeyNotFoundException>(() => host.DispatchAsync(
                "mapping.autoSuggest", "{}"));

            // 缺少 description 欄位配對時，應回報 missing_required_mapping
            var missing = await Assert.ThrowsAsync<JetActionException>(
                () => host.DispatchAsync(
                    "mapping.commit.gl",
                    """
                    {
                      "mapping": {
                        "voucherNumber": "傳票號碼", "glDate": "日期",
                        "accountNumber": "會計項目", "accountName": "項目名稱",
                        "debitAmount": "借方金額", "creditAmount": "貸方金額"
                      },
                      "amountMode": "dual"
                    }
                    """));
            Assert.Equal(JetErrorCodes.MissingRequiredMapping, missing.Code);
            Assert.Contains("傳票摘要", missing.Message);

            // commit GL（dual）
            var glCommit = await host.DispatchAsync("mapping.commit.gl", GlCommitPayload);
            Assert.True(glCommit.GetProperty("ok").GetBoolean());
            Assert.Equal(5, glCommit.GetProperty("projectedRowCount").GetInt32());

            // commit TB（debitCredit）
            var tbCommit = await host.DispatchAsync(
                "mapping.commit.tb",
                """
                {
                  "mapping": {
                    "accountNumber": "會計科目編號", "accountName": "會計科目名稱",
                    "debitAmount": "借方金額", "creditAmount": "貸方金額"
                  },
                  "changeMode": "debitCredit"
                }
                """);
            Assert.Equal(2, tbCommit.GetProperty("projectedRowCount").GetInt32());

            // 用開發工具的資料表查詢讀回投影後的 gl，確認借貸平衡的 5 列都寫進去了
            var page = await host.DispatchAsync(
                "dev.db.tableData",
                """{ "tableName": "gl", "limit": 50 }""");
            Assert.Equal(5, page.GetProperty("totalCount").GetInt64());

            // project.load 回傳接續作業需要的狀態
            var loaded = await host.DispatchAsync(
                "project.load",
                JsonSerializer.Serialize(new { projectId }));

            Assert.Equal(5, loaded.GetProperty("importState").GetProperty("gl").GetProperty("rowCount").GetInt32());
            Assert.Equal("dual", loaded.GetProperty("mapping").GetProperty("gl").GetProperty("amountMode").GetString());
            Assert.Equal("debitCredit", loaded.GetProperty("mapping").GetProperty("tb").GetProperty("changeMode").GetString());
            // 第三步摘要的筆數和確認配對當下相同，重新開啟案件不會少掉。
            Assert.Equal(5, loaded.GetProperty("mapping").GetProperty("gl").GetProperty("projectedRowCount").GetInt32());
            Assert.Equal(2, loaded.GetProperty("mapping").GetProperty("tb").GetProperty("projectedRowCount").GetInt32());
            Assert.Equal(3, loaded.GetProperty("project").GetProperty("currentStep").GetInt32());
        }
        finally
        {
            TestWorkbookBuilder.Delete(glPath);
            TestWorkbookBuilder.Delete(tbPath);
        }
    }

    [Fact]
    public async Task CommitGl_BadAmountInWorkbook_ThrowsProjectionFailedWithRowDetail()
    {
        using var host = new HandlerTestHost();

        var glPath = TestWorkbookBuilder.WriteWorkbook(ws =>
        {
            string[] headers = ["日期", "傳票號碼", "會計項目", "項目名稱", "摘要", "借方金額", "貸方金額"];
            for (var i = 0; i < headers.Length; i++)
            {
                ws.Cell(1, i + 1).Value = headers[i];
            }

            ws.Cell(2, 1).Value = new DateTime(2024, 1, 1);
            ws.Cell(2, 2).Value = "D001";
            ws.Cell(2, 3).Value = "5100";
            ws.Cell(2, 4).Value = "進貨";
            ws.Cell(2, 5).Value = "x";
            ws.Cell(2, 6).Value = "not-a-number";
        });

        try
        {
            await host.DispatchAsync("project.create", CreatePayload);
            await host.DispatchAsync("import.gl.fromFile", JsonSerializer.Serialize(new { filePath = glPath }));

            var ex = await Assert.ThrowsAsync<JetActionException>(
                () => host.DispatchAsync("mapping.commit.gl", GlCommitPayload));

            Assert.Equal(JetErrorCodes.ProjectionFailed, ex.Code);
            Assert.Contains("第 2 列", ex.Message);
            Assert.Contains("借方金額", ex.Message);
            Assert.Contains("not-a-number", ex.Message);
        }
        finally
        {
            TestWorkbookBuilder.Delete(glPath);
        }
    }

    [Fact]
    public async Task CommitGl_InvalidAmountInLaterRow_RollsBackWholeProjectionAndPreservesCommittedState()
    {
        using var host = new HandlerTestHost();
        var glPath = WriteGlWorkbook();

        try
        {
            var created = await host.DispatchAsync("project.create", CreatePayload);
            var projectId = created.GetProperty("projectId").GetString()!;
            await host.DispatchAsync(
                "import.gl.fromFile",
                JsonSerializer.Serialize(new { filePath = glPath }));
            await host.DispatchAsync("mapping.commit.gl", GlCommitPayload);

            var beforeRows = await DemoProjectPipeline.QueryStringListAsync(
                host,
                projectId,
                "SELECT voucher_number || '|' || COALESCE(line_item, '') || '|' || amount_scaled " +
                "FROM gl ORDER BY entry_id;");
            var beforeLoad = await host.DispatchAsync(
                "project.load",
                JsonSerializer.Serialize(new { projectId }));
            var beforeMapping = beforeLoad.GetProperty("mapping").GetProperty("gl");
            var beforeBatchId = beforeMapping.GetProperty("sourceBatchId").GetString();
            var beforeStep = beforeLoad.GetProperty("project").GetProperty("currentStep").GetInt32();

            // 模擬同一個已提交 batch 的第二列來源值被外部改成讀不成金額的內容。recommit 會先處理第一列，
            // 再在第二列失敗，projection transaction 必須把刪除、寫到一半的插入與設定更新全部回滾。
            var database = new SqliteProjectDatabase(new JetProjectFolder(host.ProjectsRoot));
            await using (var connection = database.CreateConnection(projectId))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText =
                    "UPDATE pbc_gl " +
                    "SET row_json = json_set(row_json, '$.\"借方金額\"', 'not-an-amount') " +
                    "WHERE row_number = (SELECT MIN(row_number) + 1 FROM pbc_gl);";
                Assert.Equal(1, await command.ExecuteNonQueryAsync());
            }

            var exception = await Assert.ThrowsAsync<JetActionException>(
                () => host.DispatchAsync("mapping.commit.gl", GlCommitPayload));

            Assert.Equal(JetErrorCodes.ProjectionFailed, exception.Code);
            Assert.Contains("not-an-amount", exception.Message, StringComparison.Ordinal);
            var afterRows = await DemoProjectPipeline.QueryStringListAsync(
                host,
                projectId,
                "SELECT voucher_number || '|' || COALESCE(line_item, '') || '|' || amount_scaled " +
                "FROM gl ORDER BY entry_id;");
            Assert.Equal(beforeRows, afterRows);

            var afterLoad = await host.DispatchAsync(
                "project.load",
                JsonSerializer.Serialize(new { projectId }));
            Assert.Equal(
                beforeBatchId,
                afterLoad.GetProperty("mapping").GetProperty("gl").GetProperty("sourceBatchId").GetString());
            Assert.Equal(beforeStep, afterLoad.GetProperty("project").GetProperty("currentStep").GetInt32());
        }
        finally
        {
            TestWorkbookBuilder.Delete(glPath);
        }
    }

    /// <summary>含 RFC4180 引號千分位金額與民國年日期的 GL CSV（4 列、兩張平衡傳票）。</summary>
    private const string GlCsvContent =
        "日期,傳票號碼,會計項目,項目名稱,摘要,借方金額,貸方金額\n" +
        "2024-01-01,D001,5100,進貨,期初轉入,\"100.50\",\n" +
        "2024-01-01,D001,1101,現金,期初轉入,,100.50\n" +
        "114/01/02,D900,5100,進貨,民國日期列,\"1,250.00\",\n" +
        "114/01/02,D900,1101,現金,民國日期列,,\"1,250.00\"\n";

    // import.*.fromFile 支援 .csv 與 .txt，.txt 當成 CSV 內容讀取。
    [Theory]
    [InlineData(".csv")]
    [InlineData(".txt")]
    public async Task ImportCsv_EndToEnd_StagesCommitsAndProjectsRocDate(string extension)
    {
        using var host = new HandlerTestHost();
        var csvPath = TestCsvBuilder.WriteFile(GlCsvContent, TestCsvBuilder.Utf8NoBom, extension);

        try
        {
            await host.DispatchAsync("project.create", CreatePayload);

            var import = await host.DispatchAsync(
                "import.gl.fromFile",
                JsonSerializer.Serialize(new { filePath = csvPath }));
            Assert.Equal(4, import.GetProperty("rowCount").GetInt32());
            Assert.Equal(7, import.GetProperty("columns").GetArrayLength());
            Assert.Equal("日期", import.GetProperty("columns")[0].GetString());

            var commit = await host.DispatchAsync("mapping.commit.gl", GlCommitPayload);
            Assert.Equal(4, commit.GetProperty("projectedRowCount").GetInt32());

            // 核對投影後的列與值：D900 的民國日期 114/01/02 要標準化為 2025-01-02，
            // 引號千分位金額 "1,250.00" 要以 scale 10000 轉為 12500000。
            var table = await host.DispatchAsync(
                "dev.db.tableData",
                """{ "tableName": "gl", "limit": 50 }""");

            var columns = table.GetProperty("columns").EnumerateArray().Select(c => c.GetString()).ToList();
            var docIndex = columns.IndexOf("voucher_number");
            var dateIndex = columns.IndexOf("gl_date");
            var debitIndex = columns.IndexOf("debit_amount_scaled");

            var d900Rows = table.GetProperty("rows").EnumerateArray()
                .Where(r => r[docIndex].GetString() == "D900")
                .ToList();

            Assert.Equal(2, d900Rows.Count);
            Assert.All(d900Rows, r => Assert.Equal("2025-01-02", r[dateIndex].GetString()));
            Assert.Contains(d900Rows, r => r[debitIndex].GetString() == "12500000");
        }
        finally
        {
            TestCsvBuilder.Delete(csvPath);
        }
    }

    [Fact]
    public async Task Import_SheetName_SelectsNamedWorksheet()
    {
        using var host = new HandlerTestHost();

        // Q1 是第一個工作表，request 指定 Q2 時必須讀到 Q2 的標頭與列數
        var path = TestWorkbookBuilder.WriteWorkbook(ws =>
        {
            ws.Name = "Q1";
            ws.Cell(1, 1).Value = "A";
            ws.Cell(2, 1).Value = "q1";

            var q2 = ws.Workbook.Worksheets.Add("Q2");
            q2.Cell(1, 1).Value = "B";
            q2.Cell(2, 1).Value = "q2";
            q2.Cell(3, 1).Value = "q2b";
        });

        try
        {
            await host.DispatchAsync("project.create", CreatePayload);

            var import = await host.DispatchAsync(
                "import.gl.fromFile",
                JsonSerializer.Serialize(new { filePath = path, sheetName = "Q2" }));

            Assert.Equal(2, import.GetProperty("rowCount").GetInt32());
            Assert.Equal("B", import.GetProperty("columns")[0].GetString());
        }
        finally
        {
            TestWorkbookBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task Import_SheetNameNotFound_ThrowsSheetNotFound()
    {
        using var host = new HandlerTestHost();

        var path = TestWorkbookBuilder.WriteWorkbook(ws =>
        {
            ws.Cell(1, 1).Value = "A";
        });

        try
        {
            await host.DispatchAsync("project.create", CreatePayload);

            var ex = await Assert.ThrowsAsync<JetActionException>(
                () => host.DispatchAsync(
                    "import.gl.fromFile",
                    JsonSerializer.Serialize(new { filePath = path, sheetName = "Q9" })));

            Assert.Equal(JetErrorCodes.SheetNotFound, ex.Code);
        }
        finally
        {
            TestWorkbookBuilder.Delete(path);
        }
    }

    /// <summary>驗證 payload 選項用的最小來源檔。兩種副檔名都用 TestWorkbookBuilder.Delete 清理。</summary>
    private static string WriteMinimalSource(string extension)
    {
        return extension == ".csv"
            ? TestCsvBuilder.WriteFile("a,b\n1,2\n", TestCsvBuilder.Utf8NoBom)
            : TestWorkbookBuilder.WriteWorkbook(ws =>
            {
                ws.Cell(1, 1).Value = "A";
                ws.Cell(2, 1).Value = "1";
            });
    }

    // import.*.fromFile 的決策表：每列是一個可選欄位和副檔名的組合，各對應一種行為
    [Theory]
    [InlineData(".csv", "sheetName", "Q1")]     // sheetName 只適用 .xlsx
    [InlineData(".csv", "encoding", "latin-1")] // encoding 不在允許的 utf-8、big5、utf-16 之內
    [InlineData(".xlsx", "encoding", "utf-8")]  // encoding 不適用 .xlsx
    [InlineData(".csv", "delimiter", "::")]     // delimiter 必須是允許清單裡的單一字元
    [InlineData(".xlsx", "delimiter", ",")]     // delimiter 不適用 .xlsx
    public async Task Import_InvalidOptionField_ThrowsInvalidPayload(string extension, string field, string value)
    {
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", CreatePayload);

        var path = WriteMinimalSource(extension);
        try
        {
            var payload = JsonSerializer.Serialize(
                new Dictionary<string, string> { ["filePath"] = path, [field] = value });

            var ex = await Assert.ThrowsAsync<JetActionException>(
                () => host.DispatchAsync("import.gl.fromFile", payload));

            Assert.Equal(JetErrorCodes.InvalidPayload, ex.Code);
        }
        finally
        {
            TestWorkbookBuilder.Delete(path);
        }
    }
}
