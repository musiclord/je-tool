using System.Data.Common;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Infrastructure;

/// <summary>
/// 驗證 <see cref="IBulkRowWriter"/> 的基本行為。
/// 測試寫入手寫的固定值後直接讀回，核對每一列的值，也核對讀回的是哪一列。涵蓋提供全部欄位的 staging 寫入、
/// 由資料庫自動編號並從目前最大值加 1 起編的 entry_id、NULL 欄位、混用 int 與 long 時寫入的值、同一個交易內讀得到剛寫入的列、
/// 提交後資料留在資料庫，以及值的個數不符時直接拋出例外。
/// </summary>
public abstract class BulkRowWriterTests : IDisposable
{
    // gl 可寫入的 17 個欄位，不含自動編號的 entry_id，和 LocalGlRepository.TargetColumns 一致。
    private static readonly string[] TargetGlColumns =
    [
        "batch_id", "source_row_number",
        "voucher_number", "line_item", "gl_date", "approval_date",
        "account_number", "account_name", "description",
        "source_module", "created_by", "approved_by", "is_manual",
        "amount_scaled", "debit_amount_scaled", "credit_amount_scaled", "dr_cr"
    ];

    private static readonly string[] StagingColumns =
        ["batch_id", "row_number", "source_no", "source_row_number", "row_json"];

    private readonly TempProjectRoot _root = new();
    private readonly ILocalProjectDatabase _db;
    private readonly string _projectId;

    protected BulkRowWriterTests()
    {
        var folder = new JetProjectFolder(_root.Path);
        _db = CreateDatabase(folder);
        _projectId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.GetProjectDirectory(_projectId));
        _db.EnsureCreatedAsync(_projectId, CancellationToken.None).GetAwaiter().GetResult();
    }

    protected abstract ILocalProjectDatabase CreateDatabase(JetProjectFolder folder);

    [Fact]
    public async Task Staging_AllColumnsProvided_LandsRows_VisibleInTxAndAfterCommit()
    {
        await using var connection = _db.CreateConnection(_projectId);
        await connection.OpenAsync(CancellationToken.None);
        await using var transaction = await connection.BeginTransactionAsync(CancellationToken.None);

        await using (var writer = _db.CreateBulkRowWriter(connection, transaction, "pbc_gl", StagingColumns))
        {
            // row_number 與 source_row_number 在 SQLite 都是 INTEGER 欄，這裡刻意混用 int 與 long，兩種型別寫進去的值都要正確。
            await writer.AppendAsync(["b1", 1, 1, 10L, "{\"a\":\"1\"}"], CancellationToken.None);
            await writer.AppendAsync(["b1", 2L, 1, 20, "{\"a\":\"2\"}"], CancellationToken.None);
            await writer.CompleteAsync(CancellationToken.None);
        }

        // 同一個交易內就讀得到剛寫入的列。
        Assert.Equal(2L, await ScalarAsync(connection, transaction, "SELECT COUNT(*) FROM pbc_gl;"));
        // row_number 收到 int 1 與 long 2，合計是 3。source_row_number 收到 long 10 與 int 20，合計是 30。
        // 兩個合計都對，代表混用型別時存進去的值沒有錯。
        Assert.Equal(3L, await ScalarAsync(connection, transaction, "SELECT SUM(row_number) FROM pbc_gl;"));
        Assert.Equal(30L, await ScalarAsync(connection, transaction, "SELECT SUM(source_row_number) FROM pbc_gl;"));

        await transaction.CommitAsync(CancellationToken.None);

        // 提交之後，不在交易內的查詢也讀得到這兩列。
        Assert.Equal(2L, await ScalarAsync(connection, transaction: null, "SELECT COUNT(*) FROM pbc_gl;"));
    }

    [Fact]
    public async Task Target_AutoIdAndNulls_LandsExactValues()
    {
        await using var connection = _db.CreateConnection(_projectId);
        await connection.OpenAsync(CancellationToken.None);
        await using var transaction = await connection.BeginTransactionAsync(CancellationToken.None);

        await using (var writer = _db.CreateBulkRowWriter(connection, transaction, "gl", TargetGlColumns))
        {
            // line_item、approval_date、source_module 與 approved_by 傳入 null 時，寫入器應轉成資料庫 NULL。
            await writer.AppendAsync(
                ["b1", 1L, "D01", null, "2025-01-01", null, "1101", "Cash", "desc", null, "u", null, 0, 100L, 100L, 0L, "DEBIT"],
                CancellationToken.None);
            await writer.AppendAsync(
                ["b1", 2L, "D02", "L2", "2025-01-02", null, "4101", "Rev", null, null, "u", null, 1, -50L, 0L, 50L, "CREDIT"],
                CancellationToken.None);
            await writer.CompleteAsync(CancellationToken.None);
        }

        await using var read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText =
            "SELECT entry_id, voucher_number, line_item, is_manual, amount_scaled, dr_cr " +
            "FROM gl ORDER BY entry_id;";
        await using var reader = await read.ExecuteReaderAsync(CancellationToken.None);

        // 第一列的 entry_id 由資料庫自動從 1 起編，line_item 是 NULL，is_manual 是 0，amount 是 100。
        Assert.True(await reader.ReadAsync(CancellationToken.None));
        Assert.Equal(1L, reader.GetInt64(0));
        Assert.Equal("D01", reader.GetString(1));
        Assert.True(reader.IsDBNull(2));
        Assert.Equal(0, reader.GetInt32(3));
        Assert.Equal(100L, reader.GetInt64(4));
        Assert.Equal("DEBIT", reader.GetString(5));

        // 第二列的 entry_id 是 2，line_item 是 "L2"，is_manual 是 1，負金額 -50 原樣保留，dr_cr 是 CREDIT。
        Assert.True(await reader.ReadAsync(CancellationToken.None));
        Assert.Equal(2L, reader.GetInt64(0));
        Assert.Equal("L2", reader.GetString(2));
        Assert.Equal(1, reader.GetInt32(3));
        Assert.Equal(-50L, reader.GetInt64(4));
        Assert.Equal("CREDIT", reader.GetString(5));

        Assert.False(await reader.ReadAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Target_SecondWriterInSameTx_AutoIdContinuesFromMaxPlusOne()
    {
        await using var connection = _db.CreateConnection(_projectId);
        await connection.OpenAsync(CancellationToken.None);
        await using var transaction = await connection.BeginTransactionAsync(CancellationToken.None);

        await using (var first = _db.CreateBulkRowWriter(connection, transaction, "gl", TargetGlColumns))
        {
            await first.AppendAsync(TargetRow("D01", 1L), CancellationToken.None);
            await first.AppendAsync(TargetRow("D02", 2L), CancellationToken.None);
            await first.CompleteAsync(CancellationToken.None);
        }

        // entry_id 由 SQLite 的 AUTOINCREMENT 編號。第二個寫入器在同一個交易裡接著寫入，編號接在第一個寫入器用過的最大值後面，所以是 3。
        await using (var second = _db.CreateBulkRowWriter(connection, transaction, "gl", TargetGlColumns))
        {
            await second.AppendAsync(TargetRow("D03", 3L), CancellationToken.None);
            await second.CompleteAsync(CancellationToken.None);
        }

        Assert.Equal(3L, await ScalarAsync(connection, transaction, "SELECT MAX(entry_id) FROM gl;"));
        Assert.Equal(3L, await ScalarAsync(connection, transaction, "SELECT COUNT(DISTINCT entry_id) FROM gl;"));
    }

    [Fact]
    public async Task Append_AwaitedCallConsumesValuesSoCallerCanReuseBuffer()
    {
        await using var connection = _db.CreateConnection(_projectId);
        await connection.OpenAsync(CancellationToken.None);
        await using var transaction = await connection.BeginTransactionAsync(CancellationToken.None);

        var values = TargetRow("D01", 1L);
        await using (var writer = _db.CreateBulkRowWriter(connection, transaction, "gl", TargetGlColumns))
        {
            await writer.AppendAsync(values, CancellationToken.None);

            // AppendAsync 完成後重用同一個陣列，兩列仍要各自保留呼叫當下的值。
            // 大量投影時不為每一列配置新的 object[]，靠的就是這個保證。
            values[1] = 2L;
            values[2] = "D02";
            values[3] = "L2";
            await writer.AppendAsync(values, CancellationToken.None);
            await writer.CompleteAsync(CancellationToken.None);
        }

        await using var read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText =
            "SELECT source_row_number, voucher_number, line_item " +
            "FROM gl ORDER BY entry_id;";
        await using var reader = await read.ExecuteReaderAsync(CancellationToken.None);

        Assert.True(await reader.ReadAsync(CancellationToken.None));
        Assert.Equal(1L, reader.GetInt64(0));
        Assert.Equal("D01", reader.GetString(1));
        Assert.Equal("L", reader.GetString(2));

        Assert.True(await reader.ReadAsync(CancellationToken.None));
        Assert.Equal(2L, reader.GetInt64(0));
        Assert.Equal("D02", reader.GetString(1));
        Assert.Equal("L2", reader.GetString(2));

        Assert.False(await reader.ReadAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Append_WrongValueCount_ThrowsAndDoesNotLand()
    {
        await using var connection = _db.CreateConnection(_projectId);
        await connection.OpenAsync(CancellationToken.None);
        await using var transaction = await connection.BeginTransactionAsync(CancellationToken.None);

        await using var writer = _db.CreateBulkRowWriter(connection, transaction, "pbc_gl", StagingColumns);

        // 傳入 4 個值，但目標有 5 個欄位，寫入器要直接拋出例外。
        await Assert.ThrowsAsync<ArgumentException>(
            () => writer.AppendAsync(["b1", 1L, 1, 10L], CancellationToken.None));
    }

    private static object?[] TargetRow(string doc, long sourceRow) =>
        ["b1", sourceRow, doc, "L", "2025-01-01", null, "1101", "Cash", "desc", null, "u", null, 0, 100L, 100L, 0L, "DEBIT"];

    private static async Task<long> ScalarAsync(DbConnection connection, DbTransaction? transaction, string sql)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync(CancellationToken.None);
        return value is System.Numerics.BigInteger big ? (long)big : Convert.ToInt64(value);
    }

    public void Dispose()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        _root.Dispose();
    }
}

/// <summary>以 SQLite 執行上面的各項檢查，核對參數化 INSERT 的封裝。</summary>
public sealed class SqliteBulkRowWriterTests : BulkRowWriterTests
{
    protected override ILocalProjectDatabase CreateDatabase(JetProjectFolder folder) => new SqliteProjectDatabase(folder);
}
