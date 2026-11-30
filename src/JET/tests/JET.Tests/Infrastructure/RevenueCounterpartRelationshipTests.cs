using JET.Domain;
using JET.Infrastructure;
using JET.Tests.Infrastructure;
using Xunit;

namespace JET.Tests.Infrastructure;

/// <summary>
/// 驗證「未預期借貸組合」（unexpected_account_pair，否定面）與「收入無一般對方科目」（revenue_without_normal_counterpart）之間的
/// 重疊關係。兩者都挑「貸記 Revenue，而且同一張傳票沒有正常對方借方」的傳票，差別在對方科目的範圍：
/// 未預期借貸組合把 Cash 算成正常對方，收入無一般對方科目不算。所以未預期借貸組合的條件比較嚴，命中的傳票應該都包含在後者裡。
///
/// 兩者認定對方的金額另有一項差異。未預期借貸組合的正常對方借方要求
/// `amount_scaled > 0`（0 元不算已收到對價），收入無一般對方科目則用 `>= 0`。因此包含關係只在
/// 沒有零元正常對方借方時成立，ZERO 傳票是唯一而且刻意保留的例外。
///
/// 未預期借貸組合照舊版 R3 的寫法，另外要求同一張傳票至少有一筆金額大於 0 的分錄。這只會讓它命中的傳票變少，
/// 不影響上面的包含關係。
///
/// 測試資料有五種傳票：
///   CS（賒銷）：借 1131 Receivables，貸 4101 Revenue。有 Receivables 對方，兩條規則都不命中。
///   CASH（現銷）：借 1101 Cash，貸 4101 Revenue。只有未預期借貸組合把 Cash 算成對方，所以收入無一般對方科目命中，未預期借貸組合不命中。
///   NONE（無對方）：借 5101 Others，貸 4101 Revenue。沒有任何正常對方，兩條規則都命中。
///   ZERO（零元對方）：借 1131 Receivables 0 元、借 5101 Others 正金額，貸 4101 Revenue。
///        未預期借貸組合不把 0 元算成對方，而且傳票有正金額分錄，所以它命中，收入無一般對方科目則不命中。
///   ZNP（只有零元對方）：借 1131 Receivables 0 元，貸 4101 Revenue。整張傳票沒有正金額分錄，兩條規則都不命中。
/// </summary>
public sealed class RevenueCounterpartRelationshipTests : IDisposable
{
    private const int MoneyScale = 100;

    private const string FixtureSql =
        """
        INSERT INTO gl
            (batch_id, source_row_number, voucher_number, line_item, gl_date, approval_date,
             account_number, account_name, description, source_module, created_by, approved_by,
             is_manual, is_excluded, amount_scaled, debit_amount_scaled, credit_amount_scaled, dr_cr)
        VALUES
            ('b1', 1, 'CS',   '1', '2025-03-05', '2025-03-06', '1131', '應收帳款', '賒銷',   NULL, '王一', NULL, 0, 0, 10000,  10000, 0,     'DEBIT'),
            ('b1', 2, 'CS',   '2', '2025-03-05', '2025-03-06', '4101', '銷貨收入', '賒銷',   NULL, '王一', NULL, 0, 0, -10000, 0,     10000, 'CREDIT'),
            ('b1', 3, 'CASH', '1', '2025-03-05', '2025-03-06', '1101', '現金',     '現銷',   NULL, '王一', NULL, 0, 0, 20000,  20000, 0,     'DEBIT'),
            ('b1', 4, 'CASH', '2', '2025-03-05', '2025-03-06', '4101', '銷貨收入', '現銷',   NULL, '王一', NULL, 0, 0, -20000, 0,     20000, 'CREDIT'),
            ('b1', 5, 'NONE', '1', '2025-03-05', '2025-03-06', '5101', '銷貨成本', '無對方', NULL, '王一', NULL, 0, 0, 30000,  30000, 0,     'DEBIT'),
            ('b1', 6, 'NONE', '2', '2025-03-05', '2025-03-06', '4101', '銷貨收入', '無對方', NULL, '王一', NULL, 0, 0, -30000, 0,     30000, 'CREDIT'),
            ('b1', 7, 'ZERO', '1', '2025-03-05', '2025-03-06', '1131', '應收帳款', '零元對方', NULL, '王一', NULL, 0, 0, 0,      0,     0,     'DEBIT'),
            ('b1', 8, 'ZERO', '2', '2025-03-05', '2025-03-06', '4101', '銷貨收入', '零元對方', NULL, '王一', NULL, 0, 0, -40000, 0,     40000, 'CREDIT'),
            -- R3 要求傳票裡有金額大於 0 的分錄；ZERO 的應收借方是 0 元，
            -- 另有一筆正金額的其他科目借方，這張傳票是零元邊界的分歧點。
            ('b1', 9, 'ZERO', '3', '2025-03-05', '2025-03-06', '5101', '銷貨成本', '零元對方', NULL, '王一', NULL, 0, 0, 40000,  40000, 0,     'DEBIT'),
            ('b1', 10, 'ZNP', '1', '2025-03-05', '2025-03-06', '1131', '應收帳款', '只有零元對方', NULL, '王一', NULL, 0, 0, 0,      0,     0,     'DEBIT'),
            ('b1', 11, 'ZNP', '2', '2025-03-05', '2025-03-06', '4101', '銷貨收入', '只有零元對方', NULL, '王一', NULL, 0, 0, -50000, 0,     50000, 'CREDIT');

        -- 科目配對一律以 category_id 連到分類表，測試資料帶 category_id。
        INSERT INTO account_mapping
            (batch_id, source_row_number, account_number, account_name, standardized_category, category_id)
        VALUES
            ('am1', 1, '1131', '應收帳款', 'Receivables', 'builtin.receivables'),
            ('am1', 2, '1101', '現金',     'Cash', 'builtin.cash'),
            ('am1', 3, '5101', '銷貨成本', 'Others', 'builtin.others'),
            ('am1', 4, '4101', '銷貨收入', 'Revenue', 'builtin.revenue');
        """;

    private readonly TempProjectRoot _root = new();
    private readonly IFilterHitRepository _repository;
    private readonly string _projectId;

    public RevenueCounterpartRelationshipTests()
    {
        var folder = new JetProjectFolder(_root.Path);
        var database = new SqliteProjectDatabase(folder);
        _projectId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.GetProjectDirectory(_projectId));

        database.EnsureCreatedAsync(_projectId, CancellationToken.None).GetAwaiter().GetResult();

        using (var connection = database.CreateConnection(_projectId))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = FixtureSql;
            command.ExecuteNonQuery();
        }

        _repository = new LocalFilterHitRepository(database);
    }

    private static FilterConditionContext Context => new(MoneyScale, "2025-12-31", "2025-01-01", "2025-12-31");

    private async Task<IReadOnlyList<string>> HitDocumentsAsync(FilterConditionType type, string? prescreenKey)
    {
        var rule = new FilterConditionSpec(FilterJoin.And, type, prescreenKey, null, [],
            null, null);
        var scenario = new FilterScenarioSpec("關係測試", "R3⊆C",
            [new FilterGroupSpec(FilterJoin.And, [rule])]);
        var result = await _repository.PreviewAsync(_projectId, scenario, Context, CancellationToken.None);
        return result.PreviewRows
            .Select(r => r.VoucherNumber!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(d => d, StringComparer.Ordinal)
            .ToList();
    }

    [Fact]
    public async Task UnexpectedAccountPair_IsSubsetOfRevenueWithoutNormalCounterpart_ExceptZeroAmountCounterpart_AndCashSaleDiscriminates()
    {
        var unexpectedPair = await HitDocumentsAsync(FilterConditionType.Prescreen, PrescreenRuleKeys.UnexpectedAccountPair);
        var revenueWithoutCounterpart = await HitDocumentsAsync(FilterConditionType.RevenueWithoutNormalCounterpart, null);

        // 未預期借貸組合挑出沒有任何「正常對方且金額大於 0」的傳票：NONE、ZERO。
        Assert.Equal(["NONE", "ZERO"], unexpectedPair);
        // 收入無一般對方科目的對方不含現金，0 元借方仍算對方：CASH、NONE。
        Assert.Equal(["CASH", "NONE"], revenueWithoutCounterpart);

        // 包含關係：排除零元對方的傳票後，未預期借貸組合命中的傳票都在收入無一般對方科目裡。
        Assert.Subset(
            revenueWithoutCounterpart.ToHashSet(StringComparer.Ordinal),
            unexpectedPair.Where(static document => document != "ZERO").ToHashSet(StringComparer.Ordinal));
        // 現銷是刻意的判別點：收入無一般對方科目命中、未預期借貸組合不命中，因為現金只在未預期借貸組合的對方科目裡。
        Assert.Contains("CASH", revenueWithoutCounterpart);
        Assert.DoesNotContain("CASH", unexpectedPair);
        // 賒銷（有 Receivables 對方）兩者皆不命中。
        Assert.DoesNotContain("CS", revenueWithoutCounterpart);
        Assert.DoesNotContain("CS", unexpectedPair);
    }

    [Fact]
    public async Task ZeroAmountNormalCounterpart_OnlyBreaksUnexpectedAccountPair_NotRevenueCounterpartRule()
    {
        var unexpectedPair = await HitDocumentsAsync(FilterConditionType.Prescreen, PrescreenRuleKeys.UnexpectedAccountPair);
        var revenueWithoutCounterpart = await HitDocumentsAsync(FilterConditionType.RevenueWithoutNormalCounterpart, null);

        // 零元邊界只影響 unexpected_account_pair。0 元的應收借方不算正常對方，所以這張傳票仍算「收入貸記缺正常對方」。
        // 但「收入無一般對方科目」的借方判定是 `>= 0`，所以同一張傳票不命中它。
        Assert.Contains("ZERO", unexpectedPair);
        Assert.DoesNotContain("ZERO", revenueWithoutCounterpart);
        // 同樣只有 0 元應收借方，但整張傳票沒有金額大於 0 的分錄時，照舊版的寫法，未預期借貸組合不命中。
        Assert.DoesNotContain("ZNP", unexpectedPair);
        Assert.DoesNotContain("ZNP", revenueWithoutCounterpart);
    }

    public void Dispose() => _root.Dispose();
}
