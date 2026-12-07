using System.Text.Json.Nodes;
using Xunit;

namespace JET.Tests.Architecture;

public sealed class LegacyFormCatalogTests
{
    // 舊版篩選條件的目錄（A 到 U 共 21 項）只放在測試夾具，給對照舊版的測試使用。
    // 正式的前端與後端程式都不讀這份目錄的代號。
    // 目錄裡的規則照舊版，G、H、I、J、T 的名稱與說明共有 7 處用語改成「總帳日期」與「GL」。
    internal static JsonObject ReadCatalog()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "JET.slnx"))) root = root.Parent;
        var path = Path.Combine(root!.FullName, "tests", "JET.Tests", "Fixtures", "legacy-form-2024-1210.json");
        Assert.True(File.Exists(path), "The retired 2024 entry catalogue must stay available as a test fixture, separate from the common filter cards.");
        return JsonNode.Parse(File.ReadAllText(path))!.AsObject();
    }

    [Fact]
    public void CatalogueCoversAllTwentyOneLettersAndFiveWorkbookExamples()
    {
        var catalog = ReadCatalog();
        Assert.Equal("je-form-2024-1210", catalog["id"]!.GetValue<string>());
        var conditions = catalog["conditions"]!.AsArray();
        Assert.Equal(Enumerable.Range('A', 21).Select(c => ((char)c).ToString()),
            conditions.Select(c => c!["letter"]!.GetValue<string>()));
        foreach (var condition in conditions)
        {
            Assert.False(string.IsNullOrWhiteSpace(condition!["label"]!.GetValue<string>()));
            Assert.False(string.IsNullOrWhiteSpace(condition["source"]!.GetValue<string>()));
            Assert.NotEmpty(condition["conditions"]!.AsArray());
        }
        Assert.Equal(new[] { "E+G+O", "E+O", "P+S", "D", "A+E+H+I" },
            catalog["examples"]!.AsArray().Select(c => c!["combination"]!.GetValue<string>()));
    }
}
