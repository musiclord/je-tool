using ClosedXML.Excel;
using JET.Application;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Infrastructure;

public sealed class DemoWorkbookWriterTests
{
    [Fact]
    public async Task WriteAuthorizedPreparer_WritesSingleColumnNames()
    {
        var writer = new DemoWorkbookWriter();
        var data = DemoDataFactory.Create();

        var file = await writer.WriteAuthorizedPreparerAsync(data, CancellationToken.None);

        Assert.Equal(data.AuthorizedPreparerFileName, file.FileName);
        Assert.True(File.Exists(file.FilePath));

        using var workbook = new XLWorkbook(file.FilePath);
        var ws = workbook.Worksheets.First();
        Assert.Equal(data.AuthorizedPreparerColumns[0], ws.Cell(1, 1).GetString());

        var names = ws.RowsUsed().Skip(1).Select(r => r.Cell(1).GetString()).ToList();
        Assert.Equal(data.AuthorizedPreparers.Count, names.Count);
        Assert.Equal(data.AuthorizedPreparers.OrderBy(x => x), names.OrderBy(x => x));
    }

    [Fact]
    public async Task WriteGl_IsMemoizedAcrossCalls()
    {
        var writer = new DemoWorkbookWriter();
        var data = DemoDataFactory.Create();

        var first = await writer.WriteGlAsync(data, CancellationToken.None);
        var second = await writer.WriteGlAsync(data, CancellationToken.None);

        Assert.Equal(first.FilePath, second.FilePath); // 同一行程只寫一次，重用同一個檔案
        Assert.True(File.Exists(first.FilePath));
    }

    [Fact]
    public async Task RunOwnedWriter_WithClosedFixtureData_WritesOnlyThatFixture()
    {
        using var root = new TempProjectRoot();
        var full = DemoDataFactory.Create();
        var fixture = full with
        {
            GlRows = full.GlRows.Take(4).ToArray(),
            TbRows = full.TbRows.Take(3).ToArray(),
        };
        var writer = new DemoWorkbookWriter(root.Path, fixture);

        var gl = await writer.WriteGlAsync(fixture, CancellationToken.None);
        var tb = await writer.WriteTbAsync(fixture, CancellationToken.None);

        using var glWorkbook = new XLWorkbook(gl.FilePath);
        using var tbWorkbook = new XLWorkbook(tb.FilePath);
        Assert.Equal(5, glWorkbook.Worksheets.First().RowsUsed().Count());
        Assert.Equal(4, tbWorkbook.Worksheets.First().RowsUsed().Count());
    }
}
