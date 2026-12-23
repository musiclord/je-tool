using JET.Domain;
using JET.Infrastructure;
using Microsoft.Extensions.Logging;
using Xunit;

namespace JET.Tests.Infrastructure;

/// <summary>
/// GL 投影的診斷日誌測試。ProjectStagingToTargetAsync 只把一次性的 SQL 記成 sql.executed 事件，包括 clear DELETE、
/// staging SELECT，以及 lineItem 未對應時才執行的 UPDATE，這句 UPDATE 會替每張傳票的分錄依序編號。逐列 INSERT 不產生事件，
/// 所以事件數固定是 3，和 GL 列數無關。同一個交易裡的事件共用 transaction_id，投影結束時另外記一筆 projection.milestone。
/// 斷言檢查 SQL 內容、共用的 id、phase 與處理列數。
/// </summary>
public sealed class GlProjectionLoggingTests
{
    private static GlMappingSpec DualSpec() => new(
        new Dictionary<string, string>
        {
            [GlMappingKeys.VoucherNumber] = "doc",
            [GlMappingKeys.GlDate] = "date",
            [GlMappingKeys.AccountNumber] = "acc",
            [GlMappingKeys.AccountName] = "name",
            [GlMappingKeys.Description] = "desc",
            [GlMappingKeys.DebitAmount] = "debit",
            [GlMappingKeys.CreditAmount] = "credit"
        },
        GlAmountMode.DualAmount);

    private static StagingRow Row(int number, string doc, string? debit, string? credit)
    {
        var values = new Dictionary<string, string>
        {
            ["doc"] = doc, ["date"] = "2024-01-01", ["acc"] = "1101", ["name"] = "現金", ["desc"] = "test"
        };
        if (debit is not null) values["debit"] = debit;
        if (credit is not null) values["credit"] = credit;
        return new StagingRow(number, values);
    }

    private static async IAsyncEnumerable<StagingRow> ToAsync(IEnumerable<StagingRow> rows)
    {
        foreach (var row in rows)
        {
            yield return row;
        }

        await Task.CompletedTask;
    }

    private static ImportSourceDescriptor Source() => new(@"C:\gl.xlsx", "gl.xlsx", null, null, null);

    private static IReadOnlyList<string> Columns => ["doc", "date", "acc", "name", "desc", "debit", "credit"];

    private static IReadOnlyList<StagingRow> ThreeRows =>
        [Row(2, "D1", "100", null), Row(3, "D1", null, "100"), Row(4, "D2", "5", null)];

    private static (RingBufferLoggerProvider Diagnostic, ILoggerFactory Factory) NewDiagnostic()
    {
        var diagnostic = new RingBufferLoggerProvider(5000);
        var factory = LoggerFactory.Create(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Trace);
            builder.AddProvider(diagnostic);
        });
        return (diagnostic, factory);
    }

    private static void AssertGlProjectionLog(
        RingBufferLoggerProvider diagnostic, string expectedProvider, int expectedRows, string schemaPrefix = "")
    {
        var entries = diagnostic.Snapshot();
        var sql = entries.Where(e => e.EventName == "sql.executed").ToList();

        // 一次性的 SQL 有 clear DELETE、staging SELECT，以及 lineItem 未對應時才執行、替每張傳票的分錄依序編號的 UPDATE。
        // 逐列 INSERT 與批次寫入不記事件，事件數不隨 GL 列數增加，所以在 DualSpec 下固定是 3。
        Assert.Equal(3, sql.Count);
        Assert.All(sql, e => Assert.Equal(expectedProvider, e.Fields["provider"]?.ToString()));
        Assert.Contains(sql, e => e.Fields["sql"]!.ToString()!.Contains($"DELETE FROM {schemaPrefix}gl"));
        Assert.Contains(sql, e => e.Fields["sql"]!.ToString()!.Contains($"{schemaPrefix}pbc_gl"));
        Assert.Contains(sql, e => e.Fields["sql"]!.ToString()!.Contains("line_item"));

        // 交易的 begin、commit 與其間的 SQL 共用同一個 transaction_id
        var begin = entries.Single(e => e.EventName == "tx.begin");
        var commit = entries.Single(e => e.EventName == "tx.commit");
        Assert.NotNull(begin.TransactionId);
        Assert.Equal(begin.TransactionId, commit.TransactionId);
        Assert.Contains(sql, e => e.TransactionId == begin.TransactionId);

        // 投影的 milestone 記下 phase 與處理列數
        var milestone = entries.Single(e => e.EventName == "projection.milestone");
        Assert.Equal("gl-projection", milestone.Fields["phase"]?.ToString());
        Assert.Equal(expectedRows, Convert.ToInt32(milestone.Fields["rows_processed"]));
        Assert.True(Convert.ToDouble(milestone.Fields["throughput"]) >= 0);
    }

    [Fact]
    public async Task Projection_Sqlite_LogsOneShotSqlAndMilestone_NotPerRow()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var db = new SqliteProjectDatabase(folder);
        var projectId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
        // 案件資料庫只在建立案件時產生，讀寫前的檢查不順便建表，所以照建立案件的做法先建表。
        await db.EnsureCreatedAsync(projectId, CancellationToken.None);

        // 用沒有接 logger 的 import repository 寫入 staging 測試資料，這些寫入才不會記進診斷緩衝區
        var batch = (await new LocalImportRepository(db).ReplaceBatchAsync(
            projectId, DatasetKind.Gl, [new ImportSourceInput(Source(), Columns, ToAsync(ThreeRows))], CancellationToken.None)).Batch;

        var (diagnostic, factory) = NewDiagnostic();
        using (factory)
        {
            var glRepo = new LocalGlRepository(db, factory.CreateLogger<LocalGlRepository>());
            var result = await glRepo.ProjectStagingToTargetAsync(
                projectId, batch.BatchId, DualSpec(), 10_000, DateParseOptions.Default, periodStart: DateOnly.MinValue, periodEnd: DateOnly.MaxValue,
                postingStatusMapped: false, postingStatusPolicy: null, committedUtc: DateTimeOffset.UnixEpoch,
                CancellationToken.None);
            Assert.Equal(3, result.ProjectedRowCount);
        }

        AssertGlProjectionLog(diagnostic, "sqlite", expectedRows: 3);
    }
}
