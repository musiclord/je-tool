using System.Collections.Concurrent;
using ClosedXML.Excel;
using JET.Domain;

namespace JET.Infrastructure;

/// <summary>
/// 把示範案件的資料寫成 xlsx 檔，供內部測試使用。同一個物件收到同一份資料時，每種檔案只寫一次，之後都回傳同一份。
/// 沒有指定資料夾時，每個檔案寫在系統暫存資料夾底下各自的子資料夾。用 internal 建構子指定資料夾時，檔案直接寫在那個資料夾，
/// 檔名又固定取自示範資料，所以一個資料夾只放一份示範資料。
/// 科目代號這類代碼欄寫成文字儲存格，日期寫成 DateTime，旗標寫成 1 或 0，用來確認匯入時讀檔程式的型別正規化。
/// </summary>
public sealed class DemoWorkbookWriter : IDemoFileWriter
{
    private readonly ConcurrentDictionary<(string FileName, DemoProjectData Data), Lazy<DemoExportedFile>> _files = new();
    private readonly string? _outputDirectory;

    public DemoWorkbookWriter()
    {
    }

    internal DemoWorkbookWriter(string outputRoot)
    {
        _outputDirectory = Path.GetFullPath(outputRoot);
    }

    public Task<DemoExportedFile> WriteGlAsync(DemoProjectData data, CancellationToken cancellationToken)
        => WriteOnce(data, data.GlFileName, WriteGlCore);

    public Task<DemoExportedFile> WriteTbAsync(DemoProjectData data, CancellationToken cancellationToken)
        => WriteOnce(data, data.TbFileName, WriteTbCore);

    public Task<DemoExportedFile> WriteAccountMappingAsync(DemoProjectData data, CancellationToken cancellationToken)
        => WriteOnce(data, data.AccountMappingFileName, WriteAccountMappingCore);

    public Task<DemoExportedFile> WriteAuthorizedPreparerAsync(DemoProjectData data, CancellationToken cancellationToken)
        => WriteOnce(data, data.AuthorizedPreparerFileName, WriteAuthorizedPreparerCore);

    // 同時收到多個相同的請求時，由 Lazy 確保只有一個執行緒寫檔。
    private Task<DemoExportedFile> WriteOnce(
        DemoProjectData data,
        string fileName,
        Func<DemoProjectData, string?, DemoExportedFile> write)
        => Task.FromResult(_files.GetOrAdd(
            (fileName, data),
            _ => new Lazy<DemoExportedFile>(() => write(data, _outputDirectory))).Value);

    private static DemoExportedFile WriteGlCore(DemoProjectData data, string? outputDirectory)
    {
        var filePath = GetExportPath(data.GlFileName, outputDirectory);

        using var workbook = new XLWorkbook();
        var worksheet = workbook.AddWorksheet("GL");
        WriteHeader(worksheet, data.GlColumns);

        var rowNumber = 1;
        foreach (var row in data.GlRows)
        {
            rowNumber++;
            worksheet.Cell(rowNumber, 1).Value = row.GlDate.ToDateTime(TimeOnly.MinValue);
            worksheet.Cell(rowNumber, 2).Value = row.VoucherNumber;
            worksheet.Cell(rowNumber, 3).Value = row.LineNumber;
            worksheet.Cell(rowNumber, 4).Value = row.AccountNumber;
            worksheet.Cell(rowNumber, 5).Value = row.AccountName;
            worksheet.Cell(rowNumber, 6).Value = row.Description;
            worksheet.Cell(rowNumber, 7).Value = row.Amount;
            worksheet.Cell(rowNumber, 8).Value = row.IsDebit ? 1 : 0;
            worksheet.Cell(rowNumber, 9).Value = row.CreatedBy;
            worksheet.Cell(rowNumber, 10).Value = row.ApprovalDate.ToDateTime(TimeOnly.MinValue);
            worksheet.Cell(rowNumber, 11).Value = row.IsManual ? 1 : 0;
        }

        workbook.SaveAs(filePath);
        return new DemoExportedFile(filePath, data.GlFileName);
    }

    private static DemoExportedFile WriteTbCore(DemoProjectData data, string? outputDirectory)
    {
        var filePath = GetExportPath(data.TbFileName, outputDirectory);

        using var workbook = new XLWorkbook();
        var worksheet = workbook.AddWorksheet("TB");
        WriteHeader(worksheet, data.TbColumns);

        var rowNumber = 1;
        foreach (var row in data.TbRows)
        {
            rowNumber++;
            worksheet.Cell(rowNumber, 1).Value = row.AccountNumber;
            worksheet.Cell(rowNumber, 2).Value = row.AccountName;
            worksheet.Cell(rowNumber, 3).Value = row.OpeningBalance;
            worksheet.Cell(rowNumber, 4).Value = row.DebitTotal;
            worksheet.Cell(rowNumber, 5).Value = row.CreditTotal;
            worksheet.Cell(rowNumber, 6).Value = row.ClosingBalance;
        }

        workbook.SaveAs(filePath);
        return new DemoExportedFile(filePath, data.TbFileName);
    }

    private static DemoExportedFile WriteAccountMappingCore(
        DemoProjectData data,
        string? outputDirectory)
    {
        var filePath = GetExportPath(data.AccountMappingFileName, outputDirectory);

        using var workbook = new XLWorkbook();
        var worksheet = workbook.AddWorksheet("AccountMapping");
        WriteHeader(worksheet, data.AccountMappingColumns);

        var rowNumber = 1;
        foreach (var row in data.AccountMappingRows)
        {
            rowNumber++;
            worksheet.Cell(rowNumber, 1).Value = row.AccountNumber;
            worksheet.Cell(rowNumber, 2).Value = row.AccountName;
            worksheet.Cell(rowNumber, 3).Value = row.Category;
        }

        workbook.SaveAs(filePath);
        return new DemoExportedFile(filePath, data.AccountMappingFileName);
    }

    private static DemoExportedFile WriteAuthorizedPreparerCore(
        DemoProjectData data,
        string? outputDirectory)
    {
        var filePath = GetExportPath(data.AuthorizedPreparerFileName, outputDirectory);

        using var workbook = new XLWorkbook();
        var worksheet = workbook.AddWorksheet("AuthorizedPreparer");
        WriteHeader(worksheet, data.AuthorizedPreparerColumns);

        var rowNumber = 1;
        foreach (var name in data.AuthorizedPreparers)
        {
            rowNumber++;
            worksheet.Cell(rowNumber, 1).Value = name;
        }

        workbook.SaveAs(filePath);
        return new DemoExportedFile(filePath, data.AuthorizedPreparerFileName);
    }

    private static void WriteHeader(IXLWorksheet worksheet, IReadOnlyList<string> columns)
    {
        for (var i = 0; i < columns.Count; i++)
        {
            worksheet.Cell(1, i + 1).Value = columns[i];
        }
    }

    private static string GetExportPath(string fileName, string? outputDirectory)
    {
        var directory = outputDirectory ?? Path.Combine(
            Path.GetTempPath(),
            "jet-demo",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, fileName);
    }
}
