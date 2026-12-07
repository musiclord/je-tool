using JET.Domain;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 測試底稿 step1-2 使用的完整編製人員彙總查詢（<see cref="IPreparerSummaryExportRepository.FetchAllAsync"/>）。
/// 人員的分組方式，以及只看納入測試分錄的條件，都和預篩選的依分錄編製者彙總相同。
/// 差別在於不加 LIMIT 50，因為 step1-2 需要完整名單。另外照舊版再依人工傳票旗標分列，同一位人員的列排在一起。
/// 預期值另外用 SQL 重新計算（<see cref="DemoProjectPipeline.QueryScalarAsync"/>）。
/// 測試核對名單的列數，以及每位編製人員依人工旗標分列的筆數、借方合計與貸方合計。
/// 測試直接建立 SQLite 的 repository 呼叫這個查詢，不經過 action handler。
/// </summary>
public sealed class PreparerSummaryExportTests
{
    private static IPreparerSummaryExportRepository SqliteRepo(HandlerTestHost host) =>
        new LocalPreparerSummaryExportRepository(new SqliteProjectDatabase(new JetProjectFolder(host.ProjectsRoot)));

    /// <summary>
    /// 刻意建立 60 位不同編製者，超過預篩選彙總的 50 列上限，每位各 1 筆。
    /// 查詢必須回傳全部 60 筆。如果查詢加上 LIMIT 50，只會回傳 50 筆，測試就會失敗，所以能確認查詢不分頁也不截斷。
    /// </summary>
    [Fact]
    public async Task FetchAllAsync_DistinctPreparersBeyondLegacyLimit_ReturnsEveryPreparer()
    {
        const int preparerCount = 60; // 超過既有的 ConcentrationLimits.CandidateRows（50）上限

        using var host = new HandlerTestHost();
        var projectId = await InlineWorkbookProject.SetupAsync(host, builder =>
        {
            builder.WithColumns("傳票號碼", "傳票日期", "科目代號", "科目名稱", "摘要", "建立人員", "金額", "借方旗標");
            for (var i = 0; i < preparerCount; i++)
            {
                // 編製者 P00..P59 各不相同，每位 1 列借方。科目都一樣，所以不會影響編製者人數。
                builder.AddRow($"JV-{i:000}", "2025-03-05", "1101", "現金", "說明", $"P{i:00}", "100.00", 1);
            }
        });

        var rows = await SqliteRepo(host).FetchAllAsync(
            projectId, "2025-01-01", "2025-12-31", CancellationToken.None);

        // 另外用 SQL 重新計算不重複的 created_by 數量。
        var distinct = await DemoProjectPipeline.QueryScalarAsync(
            host, projectId, "SELECT COUNT(DISTINCT created_by) FROM gl;");

        Assert.Equal(preparerCount, distinct); // 前置確認測試 GL 確實建立了 60 位編製者
        Assert.Equal(preparerCount, rows.Count); // 全名單不截斷，必須回傳全部 60 筆（若加上 LIMIT 50 只會回傳 50 筆）
        // 確認名單完整：P00..P59 全都在結果中，無遺漏也沒有重複。
        Assert.Equal(
            Enumerable.Range(0, preparerCount).Select(i => $"P{i:00}").OrderBy(s => s, StringComparer.Ordinal),
            rows.Select(r => r.CreatedBy).OrderBy(s => s, StringComparer.Ordinal));
    }

    /// <summary>
    /// 確認每一列的人員與數值都正確：示範案件的五位編製者逐位用獨立的 recount 核對筆數、借方與貸方合計。
    /// 如果 SUM 被誤換成 COUNT，或借貸欄位對調，測試都會失敗。
    /// </summary>
    [Fact]
    public async Task FetchAllAsync_DemoPopulation_EachRowMatchesIndependentRecount()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);

        var rows = await SqliteRepo(host).FetchAllAsync(
            context.ProjectId, "2025-01-01", "2025-12-31", CancellationToken.None);

        // 示範案件配對了人工傳票欄位，照舊版依編製人員與人工旗標分列，
        // 所以基數是「人員與人工旗標」的組數，每列的 recount 也會比對人工旗標。
        // 名單列數應等於 distinct (created_by, is_manual) 的 recount。納入測試的分錄限本期 gl_date，匯出查詢與 recount 用相同的期間。
        var distinct = await DemoProjectPipeline.QueryScalarAsync(
            host, context.ProjectId,
            "SELECT COUNT(*) FROM (SELECT DISTINCT created_by, is_manual FROM gl " +
            "WHERE gl_date >= '2025-01-01' AND gl_date <= '2025-12-31');");
        Assert.Equal(distinct, rows.Count);
        Assert.True(rows.Count > 0, "demo 應有編製者");
        Assert.Contains(rows, row => row.IsManual == true);
        Assert.Contains(rows, row => row.IsManual == false);

        foreach (var row in rows)
        {
            object manual = row.IsManual is { } isManual ? (isManual ? 1 : 0) : DBNull.Value;
            var entryCount = await DemoProjectPipeline.QueryScalarAsync(
                host, context.ProjectId,
                "SELECT COUNT(*) FROM gl WHERE created_by = @c AND is_manual IS @m " +
                "AND gl_date >= '2025-01-01' AND gl_date <= '2025-12-31';",
                ("@c", row.CreatedBy), ("@m", manual));
            var debit = await DemoProjectPipeline.QueryScalarAsync(
                host, context.ProjectId,
                "SELECT COALESCE(SUM(debit_amount_scaled), 0) FROM gl WHERE created_by = @c AND is_manual IS @m " +
                "AND gl_date >= '2025-01-01' AND gl_date <= '2025-12-31';",
                ("@c", row.CreatedBy), ("@m", manual));
            var credit = await DemoProjectPipeline.QueryScalarAsync(
                host, context.ProjectId,
                "SELECT COALESCE(SUM(credit_amount_scaled), 0) FROM gl WHERE created_by = @c AND is_manual IS @m " +
                "AND gl_date >= '2025-01-01' AND gl_date <= '2025-12-31';",
                ("@c", row.CreatedBy), ("@m", manual));

            Assert.Equal(entryCount, row.EntryCount);
            Assert.Equal(debit, row.DebitTotalScaled);
            Assert.Equal(credit, row.CreditTotalScaled);
        }
    }

    /// <summary>
    /// 確認排序：先依編製人員的總筆數降冪，再依 created_by 升冪。同一位人員的列排在一起，
    /// 照舊版先排自動、再排人工，未判定的放最後。
    /// 示範資料的編製者依 voucherIndex % 5 輪流指派，各人筆數不完全相同，所以能驗證第一排序鍵的總筆數降冪有作用。
    /// </summary>
    [Fact]
    public async Task FetchAllAsync_OrdersByPreparerTotalDescThenCreatedByThenManualFlag()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);

        var rows = await SqliteRepo(host).FetchAllAsync(
            context.ProjectId, "2025-01-01", "2025-12-31", CancellationToken.None);
        var totals = rows
            .GroupBy(row => row.CreatedBy, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Sum(row => row.EntryCount), StringComparer.Ordinal);
        static int ManualRank(PreparerSummaryExportRow row) => row.IsManual switch
        {
            false => 0,
            true => 1,
            null => 2
        };

        Assert.Contains(totals, pair => rows.Count(row => row.CreatedBy == pair.Key) > 1);
        for (var i = 1; i < rows.Count; i++)
        {
            var prev = rows[i - 1];
            var curr = rows[i];
            var samePerson = string.Equals(prev.CreatedBy, curr.CreatedBy, StringComparison.Ordinal);
            var ordered = samePerson
                ? ManualRank(prev) < ManualRank(curr)
                : totals[prev.CreatedBy] > totals[curr.CreatedBy]
                    || (totals[prev.CreatedBy] == totals[curr.CreatedBy]
                        && string.CompareOrdinal(prev.CreatedBy, curr.CreatedBy) < 0);
            Assert.True(ordered,
                $"排序違規:[{prev.CreatedBy}:{prev.IsManual}:{prev.EntryCount}] 在 [{curr.CreatedBy}:{curr.IsManual}:{curr.EntryCount}] 之前。");
        }
        Assert.Equal(
            rows.Count,
            rows.Select((row, index) => (row.CreatedBy, index))
                .GroupBy(item => item.CreatedBy, StringComparer.Ordinal)
                .Sum(group => group.Max(item => item.index) - group.Min(item => item.index) + 1));
    }
}
