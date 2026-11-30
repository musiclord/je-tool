using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace JET.Tests.Application;

/// <summary>合成預覽由真實 action 產生，固定答案要先通過。</summary>
public sealed partial class FrontendPreviewFixtureTests
{
    [Fact]
    public async Task DateAndAmountPreview_MatchesFixedAnswers_AndExportsOnRequest()
    {
        using var host = new HandlerTestHost();
        var projectId = await InlineWorkbookProject.SetupAsync(host, builder =>
        {
            builder.WithColumns("傳票號碼", "傳票項次", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標");
            foreach (var row in new[] { ("DEMO-A", "2025-12-20", 100), ("DEMO-B", "2025-12-28", 500) })
            {
                builder.AddRow(row.Item1, "1", row.Item2, "1000", "合成現金", "設計預覽合成資料", row.Item3, 1);
                builder.AddRow(row.Item1, "2", row.Item2, "2000", "合成往來", "設計預覽合成資料", row.Item3, 0);
            }
        }, validateForDownstream: true);
        await host.DispatchAsync("accountMapping.save", """
            {"changes":[{"accountNumber":"1000","categoryId":"builtin.cash"},{"accountNumber":"2000","categoryId":"builtin.receivables"}]}
            """);
        var accountPage = await host.DispatchAsync("query.accountMappingPage", "{\"pageSize\":100}");
        Assert.Equal(2, accountPage.GetProperty("rows").GetArrayLength());
        Assert.Equal("builtin.cash", accountPage.GetProperty("rows")[0].GetProperty("categoryId").GetString());
        var validation = await host.DispatchAsync("validate.run");
        await host.DispatchAsync("export.validationReports", JsonSerializer.Serialize(new
            { resultId = validation.GetProperty("resultRef").GetProperty("resultId").GetString() }));
        var prescreen = await host.DispatchAsync("prescreen.run");
        await host.DispatchAsync("export.prescreenReport", JsonSerializer.Serialize(new
            { resultId = prescreen.GetProperty("resultRef").GetProperty("resultId").GetString() }));
        var loaded = await host.DispatchAsync("project.load", JsonSerializer.Serialize(new { projectId }));
        var mappingProfiles = new JsonArray();
        foreach (var column in loaded.GetProperty("importState").GetProperty("gl").GetProperty("columns").EnumerateArray())
        {
            var sourceColumn = column.GetString()!;
            JsonElement profile = default;
            foreach (var codes in new[] { Array.Empty<string>(), new[] { "1", "0" } })
            {
                var payload = JsonSerializer.SerializeToElement(new
                { dataset = "gl", sourceColumn, limit = 50, comparisonValues = codes });
                profile = await host.DispatchAsync("mapping.valueProfile", payload.GetRawText());
                Assert.Equal(4, profile.GetProperty("blankCount").GetInt64() + profile.GetProperty("values")
                    .EnumerateArray().Sum(value => value.GetProperty("count").GetInt64()));
                mappingProfiles.Add(new JsonObject { ["payload"] = JsonNode.Parse(payload.GetRawText()), ["response"] = JsonNode.Parse(profile.GetRawText()) });
            }
            // 預先產生幾個明確列出的新增代碼例子。其他輸入仍然拒絕，不在 JS 裡另外重做大小寫或空白的規則。
            var sourceValues = profile.GetProperty("values").EnumerateArray().Select(value => value.GetProperty("value").GetString()!).ToArray();
            foreach (var code in new[] { "M", "ß", "SS" })
            {
                var payload = JsonSerializer.SerializeToElement(new
                { dataset = "gl", sourceColumn, comparisonOnly = true, comparisonValues = sourceValues.Append(code).ToArray() });
                var comparison = await host.DispatchAsync("mapping.valueProfile", payload.GetRawText());
                Assert.False(comparison.TryGetProperty("values", out _));
                mappingProfiles.Add(new JsonObject { ["payload"] = JsonNode.Parse(payload.GetRawText()), ["response"] = JsonNode.Parse(comparison.GetRawText()) });
            }
        }
        // 前端預覽用的這份情境是現行前端送出的形狀，編輯來源是第 2 版。
        var draft = JsonNode.Parse("""
            {"name":"日期與金額","rationale":"合成設計情境","groups":[{"join":"OR","matchScope":"row","conditions":[
              {"type":"fieldValue","field":"glDate","operator":"between","from":"2025-12-25","to":"2025-12-31","join":"AND","includeBlank":false},
              {"type":"fieldValue","field":"amount","operator":"between","from":"200","to":"800","amountBasis":"absolute","join":"AND","includeBlank":false}
            ]}],"editorOrigins":{"version":2,"groups":[{"cards":[null,null]}]}}
            """)!;
        var fixtures = new JsonArray();
        foreach (var empty in new[] { false, true })
        {
            var scenario = draft.DeepClone();
            if (empty) scenario["groups"]![0]!["conditions"]![1]!["from"] = "600";
            var request = new JsonObject { ["populationScope"] = "auditPeriod", ["scenario"] = scenario };
            var preview = await host.DispatchAsync("filter.preview", request.ToJsonString());
            Assert.Equal(empty ? 0 : 2, preview.GetProperty("scenario").GetProperty("count").GetInt64());
            request["pageSize"] = 50;
            var page = await host.DispatchAsync("query.filterVoucherPage", request.ToJsonString());
            Assert.Equal(empty ? 0 : 1, page.GetProperty("rows").GetArrayLength());
            JsonNode? detail = null;
            if (!empty)
            {
                Assert.Equal("DEMO-B", page.GetProperty("rows")[0].GetProperty("voucherNumber").GetString());
                request["voucherNumber"] = "DEMO-B";
                request["queryRevision"] = page.GetProperty("queryRevision").GetString();
                var rows = await host.DispatchAsync("query.filterVoucherRowsPage", request.ToJsonString());
                Assert.Equal(2, rows.GetProperty("rows").GetArrayLength());
                Assert.All(rows.GetProperty("rows").EnumerateArray(), row => Assert.True(row.GetProperty("isHit").GetBoolean()));
                detail = JsonNode.Parse(rows.GetRawText());
            }
            fixtures.Add(new JsonObject {
                ["id"] = empty ? "empty" : "matches", ["scenario"] = scenario.DeepClone(),
                ["preview"] = JsonNode.Parse(preview.GetRawText()), ["page"] = JsonNode.Parse(page.GetRawText()), ["detail"] = detail
            });
        }
        ExportPreviewBundle(loaded, accountPage, mappingProfiles, fixtures);
    }

    /// <summary>把這組合成資料另存成檔案的接點。沒有另外提供實作時，上面的呼叫不做任何事。</summary>
    static partial void ExportPreviewBundle(JsonElement loaded, JsonElement accountPage, JsonArray mappingProfiles, JsonArray fixtures);
}
