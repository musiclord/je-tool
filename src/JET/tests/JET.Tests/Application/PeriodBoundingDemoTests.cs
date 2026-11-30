using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 確認 GL 的期間界定：示範資料中的期外對照組是過帳日 2026-01-05 的兩張不平傳票
/// （見 <see cref="JET.Application.DemoDataFactory.OutOfPeriodVouchers"/>），一律不納入驗證、預篩選、INF 與完整性檢查。
///
/// 期外對照組固定有 4 列，是 2 張傳票各 2 行，gl_date=2026-01-05。這些列刻意帶有多個「若納入測試就會命中」的訊號：
/// 2 張借貸不平、1 列摘要空白、1 列 suspicious 關鍵字，以及 4 列核准日落在期外或在期末後核准。本測試先確認這 4 列
/// 確實已寫入投影，否則排除的斷言可能只是剛好通過。接著驗證各項命中數維持期內的原值。如果拿掉期間界定，讓 PeriodBounds
/// 永遠成立，這些斷言都會失敗。
/// <see cref="DemoRuleOracleTests"/> 核對期內的命中數，和本測試合起來，就涵蓋整份示範 GL 的預期命中數。
/// </summary>
public sealed class PeriodBoundingDemoTests
{
    [Fact]
    public async Task OutOfPeriodRows_ExistInProjection_ButExcludedFromEveryPopulation()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);

        // 先確認期外對照組確實已寫入投影，共有 4 列 gl_date=2026-01-05，避免後面的排除斷言只是剛好通過。
        var outOfPeriodRows = await DemoProjectPipeline.QueryScalarAsync(
            host, context.ProjectId,
            "SELECT COUNT(*) FROM gl WHERE gl_date > '2025-12-31';");
        Assert.Equal(4, outOfPeriodRows); // 2 張 × 2 行

        // 確認期外對照組確實帶有借貸不平的訊號：這 2 張期外傳票各自借貸不等，不受期間界定時 recount 應為 2。
        var unbalancedOutOfPeriod = await DemoProjectPipeline.QueryScalarAsync(
            host, context.ProjectId,
            "SELECT COUNT(*) FROM (SELECT voucher_number FROM gl " +
            "WHERE gl_date > '2025-12-31' GROUP BY voucher_number HAVING SUM(amount_scaled) <> 0) x;");
        Assert.Equal(2, unbalancedOutOfPeriod);

        var validate = await host.DispatchAsync("validate.run");
        var blankRecords = validate.GetProperty("blankRecordsTest");
        // 借貸不平：期外 2 張不平傳票已被排除，結果應為 0（未界定期間時為 2）。
        Assert.Equal(0, validate.GetProperty("voucherBalanceTest").GetProperty("unbalancedVoucherCount").GetInt64());
        // 完整性：期外 GL 不計入本期彙總，TB 也只有本期資料（BuildTbRows 限本期），所以不會出現假的差異，結果為 0。
        // 沒有界定期間時會出現差異科目。
        Assert.Equal(0, validate.GetProperty("completenessTest").GetProperty("diffAccountCount").GetInt64());
        // 空白摘要：期外的空白摘要列已被排除，維持 BlankDescriptionVouchers 的 18 列（未界定期間時為 19）。
        Assert.Equal(18, blankRecords.GetProperty("blankDescriptionCount").GetInt64());
        // 核准日不在期間：用核准日判斷是否命中，但只檢查 gl_date 在本期的分錄。
        // 命中 R1 的那組分錄過帳日在期內、核准日 2026-01-15 在期外，命中 40 列。期外對照組的過帳日與核准日都在期外，
        // 不納入測試，所以不計入（未界定期間時為 44）。
        // 也就是說，過帳日在期內而核准日在期外的分錄會納入測試並命中，過帳日在期外的分錄一律不納入。
        Assert.Equal(40, blankRecords.GetProperty("approvalDateNotInPeriodCount").GetInt64());

        var prescreen = await host.DispatchAsync("prescreen.run");
        // suspicious 關鍵字：期外那 1 列已被排除，維持 25 列（未界定期間時為 26）。
        Assert.Equal(25, prescreen.GetProperty("suspiciousKeywords").GetProperty("count").GetInt64());
        // 期末後核准：期外對照組的核准日 2026-01-20 雖然在期末當日或之後，但過帳日在期外、不納入測試，所以維持 40 列（未界定期間時為 44）。
        Assert.Equal(40, prescreen.GetProperty("prepPeriodApproval").GetProperty("count").GetInt64());

        // INF 抽樣：納入測試的分錄限本期，因此樣本不含任何期外列（未界定期間時可能抽中期外列）。
        var sampleOutOfPeriod = await DemoProjectPipeline.QueryScalarAsync(
            host, context.ProjectId,
            "SELECT COUNT(*) FROM inf_sample s " +
            "JOIN gl g ON g.entry_id = s.entry_id " +
            "WHERE g.gl_date > '2025-12-31';");
        Assert.Equal(0, sampleOutOfPeriod);
    }
}
