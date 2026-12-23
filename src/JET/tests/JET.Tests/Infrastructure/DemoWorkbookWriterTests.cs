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

        Assert.Equal(first.FilePath, second.FilePath); // 同一個寫出物件收到同一份資料時只寫一次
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
        var writer = new DemoWorkbookWriter(root.Path);

        var gl = await writer.WriteGlAsync(fixture, CancellationToken.None);
        var tb = await writer.WriteTbAsync(fixture, CancellationToken.None);

        using var glWorkbook = new XLWorkbook(gl.FilePath);
        using var tbWorkbook = new XLWorkbook(tb.FilePath);
        Assert.Equal(5, glWorkbook.Worksheets.First().RowsUsed().Count());
        Assert.Equal(4, tbWorkbook.Worksheets.First().RowsUsed().Count());
    }

    [Fact]
    public async Task WriteTb_WritesTheDataPassedByTheCaller()
    {
        var full = DemoDataFactory.Create();
        var three = full with { TbRows = full.TbRows.Take(3).ToArray() };

        var file = await new DemoWorkbookWriter().WriteTbAsync(three, CancellationToken.None);

        using var workbook = new XLWorkbook(file.FilePath);
        Assert.Equal(4, workbook.Worksheets.First().RowsUsed().Count());
    }

    [Fact]
    public async Task WriteTb_DifferentData_KeepsSeparateFiles()
    {
        var writer = new DemoWorkbookWriter();
        var full = DemoDataFactory.Create();

        var two = await writer.WriteTbAsync(full with { TbRows = full.TbRows.Take(2).ToArray() }, CancellationToken.None);
        var five = await writer.WriteTbAsync(full with { TbRows = full.TbRows.Take(5).ToArray() }, CancellationToken.None);

        Assert.NotEqual(two.FilePath, five.FilePath);
        using var twoWorkbook = new XLWorkbook(two.FilePath);
        using var fiveWorkbook = new XLWorkbook(five.FilePath);
        Assert.Equal(3, twoWorkbook.Worksheets.First().RowsUsed().Count());
        Assert.Equal(6, fiveWorkbook.Worksheets.First().RowsUsed().Count());
    }

    [Fact]
    public async Task WriteTb_ConcurrentCallsForTheSameData_WriteOneFile()
    {
        var writer = new DemoWorkbookWriter();
        var full = DemoDataFactory.Create();
        var data = full with { TbRows = full.TbRows.Take(3).ToArray() };

        var files = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() => writer.WriteTbAsync(data, CancellationToken.None))));

        Assert.Single(files.Select(file => file.FilePath).Distinct(StringComparer.Ordinal));
    }
}
