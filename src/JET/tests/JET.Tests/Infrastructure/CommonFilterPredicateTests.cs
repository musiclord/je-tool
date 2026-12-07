using JET.Domain;
using JET.Application;
using System.Text.Json;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Infrastructure;

/// <summary>
/// 常用篩選條件專用述詞的正確性測試，涵蓋季末前借記收入、收入無一般對方科目、收入之人工分錄、特定金額尾數，以及編製與核准同一人。
/// 另有兩個案例，一個是固定資產與費用組合的自訂分類子樹，另一個是期末日不在季底的情況。
/// 預期結果是手算的 9 張合成傳票，每張借貸各一列。斷言除了比對筆數，也逐一比對命中的傳票號碼。
/// </summary>
public sealed class CommonFilterPredicateTests
{
    // MoneyScale=100、查核期間 2025 全年、期末財報準備日 2025-12-31。
    // 科目分類：4101 Revenue、1131 Receivables、2251 Receipt in advance、1101 Cash、5101 Others。
    //   K01 2025-03-30  4101 借 500（建立甲、核准甲，自動）  | 1101 貸：季末前借記收入（Q1，X>=2），編製與核准同一人
    //   K02 2025-05-15  4101 借 600（建立乙、核准丙，人工）  | 1101 貸：收入的人工分錄，離季底很遠
    //   K03 2025-07-01  1131 借 700（建立甲，沒有核准人員）  | 4101 貸：收入在貸方、借方是應收，不命中收入無一般對方科目
    //   K04 2025-08-01  1101 借 800（建立乙、核准乙）        | 4101 貸：收入在貸方、借方是現金，「收入無一般對方科目」與「編製與核准同一人」都命中
    //   K05 2025-09-01  2251 借 900（建立丙，沒有核准人員）  | 4101 貸：收入在貸方、借方是預收，不命中收入無一般對方科目
    //   K06 2025-11-11  5101 借 1,999,999                    | 1101 貸：尾數 999999
    //   K07 2025-12-01  5101 借 3,000,000                    | 1101 貸：尾數 000000
    //   K08 2025-06-15  5101 借 0.39（整數部分 0）           | 1101 貸：次單位金額，依字尾比對規則不能命中 000000
    //   K09 2025-04-10  5101 借 39.00（整數部分 39）         | 1101 貸：位數不足，不能命中 6 位樣態 000039
    // 預期命中的傳票：
    //   revenueDebitNearQuarterEnd（X=2 或 3）：{K01}。K02 離季底很遠，K03 到 K05 的 4101 在貸方。
    //   revenueWithoutNormalCounterpart：{K04}。K03 借應收、K05 借預收，都被排除。
    //   manualRevenueEntry：{K02}，這是唯一 is_manual=1 的 4101 列。
    //   trailingDigits：999999 命中 {K06}，000000 命中 {K07}，000039 沒有命中。K08 的金額整數部分是 0，所以不能命中 000000，K09 則是位數不足。
    //   preparerEqualsApprover：{K01, K04}，核准人員與建立人員同名而且不是空白。
    private const string FixtureSql =
        """
        INSERT INTO gl
            (batch_id, source_row_number, voucher_number, line_item, gl_date, approval_date,
             account_number, account_name, description, source_module, created_by, approved_by,
             is_manual, amount_scaled, debit_amount_scaled, credit_amount_scaled, dr_cr)
        VALUES
            ('b1', 1,  'K01', '1', '2025-03-30', '2025-03-31', '4101', '銷貨收入', '季末借收入', NULL, '甲', '甲',  0, 50000,      50000,     0,         'DEBIT'),
            ('b1', 2,  'K01', '2', '2025-03-30', '2025-03-31', '1101', '現金',     '季末借收入', NULL, '甲', '甲',  0, -50000,     0,         50000,     'CREDIT'),
            ('b1', 3,  'K02', '1', '2025-05-15', '2025-05-16', '4101', '銷貨收入', '收入人工',   NULL, '乙', '丙',  1, 60000,      60000,     0,         'DEBIT'),
            ('b1', 4,  'K02', '2', '2025-05-15', '2025-05-16', '1101', '現金',     '收入人工',   NULL, '乙', '丙',  1, -60000,     0,         60000,     'CREDIT'),
            ('b1', 5,  'K03', '1', '2025-07-01', '2025-07-02', '1131', '應收帳款', '收入對應收', NULL, '甲', NULL,  0, 70000,      70000,     0,         'DEBIT'),
            ('b1', 6,  'K03', '2', '2025-07-01', '2025-07-02', '4101', '銷貨收入', '收入對應收', NULL, '甲', NULL,  0, -70000,     0,         70000,     'CREDIT'),
            ('b1', 7,  'K04', '1', '2025-08-01', '2025-08-02', '1101', '現金',     '收入對現金', NULL, '乙', '乙',  0, 80000,      80000,     0,         'DEBIT'),
            ('b1', 8,  'K04', '2', '2025-08-01', '2025-08-02', '4101', '銷貨收入', '收入對現金', NULL, '乙', '乙',  0, -80000,     0,         80000,     'CREDIT'),
            ('b1', 9,  'K05', '1', '2025-09-01', '2025-09-02', '2251', '預收貨款', '收入對預收', NULL, '丙', NULL,  0, 90000,      90000,     0,         'DEBIT'),
            ('b1', 10, 'K05', '2', '2025-09-01', '2025-09-02', '4101', '銷貨收入', '收入對預收', NULL, '丙', NULL,  0, -90000,     0,         90000,     'CREDIT'),
            ('b1', 11, 'K06', '1', '2025-11-11', '2025-11-12', '5101', '其他費用', '尾數九',     NULL, '甲', NULL,  0, 199999900,  199999900, 0,         'DEBIT'),
            ('b1', 12, 'K06', '2', '2025-11-11', '2025-11-12', '1101', '現金',     '尾數九',     NULL, '甲', NULL,  0, -199999900, 0,         199999900, 'CREDIT'),
            ('b1', 13, 'K07', '1', '2025-12-01', '2025-12-02', '5101', '其他費用', '尾數零',     NULL, '甲', NULL,  0, 300000000,  300000000, 0,         'DEBIT'),
            ('b1', 14, 'K07', '2', '2025-12-01', '2025-12-02', '1101', '現金',     '尾數零',     NULL, '甲', NULL,  0, -300000000, 0,         300000000, 'CREDIT'),
            -- K08：0.39（scale 100 → amount_scaled 39），主單位整數 0；買錯的取模會讓 0 % 10^6 = 0 誤命中 000000。
            ('b1', 15, 'K08', '1', '2025-06-15', '2025-06-16', '5101', '其他費用', '次單位金額', NULL, '甲', NULL,  0, 39,         39,        0,         'DEBIT'),
            ('b1', 16, 'K08', '2', '2025-06-15', '2025-06-16', '1101', '現金',     '次單位金額', NULL, '甲', NULL,  0, -39,        0,         39,        'CREDIT'),
            -- K09：39.00（amount_scaled 3900），主單位整數 39（2 位）；字尾語意下不得命中 6 位樣態 000039。
            ('b1', 17, 'K09', '1', '2025-04-10', '2025-04-11', '5101', '其他費用', '位數不足',   NULL, '甲', NULL,  0, 3900,       3900,      0,         'DEBIT'),
            ('b1', 18, 'K09', '2', '2025-04-10', '2025-04-11', '1101', '現金',     '位數不足',   NULL, '甲', NULL,  0, -3900,      0,         3900,      'CREDIT');

        UPDATE gl SET is_excluded = 0;

        -- 科目配對一律以 category_id 連到分類表，測試資料帶 category_id。
        INSERT INTO account_mapping
            (batch_id, source_row_number, account_number, account_name, standardized_category, category_id)
        VALUES
            ('am1', 1, '4101', '銷貨收入', 'Revenue', 'builtin.revenue'),
            ('am1', 2, '1131', '應收帳款', 'Receivables', 'builtin.receivables'),
            ('am1', 3, '2251', '預收貨款', 'Receipt in advance', 'builtin.receipt_in_advance'),
            ('am1', 4, '1101', '現金',     'Cash', 'builtin.cash'),
            ('am1', 5, '5101', '其他費用', 'Others', 'builtin.others');
        """;

    private const int MoneyScale = 100;
    [Theory]
    [InlineData("sqlite")]
    public async Task CustomPpeSubtree_ExcludesSeparateConstructionCategory(string provider)
    {
        const string categorySql = """
            INSERT INTO account_category (category_id,label,ordinal,semantic_role,is_builtin,revision,parent_category_id)
            VALUES ('custom.aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa','固定資產',10,'others',0,2,NULL),
                   ('custom.bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb','固定資產下層',11,'others',0,2,'custom.aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa'),
                   ('custom.cccccccccccccccccccccccccccccccc','營業費用',12,'others',0,2,NULL),
                   ('custom.dddddddddddddddddddddddddddddddd','在建工程',13,'others',0,2,NULL);
            INSERT INTO account_category_path (ancestor_id,descendant_id)
            VALUES ('custom.aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa','custom.aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa'),
                   ('custom.aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa','custom.bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb'),
                   ('custom.bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb','custom.bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb'),
                   ('custom.cccccccccccccccccccccccccccccccc','custom.cccccccccccccccccccccccccccccccc'),
                   ('custom.dddddddddddddddddddddddddddddddd','custom.dddddddddddddddddddddddddddddddd');
            UPDATE account_mapping SET category_id='custom.aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa' WHERE account_number='4101';
            UPDATE account_mapping SET category_id='custom.bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb' WHERE account_number='1131';
            UPDATE account_mapping SET category_id='custom.cccccccccccccccccccccccccccccccc' WHERE account_number='1101';
            UPDATE account_mapping SET category_id='custom.dddddddddddddddddddddddddddddddd' WHERE account_number='5101';
            UPDATE gl SET account_number='1101' WHERE voucher_number='K03' AND dr_cr='CREDIT';
            """;
        await using var fixture = await FilterPredicateProviderFixture.CreateLocalAsync(provider, FixtureSql + categorySql);
        using var json = JsonDocument.Parse("""
            {"source":"common","name":"借記固定資產且貸記費用","rationale":"合成分類固定答案","groups":[{"conditions":[{
            "type":"specialAccountCategoryPair","pairMode":"drAndCr","categorySelection":"subtree",
            "debitCategoryIds":["custom.aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"],
            "creditCategoryIds":["custom.cccccccccccccccccccccccccccccccc"]}]}]}
            """);
        var spec = FilterScenarioPayloadParser.Parse(json.RootElement, MoneyScale);
        var result = await fixture.Repository.PreviewAsync(fixture.ProjectId, spec, Context, CancellationToken.None);
        Assert.Equal(new[] { "K01", "K02", "K03" }, result.PreviewRows.Select(r => r.VoucherNumber).Distinct().Order());
        Assert.Equal(6, result.PreviewRows.Count);
    }

    [Theory]
    [InlineData("sqlite")]
    public async Task NonQuarterPeriodEnd_HitsRevenueDebit(string provider)
    {
        await using var fixture = await FilterPredicateProviderFixture.CreateLocalAsync(provider, FixtureSql);
        var result = await fixture.Repository.PreviewAsync(fixture.ProjectId,
            SingleRule(Rule(FilterConditionType.RevenueDebitNearQuarterEnd, windowDays: 5)),
            new FilterConditionContext(MoneyScale, "2025-05-15", "2025-01-01", "2025-05-15"), CancellationToken.None);
        Assert.Equal(new[] { "K01", "K02" }, result.PreviewRows.Select(r => r.VoucherNumber).Distinct().OrderBy(d => d));
    }

    private static FilterConditionContext Context => new(MoneyScale, "2025-12-31", "2025-01-01", "2025-12-31");

    private static FilterScenarioSpec SingleRule(FilterConditionSpec rule) =>
        new("卡片述詞", "固定 fixture 的命中身分斷言", [new FilterGroupSpec(FilterJoin.And, [rule])]);

    private static FilterConditionSpec Rule(
        FilterConditionType type, IReadOnlyList<string>? keywords = null, int? windowDays = null) =>
        new(FilterJoin.And, type, null, null, keywords ?? [], null, null, WindowDays: windowDays);

    // 「特定尾數」卡片加入的條件是「金額」的「整數尾數符合」，這裡經過正式的解析程式產生。
    private static FilterConditionSpec Tail(params string[] patterns) => FilterScenarioPayloadParser.Parse(JsonDocument.Parse(
        """{"groups":[{"conditions":[{"type":"fieldValue","field":"amount","operator":"endsWithDigits","amountBasis":"absolute","values":"""
        + JsonSerializer.Serialize(patterns) + "}]}]}").RootElement, MoneyScale).Groups[0].Conditions[0];

    [Theory]
    [InlineData("sqlite")]
    public async Task CommonFilterCardBoundaries_ExecuteOnBothLocalDatabases(string provider)
    {
        await using var fixture = await FilterPredicateProviderFixture.CreateLocalAsync(provider, FixtureSql);
        (FilterConditionSpec Rule, string[] Documents)[] cases =
        [
            // 邊界測試：X=1 只含季底當天 03-31，K01（03-30）不命中。X=2 含 03-30 到 03-31，K01 命中。
            // X=3 時 K02（05-15）仍然離每個季底都很遠，所以還是只有 K01。
            (Rule(FilterConditionType.RevenueDebitNearQuarterEnd, windowDays: 1), []),
            (Rule(FilterConditionType.RevenueDebitNearQuarterEnd, windowDays: 2), ["K01"]),
            (Rule(FilterConditionType.RevenueDebitNearQuarterEnd, windowDays: 3), ["K01"]),
            // K03 借應收、K05 借預收，都有一般對方科目而被排除。K04 借的是現金，沒有一般對方科目，所以命中。
            (Rule(FilterConditionType.RevenueWithoutNormalCounterpart), ["K04"]),
            // is_manual=1 的 Revenue 列只有 K02 一筆，其餘 4101 列都是 is_manual=0。
            (Rule(FilterConditionType.ManualRevenueEntry), ["K02"]),
            // 尾數比對和舊版一樣，把金額捨去小數取整數後，看最後 k 位是否和樣態相同。
            // 整數至少有 k 位才可能以 k 位樣態結尾。位數少於 k 時字串比樣態短，長度不同就不相等，
            // 所以 K08（整數 0）不命中 000000，K09（整數 39）只有 2 位，也不命中 000039。有多組樣態時，符合任一組就命中。
            // 這裡用「特定尾數」卡片加入的寫法。
            (Tail("999999"), ["K06"]),
            (Tail("000000"), ["K07"]),
            (Tail("999999","000000"), ["K06","K07"]),
            (Tail("000039"), []),
            // k=1 時任何整數都夠長，所以 K08（0.39，整數 0）對樣態 "0" 也會命中。
            // 比對只看數字本身，金額再小也不會被排除。
            (Tail("0"), ["K01","K02","K03","K04","K05","K07","K08"]),
            (Tail("9"), ["K06","K09"]),
            // K01 與 K04 的建立人員和核准人員同名，所以命中。K02 由乙建立、丙核准，所以不命中。其他傳票都沒有核准人員。
            (Rule(FilterConditionType.PreparerEqualsApprover), ["K01","K04"])
        ];
        foreach (var c in cases)
        {
            var result = await fixture.Repository.PreviewAsync(fixture.ProjectId, SingleRule(c.Rule), Context, CancellationToken.None);
            Assert.Equal(c.Documents, result.PreviewRows.Select(r=>r.VoucherNumber).Distinct().Order());
            Assert.Equal(c.Documents.Length, result.VoucherCount);
        }
    }
}
