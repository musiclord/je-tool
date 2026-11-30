using System.Text.Json;
using JET.Application;
using JET.Infrastructure;
using JET.Tests.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 用示範案件核對每條規則的命中數。完整建置示範案件後執行 prescreen.run 與 validate.run，
/// 確認每條規則的命中筆數都和 DemoDataFactory 為種子傳票定義的常數一致，並用直接查詢資料庫的
/// 獨立集合式 SQL 交叉重算。重算 SQL 和正式述詞同義但寫法不同，以免拿程式自己的結果驗證自己。
///
/// 固定的做法是建置示範案件，再逐條核對規則。每條規則有一列預期值的斷言，命中數以
/// gl 的列數計算（每張傳票固定 2 列，1 借 1 貸）。
///
/// 讀取的回應欄位已逐項對照 PrescreenRunHandler 與 ValidateRunHandler，計數都是 long，用 GetInt64 讀取。
/// prescreen 的計數鍵是 "&lt;rule&gt;.count"，validate 的計數鍵是 diffAccountCount、
/// unbalancedVoucherCount、blank*Count 與 approvalDateNotInPeriodCount。
/// </summary>
public sealed class DemoRuleOracleTests
{
    /// <summary>把種子傳票張數換算成命中分錄列數。每張傳票 2 列，借貸兩列都命中的規則，命中數是張數乘以 2。</summary>
    private static long Lines(int vouchers) => vouchers * DemoDataFactory.LinesPerVoucher;

    private static long Count(JsonElement prescreen, string key)
        => prescreen.GetProperty(key).GetProperty("count").GetInt64();

    private static string Status(JsonElement prescreen, string key)
        => prescreen.GetProperty(key).GetProperty("status").GetString()!;

    private static async Task<(JsonElement Prescreen, DemoProjectPipeline.Context Ctx)> RunPrescreenAsync(
        HandlerTestHost host)
    {
        // 完整建置示範案件：匯入 GL、TB、國定假日與補班日、授權編製人員清單與科目配對，並確認 GL 與 TB 的欄位配對。
        var ctx = await DemoProjectPipeline.SetupAsync(host);
        var prescreen = await host.DispatchAsync("prescreen.run");
        return (prescreen, ctx);
    }

    // ============================ 預篩選：逐規則精確命中 ============================

    [Fact]
    public async Task Prescreen_EveryRule_HitsExactOracleCount()
    {
        using var host = new HandlerTestHost();
        var (p, _) = await RunPrescreenAsync(host);

        // R1 期末後核准：同一張傳票的借貸兩列核准日相同，所以兩列都命中。
        Assert.Equal(Lines(DemoDataFactory.PrepPeriodApprovalVouchers), Count(p, "prepPeriodApproval"));
        // R2 摘要關鍵字：僅借方列命中（張數等於列數）。
        Assert.Equal((long)DemoDataFactory.SuspiciousKeywordVouchers, Count(p, "suspiciousKeywords"));
        // R3 未預期借貸組合（否定面）：貸方收入沒有正常的對方科目，借方費用是正金額分錄。第四步照舊版列出整張命中傳票，每張 2 列。
        Assert.Equal(Lines(DemoDataFactory.UnexpectedPairVouchers), Count(p, "unexpectedAccountPair"));
        // R4 連續零尾數：借貸金額皆為 2,000,000，兩列都會命中。
        Assert.Equal(Lines(DemoDataFactory.TrailingZerosVouchers), Count(p, "trailingZeros"));

        // 週末過帳與週末核准：過帳與核准分屬不同種子，各自以 postingCount 與 approvalCount 回報。
        Assert.Equal(
            Lines(DemoDataFactory.WeekendPostingVouchers),
            p.GetProperty("weekendActivity").GetProperty("postingCount").GetInt64());
        Assert.Equal(
            Lines(DemoDataFactory.WeekendApprovalVouchers),
            p.GetProperty("weekendActivity").GetProperty("approvalCount").GetInt64());

        // 假日過帳與假日核准：過帳與核准分屬不同種子。
        Assert.Equal(
            Lines(DemoDataFactory.HolidayPostingVouchers),
            p.GetProperty("holidayActivity").GetProperty("postingCount").GetInt64());
        Assert.Equal(
            Lines(DemoDataFactory.HolidayApprovalVouchers),
            p.GetProperty("holidayActivity").GetProperty("approvalCount").GetInt64());

        // descNull 摘要空白：僅借方列空白（張數等於列數）。
        Assert.Equal((long)DemoDataFactory.BlankDescriptionVouchers, Count(p, "blankDescription"));
        // 回溯過帳（backdatedPosting）是已停用的條件，預篩選結果沒有這一項。
        Assert.False(p.TryGetProperty("backdatedPosting", out _));
        // 非授權編製人員：同一傳票兩列的 created_by 相同，兩列都會命中。
        Assert.Equal(Lines(DemoDataFactory.NonAuthorizedVouchers), Count(p, "nonAuthorizedPreparer"));
        // 第四步照舊版沒有編製分錄較少的人員與使用較少的科目這兩條規則，預篩選結果沒有 rarePreparer 與 rareAccount。
        Assert.False(p.TryGetProperty("rarePreparer", out _));
        Assert.False(p.TryGetProperty("rareAccount", out _));
    }

    [Fact]
    public async Task Prescreen_EveryRule_StatusIsGreen()
    {
        using var host = new HandlerTestHost();
        var (p, _) = await RunPrescreenAsync(host);

        foreach (var key in new[]
        {
            "prepPeriodApproval", "suspiciousKeywords", "unexpectedAccountPair", "trailingZeros",
            "blankDescription", "nonAuthorizedPreparer"
            // 第四步照舊版沒有編製分錄較少的人員與使用較少的科目這兩條規則，不列 rarePreparer 與 rareAccount。
        })
        {
            Assert.Equal("V", Status(p, key));
        }

        // 彙總與雙計數的規則沒有單一的 count 欄位，所以另外逐一確認狀態是 V。
        Assert.Equal("V", p.GetProperty("weekendActivity").GetProperty("status").GetString());
        Assert.Equal("V", p.GetProperty("holidayActivity").GetProperty("status").GetString());
        Assert.Equal("V", p.GetProperty("preparerSummary").GetProperty("status").GetString());
        Assert.Equal("V", p.GetProperty("rareAccounts").GetProperty("status").GetString());
    }

    // ============================ 獨立重算交叉驗證（SQLite） ============================
    // 重算 SQL 和正式述詞同義，但不照抄 GlRulePredicates 的寫法，改用等價但形式不同的查詢。
    // 這樣可以同時確認 handler 的計數正確，以及種子資料確實產生設計好的命中筆數。

    [Fact]
    public async Task Prescreen_TrailingZeros_IndependentRecountMatches()
    {
        using var host = new HandlerTestHost();
        var (p, ctx) = await RunPrescreenAsync(host);

        // 正式述詞先取主單位整數再取餘數，這裡改用整數商乘回去的方式表達「主單位整數為 10^6 倍數」，
        // 寫法不同，也刻意不要求小數尾數為 0。主單位整數為 0 的列排除，而且只算查核期間內的分錄。
        var recount = await DemoProjectPipeline.QueryScalarAsync(
            host, ctx.ProjectId,
            "SELECT COUNT(*) FROM gl " +
            "WHERE gl_date BETWEEN '2025-01-01' AND '2025-12-31' " +
            "AND CAST(ABS(amount_scaled) / 10000 AS INTEGER) <> 0 " +
            "AND (CAST(ABS(amount_scaled) / 10000 AS INTEGER) / 1000000) * 1000000 " +
            "= CAST(ABS(amount_scaled) / 10000 AS INTEGER);");

        Assert.Equal(recount, Count(p, "trailingZeros"));
        Assert.Equal(Lines(DemoDataFactory.TrailingZerosVouchers), recount);
    }

    [Fact]
    public async Task Prescreen_NonAuthorizedPreparer_IndependentRecountMatches()
    {
        using var host = new HandlerTestHost();
        var (p, ctx) = await RunPrescreenAsync(host);

        // 正式述詞是 created_by 不是空的，而且不在授權編製人員清單（authorized_preparer.name）裡。這裡改用
        // LEFT JOIN 名單表、再篩選 name IS NULL 的 anti-join 寫法表達同一個集合，
        // 語意相同，只是把 NOT IN 換成 anti-join。示範資料唯一的非授權者是「未授權者」。
        var recount = await DemoProjectPipeline.QueryScalarAsync(
            host, ctx.ProjectId,
            "SELECT COUNT(*) FROM gl e " +
            "LEFT JOIN authorized_preparer a ON TRIM(e.created_by) = a.name " +
            "WHERE e.created_by IS NOT NULL AND TRIM(e.created_by) <> '' AND a.name IS NULL;");

        Assert.Equal(recount, Count(p, "nonAuthorizedPreparer"));
        Assert.Equal(Lines(DemoDataFactory.NonAuthorizedVouchers), recount);
    }

    // ============================ 反向檢查：非目標種子不影響其他規則 ============================

    [Fact]
    public async Task Prescreen_WeekendAndHoliday_AreIndependent_NoCrossContamination()
    {
        using var host = new HandlerTestHost();
        var (p, _) = await RunPrescreenAsync(host);

        // 週末種子（過帳與核准）用不是假日的週六，假日種子用落在平日的假日，兩者的計數不應互相疊加。
        // 如果週末種子誤落在假日，或假日種子誤落在週末，下面任一個斷言就會失敗。
        var weekend = p.GetProperty("weekendActivity");
        var holiday = p.GetProperty("holidayActivity");

        Assert.Equal(Lines(DemoDataFactory.WeekendPostingVouchers), weekend.GetProperty("postingCount").GetInt64());
        Assert.Equal(Lines(DemoDataFactory.HolidayPostingVouchers), holiday.GetProperty("postingCount").GetInt64());
        Assert.Equal(Lines(DemoDataFactory.WeekendApprovalVouchers), weekend.GetProperty("approvalCount").GetInt64());
        Assert.Equal(Lines(DemoDataFactory.HolidayApprovalVouchers), holiday.GetProperty("approvalCount").GetInt64());
    }

    // ============================ 驗證（validate.run）：預期值核對 ============================

    [Fact]
    public async Task Validate_CleanExceptDesignedBlankDescription()
    {
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host);
        var v = await host.DispatchAsync("validate.run");

        // V1 完整性：示範資料的 TB 由 GL 推導，所以差異科目數是 0。
        // 存入筆數與合計核對用的控制總數只在 GL 投影的同一個交易裡寫入。之後的 TB 投影不是它的上游，
        // 共用的結果失效處理不能把它清掉，所以完整流程確認 GL 與 TB 配對後，這項核對仍應成功。
        var completeness = v.GetProperty("completenessTest");
        Assert.Equal(0, completeness.GetProperty("diffAccountCount").GetInt64());
        var storedTotals = completeness.GetProperty("storedTotals");
        var rawPopulationRows =
            (long)DemoDataFactory.GlVoucherCount * DemoDataFactory.LinesPerVoucher;
        var excludedByPeriod =
            (long)DemoDataFactory.OutOfPeriodVouchers * DemoDataFactory.LinesPerVoucher;
        var glRows = rawPopulationRows - excludedByPeriod;
        Assert.Equal(
            glRows,
            storedTotals.GetProperty("eligibleSource").GetProperty("rowCount").GetInt64());
        Assert.Equal(
            glRows,
            storedTotals.GetProperty("gl").GetProperty("rowCount").GetInt64());
        Assert.True(storedTotals.GetProperty("rowCountMatch").GetBoolean());
        Assert.True(storedTotals.GetProperty("amountMatch").GetBoolean());

        var population = v.GetProperty("populationSummary");
        Assert.Equal(rawPopulationRows, population.GetProperty("raw").GetProperty("rowCount").GetInt64());
        Assert.Equal(
            glRows,
            population.GetProperty("gl").GetProperty("rowCount").GetInt64());
        var excluded = population.GetProperty("excluded");
        Assert.Equal(excludedByPeriod, excluded.GetProperty("rowCount").GetInt64());
        Assert.Equal(excludedByPeriod, excluded.GetProperty("byPeriodCount").GetInt64());
        Assert.Equal(0, excluded.GetProperty("byPostingStatusCount").GetInt64());

        // V2 借貸不平：每張種子傳票與一般傳票都平衡，所以是 0 筆。
        Assert.Equal(0, v.GetProperty("voucherBalanceTest").GetProperty("unbalancedVoucherCount").GetInt64());

        // V4 資料缺漏輔助檢視刻意安排了兩種情況：摘要空白（等於 blankDescription 種子），
        // 以及核准日不在期間（期末後核准種子共 20 張，核准日 2026-01-15 在期末之後，每張 2 列共 40 列）。空白科目與空白傳票號碼都是 0。
        // 「核准日不在期間」以核准日判定。
        var blankRecords = v.GetProperty("blankRecordsTest");
        Assert.Equal(
            (long)DemoDataFactory.BlankDescriptionVouchers,
            blankRecords.GetProperty("blankDescriptionCount").GetInt64());
        Assert.Equal(0, blankRecords.GetProperty("blankAccountNumberCount").GetInt64());
        Assert.Equal(0, blankRecords.GetProperty("blankVoucherNumberCount").GetInt64());
        Assert.Equal(
            2L * DemoDataFactory.PrepPeriodApprovalVouchers,
            blankRecords.GetProperty("approvalDateNotInPeriodCount").GetInt64());
    }

    [Fact]
    public async Task Validate_InfSampling_ReturnsRequestedSampleSize()
    {
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host);
        var v = await host.DispatchAsync("validate.run");

        // V3 INF 抽樣：GL 分錄數（14,000 列）遠大於樣本數，因此抽出正式報告預設的 59 筆。
        var inf = v.GetProperty("infSamplingTest");
        Assert.Equal("V", inf.GetProperty("status").GetString());
        Assert.Equal(59, inf.GetProperty("sampleSize").GetInt32());
    }
}
