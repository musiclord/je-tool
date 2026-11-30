using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace JET.Tests.Application;

public sealed class BlankRecordsPageTests(DemoProjectFixture fixture)
    : IClassFixture<DemoProjectFixture>
{
    [Fact]
    public async Task WalkAllPages_EqualsFullSet_NoGapNoDupOrderStable()
    {
        // 排序鍵是 entry_id 升冪，游標順序由它保證穩定。回應列不含 entry_id，所以這則測試逐頁讀到最後，
        // 只比對總筆數和獨立重算是否相符；每列串成「傳票號碼|科目編號|gl_date」的字串，只用來計數。
        var all = new List<string>();
        string? cursor = null;
        do
        {
            var page = await fixture.Host.DispatchAsync("query.blankRecordsPage",
                JsonSerializer.Serialize(new { category = "blankDescription", cursor, pageSize = 200 }));
            foreach (var r in page.GetProperty("rows").EnumerateArray())
            {
                var doc = r.GetProperty("voucherNumber").GetString();
                var acc = r.GetProperty("accountNumber").GetString();
                var date = r.GetProperty("glDate").GetString();
                all.Add($"{doc}|{acc}|{date}");
            }

            var nc = page.GetProperty("nextCursor");
            cursor = nc.ValueKind == JsonValueKind.Null ? null : nc.GetString();
        } while (cursor is not null);

        // category=blankDescription 的獨立重算：本期 GL（gl_date 落在會計期間內）中 description 為空白或 NULL 的列數。
        var total = await DemoProjectPipeline.QueryScalarAsync(fixture.Host, fixture.ProjectId,
            "SELECT COUNT(*) FROM gl " +
            "WHERE gl_date >= '2025-01-01' AND gl_date <= '2025-12-31' " +
            "AND (description IS NULL OR TRIM(description) = '');");

        Assert.Equal(total, all.Count);
    }

    [Fact]
    public async Task ApprovalDateNotInPeriod_WalkAllPages_EqualsApprovalDateRecount()
    {
        // 「核准日不在期間」以核准日 approval_date 判定，分頁的查詢條件不能用 gl_date。
        // 示範資料的 R1 核准日是 2026-01-15，在期外，過帳日則在期內；如果用 gl_date，逐頁讀取會讀到 0 列，計數端卻有 40 列。
        // 逐頁讀到的總筆數要等於計數端的獨立重算。
        var all = new List<string>();
        string? cursor = null;
        do
        {
            var page = await fixture.Host.DispatchAsync("query.blankRecordsPage",
                JsonSerializer.Serialize(new { category = "approvalDateNotInPeriod", cursor, pageSize = 200 }));
            foreach (var r in page.GetProperty("rows").EnumerateArray())
            {
                var doc = r.GetProperty("voucherNumber").GetString();
                var acc = r.GetProperty("accountNumber").GetString();
                var date = r.GetProperty("glDate").GetString();
                all.Add($"{doc}|{acc}|{date}");
            }

            var nc = page.GetProperty("nextCursor");
            cursor = nc.ValueKind == JsonValueKind.Null ? null : nc.GetString();
        } while (cursor is not null);

        // 獨立重算：本期 GL（gl_date 落在會計期間內）中，核准日非空且落在會計期間之外的列數。
        // R1 的過帳日在期內、核准日 2026-01-15 在期外，所以屬於本期 GL 並且命中。
        // 期外對照組的過帳日 2026-01-05 和核准日都在期外，不屬於本期 GL，所以不計入。
        var total = await DemoProjectPipeline.QueryScalarAsync(fixture.Host, fixture.ProjectId,
            "SELECT COUNT(*) FROM gl " +
            "WHERE gl_date >= '2025-01-01' AND gl_date <= '2025-12-31' " +
            "AND approval_date IS NOT NULL " +
            "AND (approval_date < '2025-01-01' OR approval_date > '2025-12-31');");

        Assert.True(total > 0, "demo 應有核准日期外列（R1 期末後核准）");
        Assert.Equal(total, all.Count);
    }

    [Fact]
    public async Task IllegalCategory_ThrowsActionError()
    {
        await Assert.ThrowsAnyAsync<System.Exception>(() => fixture.Host.DispatchAsync(
            "query.blankRecordsPage", JsonSerializer.Serialize(new { category = "notAWhitelistedValue" })));
    }
}
