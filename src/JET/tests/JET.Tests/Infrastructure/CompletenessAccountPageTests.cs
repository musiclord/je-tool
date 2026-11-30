using JET.Domain;
using JET.Infrastructure;
using JET.Tests.Application;
using Xunit;

namespace JET.Tests.Infrastructure;

/// <summary>
/// 完整性「全科目」keyset 分頁測試（<see cref="ICompletenessAccountPageRepository"/>，匯出底稿 step1 的資料來源）。
/// 它與 <see cref="ICompletenessDiffPageRepository"/> 共用同一套科目集合，但全科目表不依差異篩選，差異為 0 的科目也會列出。
/// 全科目表與差異表的名稱都先取 TB，TB 沒有名稱時才取 GL。
///
/// 預期的科目數用獨立的 SQL 重新計算（<see cref="DemoProjectPipeline.QueryScalarAsync"/>），等於 TB 的全部科目加上只在 GL 出現的科目。
/// 測試用較小的 pageSize 逐頁讀完，確認各頁合起來正好是全部科目，沒有缺漏或重複，排列順序也穩定。
/// 這個查詢沒有對應的 action，所以測試直接建立 SQLite repository（做法比照 <see cref="PreparerSummaryExportTests"/>），不經過 dispatcher。
/// </summary>
public sealed class CompletenessAccountPageTests
{
    private static ICompletenessAccountPageRepository SqliteRepo(HandlerTestHost host) =>
        new LocalCompletenessAccountPageRepository(new SqliteProjectDatabase(new JetProjectFolder(host.ProjectsRoot)));

    /// <summary>用較小的 pageSize 逐頁讀完全科目，確認各頁合起來正好是全部科目，沒有缺漏或重複，並依 account_number 穩定升冪排列。</summary>
    [Fact]
    public async Task WalkAllPages_EqualsEveryAccount_IncludingZeroDiff()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);

        // V_Report 5、底稿 step1 與差異頁的名稱先取 TB，TB 沒有名稱或科目只在 GL 時取 GL。
        // 全部為合成資料，另外加入足夠的零差異科目，讓每頁 50 筆的分頁確實會跨頁。
        var database = new SqliteProjectDatabase(new JetProjectFolder(host.ProjectsRoot));
        await using (var connection = database.CreateConnection(context.ProjectId))
        {
            await connection.OpenAsync();
            await using var seed = connection.CreateCommand();
            seed.CommandText = """
                INSERT INTO gl
                    (batch_id, source_row_number, voucher_number, gl_date, account_number, account_name,
                     amount_scaled, debit_amount_scaled, credit_amount_scaled, dr_cr, is_excluded)
                VALUES
                    ('name-source-fixture', 1, 'name-source-1', '2025-01-15', 'NAME-TB-FILLED', 'GL filled name', 1000, 1000, 0, 'DEBIT', 0),
                    ('name-source-fixture', 2, 'name-source-2', '2025-01-15', 'NAME-TB-NULL', 'GL null fallback', 2000, 2000, 0, 'DEBIT', 0),
                    ('name-source-fixture', 3, 'name-source-3', '2025-01-15', 'NAME-TB-EMPTY', 'GL empty fallback', 3000, 3000, 0, 'DEBIT', 0),
                    ('name-source-fixture', 4, 'name-source-4', '2025-01-15', 'NAME-GL-ONLY', 'GL only name', 4000, 4000, 0, 'DEBIT', 0);
                INSERT INTO tb (batch_id, source_row_number, account_number, account_name, change_amount_scaled)
                VALUES
                    ('name-source-fixture', 1, 'NAME-TB-FILLED', 'TB filled name', 800),
                    ('name-source-fixture', 2, 'NAME-TB-NULL', NULL, 0),
                    ('name-source-fixture', 3, 'NAME-TB-EMPTY', '', 0),
                    ('name-source-fixture', 4, NULL, 'TB blank code', 100);
                WITH RECURSIVE synthetic_accounts(n) AS (
                    SELECT 1 UNION ALL SELECT n + 1 FROM synthetic_accounts WHERE n < 60
                )
                INSERT INTO tb (batch_id, source_row_number, account_number, account_name, change_amount_scaled)
                SELECT 'name-source-fixture', n + 4, 'NAME-TB-SEED-' || printf('%03d', n), 'TB seed name', 0
                FROM synthetic_accounts;
                """;
            await seed.ExecuteNonQueryAsync();
        }

        var all = new List<string>();
        var allRows = new List<CompletenessDiffAccount>();
        string? cursor = null;
        do
        {
            var page = await SqliteRepo(host).GetPageAsync(
                context.ProjectId, moneyScale: 100, "2025-01-01", "2025-12-31",
                new PageRequest(cursor, PageSize: 50), CancellationToken.None);
            all.AddRange(page.Rows.Select(r => r.AccountNumber));
            allRows.AddRange(page.Rows);
            cursor = page.NextCursor;
        } while (cursor is not null);

        // 另外計算全科目總數，包含 TB 的全部科目與只在 GL 出現的科目。這裡不像差異查詢那樣用 COALESCE<> 條件篩掉差異為 0 的科目。
        var total = await DemoProjectPipeline.QueryScalarAsync(
            host, context.ProjectId,
            "WITH gl_by_account AS (SELECT account_number, SUM(amount_scaled) s FROM gl GROUP BY account_number), " +
            "tb_by_account AS (SELECT account_number, SUM(change_amount_scaled) s FROM tb GROUP BY account_number) " +
            "SELECT COUNT(*) FROM (" +
            " SELECT t.account_number FROM tb_by_account t " +
            " UNION ALL " +
            " SELECT g.account_number FROM gl_by_account g LEFT JOIN tb_by_account t ON t.account_number=g.account_number " +
            "   WHERE t.account_number IS NULL) x;");

        Assert.Equal(total, all.Count);
        Assert.Equal(all.Count, all.Distinct().Count()); // 無重複
        Assert.True(all.SequenceEqual(all.OrderBy(x => x, StringComparer.Ordinal))); // account_number 升冪穩定

        Assert.True(all.Count > 50);
        Assert.Equal(string.Empty, all[0]);
        Assert.Equal("TB blank code", allRows[0].AccountName);
        Assert.Equal("TB filled name", allRows.Single(r => r.AccountNumber == "NAME-TB-FILLED").AccountName);
        Assert.Equal("GL null fallback", allRows.Single(r => r.AccountNumber == "NAME-TB-NULL").AccountName);
        Assert.Equal("GL empty fallback", allRows.Single(r => r.AccountNumber == "NAME-TB-EMPTY").AccountName);
        var glOnly = allRows.Single(r => r.AccountNumber == "NAME-GL-ONLY");
        Assert.True(glOnly.NotInTb);
        Assert.Equal("GL only name", glOnly.AccountName);

        var differences = await DrainDiffAsync(new LocalCompletenessDiffPageRepository(database), context.ProjectId);
        Assert.Equal("TB filled name", differences.Single(r => r.AccountNumber == "NAME-TB-FILLED").AccountName);
        Assert.Equal("GL null fallback", differences.Single(r => r.AccountNumber == "NAME-TB-NULL").AccountName);
        Assert.Equal("GL empty fallback", differences.Single(r => r.AccountNumber == "NAME-TB-EMPTY").AccountName);
        Assert.Equal("GL only name", differences.Single(r => r.AccountNumber == "NAME-GL-ONLY").AccountName);
    }

    /// <summary>
    /// 全科目集合嚴格包含只列差異的集合，而且多出來的科目差異都是 0。
    /// 兩者唯一的不同是全科目表不依差異篩選。如果誤加 tb_s &lt;&gt; gl_s 條件，兩個集合會相等，這個測試就會失敗。
    /// </summary>
    [Fact]
    public async Task AllAccounts_StrictlySupersetOfDiffOnly_ExtraAreZeroDiff()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);

        var allRows = await DrainAsync(SqliteRepo(host), context.ProjectId);
        var diffRepo = new LocalCompletenessDiffPageRepository(
            new SqliteProjectDatabase(new JetProjectFolder(host.ProjectsRoot)));
        var diffRows = await DrainDiffAsync(diffRepo, context.ProjectId);

        var allCodes = allRows.Select(r => r.AccountNumber).ToHashSet(StringComparer.Ordinal);
        var diffCodes = diffRows.Select(r => r.AccountNumber).ToHashSet(StringComparer.Ordinal);

        Assert.ProperSuperset(diffCodes, allCodes); // 全科目嚴格包含差異科目（示範資料含有差異為 0 的科目）
        // 全科目扣掉差異科目後，多出來的科目差異必為 0。
        var extra = allRows.Where(r => !diffCodes.Contains(r.AccountNumber));
        Assert.All(extra, r => Assert.Equal(0, r.DiffScaled));
    }

    private static async Task<List<CompletenessDiffAccount>> DrainAsync(
        ICompletenessAccountPageRepository repo, string projectId)
    {
        var rows = new List<CompletenessDiffAccount>();
        string? cursor = null;
        do
        {
            var page = await repo.GetPageAsync(projectId, 100, "2025-01-01", "2025-12-31", new PageRequest(cursor, 200), CancellationToken.None);
            rows.AddRange(page.Rows);
            cursor = page.NextCursor;
        } while (cursor is not null);

        return rows;
    }

    private static async Task<List<CompletenessDiffAccount>> DrainDiffAsync(
        ICompletenessDiffPageRepository repo, string projectId)
    {
        var rows = new List<CompletenessDiffAccount>();
        string? cursor = null;
        do
        {
            var page = await repo.GetPageAsync(projectId, 100, "2025-01-01", "2025-12-31", new PageRequest(cursor, 200), CancellationToken.None);
            rows.AddRange(page.Rows);
            cursor = page.NextCursor;
        } while (cursor is not null);

        return rows;
    }
}
