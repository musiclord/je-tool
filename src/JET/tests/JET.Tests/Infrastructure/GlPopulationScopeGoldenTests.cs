using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using JET.Application;
using JET.AuditCore;
using JET.Domain;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Infrastructure;

/// <summary>
/// revision 層級篩選範圍（populationScope）的固定答案測試，由 SQLite 的子類別執行。
/// 預期結果是依篩選條件的規則與投影後納入測試的分錄，從 21 列固定資料手算出來。
/// 每條斷言除了筆數，也逐一核對 voucher_number 與 line_item。
/// </summary>
public abstract class GlPopulationScopeGoldenTests
{
    protected const int MoneyScale = 10_000;

    /// <summary>
    /// 固定測試資料共 21 列，MoneyScale=10,000，查核期間 2025-01-01 到 2025-12-31。
    /// 下面說的狀態排除，是 gl_date 在查核期間內、但 is_excluded 是 1 的列，模擬過帳狀態不符而沒有納入測試的分錄。
    /// C01：Revenue 貸方納入測試，正常的 Receivables 對方一筆在期外、一筆狀態排除。
    ///      如果 counterpart 子查詢繞過「只看納入測試的分錄」，這張傳票就會讓測試失敗。
    ///      未預期借貸組合照舊版 R3 的寫法，另外要求同一張傳票在 GL 中有金額大於 0 的分錄。
    ///      C01 的正金額列都沒有納入測試，所以它不命中未預期借貸組合，藉此確認正金額子查詢也只看納入測試的分錄。
    /// F01 與 F02：同一科目各有一筆，F01 納入測試、F02 在期外，另有一筆狀態排除。用分錄筆數小於或等於 1 的條件確認頻率子查詢的範圍。
    /// N01：gl_date 是 NULL，固定不會成為查核期間內納入測試的分錄。
    /// ZP、ZN、ZSUB 是 1,000.99、-1,000.99、0.99，Z6 與 Z6N 是 1,000,000.1234 與 999,999.9999，
    /// 用來確認金額整數部分的尾零與固定六個 0 的邊界，只有小數的金額與零值不算。
    /// DIG 與 SHORT 是 -12,345.67 與 45.67，確認 trailingDigits 先取金額的整數部分，位數不足 k 位時不匹配。
    /// T1 有一列納入測試的命中列，另有期外、NULL 與狀態排除的伴隨列。T2 有一列納入測試的伴隨列，唯一的命中列在期外。
    /// 這兩張傳票用來確認高風險條件彙總的外層、命中結果與 voucherTotal 都套用相同的範圍。
    /// </summary>
    protected const string FixtureSql =
        """
        INSERT INTO gl
            (batch_id, source_row_number, voucher_number, line_item, gl_date, approval_date,
             account_number, account_name, description, source_module, created_by, approved_by,
             is_manual, is_excluded, amount_scaled, debit_amount_scaled, credit_amount_scaled, dr_cr)
        VALUES
            ('scope', 1,  'C01',   '1', '2025-06-30', '2025-06-30', '4100', '收入',     '跨期收入',             NULL, 'CrossPreparer', NULL, 1, 0, -2500000,    0,           2500000,   'CREDIT'),
            ('scope', 2,  'C01',   '2', '2026-01-01', '2026-01-01', '1200', '應收款',   '跨期正常對方',         NULL, 'CrossPreparer', NULL, 1, 1,  2500000,    2500000,     0,         'DEBIT'),
            ('scope', 3,  'F01',   '1', '2025-02-01', '2025-02-01', '6001', '較少使用科目', '期內較少使用科目',         NULL, 'FreqIn',        NULL, 0, 0,  777700,     777700,      0,         'DEBIT'),
            ('scope', 4,  'F02',   '1', '2024-12-31', '2024-12-31', '6001', '較少使用科目', '期外同科目',           NULL, 'FreqOut',       NULL, 0, 1,  888800,     888800,      0,         'DEBIT'),
            ('scope', 5,  'N01',   '1', NULL,         NULL,         '7000', '無日期',   NULL,                   NULL, 'NullDate',      NULL, 0, 1,  12300,      12300,       0,         'DEBIT'),
            ('scope', 6,  'ZP',    '1', '2025-03-01', '2025-03-01', '7101', '尾零正數', '主單位一千點九九',     NULL, 'ZeroPositive',  NULL, 0, 0,  10009900,   10009900,    0,         'DEBIT'),
            ('scope', 7,  'ZN',    '1', '2025-03-02', '2025-03-02', '7102', '尾零負數', '主單位負一千點九九',   NULL, 'ZeroNegative',  NULL, 0, 0, -10009900,   0,           10009900,  'CREDIT'),
            ('scope', 8,  'ZSUB',  '1', '2025-03-03', '2025-03-03', '7103', '次單位',   '零點九九',             NULL, 'SubUnit',       NULL, 0, 0,  9900,       9900,        0,         'DEBIT'),
            ('scope', 9,  'Z6',    '1', '2025-03-04', '2025-03-04', '7104', '六零命中', '一百萬點一二三四',     NULL, 'SixZerosHit',   NULL, 0, 0,  10000001234,10000001234, 0,         'DEBIT'),
            ('scope', 10, 'Z6N',   '1', '2025-03-05', '2025-03-05', '7105', '六零邊界', '九十九萬九千九百九九', NULL, 'SixZerosMiss',  NULL, 0, 0,  9999999999, 9999999999,  0,         'DEBIT'),
            ('scope', 11, 'DIG',   '1', '2025-04-01', '2025-04-01', '7201', '尾碼',     '負一萬二千三百四十五', NULL, 'DigitsLong',    NULL, 0, 0, -123456700,  0,           123456700, 'CREDIT'),
            ('scope', 12, 'SHORT', '1', '2025-04-02', '2025-04-02', '7202', '短尾碼',   '四十五點六七',         NULL, 'DigitsShort',   NULL, 0, 0,  456700,     456700,      0,         'DEBIT'),
            ('scope', 13, 'ZERO',  '1', '2025-04-03', '2025-04-03', '7203', '零值',     '零值不算尾零',         NULL, 'ZeroValue',     NULL, 0, 0,  0,          0,           0,         'DEBIT'),
            ('scope', 14, 'T1',    '1', '2025-05-01', '2025-05-01', '7301', '彙總',     'summary-hit-in',         NULL, 'TagOne',        NULL, 0, 0,  1000000,    1000000,     0,         'DEBIT'),
            ('scope', 15, 'T1',    '2', '2026-05-01', '2026-05-01', '7302', '彙總',     'summary-companion-out',  NULL, 'TagOne',        NULL, 0, 1,  2000000,    2000000,     0,         'DEBIT'),
            ('scope', 16, 'T2',    '1', '2025-05-02', '2025-05-02', '7303', '彙總',     'summary-companion-in',   NULL, 'TagTwo',        NULL, 0, 0,  3000000,    3000000,     0,         'DEBIT'),
            ('scope', 17, 'T2',    '2', '2026-05-02', '2026-05-02', '7304', '彙總',     'summary-hit-out',        NULL, 'TagTwo',        NULL, 0, 1,  4000000,    4000000,     0,         'DEBIT'),
            ('scope', 18, 'T1',    '3', NULL,         NULL,         '7305', '彙總',     'summary-companion-null', NULL, 'TagOne',        NULL, 0, 1,  12300,      12300,       0,         'DEBIT'),
            ('scope', 19, 'C01',   '3', '2025-07-01', '2026-01-15', '1200', '應收款',   '狀態排除正常對方',     NULL, 'CrossPreparer', NULL, 1, 1,  2500000,    2500000,     0,         'DEBIT'),
            ('scope', 20, 'F01',   '2', '2025-02-02', '2025-02-02', '6001', '較少使用科目', '狀態排除頻率列',       NULL, 'CrossPreparer', NULL, 0, 1,  999900,     999900,      0,         'DEBIT'),
            ('scope', 21, 'T1',    '4', '2025-05-03', '2025-05-03', '7306', '彙總',     'summary-hit-in',         NULL, 'TagOne',        NULL, 0, 1,  500000,     500000,      0,         'DEBIT');

        -- 科目配對一律以 category_id 連到分類表，測試資料帶 category_id。
        INSERT INTO account_mapping
            (batch_id, source_row_number, account_number, account_name, standardized_category, category_id)
        VALUES
            ('scope-map', 1, '4100', '收入',   'Revenue', 'builtin.revenue'),
            ('scope-map', 2, '1200', '應收款', 'Receivables', 'builtin.receivables'),
            ('scope-map', 3, '6001', '較少使用科目', 'Others', 'builtin.others');

        -- 條件組結果依條件組編號儲存，高風險條件彙總要從條件組定義表找顯示順序，彙總測試用的兩個條件組先登記定義。
        INSERT INTO filter_scenario (scenario_id, position, name, rationale, definition_json, saved_utc)
        VALUES
            (1, 1, 'summary-in',  'synthetic', '{}', '2026-10-31T00:00:00Z'),
            (2, 2, 'summary-out', 'synthetic', '{}', '2026-10-31T00:00:00Z');
        """;

    protected abstract IFilterHitRepository FilterRepository { get; }

    protected abstract IFilterHitMaterializer Materializer { get; }

    protected abstract IHighRiskSummaryRowPageRepository HighRiskSummaryRowRepository { get; }

    protected abstract IHighRiskSummaryVoucherPageRepository HighRiskSummaryVoucherRepository { get; }

    private protected abstract IValidationFactsPort ValidationFactsPort { get; }

    private protected abstract IPrescreenFactsPort PrescreenFactsPort { get; }

    protected abstract IBlankRecordsPageRepository BlankRecordsRepository { get; }

    protected abstract IHighRiskSummaryScenariosRepository HighRiskSummaryCountsRepository { get; }

    protected abstract string ProjectId { get; }

    [Fact]
    public async Task BlankGlDateDetection_IsSourceQualityOnly()
    {
        var plan = JetAuditProgram.Plan(new ValidationRequest(
            ProjectId,
            HasGlMapping: true,
            HasTbMapping: false,
            PeriodStart: "2025-01-01",
            PeriodEnd: "2025-12-31",
            MoneyScale: MoneyScale,
            SampleSeed: 48271,
            ResultId: "blank-date-run",
            GeneratedUtc: DateTimeOffset.UnixEpoch,
            SampleSize: 0));
        var result = await ValidationExecutionTestData.ExecuteForFactsAsync(ValidationFactsPort, plan, CancellationToken.None);

        Assert.Equal(2, result.SourceQualityFindingCount);
        Assert.Equal(0, result.BlankAccountNumberCount);
        Assert.Equal(0, result.BlankVoucherNumberCount);
        Assert.Equal(0, result.BlankDescriptionCount);
        Assert.Equal(0, result.ApprovalDateNotInPeriodCount);

    }

    [Fact]
    public async Task ValidationRules_UseGl_AndExposePartitionSummary()
    {
        var plan = JetAuditProgram.Plan(new ValidationRequest(
            ProjectId,
            HasGlMapping: true,
            HasTbMapping: false,
            PeriodStart: "2025-01-01",
            PeriodEnd: "2025-12-31",
            MoneyScale: MoneyScale,
            SampleSeed: 48271,
            ResultId: "effective-population-run",
            GeneratedUtc: DateTimeOffset.UnixEpoch,
            SampleSize: 100));

        var result = await ValidationExecutionTestData.ExecuteForFactsAsync(ValidationFactsPort, plan, CancellationToken.None);

        Assert.Equal(21, result.PopulationSummary.Raw.RowCount);
        Assert.Equal(12, result.PopulationSummary.Gl.RowCount);
        Assert.Equal(9, result.PopulationSummary.Excluded.RowCount);
        Assert.Equal(
            result.PopulationSummary.Raw.RowCount,
            result.PopulationSummary.Gl.RowCount + result.PopulationSummary.Excluded.RowCount);
        Assert.Equal(12, result.AmountBinCounts.Sum(bin => bin.Count));
        Assert.Equal(11, result.UnbalancedVoucherCount);
        Assert.Equal(12, result.InfSampleCount);
        Assert.Equal(2, result.SourceQualityFindingCount);
    }

    [Fact]
    public async Task PrescreenRulesAndSummaries_UseGl()
    {
        var plan = JetAuditProgram.Plan(new PrescreenRequest(
            ProjectId: ProjectId,
            HasGlMapping: true,
            PeriodStart: "2025-01-01",
            PeriodEnd: "2025-12-31",
            MoneyScale: MoneyScale,
            SampleSeed: 48_271,
            ResultId: "effective-prescreen-run",
            GeneratedUtc: DateTimeOffset.UnixEpoch,
            PrepStartDate: "2025-12-31",
            // 不帶可用欄位清單就不檢查欄位，等同核准日與建立人員兩欄都可用。
            AvailableGlFields: null,
            HasHolidays: false,
            HasAccountMapping: true,
            HasRevenue: true,
            HasCounterpart: true,
            HasAuthorizedPreparers: false,
            NonWorkingDays: [0, 6])
        {
            // 0 的個數照舊版由 GL 算出，請求要帶 0 的個數。這則測試直接建立請求並帶入 6 個，從 GL 算出個數的部分另由 PrescreenRunHandlerTests 核對。
            ZerosThreshold = 6
        });

        var result = await PrescreenFactsPort.ExecuteAsync(plan, CancellationToken.None);

        Assert.Equal(0, result.PrepPeriodApprovalCount);
        // C01 的正金額列都不在 GL 中，所以照舊版 R3 的寫法，它不命中未預期借貸組合。
        Assert.Equal(0, result.UnexpectedAccountPairCount);
        Assert.Equal(12, result.TotalEntryCount);
        Assert.Equal(12, result.TotalPreparerCount);
        Assert.Equal(12, result.Preparers.Sum(row => row.EntryCount));
        Assert.Equal(12, result.DistinctAccountCount);
        Assert.Equal(12, result.Accounts.Sum(row => row.EntryCount));
    }

    // 0 的個數照舊版由 GL 算出、跟著條件環境帶入。這組合成資料直接組條件環境，固定帶 6 個，
    // 用來測尾零規則的六個 0 邊界。沒有個數時會明確丟出例外。
    private static FilterConditionContext RuleContext(GlPopulationScope scope) =>
        new(MoneyScale, null, "2025-01-01", "2025-12-31", PopulationScope: scope) { ZerosThreshold = 6 };

    private static GlPopulationContext PopulationContext(GlPopulationScope scope) =>
        new(scope, "2025-01-01", "2025-12-31");

    private static FilterConditionSpec Rule(FilterConditionType type) =>
        new(FilterJoin.And, type, null, null, [], null, null);

    // 文字欄位的欄位值條件，預設是「符合清單」；比較方式與空白是否列入可以另外指定。
    private static FilterConditionSpec TextRule(string field, string value, string @operator = "in", bool? includeBlank = null) =>
        Rule(FilterConditionType.FieldValue) with
        {
            Field = field, TypedOperator = @operator, TypedValues = [value], IncludeBlank = includeBlank
        };

    // 用畫面送出的條件寫法建立規則，走正式的解析。
    private static FilterConditionSpec Parsed(string rule) => FilterScenarioPayloadParser.Parse(
        JsonDocument.Parse($$"""{"groups":[{"conditions":[{{rule}}]}]}""").RootElement, MoneyScale).Groups[0].Conditions[0];

    private static readonly IReadOnlyDictionary<FilterConditionType, FilterConditionSpec> CounterpartRules =
        new Dictionary<FilterConditionType, FilterConditionSpec>
        {
            [FilterConditionType.Prescreen] = Rule(FilterConditionType.Prescreen) with
            {
                PrescreenKey = PrescreenRuleKeys.UnexpectedAccountPair
            },
            [FilterConditionType.RevenueWithoutNormalCounterpart] =
                Rule(FilterConditionType.RevenueWithoutNormalCounterpart)
        };

    private static FilterScenarioSpec Scenario(params FilterConditionSpec[] rules) =>
        new("母體 scope golden", "21 列手算 fixture", [new FilterGroupSpec(FilterJoin.And, rules)]);

    private static string Identity(FilterPreviewRow row) =>
        $"{row.VoucherNumber}|{row.LineItem}";

    private static string Identity(RowTagRow row) =>
        $"{row.VoucherNumber}|{row.LineItem}";

    private async Task<IReadOnlyList<string>> HitIdentitiesAsync(
        FilterScenarioSpec scenario,
        GlPopulationScope scope)
    {
        var result = await FilterRepository.PreviewAsync(
            ProjectId, scenario, RuleContext(scope), CancellationToken.None);

        Assert.Equal(result.Count, (long)result.PreviewRows.Count);
        return result.PreviewRows
            .Select(Identity)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToList();
    }

    // 篩選範圍只有 auditPeriod 一種，它只看 is_excluded，所以期外、gl_date 是 NULL 與狀態排除的列都不在範圍內。
    [Theory]
    [InlineData(GlPopulationScope.AuditPeriod, new[]
    {
        "C01|1", "DIG|1", "F01|1", "SHORT|1", "T1|1",
        "T2|1", "Z6N|1", "Z6|1", "ZERO|1", "ZN|1", "ZP|1", "ZSUB|1"
    })]
    public async Task OuterPopulationScope_FixedFixture_ReturnsExactRows(
        GlPopulationScope scope,
        string[] expectedIdentities)
    {
        // 摘要空白的分錄也列入，才會選出範圍內的每一筆分錄。
        var matchEverything = Scenario(TextRule("description", "__fixture_never_contains__", "notContains", includeBlank: true));

        Assert.Equal(expectedIdentities, await HitIdentitiesAsync(matchEverything, scope));
    }

    // C01 的正常對方只存在於期外或狀態排除的列，所以收入無一般對方科目必須命中 Revenue 貸方。
    // 未預期借貸組合照舊版 R3 的寫法，還要求同一張傳票在 GL 中有金額大於 0 的分錄，判斷時用的是同一個篩選範圍。
    // C01 的正金額列都沒有納入測試，所以不命中。
    // 如果正金額子查詢繞過「只看納入測試的分錄」，C01 會被期外的應收借方湊成命中，所以預期沒有命中的未預期借貸組合案例仍能抓出這種錯誤。
    // 正常對方與正金額兩個子查詢共用同一個篩選範圍述詞，正常對方子查詢的篩選範圍則由收入無一般對方科目那個案例確認。
    [Theory]
    [InlineData(FilterConditionType.Prescreen, GlPopulationScope.AuditPeriod, new string[0])]
    [InlineData(FilterConditionType.RevenueWithoutNormalCounterpart, GlPopulationScope.AuditPeriod, new[] { "C01|1" })]
    public async Task CounterpartSubquery_CrossPeriodVoucher_UsesRevisionScope(
        FilterConditionType type,
        GlPopulationScope scope,
        string[] expectedIdentities)
    {
        Assert.Equal(
            expectedIdentities,
            await HitIdentitiesAsync(Scenario(CounterpartRules[type]), scope));
    }

    [Theory]
    [InlineData(GlPopulationScope.AuditPeriod, new string[0])]
    public async Task AccountPairSubquery_CrossPeriodVoucher_UsesRevisionScope(
        GlPopulationScope scope,
        string[] expectedIdentities)
    {
        var exactPair = Rule(FilterConditionType.AccountPair) with
        {
            PairMode = AccountPairModes.Exact,
            // 用分類 ID 的陣列表示這一組分類。
            DebitCategoryIds = [AccountCategoryBuiltIns.ReceivablesId],
            CreditCategoryIds = [AccountCategoryBuiltIns.RevenueId]
        };

        Assert.Equal(expectedIdentities, await HitIdentitiesAsync(Scenario(exactPair), scope));
    }

    // 同一個分組鍵在 GL 中只有 1 列，期外與狀態排除的列不能讓 frequency count 變多。
    // 條件用「科目與人員統計」的分錄筆數小於或等於 1。
    [Theory]
    [InlineData("createdBy", "CrossPreparer", GlPopulationScope.AuditPeriod, new[] { "C01|1" })]
    [InlineData("accountNumber", "6001", GlPopulationScope.AuditPeriod, new[] { "F01|1" })]
    public async Task FrequencySubquery_CrossPeriodGroup_UsesRevisionScope(
        string field,
        string value,
        GlPopulationScope scope,
        string[] expectedIdentities)
    {
        var frequency = Rule(FilterConditionType.EntityFrequency) with
        {
            Field = field, CountUnit = "entries", CountOperator = "lessThanOrEqual", CountFrom = 1
        };
        var scenario = Scenario(TextRule(field, value), frequency);

        Assert.Equal(expectedIdentities, await HitIdentitiesAsync(scenario, scope));
    }

    [Fact]
    public async Task EndsWithZeroDigits_DecimalAndNegativeAmounts_UsesMajorUnitInteger()
    {
        // 照舊版取金額的整數部分。±1,000.99 的整數部分都是 1,000，所以命中 3 個尾零，0.99 與零值不命中。
        // 條件寫成同一個子條件組裡的「整數尾數符合 000」與「大於或等於 1」。
        var rule = Parsed("""{"type":"group","conditions":[{"type":"fieldValue","field":"amount","operator":"endsWithDigits","values":["000"],"amountBasis":"absolute"},{"type":"fieldValue","field":"amount","operator":"greaterThanOrEqual","value":"1","amountBasis":"absolute"}]}""");

        Assert.Equal(
            ["Z6|1", "ZN|1", "ZP|1"],
            await HitIdentitiesAsync(Scenario(rule), GlPopulationScope.AuditPeriod));
    }

    [Fact]
    public async Task PrescreenTrailingZeros_FractionalAmount_UsesSixZeroMajorUnitBoundary()
    {
        // 邊界測試：1,000,000.1234 的整數部分剛好在六個 0 的邊界上，999,999.9999 剛好在邊界下方，只有前者命中。
        var rule = Rule(FilterConditionType.Prescreen) with
        {
            PrescreenKey = PrescreenRuleKeys.TrailingZeros
        };

        Assert.Equal(
            ["Z6|1"],
            await HitIdentitiesAsync(Scenario(rule), GlPopulationScope.AuditPeriod));
    }

    [Fact]
    public async Task TrailingDigits_DecimalAndNegativeAmount_UsesMajorUnitIntegerAndLengthGuard()
    {
        // 照舊版取金額整數部分的末 3 位：-12,345.67 取 345，45.67 因整數部分只有兩位而不匹配。
        // 條件用「金額」的「整數尾數符合」。
        var rule = Parsed("""{"type":"fieldValue","field":"amount","operator":"endsWithDigits","values":["345"],"amountBasis":"absolute"}""");

        Assert.Equal(
            ["DIG|1"],
            await HitIdentitiesAsync(Scenario(rule), GlPopulationScope.AuditPeriod));
    }

    [Fact]
    public async Task HighRiskSummary_InScopeHitWithOutOfScopeCompanion_ScopesRowsPositionsAndVoucherTotal()
    {
        await MaterializeTagScenariosAsync();
        var request = new PageRequest(null, 50);

        var auditRows = await HighRiskSummaryRowRepository.GetPageAsync(
            ProjectId, PopulationContext(GlPopulationScope.AuditPeriod), request, [1], CancellationToken.None);
        Assert.Equal(["T1|1"], auditRows.Page.Rows.Select(Identity).ToList());
        Assert.Equal([1], auditRows.PositionsByEntry[auditRows.EntryIds[0]]);

        var auditVouchers = await HighRiskSummaryVoucherRepository.GetPageAsync(
            ProjectId, PopulationContext(GlPopulationScope.AuditPeriod), request, [1], CancellationToken.None);
        var auditVoucher = Assert.Single(auditVouchers.Page.Rows);
        Assert.Equal("T1", auditVoucher.VoucherNumber);
        Assert.Equal(1_000_000L, auditVoucher.VoucherTotalScaled);
        Assert.Equal([1], auditVouchers.PositionsByDoc["T1"]);

        var scenarioCounts = await HighRiskSummaryCountsRepository.GetCountsAsync(
            ProjectId,
            CancellationToken.None);
        Assert.Equal((1L, 1L), scenarioCounts[1]);
        Assert.DoesNotContain(2, scenarioCounts.Keys);

    }

    [Fact]
    public async Task HighRiskSummary_OutOfScopeOnlyHit_AuditScopeDoesNotAdmitVoucher()
    {
        await MaterializeTagScenariosAsync();
        var request = new PageRequest(null, 50);

        var auditRows = await HighRiskSummaryRowRepository.GetPageAsync(
            ProjectId, PopulationContext(GlPopulationScope.AuditPeriod), request, [2], CancellationToken.None);
        var auditVouchers = await HighRiskSummaryVoucherRepository.GetPageAsync(
            ProjectId, PopulationContext(GlPopulationScope.AuditPeriod), request, [2], CancellationToken.None);
        Assert.Empty(auditRows.Page.Rows);
        Assert.Empty(auditRows.PositionsByEntry);
        Assert.Empty(auditVouchers.Page.Rows);
        Assert.Empty(auditVouchers.PositionsByDoc);

    }

    private async Task MaterializeTagScenariosAsync()
    {
        await Materializer.MaterializeAsync(
            ProjectId,
            [
                new MaterializableScenario(1, Scenario(TextRule("description", "summary-hit-in"))),
                new MaterializableScenario(2, Scenario(TextRule("description", "summary-hit-out")))
            ],
            RuleContext(GlPopulationScope.AuditPeriod),
            CancellationToken.None);
    }
}

public sealed class SqliteGlPopulationScopeGoldenTests : GlPopulationScopeGoldenTests, IDisposable
{
    private readonly TempProjectRoot _root = new();

    public SqliteGlPopulationScopeGoldenTests()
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

        FilterRepository = new LocalFilterHitRepository(database);
        Materializer = new LocalFilterHitMaterializer(database);
        HighRiskSummaryRowRepository = new LocalHighRiskSummaryRowPageRepository(database);
        HighRiskSummaryVoucherRepository = new LocalHighRiskSummaryVoucherPageRepository(database);
        ValidationFactsPort = new LocalValidationRunRepository(database);
        PrescreenFactsPort = new LocalPrescreenRunRepository(database);
        BlankRecordsRepository = new LocalBlankRecordsPageRepository(database);
        HighRiskSummaryCountsRepository = new LocalHighRiskSummaryScenariosRepository(database);
    }

    protected override IFilterHitRepository FilterRepository { get; }

    protected override IFilterHitMaterializer Materializer { get; }

    protected override IHighRiskSummaryRowPageRepository HighRiskSummaryRowRepository { get; }

    protected override IHighRiskSummaryVoucherPageRepository HighRiskSummaryVoucherRepository { get; }

    private protected override IValidationFactsPort ValidationFactsPort { get; }

    private protected override IPrescreenFactsPort PrescreenFactsPort { get; }

    protected override IBlankRecordsPageRepository BlankRecordsRepository { get; }

    protected override IHighRiskSummaryScenariosRepository HighRiskSummaryCountsRepository { get; }

    protected override string ProjectId { get; }

    public void Dispose() => _root.Dispose();
}
