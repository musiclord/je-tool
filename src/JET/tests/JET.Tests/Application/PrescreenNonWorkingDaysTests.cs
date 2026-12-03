using System.Text.Json;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 每週休息日改成不是預設的週六與週日之後，第四步預篩選的「週末過帳」照案件的設定挑分錄。
/// 資料是 2025-03-03 星期一到 2025-03-09 星期日，每天一張兩列的傳票，預期值依星期手算。
/// </summary>
public sealed class PrescreenNonWorkingDaysTests
{
    [Fact]
    public async Task WeekendPosting_FollowsTheNonWorkingDaysSetForTheCase()
    {
        using var host = new HandlerTestHost();
        await InlineWorkbookProject.SetupAsync(host, builder =>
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

        // 沒有設定時是週六與週日。
        Assert.Equal(["SAT:1", "SAT:2", "SUN:1", "SUN:2"], await WeekendPostingHitsAsync(host));

        // 改成週五與週六（週日是 0，週五是 5，週六是 6）。星期日不再命中，星期五改成命中。
        await host.DispatchAsync("calendar.setNonWorkingDays", """{ "days": [5, 6] }""");
        Assert.Equal(["FRI:1", "FRI:2", "SAT:1", "SAT:2"], await WeekendPostingHitsAsync(host));

        // 只有週三。
        await host.DispatchAsync("calendar.setNonWorkingDays", """{ "days": [3] }""");
        Assert.Equal(["WED:1", "WED:2"], await WeekendPostingHitsAsync(host));
    }

    /// <summary>執行預篩選，核對「週末過帳」的命中筆數和明細頁的列數相同，回傳明細頁列出的分錄。</summary>
    private static async Task<string[]> WeekendPostingHitsAsync(HandlerTestHost host)
    {
        var prescreen = await host.DispatchAsync("prescreen.run");
        var rule = prescreen.GetProperty("rulePeriod").GetProperty("rules").EnumerateArray()
            .Single(item => item.GetProperty("key").GetString() == "weekendPosting");
        Assert.Equal(JsonValueKind.Null, rule.GetProperty("naReason").ValueKind);

        var page = await host.DispatchAsync("query.prescreenPage", """{ "ruleKey": "weekendPosting", "pageSize": 200 }""");
        Assert.Equal(JsonValueKind.Null, page.GetProperty("nextCursor").ValueKind);
        var hits = page.GetProperty("rows").EnumerateArray()
            .Select(row => row.GetProperty("voucherNumber").GetString() + ":" + row.GetProperty("lineItem").GetString())
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(hits.Length, rule.GetProperty("hitLines").GetInt64());
        return hits;
    }
}
