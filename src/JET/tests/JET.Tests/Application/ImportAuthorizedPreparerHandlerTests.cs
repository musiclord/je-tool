using System.Text.Json;
using JET.Domain;
using JET.Tests.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// import.authorizedPreparer.fromFile 黑箱測試：
/// 單欄姓名 .xlsx、匯入即投影、只支援整份取代、去掉前後空白、略過空白列並移除重複姓名。
/// 以自建工作簿整理後的不重複姓名集合搭配獨立 SQL 重算來核對結果。
/// </summary>
public sealed class ImportAuthorizedPreparerHandlerTests
{
    private static string WriteCsv(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), "jet-ap-tests", Guid.NewGuid().ToString("N") + ".csv");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public async Task ImportAuthorizedPreparer_SingleColumn_PersistsTrimmedDedupedNames()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);

        // 連同標題共 8 列。資料列包含前後空白（去掉空白後同名）、重複值與純空白列，移除重複後應剩 3 個姓名。
        var path = TestWorkbookBuilder.WriteWorkbook(ws =>
        {
            ws.Cell(1, 1).Value = "AUTHORIZED_PREPARER";
            ws.Cell(2, 1).Value = "王小明";
            ws.Cell(3, 1).Value = "  王小明  ";
            ws.Cell(4, 1).Value = "李大華";
            ws.Cell(5, 1).Value = "李大華";
            ws.Cell(6, 1).Value = "   ";
            ws.Cell(7, 1).Value = "陳美玲";
            ws.Cell(8, 1).Value = " 陳美玲";
        });

        try
        {
            // 匯入人員清單必須指定 sourceColumn。
            var data = await host.DispatchAsync("import.authorizedPreparer.fromFile", JsonSerializer.Serialize(new
            {
                filePath = path,
                fileName = "authorized-preparers.xlsx",
                sourceColumn = "AUTHORIZED_PREPARER"
            }));

            Assert.Equal(3, data.GetProperty("rowCount").GetInt32());
            Assert.False(string.IsNullOrWhiteSpace(data.GetProperty("batchId").GetString()));
            Assert.Equal("authorized-preparers.xlsx", data.GetProperty("fileName").GetString());

            var targetCount = await DemoProjectPipeline.QueryScalarAsync(
                host, context.ProjectId, "SELECT COUNT(*) FROM authorized_preparer;");
            Assert.Equal(3, targetCount);

            // TRIM 正規化：寫入資料庫的姓名不含前後空白。
            Assert.Equal(1, await DemoProjectPipeline.QueryScalarAsync(
                host, context.ProjectId,
                "SELECT COUNT(*) FROM authorized_preparer WHERE name = '王小明';"));
            Assert.Equal(0, await DemoProjectPipeline.QueryScalarAsync(
                host, context.ProjectId,
                "SELECT COUNT(*) FROM authorized_preparer WHERE name = '  王小明  ';"));
        }
        finally
        {
            TestWorkbookBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task ImportAuthorizedPreparer_ReplaceOnly_SecondImportSupersedesFirst()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);

        var first = TestWorkbookBuilder.WriteWorkbook(ws =>
        {
            ws.Cell(1, 1).Value = "姓名";
            ws.Cell(2, 1).Value = "甲";
            ws.Cell(3, 1).Value = "乙";
        });
        var second = TestWorkbookBuilder.WriteWorkbook(ws =>
        {
            ws.Cell(1, 1).Value = "姓名";
            ws.Cell(2, 1).Value = "丙";
        });

        try
        {
            await host.DispatchAsync("import.authorizedPreparer.fromFile",
                JsonSerializer.Serialize(new { filePath = first, sourceColumn = "姓名" }));
            await host.DispatchAsync("import.authorizedPreparer.fromFile",
                JsonSerializer.Serialize(new { filePath = second, sourceColumn = "姓名" }));

            // replace：第二次匯入會整份取代，只剩「丙」。
            Assert.Equal(1, await DemoProjectPipeline.QueryScalarAsync(
                host, context.ProjectId, "SELECT COUNT(*) FROM authorized_preparer;"));
            Assert.Equal(1, await DemoProjectPipeline.QueryScalarAsync(
                host, context.ProjectId, "SELECT COUNT(*) FROM authorized_preparer WHERE name = '丙';"));
        }
        finally
        {
            TestWorkbookBuilder.Delete(first);
            TestWorkbookBuilder.Delete(second);
        }
    }

    [Fact]
    public async Task ImportAuthorizedPreparer_AppendMode_ThrowsUnsupportedMode()
    {
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host);

        var path = TestWorkbookBuilder.WriteWorkbook(ws =>
        {
            ws.Cell(1, 1).Value = "姓名";
            ws.Cell(2, 1).Value = "甲";
        });

        try
        {
            // 指定 sourceColumn，讓這則只驗證不支援 append 的錯誤。
            var ex = await Assert.ThrowsAsync<JetActionException>(() => host.DispatchAsync(
                "import.authorizedPreparer.fromFile", JsonSerializer.Serialize(new
                {
                    filePath = path,
                    mode = "append",
                    sourceColumn = "姓名"
                })));

            Assert.Equal("unsupported_mode", ex.Code);
        }
        finally
        {
            TestWorkbookBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task ImportAuthorizedPreparer_CsvExtension_ThrowsUnsupportedFileType()
    {
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host);

        var path = WriteCsv("姓名\n甲\n乙\n");

        // 指定 sourceColumn，讓這則只驗證不支援 CSV 的錯誤。
        var ex = await Assert.ThrowsAsync<JetActionException>(() => host.DispatchAsync(
            "import.authorizedPreparer.fromFile", JsonSerializer.Serialize(new { filePath = path, sourceColumn = "姓名" })));

        Assert.Equal("unsupported_file_type", ex.Code);
    }

    [Fact]
    public async Task ProjectLoad_AfterAuthorizedPreparerImport_ResumesImportState()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);

        // 略過空白列、移除重複後共有 3 個姓名，去掉前後空白後同名的算同一個。
        var path = TestWorkbookBuilder.WriteWorkbook(ws =>
        {
            ws.Cell(1, 1).Value = "姓名";
            ws.Cell(2, 1).Value = "甲";
            ws.Cell(3, 1).Value = "乙";
            ws.Cell(4, 1).Value = " 乙 ";
            ws.Cell(5, 1).Value = "   ";
            ws.Cell(6, 1).Value = "丙";
        });

        try
        {
            await host.DispatchAsync("import.authorizedPreparer.fromFile",
                JsonSerializer.Serialize(new { filePath = path, sourceColumn = "姓名" }));

            var loaded = await host.DispatchAsync(
                "project.load", JsonSerializer.Serialize(new { projectId = context.ProjectId }));

            var state = loaded.GetProperty("importState").GetProperty("authorizedPreparer");
            Assert.Equal(JsonValueKind.Object, state.ValueKind);
            Assert.Equal(3, state.GetProperty("rowCount").GetInt32());

            // 授權清單只存姓名集合、不進 import_batch，因此不儲存 fileName 與 importedUtc。
            Assert.False(state.TryGetProperty("fileName", out _));
            Assert.False(state.TryGetProperty("importedUtc", out _));
        }
        finally
        {
            TestWorkbookBuilder.Delete(path);
        }
    }

    [Fact]
    public async Task ProjectLoad_WithoutAuthorizedPreparerImport_ReturnsNullImportState()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host, importAuthorizedPreparer: false);

        var loaded = await host.DispatchAsync(
            "project.load", JsonSerializer.Serialize(new { projectId = context.ProjectId }));

        var state = loaded.GetProperty("importState").GetProperty("authorizedPreparer");
        Assert.Equal(JsonValueKind.Null, state.ValueKind);
    }
}
