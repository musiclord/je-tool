using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using JET.Domain;
using Xunit;

namespace JET.Tests.Application;

public sealed class CompletenessDiffPageTests(DemoProjectFixture fixture)
    : IClassFixture<DemoProjectFixture>
{
    [Fact]
    public async Task IncludeMatched_ReturnsBalancedAccountsWithPagingAndSearch()
    {
        const string action = "query.completenessDiffPage";
        var page = await fixture.Host.DispatchAsync(action, """{"includeMatched":true,"pageSize":1}""");
        var first = Assert.Single(page.GetProperty("rows").EnumerateArray());
        Assert.True(page.GetProperty("totalCount").GetInt64() > 1);
        Assert.Equal(first.GetProperty("tbAmount").GetDecimal(), first.GetProperty("glAmount").GetDecimal());
        Assert.Equal(0m, first.GetProperty("diff").GetDecimal());
        var number = first.GetProperty("accountNumber").GetString();
        Assert.False(string.IsNullOrWhiteSpace(number));
        var cursor = page.GetProperty("nextCursor").GetString();
        Assert.NotNull(cursor);
        var next = await fixture.Host.DispatchAsync(action,
            JsonSerializer.Serialize(new { includeMatched = true, pageSize = 1, cursor }));
        Assert.NotEqual(number, Assert.Single(next.GetProperty("rows").EnumerateArray()).GetProperty("accountNumber").GetString());
        var found = await fixture.Host.DispatchAsync(action,
            JsonSerializer.Serialize(new { includeMatched = true, search = number, sort = new { key = "accountNumber", direction = "desc" } }));
        Assert.Contains(found.GetProperty("rows").EnumerateArray(), row => row.GetProperty("accountNumber").GetString() == number);
    }

    [Fact]
    public async Task IncludeMatched_RejectsNonBoolean()
    {
        var error = await Assert.ThrowsAsync<JetActionException>(() => fixture.Host.DispatchAsync(
            "query.completenessDiffPage", """{"includeMatched":"false"}"""));
        Assert.Equal(JetErrorCodes.InvalidPayload, error.Code);
    }

    [Fact]
    public async Task WalkAllPages_EqualsFullSet_NoGapNoDupOrderStable()
    {
        var all = new List<string>();
        string? cursor = null;
        do
        {
            var page = await fixture.Host.DispatchAsync("query.completenessDiffPage",
                JsonSerializer.Serialize(new { cursor, pageSize = 200 }));
            foreach (var r in page.GetProperty("rows").EnumerateArray())
                all.Add(r.GetProperty("accountNumber").GetString()!);
            var nc = page.GetProperty("nextCursor");
            cursor = nc.ValueKind == JsonValueKind.Null ? null : nc.GetString();
        } while (cursor is not null);

        // gl 只取本期，tb 取全部，因為 TB 本身就是本期變動。這個算法和完整性 CTE 相同，期外的對照組不計入 gl 彙總。
        var total = await DemoProjectPipeline.QueryScalarAsync(fixture.Host, fixture.ProjectId,
            "WITH gl_by_account AS (SELECT account_number, SUM(amount_scaled) s FROM gl " +
            "  WHERE gl_date >= '2025-01-01' AND gl_date <= '2025-12-31' GROUP BY account_number), " +
            "tb_by_account AS (SELECT account_number, SUM(change_amount_scaled) s FROM tb GROUP BY account_number) " +
            "SELECT COUNT(*) FROM (" +
            " SELECT t.account_number FROM tb_by_account t LEFT JOIN gl_by_account g ON g.account_number=t.account_number " +
            "   WHERE COALESCE(g.s,0) <> t.s " +
            " UNION ALL " +
            " SELECT g.account_number FROM gl_by_account g LEFT JOIN tb_by_account t ON t.account_number=g.account_number " +
            "   WHERE t.account_number IS NULL AND g.s <> 0) x;");

        Assert.Equal(total, all.Count);
        Assert.Equal(all.Count, all.Distinct().Count());
        Assert.True(all.SequenceEqual(all.OrderBy(x => x, System.StringComparer.Ordinal)));
    }

    [Fact]
    public async Task MalformedCursor_ThrowsInvalidPayload()
    {
        // 傳入的 cursor 不是合法的 Base64、無法解碼時，要直接回報錯誤，不能默默當成第一頁處理。
        var ex = await Assert.ThrowsAsync<JetActionException>(() => fixture.Host.DispatchAsync(
            "query.completenessDiffPage",
            JsonSerializer.Serialize(new { cursor = "not-a-valid-base64-cursor!!!", pageSize = 200 })));

        Assert.Equal(JetErrorCodes.InvalidPayload, ex.Code);
    }

    [Fact]
    public async Task OmittedCursor_ReturnsFirstPage()
    {
        // 省略 cursor 時查詢第一頁，要正常回傳結果而不拋出例外。
        var page = await fixture.Host.DispatchAsync(
            "query.completenessDiffPage", JsonSerializer.Serialize(new { pageSize = 200 }));

        // 示範 TB 逐科目取本期 GL 同額彙總，
        // 兩張期外傳票不計入任一側，因此首頁固定沒有差異，也沒有下一頁。
        Assert.Equal(0, page.GetProperty("rows").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("nextCursor").ValueKind);
    }
}
