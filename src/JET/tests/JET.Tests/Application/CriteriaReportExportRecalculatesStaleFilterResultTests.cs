using System.Text.Json;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 案件裡已儲存的篩選情境是舊規則版本存的，開啟案件時會整批改用目前規則，存好的篩選結果同時清空並標成過期。
/// 使用者這時不看任何篩選結果、直接匯出條件篩選報告，報告要先用目前規則重算每個情境，不能照清空的結果寫成沒有分錄符合。
/// 預期值依合成總帳手算。
/// </summary>
public sealed class CriteriaReportExportRecalculatesStaleFilterResultTests
{
    private const string OlderRuleVersion = "filter-2026-09-18-v15";

    [Fact]
    public async Task ExportRightAfterOpeningACaseSavedWithOlderRules_WritesTheRecalculatedHitsOfEachScenario()
    {
        using var host = new HandlerTestHost();
        // 三張借貸平衡的傳票共 8 列，另有 2 列沒有傳票號碼。「合成標記」是沒有配對的欄位，用來認出每一列。
        // 情境一只挑借方：有傳票號碼的是 A1、B1、C1 共 3 列，3 張傳票都有，明細工作表列出 3 張傳票的全部 8 列。
        // 情境二挑摘要含「調整」：有傳票號碼的是 A1、C1、C2、C3 共 4 列，在 JV-1 與 JV-3 這 2 張傳票，明細工作表列出這 2 張傳票的 5 列。
        // 沒有傳票號碼的 X1 是借方而且摘要含「調整」，兩個情境都符合。它算進分錄筆數，不算一張傳票，也不列在明細工作表，
        // 所以情境一的分錄筆數是 4、情境二是 5。X2 兩個情境都不符合。
        var projectId = await InlineWorkbookProject.SetupAsync(
            host,
            builder => builder
                .WithColumns("傳票號碼", "傳票日期", "核准日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標", "合成標記")
                .AddRow("JV-1", "2025-03-03", "2025-03-03", "1101", "現金", "調整分錄", "100", 1, "A1")
                .AddRow("JV-1", "2025-03-03", "2025-03-03", "4101", "收入", "一般", "100", 0, "A2")
                .AddRow("JV-2", "2025-03-04", "2025-03-04", "1101", "現金", "一般", "200", 1, "B1")
                .AddRow("JV-2", "2025-03-04", "2025-03-04", "4101", "收入", "一般", "150", 0, "B2")
                .AddRow("JV-2", "2025-03-04", "2025-03-04", "4101", "收入", "一般", "50", 0, "B3")
                .AddRow("JV-3", "2025-03-05", "2025-03-05", "1101", "現金", "調整", "300", 1, "C1")
                .AddRow("JV-3", "2025-03-05", "2025-03-05", "4101", "收入", "調整", "200", 0, "C2")
                .AddRow("JV-3", "2025-03-05", "2025-03-05", "4101", "收入", "調整", "100", 0, "C3")
                .AddRow(null, "2025-03-06", "2025-03-06", "1101", "現金", "調整", "40", 1, "X1")
                .AddRow(null, "2025-03-06", "2025-03-06", "4101", "收入", "一般", "40", 0, "X2"),
            validateForDownstream: true);
        await host.DispatchAsync("filter.commit", JsonSerializer.Serialize(new
        {
            scenarios = new object[]
            {
                new
                {
                    name = "只挑借方",
                    rationale = "合成情境一",
                    groups = new[] { new { join = "AND", conditions = new object[] { new { join = "AND", type = "drCrOnly", drCr = "debit" } } } }
                },
                new
                {
                    name = "摘要含調整",
                    rationale = "合成情境二",
                    groups = new[]
                    {
                        new
                        {
                            join = "AND",
                            conditions = new object[]
                            {
                                new { join = "AND", type = "fieldValue", field = "description", @operator = "contains", values = new[] { "調整" } }
                            }
                        }
                    }
                }
            }
        }));
        Assert.Equal(9, await ScalarAsync(host, projectId, "SELECT COUNT(*) FROM filter_hit;"));

        // 把兩個情境的定義改成舊規則版本存下來的樣子：版本是舊的，而且還沒有篩選範圍這個欄位。
        await RewriteDefinitionsAsOlderVersionAsync(host, projectId);

        // 使用者開啟這個案件。兩個情境整批改用目前規則，存好的篩選結果清空並標成過期。
        var loaded = await host.DispatchAsync("project.load", JsonSerializer.Serialize(new { projectId }));
        Assert.Equal("recalculated", loaded.GetProperty("filterScenarioCheck").GetProperty("status").GetString());
        Assert.True(loaded.GetProperty("staleState").GetProperty("filter").GetBoolean());
        Assert.Equal(0, await ScalarAsync(host, projectId, "SELECT COUNT(*) FROM filter_hit;"));
        Assert.Equal(1, await ScalarAsync(host, projectId, "SELECT filter_stale FROM result_stale_state WHERE singleton = 1;"));

        // 不先查任何篩選結果，直接匯出條件篩選報告。
        var exported = await host.DispatchAsync("export.criteriaSelectionReport", JsonSerializer.Serialize(new
        {
            validationResultId = loaded.GetProperty("validationResult").GetProperty("resultRef").GetProperty("resultId").GetString(),
            revision = loaded.GetProperty("filterResultRef").GetProperty("revision").GetString()
        }));
        var report = exported.GetProperty("publishedReport");
        Assert.False(report.GetProperty("stale").GetBoolean());

        using (var workbook = new XLWorkbook(report.GetProperty("fullPath").GetString()!))
        {
            // 摘要頁從第 5 列起一個情境一列，C 欄是符合條件的傳票數量，D 欄是符合條件的分錄筆數。
            // 情境有傳票號碼空白的分錄符合時，情境列的下方另有一列說明有幾筆沒有列入明細工作表。
            var summary = workbook.Worksheet("Summary Inforamtion");
            Assert.Equal("Criteria Selection 1", summary.Cell("A5").GetString());
            Assert.Equal((3, 4), (summary.Cell("C5").GetValue<long>(), summary.Cell("D5").GetValue<long>()));
            Assert.Equal("Criteria Selection 2", summary.Cell("A6").GetString());
            Assert.Equal((2, 5), (summary.Cell("C6").GetValue<long>(), summary.Cell("D6").GetValue<long>()));
            Assert.Equal("另有 1 筆分錄的傳票號碼空白，未列入明細表。", BlankVoucherNumberNote(summary, 1));
            Assert.Equal("另有 1 筆分錄的傳票號碼空白，未列入明細表。", BlankVoucherNumberNote(summary, 2));

            // 明細工作表列出符合條件的傳票的全部分錄，直接符合條件的那幾列在 Final_TAG 寫 Y。
            // 每個情境寫 Y 的列數加上傳票號碼空白的 1 筆，就是摘要頁的分錄筆數。
            Assert.Equal(
                [("A1", "Y"), ("A2", ""), ("B1", "Y"), ("B2", ""), ("B3", ""), ("C1", "Y"), ("C2", ""), ("C3", "")],
                TaggedRows(workbook.Worksheet("#Criteria Select 1")));
            Assert.Equal(
                [("A1", "Y"), ("A2", ""), ("C1", "Y"), ("C2", "Y"), ("C3", "Y")],
                TaggedRows(workbook.Worksheet("#Criteria Select 2")));
        }

        // 匯出時重算過，結果不再是過期的，存下的每個情境的符合筆數是 4 與 5。
        Assert.Equal(0, await ScalarAsync(host, projectId, "SELECT filter_stale FROM result_stale_state WHERE singleton = 1;"));
        Assert.Equal(4, await ScalarAsync(host, projectId,
            "SELECT COUNT(*) FROM filter_hit h JOIN filter_scenario s ON s.scenario_id = h.scenario_id WHERE s.position = 1;"));
        Assert.Equal(5, await ScalarAsync(host, projectId,
            "SELECT COUNT(*) FROM filter_hit h JOIN filter_scenario s ON s.scenario_id = h.scenario_id WHERE s.position = 2;"));
    }

    /// <summary>讀摘要頁上某個情境說明傳票號碼空白的那一列，回傳 B 欄的句子。這一列的 A 欄寫情境編號加「（說明）」。</summary>
    private static string BlankVoucherNumberNote(IXLWorksheet summary, int position) =>
        Assert.Single(summary.RowsUsed(), row => row.Cell(1).GetString() == $"Criteria Selection {position}（說明）")
            .Cell(2).GetString();

    /// <summary>讀明細工作表第 2 列起每一列的「合成標記」與 Final_TAG，照工作表上的列順序回傳。</summary>
    private static (string Tag, string FinalTag)[] TaggedRows(IXLWorksheet sheet)
    {
        int Column(string header) =>
            sheet.Row(1).CellsUsed().Single(cell => cell.GetString() == header).Address.ColumnNumber;
        var tagColumn = Column("合成標記");
        var finalTagColumn = Column("Final_TAG");
        var lastRow = sheet.LastRowUsed()!.RowNumber();
        return Enumerable.Range(2, lastRow - 1)
            .Select(row => (sheet.Cell(row, tagColumn).GetString(), sheet.Cell(row, finalTagColumn).GetString()))
            .ToArray();
    }

    private static async Task RewriteDefinitionsAsOlderVersionAsync(HandlerTestHost host, string projectId)
    {
        await using var connection = Database(host).CreateConnection(projectId);
        await connection.OpenAsync();
        var definitions = new List<(long ScenarioId, string DefinitionJson)>();
        await using (var read = connection.CreateCommand())
        {
            read.CommandText = "SELECT scenario_id, definition_json FROM filter_scenario ORDER BY position;";
            await using var reader = await read.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                definitions.Add((reader.GetInt64(0), reader.GetString(1)));
            }
        }

        Assert.Equal(2, definitions.Count);
        foreach (var (scenarioId, definitionJson) in definitions)
        {
            var definition = JsonNode.Parse(definitionJson)!.AsObject();
            definition["logicVersion"] = OlderRuleVersion;
            definition.Remove("populationScope");
            await using var write = connection.CreateCommand();
            write.CommandText = "UPDATE filter_scenario SET definition_json = @definition WHERE scenario_id = @scenarioId;";
            write.AddWithValue("@definition", definition.ToJsonString());
            write.AddWithValue("@scenarioId", scenarioId);
            Assert.Equal(1, await write.ExecuteNonQueryAsync());
        }
    }

    private static async Task<long> ScalarAsync(HandlerTestHost host, string projectId, string sql)
    {
        await using var connection = Database(host).CreateConnection(projectId);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static ILocalProjectDatabase Database(HandlerTestHost host) =>
        new SqliteProjectDatabase(new JetProjectFolder(host.ProjectsRoot));
}
