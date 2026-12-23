using JET.Domain;
using JET.Infrastructure;
using Microsoft.Extensions.Logging;
using Xunit;

namespace JET.Tests.Infrastructure;

/// <summary>
/// SQL 與交易的診斷日誌測試。日誌要記下完整的 SQL 命令、參數與 rows_affected，
/// 交易的 tx.begin 和之後的 tx.commit 或 tx.rollback 共用同一個 transaction_id。
/// 測試在真的 SQLite 暫存資料庫上搭配 ring buffer logger 執行匯入，再核對 ring buffer 裡 sql.executed 與 tx.* 的結構化欄位。
/// </summary>
public sealed class SqlExecutionLoggingTests
{
    private static ImportSourceDescriptor Src() => new("/x.csv", "x.csv", null, null, null);

    private static StagingRow Row(int number, params (string Key, string Value)[] cells) =>
        new(number, cells.ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal));

    private static async IAsyncEnumerable<StagingRow> Stream(IReadOnlyList<StagingRow> rows)
    {
        foreach (var row in rows)
        {
            yield return row;
        }

        await Task.CompletedTask;
    }

    private sealed class Env : IDisposable
    {
        private readonly ILoggerFactory _factory;
        private readonly TempProjectRoot _root = new();

        public Env()
        {
            _factory = LoggerFactory.Create(builder =>
            {
                builder.SetMinimumLevel(LogLevel.Trace);
                builder.AddProvider(Diagnostic);
            });
            var folder = new JetProjectFolder(_root.Path);
            var database = new SqliteProjectDatabase(folder);
            Directory.CreateDirectory(folder.GetProjectDirectory(ProjectId));
            // 案件資料庫只在建立案件時產生，讀寫前的檢查不順便建表，所以照建立案件的做法先建表。
            database.EnsureCreatedAsync(ProjectId, CancellationToken.None).GetAwaiter().GetResult();
            Repo = new LocalImportRepository(database, _factory.CreateLogger<LocalImportRepository>());
        }

        public RingBufferLoggerProvider Diagnostic { get; } = new(5000);

        public LocalImportRepository Repo { get; }

        public string ProjectId { get; } = Guid.NewGuid().ToString("N");

        public void Dispose()
        {
            _factory.Dispose();
            _root.Dispose();
        }
    }

    [Fact]
    public async Task ImportReplace_LogsSql_WithCommandParamsAndRowsAffected()
    {
        using var env = new Env();

        await env.Repo.ReplaceBatchAsync(env.ProjectId, DatasetKind.Gl, [new ImportSourceInput(Src(), new[] { "科目", "金額" },
            Stream([Row(2, ("科目", "1001"), ("金額", "100"))]))], CancellationToken.None);

        var sql = env.Diagnostic.Snapshot().Where(e => e.EventName == "sql.executed").ToList();
        Assert.NotEmpty(sql);
        Assert.All(sql, e => Assert.Equal("sqlite", e.Fields["provider"]?.ToString()));

        // staging 逐列 INSERT 只記 milestone，不會每一筆都記事件
        Assert.DoesNotContain(sql, e => e.Fields["sql"]!.ToString()!.Contains("INSERT INTO pbc_gl"));

        // 一次性的語句仍然每句都記錄，例如 INSERT import_batch 帶有 @columnsJson 的參數值（欄名），rows_affected 是 1
        var batchInsert = sql.First(e => e.Fields["parameters"]!.ToString()!.Contains("@columnsJson"));
        var parameters = batchInsert.Fields["parameters"]!.ToString()!;
        Assert.Contains("@batchId", parameters);          // 參數名稱
        Assert.Contains("科目", parameters);               // 參數值（columns_json 內含欄名）
        Assert.Equal(1, Convert.ToInt32(batchInsert.Fields["rows_affected"]));
    }

    [Fact]
    public async Task Transaction_Commit_BeginAndCommitShareTransactionId()
    {
        using var env = new Env();

        await env.Repo.ReplaceBatchAsync(env.ProjectId, DatasetKind.Gl, [new ImportSourceInput(Src(), new[] { "科目", "金額" },
            Stream([Row(2, ("科目", "1001"), ("金額", "100"))]))], CancellationToken.None);

        var entries = env.Diagnostic.Snapshot();
        var begin = entries.Single(e => e.EventName == "tx.begin");
        var commit = entries.Single(e => e.EventName == "tx.commit");

        Assert.NotNull(begin.TransactionId);
        Assert.Equal(begin.TransactionId, commit.TransactionId);
        // BeginScope 涵蓋交易期間的 SQL，所以這些 SQL 也共用同一個 transaction_id
        Assert.Contains(entries, e => e.EventName == "sql.executed" && e.TransactionId == begin.TransactionId);
    }

    [Fact]
    public async Task Transaction_Rollback_BeginAndRollbackShareTransactionId()
    {
        using var env = new Env();

        // 空來源會觸發 rollback
        await Assert.ThrowsAsync<JetActionException>(() => env.Repo.ReplaceBatchAsync(
            env.ProjectId, DatasetKind.Gl, [new ImportSourceInput(Src(), new[] { "科目", "金額" }, Stream([]))], CancellationToken.None));

        var entries = env.Diagnostic.Snapshot();
        var begin = entries.Single(e => e.EventName == "tx.begin");
        var rollback = entries.Single(e => e.EventName == "tx.rollback");

        Assert.NotNull(begin.TransactionId);
        Assert.Equal(begin.TransactionId, rollback.TransactionId);
    }

    [Fact]
    public async Task ImportReplace_LogsMilestone_WithPhaseRowsElapsedThroughput()
    {
        using var env = new Env();

        await env.Repo.ReplaceBatchAsync(env.ProjectId, DatasetKind.Gl, [new ImportSourceInput(Src(), new[] { "科目", "金額" },
            Stream([Row(2, ("科目", "1001"), ("金額", "100")), Row(3, ("科目", "1002"), ("金額", "200"))]))],
            CancellationToken.None);

        var milestones = env.Diagnostic.Snapshot().Where(e => e.EventName == "import.milestone").ToList();
        // staging 階段與 replace 總結各有一筆 milestone
        Assert.Contains(milestones, e => e.Fields["phase"]?.ToString() == "staging");
        var replace = milestones.Single(e => e.Fields["phase"]?.ToString() == "replace");
        Assert.Equal(2, Convert.ToInt32(replace.Fields["rows_processed"]));     // 處理列數
        Assert.True(Convert.ToInt64(replace.Fields["elapsed_ms"]) >= 0);
        Assert.True(Convert.ToDouble(replace.Fields["throughput"]) >= 0);       // 列/秒
    }

    /// <summary>
    /// staging 逐列 INSERT 時不會每一筆都記事件。單一來源的 sql.executed 固定是 6 筆，分別是 cleanup、batch、source、
    /// columns、counts，以及交易內讀回來源中繼資料，和匯入的列數無關。
    /// 所以即使匯入百萬列，事件也遠少於 100 筆，不會塞滿 ring buffer。
    /// </summary>
    [Theory]
    [InlineData(20)]
    [InlineData(200)]
    public async Task ImportReplace_StagingEvents_DoNotScaleWithRowCount(int rowCount)
    {
        using var env = new Env();

        var rows = Enumerable.Range(2, rowCount)
            .Select(i => Row(i, ("科目", i.ToString()), ("金額", "100")))
            .ToList();
        await env.Repo.ReplaceBatchAsync(env.ProjectId, DatasetKind.Gl, [new ImportSourceInput(Src(), new[] { "科目", "金額" },
            Stream(rows))], CancellationToken.None);

        // 正式 batch 入口在 commit 前只查一次 import_batch_source。
        var sql = env.Diagnostic.Snapshot().Where(e => e.EventName == "sql.executed").ToList();
        Assert.Equal(6, sql.Count); // 20 列與 200 列都是 6，不會隨 staging 列數增加。
        // 每個來源存有欄名在第幾列，這一句查詢也讀 header_row。
        const string expectedSourceQuery = """
            SELECT source_no, source_file_name, sheet_name, encoding, delimiter, row_count, imported_utc, header_row
            FROM import_batch_source
            WHERE batch_id = @batchId
            ORDER BY source_no;
            """;
        var sourceQuery = Assert.Single(sql, entry => entry.Fields["sql"]?.ToString()
            ?.StartsWith("SELECT source_no,", StringComparison.Ordinal) == true);
        Assert.Equal(expectedSourceQuery.ReplaceLineEndings("\n"), sourceQuery.Fields["sql"]!.ToString()!.ReplaceLineEndings("\n"));
        Assert.Equal(sourceQuery, sql[^1]);
    }
}
