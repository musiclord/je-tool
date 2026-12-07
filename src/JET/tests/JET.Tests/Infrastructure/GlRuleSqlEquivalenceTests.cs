using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using JET.Application;
using JET.Domain;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Infrastructure;

/// <summary>
/// GL 規則述詞的等價測試基底。
/// 預期值是用不超過 20 列的固定測試資料手算出來的，下方註解列出每條述詞預期命中的傳票。
/// 斷言比對的是命中哪幾張傳票，筆數剛好相同但命中的傳票不同時也會失敗。
/// </summary>
public abstract class GlRuleSqlEquivalenceTests
{
    /// <summary>
    /// 固定測試資料的設定是 MoneyScale=100、查核期間 2025-01-01 到 2025-12-31、期末財報準備日 2025-12-31，
    /// 假日 2025-10-10、補班日 2025-02-08。每張傳票有兩列，借貸互相沖銷：
    ///   D01 2025-03-05（三） 核准 03-06         摘要「進貨」          |100.00|
    ///   D02 2025-04-03（四） 核准 2026-01-12    摘要「調整分錄」      |1,000.00| 人工
    ///   D03 2025-06-07（六） 核准 2025-10-10    摘要 NULL 與「沖回」  |123.45|  旗標 NULL
    ///   D04 2025-10-10（五，假日） 核准 10-11（六） 摘要「例假日入帳」 |7.77|
    ///   D05 2025-02-08（六，補班） 核准 02-08   摘要「補班日傳票」    |5.00|   人工
    ///   D06 2025-05-14（三） 核准 05-15         摘要「整數金額」      |2,000,000.00|（6 個尾數 0，條件環境帶入 6 個 0）
    ///   D07 2026-01-05（一，期外） 核准 2025-12-22（一） 摘要「期外分錄」 |3.33|
    ///   D08 日期 NULL                           摘要「無日期」        |1.11|
    ///   D09 2025-07-09（三） 核准 07-10         摘要「零元測試」      借方 0 元、貸方 |0.50|
    ///   D10 2025-09-10（三） 核准 09-11         摘要「領料出庫」      借 5101 銷貨成本、貸 4101 銷貨收入 |333.33|
    /// 固定資料的科目配對是 1101 為 Cash、2201 為 Receivables、4101 為自訂分類（semantic role 為 revenue）、
    /// 5101 為 Others。4101 的 standardized_category 刻意寫成 Others。述詞如果比較的是顯示文字而不是 semantic role，
    /// 所有收入規則都會失敗，所以這組固定資料可以確認述詞是依 semantic role 判斷。
    /// 預篩選尾數規則的 0 的個數在正式流程中由 GL 算出，這組固定資料的條件環境帶入 6。
    /// 規則先取金額的整數部分，再對 10⁶ 取模，所以只有 D06 會命中，它的 |2,000,000.00| 整數部分是 2,000,000。
    /// 各條述詞預期命中的傳票：
    ///   prepPeriodApproval：{D02}
    ///   suspiciousKeywords：{D02}，摘要含「調整」
    ///   trailingZeros：{D06}，條件環境帶入 6 個 0。D02 的 1,000 只有 3 個 0，所以不命中
    ///   weekendPosting：{D03, D05}
    ///   weekendApproval：{D04, D05}，兩條週末規則都把補班日算在內
    ///   holidayPosting：{D04}
    ///   holidayApproval：{D03}
    ///   blankDescription：{D03}，摘要為 NULL 的那一列
    ///   unexpectedAccountPair（否定面）：{D10}，只標記貸方列。命中條件是貸方為 Revenue、同一張傳票沒有
    ///     「金額大於 0 的 Cash、Receivables 或 ReceiptInAdvance 借方」，而且傳票裡至少有一筆金額大於 0 的分錄。
    ///     D01、D02、D04 到 D06 都有正值的 Cash 借方當對方，所以不命中。D03 沒有 Revenue 貸方，也不命中。
    ///     D09 的 Cash 借方是 0 元，不算對方，但整張傳票沒有金額大於 0 的分錄，所以同樣不命中。
    /// </summary>
    protected const string FixtureSql =
        """
        INSERT INTO gl
            (batch_id, source_row_number, voucher_number, line_item, gl_date, approval_date,
             account_number, account_name, description, source_module, created_by, approved_by,
             is_manual, is_excluded, amount_scaled, debit_amount_scaled, credit_amount_scaled, dr_cr)
        VALUES
            ('b1', 1,  'D01', '1', '2025-03-05', '2025-03-06', '1101', '現金',     '進貨',       NULL, '王一', NULL, 0,    0, 10000,  10000, 0,      'DEBIT'),
            ('b1', 2,  'D01', '2', '2025-03-05', '2025-03-06', '4101', '銷貨收入', '進貨',       NULL, '王一', NULL, 0,    0, -10000, 0,     10000,  'CREDIT'),
            ('b1', 3,  'D02', '1', '2025-04-03', '2026-01-12', '1101', '現金',     '調整分錄',   NULL, '李二', NULL, 1,    0, 100000, 100000, 0,     'DEBIT'),
            ('b1', 4,  'D02', '2', '2025-04-03', '2026-01-12', '4101', '銷貨收入', '調整分錄',   NULL, '李二', NULL, 1,    0, -100000, 0,    100000, 'CREDIT'),
            ('b1', 5,  'D03', '1', '2025-06-07', '2025-10-10', '2201', '應付帳款', NULL,         NULL, '王一', NULL, NULL, 0, 12345,  12345, 0,      'DEBIT'),
            ('b1', 6,  'D03', '2', '2025-06-07', '2025-10-10', '1101', '現金',     '沖回',       NULL, '王一', NULL, NULL, 0, -12345, 0,     12345,  'CREDIT'),
            ('b1', 7,  'D04', '1', '2025-10-10', '2025-10-11', '1101', '現金',     '例假日入帳', NULL, '李二', NULL, 0,    0, 777,    777,   0,      'DEBIT'),
            ('b1', 8,  'D04', '2', '2025-10-10', '2025-10-11', '4101', '銷貨收入', '例假日入帳', NULL, '李二', NULL, 0,    0, -777,   0,     777,    'CREDIT'),
            ('b1', 9,  'D05', '1', '2025-02-08', '2025-02-08', '1101', '現金',     '補班日傳票', NULL, '王一', NULL, 1,    0, 500,    500,   0,      'DEBIT'),
            ('b1', 10, 'D05', '2', '2025-02-08', '2025-02-08', '4101', '銷貨收入', '補班日傳票', NULL, '王一', NULL, 1,    0, -500,   0,     500,    'CREDIT'),
            ('b1', 11, 'D06', '1', '2025-05-14', '2025-05-15', '1101', '現金',     '整數金額',   NULL, '李二', NULL, 0,    0, 200000000, 200000000, 0,     'DEBIT'),
            ('b1', 12, 'D06', '2', '2025-05-14', '2025-05-15', '4101', '銷貨收入', '整數金額',   NULL, '李二', NULL, 0,    0, -200000000, 0,    200000000, 'CREDIT'),
            ('b1', 13, 'D07', '1', '2026-01-05', '2025-12-22', '1101', '現金',     '期外分錄',   NULL, '王一', NULL, 0,    1, 333,    333,   0,      'DEBIT'),
            ('b1', 14, 'D07', '2', '2026-01-05', '2025-12-22', '4101', '銷貨收入', '期外分錄',   NULL, '王一', NULL, 0,    1, -333,   0,     333,    'CREDIT'),
            ('b1', 15, 'D08', '1', NULL,         NULL,         '1101', '現金',     '無日期',     NULL, '王一', NULL, 0,    1, 111,    111,   0,      'DEBIT'),
            ('b1', 16, 'D08', '2', NULL,         NULL,         '4101', '銷貨收入', '無日期',     NULL, '王一', NULL, 0,    1, -111,   0,     111,    'CREDIT'),
            ('b1', 17, 'D09', '1', '2025-07-09', '2025-07-10', '1101', '現金',     '零元測試',   NULL, '王一', NULL, 0,    0, 0,      0,     0,      'DEBIT'),
            ('b1', 18, 'D09', '2', '2025-07-09', '2025-07-10', '4101', '銷貨收入', '零元測試',   NULL, '王一', NULL, 0,    0, -50,    0,     50,     'CREDIT'),
            ('b1', 19, 'D10', '1', '2025-09-10', '2025-09-11', '5101', '銷貨成本', '領料出庫',   NULL, '王一', NULL, 0,    0, 33333,  33333, 0,      'DEBIT'),
            ('b1', 20, 'D10', '2', '2025-09-10', '2025-09-11', '4101', '銷貨收入', '領料出庫',   NULL, '王一', NULL, 0,    0, -33333, 0,     33333,  'CREDIT');

        INSERT INTO calendar_day (day_type, date) VALUES
            ('holiday', '2025-10-10'),
            ('makeup',  '2025-02-08');

        INSERT INTO account_category
            (category_id, label, ordinal, semantic_role, is_builtin, revision)
        VALUES
            ('custom.0123456789abcdef0123456789abcdef', 'Custom revenue', 5, 'revenue', 0, 1);

        -- 科目配對一律以 category_id 連到分類表，每一列都帶內建分類。
        INSERT INTO account_mapping
            (batch_id, source_row_number, account_number, account_name, standardized_category, category_id)
        VALUES
            ('am1', 1, '1101', '現金',     'Cash',        'builtin.cash'),
            ('am1', 2, '2201', '應付帳款', 'Receivables', 'builtin.receivables'),
            ('am1', 3, '4101', '銷貨收入', 'Others',      'custom.0123456789abcdef0123456789abcdef'),
            ('am1', 4, '5101', '銷貨成本', 'Others',      'builtin.others');
        """;

    protected const int MoneyScale = 100;

    protected abstract IFilterHitRepository Repository { get; }
    protected abstract string ProjectId { get; }

    // 所有規則共用同一個「只看納入測試的分錄」述詞。D07、D08 留在固定資料裡，用來確認未納入測試的列不會混進結果。
    private static FilterConditionContext Context => new(
        MoneyScale,
        "2025-12-31",
        "2025-01-01",
        "2025-12-31",
        PopulationScope: GlPopulationScope.AuditPeriod)
    {
        // 預篩選尾數規則的 0 的個數由 GL 算出，再由條件環境帶入。這組固定答案是照 6 個 0 設計的，所以這裡帶入 6。
        ZerosThreshold = 6
    };

    private static FilterScenarioSpec SingleRule(FilterConditionSpec rule) =>
        new("等價測試", "固定 fixture 的述詞等價斷言", [new FilterGroupSpec(FilterJoin.And, [rule])]);

    // 用畫面送出的條件寫法建立規則，走正式的解析。
    private static FilterConditionSpec Parsed(string rule) => FilterScenarioPayloadParser.Parse(
        JsonDocument.Parse($$"""{"groups":[{"conditions":[{{rule}}]}]}""").RootElement, MoneyScale).Groups[0].Conditions[0];

    private static FilterConditionSpec Prescreen(string key) =>
        new(FilterJoin.And, FilterConditionType.Prescreen, key, null, [], null, null);

    private async Task<IReadOnlyList<string>> HitDocumentsAsync(FilterConditionSpec rule)
    {
        var result = await Repository.PreviewAsync(ProjectId, SingleRule(rule), Context, CancellationToken.None);
        return result.PreviewRows
            .Select(r => r.VoucherNumber!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(d => d, StringComparer.Ordinal)
            .ToList();
    }

    [Theory]
    [InlineData(PrescreenRuleKeys.PrepPeriodApproval, new[] { "D02" })]
    [InlineData(PrescreenRuleKeys.SuspiciousKeywords, new[] { "D02" })]
    [InlineData(PrescreenRuleKeys.TrailingZeros, new[] { "D06" })]
    [InlineData(PrescreenRuleKeys.WeekendPosting, new[] { "D03", "D05" })]
    [InlineData(PrescreenRuleKeys.WeekendApproval, new[] { "D04", "D05" })]
    [InlineData(PrescreenRuleKeys.HolidayPosting, new[] { "D04" })]
    [InlineData(PrescreenRuleKeys.HolidayApproval, new[] { "D03" })]
    [InlineData(PrescreenRuleKeys.BlankDescription, new[] { "D03" })]
    public async Task PrescreenPredicate_FixedFixture_HitsExpectedDocuments(string key, string[] expectedDocs)
    {
        Assert.Equal(expectedDocs, await HitDocumentsAsync(Prescreen(key)));
    }

    [Fact]
    public async Task UnexpectedAccountPair_FixedFixture_HitsRevenueCreditWithoutCounterpart()
    {
        // 否定面與零元邊界：貸方為 Revenue，而且同一張傳票沒有任何
        // 「金額 > 0 的 Cash、Receivables 或 ReceiptInAdvance 借方」時才命中，只標記貸方列。
        // 照舊版的規則，傳票裡還要至少有一筆金額 > 0 的分錄。
        // D01、D02、D04 到 D06 都有正值的 Cash（1101）借方當對方，所以不命中。D03 沒有 Revenue 貸方，也不命中。
        // D09 的 Cash 借方是 0 元，不算對方，但整張傳票沒有正金額的分錄，所以同樣不命中。
        // D10 的借方是 5101（Others），沒有正常的對方，而且借方 333.33 是正金額，所以命中。
        Assert.Equal(
            ["D10"],
            await HitDocumentsAsync(Prescreen(PrescreenRuleKeys.UnexpectedAccountPair)));
    }

    [Fact]
    public async Task NonAuthorizedPreparer_EmptyAuthorizedList_HitsNothing()
    {
        // 這個測試繞過 Application 的驗證，直接執行非授權編製人員述詞。測試資料沒有任何 authorized_preparer 資料列。
        // 述詞前面靠 EXISTS 擋下這種情況：少了 EXISTS 前綴時，`created_by NOT IN (空集合)` 會變成 8 張有編製者的傳票全部命中。
        // 有前綴時整個述詞為 FALSE，命中 0 筆，和 prescreen.run 回報 na 的語意一致。這裡直接斷言結果為空。
        Assert.Empty(await HitDocumentsAsync(Prescreen(PrescreenRuleKeys.NonAuthorizedPreparer)));
    }

    // 特定金額尾數比對是看整數化金額的末 k 位是否和樣態相同，做法和舊版一致。k>=2 時，整數必須 >= 10^(k-1)。
    // 000000（k=6，下界 10^5）：D06 是 2,000,000，整數末 6 位是 000000，所以命中。D09 的次單位金額是 0.50 與 0，
    //   整數為 0，位數少於 6，字串比樣態短，長度不同所以不命中。
    // 000333：D10 的整數 333 只有 3 位，少於 6 位，和樣態不相等，所以結果是空集合。
    [Theory]
    [InlineData("000000", new[] { "D06" })]
    [InlineData("000333", new string[0])]
    public async Task TrailingDigits_FixedFixture_MajorUnitTailRequiresEnoughDigits(string pattern, string[] expectedDocs)
    {
        // 條件用「金額」的「整數尾數符合」。
        var rule = Parsed($$"""{"type":"fieldValue","field":"amount","operator":"endsWithDigits","values":["{{pattern}}"],"amountBasis":"absolute"}""");

        Assert.Equal(expectedDocs, await HitDocumentsAsync(rule));
    }

    [Fact]
    public async Task DrCrOnly_FixedFixture_CreditSideOnly()
    {
        var rule = new FilterConditionSpec(FilterJoin.And, FilterConditionType.DrCrOnly, null, null,
            [], "credit", null);

        var result = await Repository.PreviewAsync(ProjectId, SingleRule(rule), Context, CancellationToken.None);

        // 查核期間內每張傳票剛好有一列貸方，共 8 列、8 張傳票。D09 的 0 元列屬於借方側，所以不在結果裡。
        Assert.Equal(8, result.Count);
        Assert.All(result.PreviewRows, r => Assert.Equal("CREDIT", r.DrCr));
    }

    [Fact]
    public async Task ManualAuto_FixedFixture_NullFlagNeverMatches()
    {
        var rule = new FilterConditionSpec(FilterJoin.And, FilterConditionType.ManualAuto, null, null,
            [], null, true);

        // is_manual=1 的 D02 與 D05 命中。D03 的旗標是 NULL，條件設成 true 或 false 都不會命中它。
        Assert.Equal(["D02", "D05"], await HitDocumentsAsync(rule));
    }

    [Fact]
    public async Task AccountPairDebitAnchor_FixedFixture_OutputsAnchorAndCounterRows()
    {
        // 借方錨定 Receivables（2201）：只有 D03 含 Receivables 借方，應輸出錨定列與同傳票貸方列。
        var rule = new FilterConditionSpec(FilterJoin.And, FilterConditionType.AccountPair, null, null,
            [], null, null,
            PairMode: AccountPairModes.DebitAnchor)
        {
            // 用分類身分陣列表達這一組分類。
            DebitCategoryIds = [AccountCategoryBuiltIns.ReceivablesId]
        };

        var result = await Repository.PreviewAsync(ProjectId, SingleRule(rule), Context, CancellationToken.None);

        Assert.Equal(["D03"], result.PreviewRows.Select(r => r.VoucherNumber).Distinct().ToList());
        Assert.Equal(2, result.Count);
    }

    [Fact]
    public async Task AccountPairExact_FixedFixture_ZeroAmountDebitCountsAsDebitSide()
    {
        // 精確配對 Cash 借方與 Revenue 貸方：查核期間內除了 D03 與 D10，其他傳票都命中。
        // D09 的 0 元 Cash 借方屬於借方側，因為借方側的判定條件是 `>= 0`。條件改成 `>` 就會漏掉 D09。
        var rule = new FilterConditionSpec(FilterJoin.And, FilterConditionType.AccountPair, null, null,
            [], null, null,
            PairMode: AccountPairModes.Exact)
        {
            // 用分類身分陣列表達這一組分類。
            DebitCategoryIds = [AccountCategoryBuiltIns.CashId],
            CreditCategoryIds = [AccountCategoryBuiltIns.RevenueId]
        };

        Assert.Equal(
            ["D01", "D02", "D04", "D05", "D06", "D09"],
            await HitDocumentsAsync(rule));
    }

    [Fact]
    public async Task AccountPairExact_FixedFixture_NoQualifyingDocReturnsEmpty()
    {
        // Receivables 借方配 Revenue 貸方：D03 有 Receivables 借方但無 Revenue 貸方，結果為空集合。
        var rule = new FilterConditionSpec(FilterJoin.And, FilterConditionType.AccountPair, null, null,
            [], null, null,
            PairMode: AccountPairModes.Exact)
        {
            // 用分類身分陣列表達這一組分類。
            DebitCategoryIds = [AccountCategoryBuiltIns.ReceivablesId],
            CreditCategoryIds = [AccountCategoryBuiltIns.RevenueId]
        };

        var result = await Repository.PreviewAsync(ProjectId, SingleRule(rule), Context, CancellationToken.None);

        Assert.Equal(0, result.Count);
    }

    [Theory]
    [InlineData(2, new[] { "D01", "D02", "D06" })] // 整數部分是 10^2 的倍數：100.00、1,000.00、2,000,000.00
    [InlineData(3, new[] { "D02", "D06" })]        // 整數部分是 10^3 的倍數：1,000.00、2,000,000.00
    [InlineData(6, new[] { "D06" })]               // 固定預設 6：只剩 D06（|2,000,000.00| 為 10^6 整數倍）
    public async Task EndsWithZeroDigits_FixedFixture_FixedDigitsBoundaries(int digits, string[] expectedDocs)
    {
        // 條件寫成同一個子條件組裡的「整數尾數符合」N 個 0
        // 與「大於或等於 1」。
        var tail = new string('0', digits);
        var rule = Parsed($$"""{"type":"group","conditions":[{"type":"fieldValue","field":"amount","operator":"endsWithDigits","values":["{{tail}}"],"amountBasis":"absolute"},{"type":"fieldValue","field":"amount","operator":"greaterThanOrEqual","value":"1","amountBasis":"absolute"}]}""");

        Assert.Equal(expectedDocs, await HitDocumentsAsync(rule));
    }

    [Fact]
    public async Task LeftFoldJoin_FixedFixture_OrThenAndGroups()
    {
        // ((suspiciousKeywords OR trailingZeros)) AND (|金額| >= 1,500.00)
        // suspiciousKeywords 命中 {D02}，trailingZeros 帶入 6 個 0 命中 {D06}，兩者聯集是 {D02, D06}。
        // 再和 |金額| >= 1,500.00 的結果 {D06} 取交集，得到 {D06}，用來確認左折疊與群組 AND 的優先順序。
        var scenario = new FilterScenarioSpec("組合", "左折疊驗證",
        [
            new FilterGroupSpec(FilterJoin.And,
            [
                Prescreen(PrescreenRuleKeys.SuspiciousKeywords),
                Prescreen(PrescreenRuleKeys.TrailingZeros) with { Join = FilterJoin.Or }
            ]),
            new FilterGroupSpec(FilterJoin.And,
            [
                Parsed("""{"type":"fieldValue","field":"amount","operator":"greaterThanOrEqual","value":"1500","amountBasis":"absolute"}""")
            ])
        ]);

        var result = await Repository.PreviewAsync(ProjectId, scenario, Context, CancellationToken.None);

        Assert.Equal(["D06"], result.PreviewRows.Select(r => r.VoucherNumber).Distinct().ToList());
    }
}

/// <summary>SQLite provider 的等價測試子類別，在暫存的案件資料庫寫入固定測試資料。</summary>
public sealed class SqliteGlRuleSqlEquivalenceTests : GlRuleSqlEquivalenceTests, IDisposable
{
    private readonly TempProjectRoot _root = new();

    public SqliteGlRuleSqlEquivalenceTests()
    {
        var folder = new JetProjectFolder(_root.Path);
        var database = new SqliteProjectDatabase(folder);
        ProjectId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.GetProjectDirectory(ProjectId));

        database.EnsureCreatedAsync(ProjectId, CancellationToken.None).GetAwaiter().GetResult();

        using (var connection = database.CreateConnection(ProjectId))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = FixtureSql;
            command.ExecuteNonQuery();
        }

        Repository = new LocalFilterHitRepository(database);
    }

    protected override IFilterHitRepository Repository { get; }
    protected override string ProjectId { get; }

    public void Dispose() => _root.Dispose();
}
