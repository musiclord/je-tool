using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// query.infSamplePage 逐頁讀取測試。
/// validate.run 會改變狀態，所以每個測試自建 host，不共用唯讀的 fixture。
///
/// 測試方式結合狀態轉換（先由 validate.run 寫入樣本，再逐頁讀取）與獨立重算核對：
///   - 逐頁讀完的筆數要等於 inf_sample 最新一次驗證的列數，也等於 validate.run 回傳的
///     infSamplingTest.sampleSize。示範資料的 GL 至少有 59 筆，所以樣本數是 59。
///   - 用較小的 pageSize 走到續頁的程式路徑，並斷言借方、貸方、日期與人員的顯示欄都存在。
///   - 只讀最新一次驗證：跑兩次 validate.run 後，逐頁讀到的筆數仍等於單次的 sampleSize，不會把兩次的樣本加在一起。
/// </summary>
public sealed class InfSamplePageTests
{
    [Fact]
    public async Task WalkAllPages_EqualsLatestResultSample_WithDisplayColumns()
    {
        using var host = new HandlerTestHost();
        var ctx = await DemoProjectPipeline.SetupAsync(host, runValidation: false);
        var validate = await host.DispatchAsync("validate.run");
        var sampleSize = validate.GetProperty("infSamplingTest").GetProperty("sampleSize").GetInt64();
        Assert.True(sampleSize > 0); // 確認示範資料真的抽出樣本，避免 0 筆時也通過

        var keys = new List<string>();
        var firstRow = default(JsonElement);
        var sawRow = false;
        string? cursor = null;
        do
        {
            var page = await host.DispatchAsync("query.infSamplePage",
                JsonSerializer.Serialize(new { cursor, pageSize = 25 }));
            foreach (var r in page.GetProperty("rows").EnumerateArray())
            {
                if (!sawRow) { firstRow = r.Clone(); sawRow = true; }
                keys.Add($"{r.GetProperty("voucherNumber").GetString()}|{r.GetProperty("accountNumber").GetString()}|{r.GetProperty("glDate").GetString()}");
            }

            var nc = page.GetProperty("nextCursor");
            cursor = nc.ValueKind == JsonValueKind.Null ? null : nc.GetString();
        } while (cursor is not null);

        var sampleRows = await DemoProjectPipeline.QueryScalarAsync(host, ctx.ProjectId,
            "SELECT COUNT(*) FROM inf_sample;");

        // 逐頁讀到的筆數、表的列數與單次驗證的 sampleSize 三者相等，就確認了沒有漏讀或重複讀：keyset 以唯一的 entry_id
        // 升冪推進，不可能重複讀到同一列。這裡不另外用傳票號碼、科目與日期檢查是否重複，
        // 因為同一張傳票的多列會共用這三個值，這組值本來就不唯一。
        Assert.Equal(sampleSize, sampleRows);
        Assert.Equal(sampleSize, keys.Count);

        // 借方、貸方、日期與人員的顯示欄都要存在，這些欄位經過拆欄與 ToDisplay 轉換。
        Assert.True(sawRow);
        Assert.True(firstRow.TryGetProperty("debit", out _));
        Assert.True(firstRow.TryGetProperty("credit", out _));
        Assert.True(firstRow.TryGetProperty("approvalDate", out _));
        Assert.True(firstRow.TryGetProperty("createdBy", out _));
        Assert.True(firstRow.TryGetProperty("approvedBy", out _));
    }

    [Fact]
    public async Task WalkAllPages_AfterSecondValidateRun_LimitsToLatestResult()
    {
        // inf_sample 以 (result_id, entry_id) 為鍵，跨多次驗證累積，validate.run 不會清表。
        // 所以 infSamplePage 必須只讀最新一次 validate.run 的樣本，逐頁讀到的筆數要等於單次的 sampleSize，不能是累積的兩倍。
        using var host = new HandlerTestHost();
        var ctx = await DemoProjectPipeline.SetupAsync(host, runValidation: false);
        var first = await host.DispatchAsync("validate.run");
        var sampleSize = first.GetProperty("infSamplingTest").GetProperty("sampleSize").GetInt64();
        await host.DispatchAsync("validate.run"); // 第二次執行後，表裡累積了兩個 result_id 的樣本

        var accumulated = await DemoProjectPipeline.QueryScalarAsync(host, ctx.ProjectId,
            "SELECT COUNT(*) FROM inf_sample;");
        Assert.Equal(sampleSize * 2, accumulated); // 先確認表裡確實累積了兩次的樣本

        var walked = 0;
        string? cursor = null;
        do
        {
            var page = await host.DispatchAsync("query.infSamplePage",
                JsonSerializer.Serialize(new { cursor, pageSize = 200 }));
            walked += page.GetProperty("rows").EnumerateArray().Count();
            var nc = page.GetProperty("nextCursor");
            cursor = nc.ValueKind == JsonValueKind.Null ? null : nc.GetString();
        } while (cursor is not null);

        Assert.Equal(sampleSize, walked); // 只回最新一次驗證的樣本，筆數不會變成兩倍
    }
}
