using JET.AuditCore;
using JET.Domain;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Infrastructure;

/// <summary>
/// LocalDataPreviewRepository 在真實 SQLite 上的契約測試。
/// 行事曆用固定的假日與補班資料核對內容與排序，schemaOverview 依 JetSchemaCatalog 產生，
/// GL 與 GL(未納入測試) 兩頁則用固定的納入測試與未納入測試的列，確認讀取的筆數有上限。
/// </summary>
public sealed class SqliteDataPreviewRepositoryTests
{
    private sealed class Fixture : IDisposable
    {
        private readonly TempProjectRoot _root = new();
        private readonly JetProjectFolder _folder;

        public Fixture(string provider = ProjectDocument.DefaultDatabaseProvider)
        {
            _folder = new JetProjectFolder(_root.Path);
            Database = provider switch
            {
                ProjectDocument.DefaultDatabaseProvider => new SqliteProjectDatabase(_folder),
                _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, "未知的 local provider。")
            };
            ProjectId = Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(_folder.GetProjectDirectory(ProjectId));
            Calendar = new LocalCalendarStore(Database);
            Repository = new LocalDataPreviewRepository(Database);
        }

        public string ProjectId { get; }

        public ILocalProjectDatabase Database { get; }

        public LocalCalendarStore Calendar { get; }

        public LocalDataPreviewRepository Repository { get; }

        public void Dispose() => _root.Dispose();
    }

    [Fact]
    public async Task GetPreviewAsync_Calendar_ReturnsImportedHolidayAndMakeupDaysSortedByDate()
    {
        using var fixture = new Fixture();
        // 案件資料庫只在建立案件時產生，讀寫前的檢查不順便建表，所以照建立案件的做法先建表。
        await fixture.Database.EnsureCreatedAsync(fixture.ProjectId, CancellationToken.None);

        // 固定資料有 2 個假日（其中一個有名稱）與 1 個補班日，刻意不照日期順序匯入，用來確認 ORDER BY date。
        await fixture.Calendar.ReplaceDaysAsync(
            fixture.ProjectId,
            CalendarDayType.Holiday,
            [new CalendarDayEntry("2025-10-10", "國慶日"), new CalendarDayEntry("2025-01-01", null)],
            CancellationToken.None);
        await fixture.Calendar.ReplaceDaysAsync(
            fixture.ProjectId,
            CalendarDayType.Makeup,
            [new CalendarDayEntry("2025-02-08", "補班")],
            CancellationToken.None);

        var result = await fixture.Repository.GetPreviewAsync(
            fixture.ProjectId,
            DataPreviewDataset.Calendar,
            moneyScale: 10_000,
            limit: 50,
            CancellationToken.None);

        Assert.Equal(["date", "dayType", "dayName"], result.Columns);
        Assert.Equal(3, result.TotalCount);
        Assert.Null(result.Stats);

        // 依 date 升冪核對每一列的 date、day_type 原值與 day_name，沒有名稱時是 null。
        Assert.Equal(["2025-01-01", "holiday", null], result.Rows[0]);
        Assert.Equal(["2025-02-08", "makeup", "補班"], result.Rows[1]);
        Assert.Equal(["2025-10-10", "holiday", "國慶日"], result.Rows[2]);
    }

    [Fact]
    public async Task GetPreviewAsync_Calendar_EmptyReturnsZeroCountNotError()
    {
        using var fixture = new Fixture();
        await fixture.Database.EnsureCreatedAsync(fixture.ProjectId, CancellationToken.None);

        var result = await fixture.Repository.GetPreviewAsync(
            fixture.ProjectId,
            DataPreviewDataset.Calendar,
            moneyScale: 10_000,
            limit: 50,
            CancellationToken.None);

        Assert.Empty(result.Columns);
        Assert.Empty(result.Rows);
        Assert.Equal(0, result.TotalCount);
        Assert.Null(result.Stats);
    }

    [Theory]
    [InlineData(ProjectDocument.DefaultDatabaseProvider)]
    public async Task GetPreviewAsync_GlPopulations_AreProviderNeutralAndBounded(string provider)
    {
        using var fixture = new Fixture(provider);
        await SeedGlPopulationAsync(fixture);

        // 資料預覽依配對結果列出欄位，倉儲的欄位計畫由呼叫端傳入，
        // 這裡用配對了過帳狀態的計畫。
        var effective = await fixture.Repository.GetPreviewAsync(
            fixture.ProjectId,
            DataPreviewDataset.Gl,
            moneyScale: 100,
            limit: 100,
            CancellationToken.None,
            glColumns: DataPreviewGlColumns.For(DataPreviewDataset.Gl, PostingStatusMapping, options: null));

        Assert.Equal(1, effective.TotalCount);
        Assert.Equal("JV-100", Assert.Single(effective.Rows)[0]);
        var effectiveStats = Assert.IsType<GlPreviewStats>(effective.Stats);
        Assert.Equal(123.45m, effectiveStats.AmountAbsMin);
        Assert.Equal(123.45m, effectiveStats.AmountAbsMax);
        Assert.Equal(1, effectiveStats.VoucherCount);

        var excluded = await fixture.Repository.GetPreviewAsync(
            fixture.ProjectId,
            DataPreviewDataset.GlExcluded,
            moneyScale: 100,
            limit: 1,
            CancellationToken.None,
            glColumns: DataPreviewGlColumns.For(DataPreviewDataset.GlExcluded, PostingStatusMapping, options: null));

        // 過帳狀態是選填欄位，接在核心八欄後面。
        Assert.Equal(
            [
                "voucherNumber", "lineItem", "glDate", "accountNumber", "accountName",
                "description", "amount", "drCr", "postingStatus", "exclusionReason"
            ],
            excluded.Columns);
        Assert.Equal(excluded.Columns, excluded.ColumnDetails!.Select(column => column.Key));
        Assert.Equal(3, excluded.TotalCount);
        var row = Assert.Single(excluded.Rows);
        // 總帳日期空白的列記成 blank_gl_date，讀回時是 blankGlDate。
        Assert.Equal(
            ["JV-200", "1", null, "5200", "一般費用", "期外", "10", "DEBIT", "POSTED", "blankGlDate"],
            row);
        // 未納入原因共有五種，這裡核對其中總帳日期空白、早於查核期間、晚於查核期間與過帳狀態不符這四種的筆數。
        var excludedStats = Assert.IsType<GlExcludedPreviewStats>(excluded.Stats);
        Assert.Equal(1, excludedStats.BlankGlDateCount);
        Assert.Equal(0, excludedStats.BeforePeriodCount);
        Assert.Equal(0, excludedStats.AfterPeriodCount);
        Assert.Equal(2, excludedStats.PostingStatusCount);
    }

    [Theory]
    [InlineData(ProjectDocument.DefaultDatabaseProvider)]
    public async Task GetPreviewAsync_GlExcluded_EmptyReturnsFixedContract(string provider)
    {
        using var fixture = new Fixture(provider);
        await fixture.Database.EnsureCreatedAsync(fixture.ProjectId, CancellationToken.None);

        // 還沒確認 GL 配對時只列核心八欄與未納入原因。
        var result = await fixture.Repository.GetPreviewAsync(
            fixture.ProjectId,
            DataPreviewDataset.GlExcluded,
            moneyScale: 100,
            limit: 1,
            CancellationToken.None,
            glColumns: DataPreviewGlColumns.For(DataPreviewDataset.GlExcluded, mapping: null, options: null));

        Assert.Equal(9, result.Columns.Count);
        Assert.Empty(result.Rows);
        Assert.Equal(0, result.TotalCount);
        // 資料集是空的時候，未納入原因的筆數都是 0，這裡核對其中總帳日期空白、早於查核期間、晚於查核期間與過帳狀態不符這四種。
        var stats = Assert.IsType<GlExcludedPreviewStats>(result.Stats);
        Assert.Equal(0, stats.BlankGlDateCount);
        Assert.Equal(0, stats.BeforePeriodCount);
        Assert.Equal(0, stats.AfterPeriodCount);
        Assert.Equal(0, stats.PostingStatusCount);
    }

    [Theory]
    [InlineData(DataPreviewDataset.Gl)]
    [InlineData(DataPreviewDataset.GlExcluded)]
    public async Task GetPreviewAsync_GlPagesWithoutColumnPlan_Throw(DataPreviewDataset dataset)
    {
        // GL 兩頁的欄位由呼叫端依配對決定，倉儲不會自己推測，漏傳時直接拋出例外。
        using var fixture = new Fixture();
        await fixture.Database.EnsureCreatedAsync(fixture.ProjectId, CancellationToken.None);

        var exception = await Assert.ThrowsAsync<ArgumentNullException>(() => fixture.Repository.GetPreviewAsync(
            fixture.ProjectId, dataset, moneyScale: 100, limit: 1, CancellationToken.None));

        Assert.Equal("glColumns", exception.ParamName);
    }

    [Fact]
    public async Task GetPreviewAsync_SchemaOverview_ListsExactlyCatalogExposedEntries()
    {
        using var fixture = new Fixture();

        var result = await fixture.Repository.GetPreviewAsync(
            fixture.ProjectId,
            DataPreviewDataset.SchemaOverview,
            moneyScale: 10_000,
            limit: 50,
            CancellationToken.None);

        Assert.Equal(["canonicalName", "physicalName", "layer", "audience", "browsable"], result.Columns);
        Assert.Null(result.Stats);

        // 列出的項目要和 catalog 裡 DataView 與 StructureOnly 的項目完全相同，Hidden 的不列，比對時用 CanonicalName。
        var expectedCanonical = JetSchemaCatalog.All
            .Where(e => e.Audience is SchemaAudience.DataView or SchemaAudience.StructureOnly)
            .Select(e => (string?)e.CanonicalName)
            .ToList();

        var actualCanonical = result.Rows.Select(r => r[0]).ToList();
        Assert.Equal(expectedCanonical, actualCanonical);
        Assert.Equal(expectedCanonical.Count, result.TotalCount);

        // 該列出的表確實都在，這裡各檢查一張 DataView 與一張 StructureOnly。
        Assert.Contains("PBC-GL", actualCanonical);
        Assert.Contains("VALIDATION_OVERVIEW", actualCanonical);

        // Hidden 的表一張都不能出現，例如 gl_control_total、message_log、schema_info，以及科目配對與授權編製人員匯入原貌的暫存表。
        Assert.DoesNotContain("GL_CONTROL_TOTAL", actualCanonical);
        Assert.DoesNotContain("MESSAGE_LOG", actualCanonical);
        Assert.DoesNotContain("SCHEMA_INFO", actualCanonical);
        Assert.DoesNotContain("ACCOUNT_MAPPING_PBC", actualCanonical);
        Assert.DoesNotContain("AUTHORIZED_PREPARER_PBC", actualCanonical);

        // 同時確認實體名稱裡沒有 Hidden 的表，而且 browsable 與 audience 一致。
        var physicalNames = result.Rows.Select(r => r[1]).ToList();
        Assert.DoesNotContain("gl_control_total", physicalNames);
        Assert.DoesNotContain("message_log", physicalNames);

        foreach (var row in result.Rows)
        {
            var audience = row[3];
            var browsable = row[4];
            Assert.Equal(audience == "DataView" ? "是" : "—", browsable);
        }
    }

    [Fact]
    public async Task GetPreviewAsync_SchemaOverview_RowForGlIsCanonicalMetadata()
    {
        using var fixture = new Fixture();

        var result = await fixture.Repository.GetPreviewAsync(
            fixture.ProjectId,
            DataPreviewDataset.SchemaOverview,
            moneyScale: 10_000,
            limit: 50,
            CancellationToken.None);

        // GL 這一列依序是 CanonicalName、實體名稱、分層、曝光程度與可瀏覽標記，和 catalog 的宣告一致。
        // 同一張表也存放 GL(未納入測試) 的資料。
        var gl = result.Rows.Single(r => r[0] == "GL、GL(未納入測試)");
        Assert.Equal(["GL、GL(未納入測試)", "gl", "Staging", "DataView", "是"], gl);

        // StructureOnly 的列在可瀏覽欄寫「—」。
        var overview = result.Rows.Single(r => r[0] == "VALIDATION_OVERVIEW");
        Assert.Equal("—", overview[4]);
        Assert.Equal("StructureOnly", overview[3]);
    }

    /// <summary>必填欄位與過帳狀態都有來源欄、其他選填欄位沒有配對的 GL 配對。</summary>
    private static readonly IReadOnlyDictionary<string, string> PostingStatusMapping =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [GlMappingKeys.VoucherNumber] = "doc",
            [GlMappingKeys.GlDate] = "date",
            [GlMappingKeys.AccountNumber] = "account",
            [GlMappingKeys.AccountName] = "name",
            [GlMappingKeys.Description] = "description",
            [GlMappingKeys.Amount] = "amount",
            [GlMappingKeys.PostingStatus] = "status"
        };

    private static async Task SeedGlPopulationAsync(Fixture fixture)
    {
        await fixture.Database.EnsureCreatedAsync(fixture.ProjectId, CancellationToken.None);
        await using var connection = fixture.Database.CreateConnection(fixture.ProjectId);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO gl (
                batch_id, source_row_number, voucher_number, line_item, gl_date, posting_status,
                is_excluded, exclusion_reason, account_number, account_name, description,
                amount_scaled, debit_amount_scaled, credit_amount_scaled, dr_cr)
            VALUES
                ('preview', 1, 'JV-100', '1', '2024-01-01', 'POSTED', 0, NULL,
                 '1101', '現金', '有效', 12345, 12345, 0, 'DEBIT'),
                ('preview', 2, 'JV-200', '1', NULL, 'POSTED', 1, 'blank_gl_date',
                 '5200', '一般費用', '期外', 1000, 1000, 0, 'DEBIT'),
                ('preview', 3, 'JV-300', '1', '2024-02-01', 'DRAFT', 1, 'posting_status',
                 '6100', '其他費用', '未過帳', -750, 0, 750, 'CREDIT'),
                ('preview', 4, 'JV-400', '1', '2024-03-01', NULL, 1, 'posting_status',
                 '6200', '雜項費用', '空白狀態', 250, 250, 0, 'DEBIT');
            """;
        await command.ExecuteNonQueryAsync();
    }
}
