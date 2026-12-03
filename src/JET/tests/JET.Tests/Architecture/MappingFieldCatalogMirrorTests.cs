using System.Text.RegularExpressions;
using JET.Domain;
using Xunit;

namespace JET.Tests.Architecture;

public sealed class MappingFieldCatalogMirrorTests
{
    [Fact]
    public void GlMappingFields_MirrorCatalogExactly()
    {
        var frontend = ExtractFrontendSlots("GL_FIELDS");
        var expected = JetFieldCatalog.GlMappingUiSlots
            .Select(slot => ToMirrorSlot(slot, DatasetKind.Gl))
            .ToArray();

        Assert.NotEmpty(frontend);
        Assert.Equal(expected, frontend);
    }

    [Fact]
    public void TbMappingFields_MirrorCatalogExactly()
    {
        var frontend = ExtractFrontendSlots("TB_FIELDS");
        var expected = JetFieldCatalog.TbMappingUiSlots.Select(slot => ToMirrorSlot(slot, DatasetKind.Tb)).ToArray();

        Assert.NotEmpty(frontend);
        Assert.Equal(expected, frontend);
    }

    // amount 鏡射 JetFieldCatalog.AmountMappingKeys：第三步來源表只把配到這些位置的來源欄靠右。
    // report 鏡射配對位置所屬欄位在報告上的名稱 LegacyFieldName，金額的各種配對位置都屬於同一個欄位，名稱相同。
    private static MirrorSlot ToMirrorSlot(JetMappingSlot slot, DatasetKind dataset) =>
        new(
            slot.Key,
            slot.Label,
            slot.IsAlwaysRequired
                ? "always"
                : slot.RequiredModes.Count == 0
                    ? "optional"
                    : string.Join("|", slot.RequiredModes),
            slot.IsLiteral,
            JetFieldCatalog.AmountMappingKeys(dataset).Contains(slot.Key),
            (dataset == DatasetKind.Gl ? JetFieldCatalog.GlFields : JetFieldCatalog.TbFields)
                .Single(field => field.MappingSlots.Any(owned => owned.Key == slot.Key))
                .LegacyFieldName!);

    private static IReadOnlyList<MirrorSlot> ExtractFrontendSlots(string arrayName)
    {
        var source = ReadUiCore();
        var arrayMatch = Regex.Match(
            source,
            arrayName + @"\s*=\s*\[(?<body>.*?)\];",
            RegexOptions.Singleline);
        Assert.True(arrayMatch.Success, $"ui-core.js 找不到 {arrayName} 陣列。");

        var slots = new List<MirrorSlot>();
        foreach (Match objectMatch in Regex.Matches(arrayMatch.Groups["body"].Value, @"\{(?<body>[^{}]+)\}"))
        {
            var body = objectMatch.Groups["body"].Value;
            var key = RequiredStringProperty(body, "key");
            var label = RequiredStringProperty(body, "label");
            var requirement = ReadRequirement(body);
            var literal = Regex.IsMatch(body, @"\bliteral\s*:\s*true\b");
            var amount = Regex.IsMatch(body, @"\bamount\s*:\s*true\b");
            var report = RequiredStringProperty(body, "report");
            slots.Add(new MirrorSlot(key, label, requirement, literal, amount, report));
        }

        Assert.NotEmpty(slots);
        return slots;
    }

    private static string ReadRequirement(string body)
    {
        var single = Regex.Match(body, @"\breq\s*:\s*'(?<value>[^']+)'");
        if (single.Success)
        {
            return single.Groups["value"].Value;
        }

        var array = Regex.Match(body, @"\breq\s*:\s*\[(?<values>[^\]]*)\]");
        Assert.True(array.Success, $"mapping field 缺少可解析的 req：{{{body}}}");
        var modes = Regex.Matches(array.Groups["values"].Value, @"'(?<value>[^']+)'")
            .Cast<Match>()
            .Select(static match => match.Groups["value"].Value)
            .ToArray();
        Assert.NotEmpty(modes);
        return string.Join("|", modes);
    }

    private static string RequiredStringProperty(string body, string property)
    {
        var match = Regex.Match(body, $@"\b{Regex.Escape(property)}\s*:\s*'(?<value>[^']+)'");
        Assert.True(match.Success, $"mapping field 缺少可解析的 {property}：{{{body}}}");
        return match.Groups["value"].Value;
    }

    private static string ReadUiCore()
    {
        var path = Path.Combine(SolutionRoot(), "JET", "wwwroot", "js", "ui-core.js");
        Assert.True(File.Exists(path), $"找不到前端核心檔：{path}");
        return File.ReadAllText(path);
    }

    private static string SolutionRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "JET.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("向上尋不到 JET.slnx。");
    }

    private sealed record MirrorSlot(
        string Key,
        string Label,
        string Requirement,
        bool IsLiteral,
        bool IsAmount,
        string ReportName);
}
