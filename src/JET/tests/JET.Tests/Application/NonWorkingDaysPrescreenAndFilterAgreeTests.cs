using System.Text.Json;
using System.Text.Json.Nodes;
using JET.Infrastructure;
using Xunit;
using static JET.Tests.Application.TaiwanSmeScenarioSupport;

namespace JET.Tests.Application;

/// <summary>
/// 每週休息日不論設成哪幾天，第四步預篩選的「週末過帳」和第五步用週末過帳當條件的情境，命中的是同一批分錄。
/// 資料是 2025-03-03 星期一到 2025-03-09 星期日，每天一張兩列的傳票，傳票號碼就是星期的英文縮寫，預期值依星期手算。
/// 第五步有兩種寫法會用到每週休息日，一種是常用篩選條件的「週末過帳」，一種是欄位條件的「總帳日期在週末」，兩種都要測。
/// </summary>
public sealed class NonWorkingDaysPrescreenAndFilterAgreeTests
{
    [Fact]
    public async Task WeekendPosting_HitsTheSameEntriesInPrescreenAndInSavedScenarios_ForEachNonWorkingDaysSetting()
    {
        using var host = new HandlerTestHost();
        var projectId = await SetupOneVoucherPerWeekdayAsync(host);

        // 沒有設定時是週六與週日，命中兩張傳票共四列。
        await AssertSameHitsAsync(host, Keys("SAT:1,2;SUN:1,2"), expectedVouchers: 2);

        // 改成週五與週六（週日是 0，週五是 5，週六是 6）。星期日不再命中，星期五改成命中。
        await host.DispatchAsync("calendar.setNonWorkingDays", """{ "days": [5, 6] }""");
        await AssertSameHitsAsync(host, Keys("FRI:1,2;SAT:1,2"), expectedVouchers: 2);

        // 只有週三，命中一張傳票共兩列。
        await host.DispatchAsync("calendar.setNonWorkingDays", """{ "days": [3] }""");
        var revision = await AssertSameHitsAsync(host, Keys("WED:1,2"), expectedVouchers: 1);

        // 重新開啟案件之後，已儲存的兩個情境讀回的仍是週三那兩列。
        await host.DispatchAsync("project.releaseLock");
        var loaded = await host.DispatchAsync("project.load", JsonSerializer.Serialize(new { projectId }));
        Assert.Equal(revision, loaded.GetProperty("filterResultRef").GetProperty("revision").GetString());
        Assert.Equal(Keys("WED:1,2"), await ReadHitsAsync(host, 1, revision));
        Assert.Equal(Keys("WED:1,2"), await ReadHitsAsync(host, 2, revision));
    }

    /// <summary>
    /// 一次儲存一個情境的動作，以及開啟案件時用目前規則重算已儲存情境，這兩條路也要照案件的每週休息日。
    /// 每週休息日設成只有週三，手算的答案是週三那張傳票的兩列。
    /// </summary>
    [Fact]
    public async Task WeekendPosting_FollowsTheNonWorkingDays_WhenSavedOneScenarioAtATime_AndWhenRecalculatedOnOpening()
    {
        using var host = new HandlerTestHost();
        var projectId = await SetupOneVoucherPerWeekdayAsync(host);
        await host.DispatchAsync("calendar.setNonWorkingDays", """{ "days": [3] }""");

        JsonElement saved = default;
        foreach (var scenario in new[] { CommonCondition(), FieldCondition() })
        {
            saved = await host.DispatchAsync("filter.scenario.save", new JsonObject
            {
                ["populationScope"] = "auditPeriod",
                ["position"] = null,
                ["scenario"] = scenario
            }.ToJsonString());
        }

        var revision = saved.GetProperty("resultRef").GetProperty("revision").GetString()!;
        Assert.Equal(Keys("WED:1,2"), await ReadHitsAsync(host, 1, revision));
        Assert.Equal(Keys("WED:1,2"), await ReadHitsAsync(host, 2, revision));

        // 把兩個情境改成舊規則版本存下來的樣子。重新開啟案件時，存好的命中會清空，之後用目前規則重算。
        await RewriteDefinitionsAsOlderVersionAsync(host, projectId);
        await host.DispatchAsync("project.releaseLock");
        var loaded = await host.DispatchAsync("project.load", JsonSerializer.Serialize(new { projectId }));
        Assert.Equal("recalculated", loaded.GetProperty("filterScenarioCheck").GetProperty("status").GetString());
        var reloadedRevision = loaded.GetProperty("filterResultRef").GetProperty("revision").GetString()!;
        Assert.Equal(Keys("WED:1,2"), await ReadHitsAsync(host, 1, reloadedRevision));
        Assert.Equal(Keys("WED:1,2"), await ReadHitsAsync(host, 2, reloadedRevision));
    }

    private static JsonObject CommonCondition() =>
        OneRule("常用篩選條件的週末過帳", """{"type":"prescreen","prescreenKey":"weekendPosting"}""");

    private static JsonObject FieldCondition() =>
        OneRule("總帳日期在週末", """{"type":"fieldValue","field":"glDate","operator":"isWeekend"}""");

    /// <summary>2025-03-03 星期一到 2025-03-09 星期日，每天一張借貸各一列的傳票，傳票號碼是星期的英文縮寫。</summary>
    private static Task<string> SetupOneVoucherPerWeekdayAsync(HandlerTestHost host) =>
        InlineWorkbookProject.SetupAsync(host, builder =>
        {
            builder.WithColumns("傳票號碼", "傳票項次", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標");
            foreach (var (voucher, date) in new[]
            {
                ("MON", "2025-03-03"), ("TUE", "2025-03-04"), ("WED", "2025-03-05"), ("THU", "2025-03-06"),
                ("FRI", "2025-03-07"), ("SAT", "2025-03-08"), ("SUN", "2025-03-09")
            })
            {
                builder.AddRow(voucher, "1", date, "1101", "現金", "合成", 100, 1);
                builder.AddRow(voucher, "2", date, "4101", "銷貨收入", "合成", 100, 0);
            }
        }, validateForDownstream: true);

    private static async Task RewriteDefinitionsAsOlderVersionAsync(HandlerTestHost host, string projectId)
    {
        await using var connection = new SqliteProjectDatabase(new JetProjectFolder(host.ProjectsRoot)).CreateConnection(projectId);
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
            definition["logicVersion"] = "filter-2026-09-18-v15";
            definition.Remove("populationScope");
            await using var write = connection.CreateCommand();
            write.CommandText = "UPDATE filter_scenario SET definition_json = @definition WHERE scenario_id = @scenarioId;";
            write.AddWithValue("@definition", definition.ToJsonString());
            write.AddWithValue("@scenarioId", scenarioId);
            Assert.Equal(1, await write.ExecuteNonQueryAsync());
        }
    }

    /// <summary>
    /// 在目前的每週休息日設定下執行預篩選並讀「週末過帳」的明細頁，再預覽並儲存第五步的兩個情境後逐筆讀回命中分錄。
    /// 第四步、第五步的預覽筆數與儲存後讀回的分錄都要等於手算的答案。回傳這次儲存的情境版本。
    /// </summary>
    private static async Task<string> AssertSameHitsAsync(HandlerTestHost host, string[] expected, long expectedVouchers)
    {
        var prescreen = await host.DispatchAsync("prescreen.run");
        var rule = prescreen.GetProperty("rulePeriod").GetProperty("rules").EnumerateArray()
            .Single(item => item.GetProperty("key").GetString() == "weekendPosting");
        Assert.Equal(JsonValueKind.Null, rule.GetProperty("naReason").ValueKind);
        Assert.Equal(expected.Length, rule.GetProperty("hitLines").GetInt64());

        var page = await host.DispatchAsync("query.prescreenPage", """{ "ruleKey": "weekendPosting", "pageSize": 200 }""");
        Assert.Equal(JsonValueKind.Null, page.GetProperty("nextCursor").ValueKind);
        var prescreenHits = page.GetProperty("rows").EnumerateArray()
            .Select(row => row.GetProperty("voucherNumber").GetString() + "|" + row.GetProperty("lineItem").GetString())
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(expected, prescreenHits);

        var commonCondition = CommonCondition();
        var fieldCondition = FieldCondition();
        Assert.Equal((expected.LongLength, expectedVouchers), await PreviewAsync(host, commonCondition));
        Assert.Equal((expected.LongLength, expectedVouchers), await PreviewAsync(host, fieldCondition));

        var committed = await CommitAsync(host, commonCondition, fieldCondition);
        var revision = committed.GetProperty("resultRef").GetProperty("revision").GetString()!;
        var commonHits = await ReadHitsAsync(host, 1, revision);
        var fieldHits = await ReadHitsAsync(host, 2, revision);
        Assert.Equal(expected, commonHits);
        Assert.Equal(expected, fieldHits);
        Assert.Equal(prescreenHits, commonHits);
        Assert.Equal(prescreenHits, fieldHits);
        return revision;
    }
}
