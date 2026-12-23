using System.Text.Json;
using Xunit;

namespace JET.Tests.Application;

public sealed partial class ProcessingLogTests
{
    [Fact]
    public async Task CaseRecord_DifferentTextDelimiters_ListsEachDelimiterWithItsSource()
    {
        using var host = new HandlerTestHost(userFullName: Operator);
        var id = await CreatePbcCaseAsync(host);
        var first = Path.Combine(host.ProjectsRoot, "明細一.txt");
        var second = Path.Combine(host.ProjectsRoot, "明細二.txt");
        await File.WriteAllTextAsync(first, "單號,金額\nA,10\n");
        await File.WriteAllTextAsync(second, "單號\t金額\nB\t20\n");
        await host.DispatchAsync("import.gl.fromFile", JsonSerializer.Serialize(new
        {
            sources = new[]
            {
                new { filePath = first, encoding = "utf-8", headerRow = 1, delimiter = "," },
                new { filePath = second, encoding = "utf-8", headerRow = 1, delimiter = "\t" }
            }
        }));

        var text = Normalize(await File.ReadAllTextAsync(Path.Combine(host.ProjectsRoot, id, "案件記錄.txt")));
        var groups = Entry(text, "匯入 PBC-GL").Split("\n\n");
        var comma = Assert.Single(groups, group => group.Contains(Path.GetFileName(first), StringComparison.Ordinal));
        var tab = Assert.Single(groups, group => group.Contains(Path.GetFileName(second), StringComparison.Ordinal));
        Assert.Contains(ImportField(comma, "分隔符"), new[] { "逗號 ,", "逗號", "," });
        Assert.Equal("Tab", ImportField(tab, "分隔符"));
    }

    [Fact]
    public async Task CaseRecord_UppercaseAppendWithSpaces_ListsOnlyNewSourcesAndBothCounts()
    {
        using var host = new HandlerTestHost(userFullName: Operator);
        var id = await CreatePbcCaseAsync(host);
        var first = Path.Combine(host.ProjectsRoot, "原始.csv");
        var second = Path.Combine(host.ProjectsRoot, "追加.csv");
        await File.WriteAllTextAsync(first, "代號,金額\nA,10\n");
        await File.WriteAllTextAsync(second, "代號,金額\nB,20\nC,30\n");
        await host.DispatchAsync("import.tb.fromFile", JsonSerializer.Serialize(new { filePath = first }));
        var result = await host.DispatchAsync("import.tb.fromFile", JsonSerializer.Serialize(new { filePath = second, mode = " APPEND " }));
        Assert.Equal(2, result.GetProperty("addedRowCount").GetInt32());
        Assert.Equal(3, result.GetProperty("rowCount").GetInt32());

        var text = Normalize(await File.ReadAllTextAsync(Path.Combine(host.ProjectsRoot, id, "案件記錄.txt")));
        var entries = text.Split("■ 匯入 PBC-TB");
        Assert.Equal(3, entries.Length);
        Assert.Contains(Path.GetFileName(first), entries[1]);
        var appended = entries[2];
        Assert.Equal("加在原有資料之後", ImportField(appended, "匯入方式"));
        Assert.Equal("自動偵測", ImportField(appended, "分隔符"));
        Assert.DoesNotContain(Path.GetFileName(first), appended);
        Assert.Equal(Path.GetFileName(second), ImportField(appended, "來源 2"));
        Assert.Equal("2 筆", ImportField(appended, "這次加入"));
        Assert.Equal("3 筆", ImportField(appended, "PBC-TB 合計"));
    }

    private static string ImportField(string entry, string label)
    {
        var line = Assert.Single(entry.Split('\n', StringSplitOptions.TrimEntries),
            value => value.StartsWith(label + ":", StringComparison.Ordinal));
        return line[(label.Length + 1)..].Trim();
    }
}
