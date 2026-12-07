using System.Text.Json;
using JET.Application;
using JET.Domain;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 示範案件資料的建構不變量測試（基準資料不觸發規則、種子資料確定觸發規則）。
/// 不操作資料庫，只直接斷言資料物件，作為端到端規則比對測試（DemoRuleOracleTests）之前的快速檢查。
/// </summary>
public sealed class DemoDataFactoryTests
{
    // 第五步欄位條件的常用查法「較少使用的科目」「編製分錄較少的人員」加入時預設 11 筆以下（前端 ui-core.js 的 PRESCREEN_DEFAULTS）。
    // 第四步照舊版只列出依筆數排序的編製人員與科目彙總，不用 11 筆的門檻，所以後端沒有這個常數。
    // 範例資料仍照這個預設，安排編製分錄較少的人員與較少使用的科目。
    private const int FilterRareAccountAndPreparerDefaultMaxEntries = 11;

    [Fact]
    public void Create_ReturnsExactScale()
    {
        var data = DemoDataFactory.Create();

        Assert.Equal(DemoDataFactory.GlVoucherCount, data.GlRows.Select(r => r.VoucherNumber).Distinct().Count());
        Assert.Equal(DemoDataFactory.GlVoucherCount * DemoDataFactory.LinesPerVoucher, data.GlRows.Count);
        Assert.Equal(DemoDataFactory.TbAccountCount, data.TbRows.Count);
        Assert.Equal(DemoDataFactory.TbAccountCount, data.AccountMappingRows.Count);
    }

    [Fact]
    public void Create_IsDeterministic()
    {
        var first = JsonSerializer.Serialize(DemoDataFactory.Create());
        var second = JsonSerializer.Serialize(DemoDataFactory.Create());

        Assert.Equal(first, second);
    }

    [Fact]
    public void EveryVoucherBalanced_ExceptDesignedOutOfPeriodPair()
    {
        var data = DemoDataFactory.Create();

        var unbalanced = data.GlRows
            .GroupBy(r => r.VoucherNumber)
            .Where(v => v.Sum(r => r.IsDebit ? r.Amount : -r.Amount) != 0m)
            .ToList();

        // 唯一不平的是期外對照組（共 OutOfPeriodVouchers 張，gl_date 皆為 2026-01-05），刻意設計用來驗證
        // 期外的不平傳票不會被借貸不平測試算進去。兩張互為鏡像，所以整體借貸淨額仍為 0。
        Assert.Equal(DemoDataFactory.OutOfPeriodVouchers, unbalanced.Count);
        Assert.All(unbalanced, v => Assert.All(v, r =>
        {
            Assert.Equal(2026, r.GlDate.Year);
            Assert.Equal(1, r.GlDate.Month);
            Assert.Equal(5, r.GlDate.Day);
        }));
        Assert.Equal(0m, data.GlRows.Sum(r => r.IsDebit ? r.Amount : -r.Amount));
    }

    [Fact]
    public void AllGlDatesWithin2025_ExceptDesignedOutOfPeriodRows()
    {
        var data = DemoDataFactory.Create();

        var outOfPeriod = data.GlRows.Where(r => r.GlDate.Year != 2025).ToList();
        // 期外對照組共 OutOfPeriodVouchers 張、每張 LinesPerVoucher 列，日期皆為 2026-01-05，用來測試查核期間的界定。
        Assert.Equal(DemoDataFactory.OutOfPeriodVouchers * DemoDataFactory.LinesPerVoucher, outOfPeriod.Count);
        Assert.All(outOfPeriod, r =>
        {
            Assert.Equal(2026, r.GlDate.Year);
            Assert.Equal(1, r.GlDate.Month);
            Assert.Equal(5, r.GlDate.Day);
        });
        Assert.All(data.GlRows.Where(r => r.GlDate.Year == 2025), r => Assert.Equal(2025, r.GlDate.Year));
    }

    [Fact]
    public void TbTotalsAreDerivedFromInPeriodGl()
    {
        var data = DemoDataFactory.Create();

        // TB 本期變動只由本期（2025）的 GL 彙總而得。期外對照組不計入 TB，完整性測試 GL 那一側也一樣不算它。
        var inPeriod = data.GlRows.Where(r => r.GlDate.Year == 2025).ToList();
        var glDebit = inPeriod.Where(r => r.IsDebit)
            .GroupBy(r => r.AccountNumber).ToDictionary(g => g.Key, g => g.Sum(r => r.Amount));
        var glCredit = inPeriod.Where(r => !r.IsDebit)
            .GroupBy(r => r.AccountNumber).ToDictionary(g => g.Key, g => g.Sum(r => r.Amount));

        Assert.All(data.TbRows, tb =>
        {
            Assert.Equal(glDebit.GetValueOrDefault(tb.AccountNumber, 0m), tb.DebitTotal);
            Assert.Equal(glCredit.GetValueOrDefault(tb.AccountNumber, 0m), tb.CreditTotal);
            Assert.Equal(tb.OpeningBalance + tb.DebitTotal - tb.CreditTotal, tb.ClosingBalance);
        });
    }

    // ── 建構不變量：基準資料不觸發任何規則 ──

    [Fact]
    public void Baseline_NoAmountIsMillionMultiple_ExceptTrailingZerosSeed()
    {
        var data = DemoDataFactory.Create();

        // 金額為 1,000,000 整數倍（連續零尾數門檻為 6）的分錄，只能出現在金額為 2,000,000 的 R4 種子中。
        var millionMultiples = data.GlRows.Where(r => r.Amount % 1_000_000m == 0m).ToList();
        Assert.All(millionMultiples, r => Assert.Equal(2_000_000m, r.Amount));
        // 數量 = R4 種子的列數
        Assert.Equal(DemoDataFactory.TrailingZerosVouchers * DemoDataFactory.LinesPerVoucher, millionMultiples.Count);
    }

    [Fact]
    public void RareAccounts_AreExactlyThree_EachAtMostElevenEntries()
    {
        var data = DemoDataFactory.Create();

        var lowFreq = data.GlRows
            .GroupBy(r => r.AccountNumber)
            .Where(g => g.Count() <= FilterRareAccountAndPreparerDefaultMaxEntries)
            .ToList();

        Assert.Equal(DemoDataFactory.RareAccountCount, lowFreq.Count);
        Assert.Equal(
            DemoDataFactory.RareAccountCount * DemoDataFactory.RareAccountVouchersEach,
            lowFreq.Sum(g => g.Count()));
    }

    [Fact]
    public void RarePreparer_IsExactlyOne_Authorized_AtMostEleven()
    {
        var data = DemoDataFactory.Create();

        var lowFreq = data.GlRows
            .GroupBy(r => r.CreatedBy)
            .Where(g => g.Count() <= FilterRareAccountAndPreparerDefaultMaxEntries)
            .ToList();

        Assert.Single(lowFreq);
        Assert.Equal(DemoDataFactory.RarePreparer, lowFreq[0].Key);
        Assert.Contains(DemoDataFactory.RarePreparer, data.AuthorizedPreparers);
        Assert.Equal(DemoDataFactory.RarePreparerVouchers * DemoDataFactory.LinesPerVoucher, lowFreq[0].Count());
    }

    [Fact]
    public void NonAuthorizedPreparer_NotInList_AndAboveRareThreshold()
    {
        var data = DemoDataFactory.Create();

        Assert.DoesNotContain(DemoDataFactory.NonAuthorizedPreparer, data.AuthorizedPreparers);
        var entries = data.GlRows.Count(r => r.CreatedBy == DemoDataFactory.NonAuthorizedPreparer);
        Assert.True(entries > FilterRareAccountAndPreparerDefaultMaxEntries, $"非授權者列數應 > 11,實際 {entries}");
        Assert.Equal(DemoDataFactory.NonAuthorizedVouchers * DemoDataFactory.LinesPerVoucher, entries);
    }

    [Fact]
    public void SafeDescriptions_ContainNoSuspiciousKeyword()
    {
        var data = DemoDataFactory.Create();

        var keywords = SuspiciousKeywordDefaults.Defaults;
        var blankCount = data.GlRows.Count(r => string.IsNullOrWhiteSpace(r.Description));
        var keywordCount = data.GlRows.Count(r =>
            !string.IsNullOrWhiteSpace(r.Description) &&
            keywords.Any(k => r.Description.ToUpperInvariant().Contains(k.ToUpperInvariant())));

        // 兩個 +1 都來自期外對照組的兩張傳票：第一張的借方摘要含關鍵字，第二張的借方摘要是空白。這裡數的是原始資料，沒有先限定期間。
        Assert.Equal(DemoDataFactory.BlankDescriptionVouchers + 1, blankCount);
        Assert.Equal(DemoDataFactory.SuspiciousKeywordVouchers + 1, keywordCount);
    }

    [Fact]
    public void AuthorizedPreparers_AreSeven_AndExcludeNonAuthorized()
    {
        var data = DemoDataFactory.Create();

        Assert.Equal(7, data.AuthorizedPreparers.Count);
        Assert.DoesNotContain(DemoDataFactory.NonAuthorizedPreparer, data.AuthorizedPreparers);
    }

    [Fact]
    public void AccountMapping_CategoryCounts_MatchDerivation()
    {
        var data = DemoDataFactory.Create();
        var rows = data.AccountMappingRows;

        Assert.Equal(2, rows.Count(r => r.Category == AccountMappingCategories.Cash));
        Assert.Equal(2, rows.Count(r => r.Category == AccountMappingCategories.Receivables));
        Assert.Equal(1, rows.Count(r => r.Category == AccountMappingCategories.ReceiptInAdvance));
        Assert.Equal(3, rows.Count(r => r.Category == AccountMappingCategories.Revenue));
        Assert.Equal(
            DemoDataFactory.TbAccountCount - 2 - 2 - 1 - 3,
            rows.Count(r => r.Category == AccountMappingCategories.Others));
    }

    [Fact]
    public void ClientName_IsFixedFictitiousConstant()
    {
        var data = DemoDataFactory.Create();
        Assert.Equal(DemoDataFactory.ClientNameConst, data.ClientName);
        Assert.Equal("範例製造股份有限公司", data.ClientName);
    }

    [Fact]
    public void ProjectMetadata_CoversAudit2025Period()
    {
        var data = DemoDataFactory.Create();
        Assert.Equal("2025-01-01", data.PeriodStart);
        Assert.Equal("2025-12-31", data.PeriodEnd);
        Assert.Equal("2025-12-31", data.PrepStartDate);
    }
}
