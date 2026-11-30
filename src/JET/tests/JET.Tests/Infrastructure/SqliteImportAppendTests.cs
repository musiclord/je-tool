using JET.Domain;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Infrastructure;

/// <summary>
/// 多來源模型下，附加匯入（mode:"append"）在 repository 層的行為測試。
/// 預期值來自依規格手算的小型固定資料集，斷言除了核對值，也核對列號集合、來源序號與欄名差集這些識別資訊。
/// </summary>
public sealed class SqliteImportAppendTests
{
    private static readonly IReadOnlyList<string> GlColumns =
        ["doc", "date", "acc", "name", "desc", "debit", "credit"];

    private static async IAsyncEnumerable<StagingRow> ToAsync(IEnumerable<StagingRow> rows)
    {
        foreach (var row in rows)
        {
            yield return row;
        }

        await Task.CompletedTask;
    }

    private static StagingRow Row(int number, string doc, string? debit, string? credit)
    {
        var values = new Dictionary<string, string>
        {
            ["doc"] = doc,
            ["date"] = "2024-01-01",
            ["acc"] = "1101",
            ["name"] = "現金",
            ["desc"] = "test"
        };

        if (debit is not null)
        {
            values["debit"] = debit;
        }

        if (credit is not null)
        {
            values["credit"] = credit;
        }

        return new StagingRow(number, values);
    }

    private static ImportSourceDescriptor Source(
        string fileName, string? sheetName = null, string? encoding = null) =>
        new($@"C:\{fileName}", fileName, sheetName, encoding, null);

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

    /// <summary>每個測試各自建立獨立的環境，符合 FIRST 原則的 Independent。</summary>
    private sealed class Env : IDisposable
    {
        private readonly TempProjectRoot _root = new();

        public Env()
        {
            Folder = new JetProjectFolder(_root.Path);
            Database = new SqliteProjectDatabase(Folder);
            ImportRepo = new LocalImportRepository(Database);
            ProjectId = Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(Folder.GetProjectDirectory(ProjectId));
            // 只有建案會建立案件資料庫，讀寫前的檢查不順便建表，所以照建案的做法先建表。
            Database.EnsureCreatedAsync(ProjectId, CancellationToken.None).GetAwaiter().GetResult();
        }

        public JetProjectFolder Folder { get; }
        public SqliteProjectDatabase Database { get; }
        public LocalImportRepository ImportRepo { get; }
        public string ProjectId { get; }

        public Task<ImportBatchResult> ReplaceThreeRowsAsync()
        {
            return ImportRepo.ReplaceBatchAsync(
                ProjectId, DatasetKind.Gl, [new ImportSourceInput(Source("q1.csv"), GlColumns,
                ToAsync([Row(2, "D1", "100", null), Row(3, "D1", null, "100"), Row(4, "D2", "5", null)]))],
                CancellationToken.None);
        }

        public async Task<long> ScalarAsync(string sql)
        {
            await using var connection = Database.CreateConnection(ProjectId);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            var result = await command.ExecuteScalarAsync();
            return result is DBNull or null ? 0L : Convert.ToInt64(result);
        }

        public async Task<List<(long RowNumber, int SourceNo, int SourceRowNumber)>> StagingKeysAsync()
        {
            var keys = new List<(long, int, int)>();
            await using var connection = Database.CreateConnection(ProjectId);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText =
                "SELECT row_number, source_no, source_row_number FROM pbc_gl ORDER BY row_number;";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                keys.Add((reader.GetInt64(0), reader.GetInt32(1), reader.GetInt32(2)));
            }

            return keys;
        }

        public void Dispose() => _root.Dispose();
    }

    [Fact]
    public async Task AppendBatch_ContinuesRowNumbersAndRecordsSource()
    {
        using var env = new Env();
        var first = await env.ReplaceThreeRowsAsync();

        // 附加來源自己的檔內列號也從 2 開始（標頭是 1），批次排序鍵必須接著既有的最大值 4 續編
        var result = await env.ImportRepo.AppendToBatchAsync(
            env.ProjectId, DatasetKind.Gl, [new ImportSourceInput(Source("q2.csv", encoding: "big5"), GlColumns,
            ToAsync([Row(2, "D3", "7", null), Row(3, "D3", null, "7")]))],
            CancellationToken.None);

        Assert.Equal(first.Batch.BatchId, result.Batch.BatchId); // 同一批次（一個資料集一個批次）
        Assert.Equal(2, result.AddedRowCount);
        Assert.Equal(5, result.Batch.RowCount);
        Assert.Equal(GlColumns, result.Batch.Columns); // 欄序以第一個來源為準

        // 排序鍵是原有的 {2,3,4} 再續編 {5,6}，來源列號保留檔內原本的 {2,3}
        var keys = await env.StagingKeysAsync();
        Assert.Equal([(2, 1, 2), (3, 1, 3), (4, 1, 4), (5, 2, 2), (6, 2, 3)], keys);

        // 核對第二個來源紀錄的來源序號與各項值
        Assert.Equal(2, result.Batch.Sources.Count);
        var second = result.Batch.Sources[1];
        Assert.Equal(2, second.SourceNo);
        Assert.Equal("q2.csv", second.FileName);
        Assert.Equal("big5", second.Encoding);
        Assert.Null(second.SheetName);
        Assert.Equal(2, second.RowCount);
        Assert.Equal(3, await env.ScalarAsync("SELECT row_count FROM import_batch_source WHERE source_no = 1"));
    }

    [Fact]
    public async Task AppendBatch_WithoutExistingBatch_ThrowsNoImportBatch()
    {
        using var env = new Env();

        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => env.ImportRepo.AppendToBatchAsync(
                env.ProjectId, DatasetKind.Gl, [new ImportSourceInput(Source("q1.csv"), GlColumns,
                ToAsync([Row(2, "D1", "1", null)]))],
                CancellationToken.None));

        Assert.Equal(JetErrorCodes.NoImportBatch, ex.Code);
    }

    [Fact]
    public async Task AppendBatch_ColumnSetMismatch_ReportsBothDirections()
    {
        using var env = new Env();
        await env.ReplaceThreeRowsAsync();

        // 來源把 credit 改名成 extra1，兩個方向的差集都必須在訊息裡指名，錯誤碼是 column_mismatch
        IReadOnlyList<string> renamed = ["doc", "date", "acc", "name", "desc", "debit", "extra1"];

        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => env.ImportRepo.AppendToBatchAsync(
                env.ProjectId, DatasetKind.Gl, [new ImportSourceInput(Source("q2.csv"), renamed,
                ToAsync([Row(2, "D3", "7", null)]))],
                CancellationToken.None));

        Assert.Equal(JetErrorCodes.ColumnMismatch, ex.Code);
        Assert.Contains("extra1", ex.Message);
        Assert.Contains("credit", ex.Message);

        // 既有的批次沒有被改動
        Assert.Equal(3, await env.ScalarAsync("SELECT COUNT(*) FROM pbc_gl"));
        Assert.Equal(1, await env.ScalarAsync("SELECT COUNT(*) FROM import_batch_source"));
    }

    [Fact]
    public async Task AppendBatch_EmptySource_RollsBackKeepingExistingBatch()
    {
        using var env = new Env();
        await env.ReplaceThreeRowsAsync();

        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => env.ImportRepo.AppendToBatchAsync(
                env.ProjectId, DatasetKind.Gl, [new ImportSourceInput(Source("empty.csv"), GlColumns,
                ToAsync([]))],
                CancellationToken.None));

        Assert.Equal(JetErrorCodes.EmptyWorkbook, ex.Code);
        Assert.Equal(3, await env.ScalarAsync("SELECT COUNT(*) FROM pbc_gl"));
        Assert.Equal(1, await env.ScalarAsync("SELECT COUNT(*) FROM import_batch_source"));
        Assert.Equal(3, await env.ScalarAsync("SELECT row_count FROM import_batch"));
    }

    [Fact]
    public async Task AppendBatch_ClearsTargetAndCommittedMapping_LeavesOtherKindAlone()
    {
        using var env = new Env();
        var first = await env.ReplaceThreeRowsAsync();

        // 先投影並 commit mapping，模擬已經完成配對的狀態
        var glRepo = new LocalGlRepository(env.Database);
        var projection = await glRepo.ProjectStagingToTargetAsync(
            env.ProjectId, first.Batch.BatchId, DualSpec(), 10_000, DateParseOptions.Default, periodStart: DateOnly.MinValue, periodEnd: DateOnly.MaxValue,
            postingStatusMapped: false, postingStatusPolicy: null, committedUtc: DateTimeOffset.UnixEpoch,
            CancellationToken.None);
        Assert.Empty(projection.Errors);

        var mappingStore = new LocalMappingStateStore(env.Database);
        await mappingStore.SaveAsync(
            env.ProjectId,
            new CommittedMapping(DatasetKind.Gl, DualSpec().Mapping, "dual", first.Batch.BatchId, DateTimeOffset.UtcNow),
            CancellationToken.None);
        await mappingStore.SaveAsync(
            env.ProjectId,
            new CommittedMapping(
                DatasetKind.Tb,
                new Dictionary<string, string> { [TbMappingKeys.AccountNumber] = "acc" },
                "direct", "tb-batch", DateTimeOffset.UtcNow),
            CancellationToken.None);

        await env.ImportRepo.AppendToBatchAsync(
            env.ProjectId, DatasetKind.Gl, [new ImportSourceInput(Source("q2.csv"), GlColumns,
            ToAsync([Row(2, "D3", "7", null)]))],
            CancellationToken.None);

        // 附加資料會改變這個資料集的內容，所以它的 target 與 mapping 都要失效，TB 的 mapping 則不受影響
        Assert.Equal(0, await env.ScalarAsync("SELECT COUNT(*) FROM gl"));
        Assert.Null(await mappingStore.FindAsync(env.ProjectId, DatasetKind.Gl, CancellationToken.None));
        Assert.NotNull(await mappingStore.FindAsync(env.ProjectId, DatasetKind.Tb, CancellationToken.None));
    }

    [Fact]
    public async Task GlProjection_MultiSource_TargetKeysAreBatchSortKeys()
    {
        using var env = new Env();
        var first = await env.ReplaceThreeRowsAsync();

        await env.ImportRepo.AppendToBatchAsync(
            env.ProjectId, DatasetKind.Gl, [new ImportSourceInput(Source("q2.csv"), GlColumns,
            ToAsync([Row(2, "D3", "7", null), Row(3, "D3", null, "7")]))],
            CancellationToken.None);

        var glRepo = new LocalGlRepository(env.Database);
        var result = await glRepo.ProjectStagingToTargetAsync(
            env.ProjectId, first.Batch.BatchId, DualSpec(), 10_000, DateParseOptions.Default, periodStart: DateOnly.MinValue, periodEnd: DateOnly.MaxValue,
            postingStatusMapped: false, postingStatusPolicy: null, committedUtc: DateTimeOffset.UnixEpoch,
            CancellationToken.None);

        Assert.Equal(5, result.ProjectedRowCount);

        // target.source_row_number 存的是批次排序鍵，資料可靠性測試（V3）的抽樣以它為基礎。兩個來源的檔內列號 {2,3} 會重複，
        // 所以排序鍵 {2,3,4,5,6} 必須唯一，否則抽樣的排序不穩定
        Assert.Equal(5, await env.ScalarAsync(
            "SELECT COUNT(DISTINCT source_row_number) FROM gl"));
        Assert.Equal(2 + 3 + 4 + 5 + 6, await env.ScalarAsync(
            "SELECT SUM(source_row_number) FROM gl"));
    }

    // ---- 欄位集合收斂，預期值來自依規格手算的小型固定資料集 ----

    private static StagingRow RawRow(int number, params (string Key, string Value)[] cells)
    {
        return new StagingRow(
            number,
            cells.ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal));
    }

    [Fact]
    public async Task ReplaceBatch_PlaceholderWithoutData_DroppedFromBatchAndPersistedColumns()
    {
        using var env = new Env();

        // 標頭中間有一格空白，讀取時會替它產生 COL_2 欄。這一欄整欄沒有資料，所以要從批次欄位中移除，存進資料庫的 columns_json 也要跟著更新
        var result = await env.ImportRepo.ReplaceBatchAsync(
            env.ProjectId, DatasetKind.Gl, [new ImportSourceInput(Source("h1.xlsx", sheetName: "上半年"),
            ["doc", "COL_2", "amt"],
            ToAsync([RawRow(2, ("doc", "D1"), ("amt", "100")), RawRow(3, ("doc", "D2"), ("amt", "5"))]))],
            CancellationToken.None);

        Assert.Equal(["doc", "amt"], result.Batch.Columns);

        await using var connection = env.Database.CreateConnection(env.ProjectId);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT columns_json FROM import_batch";
        Assert.Equal("""["doc","amt"]""", (string)(await command.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task ReplaceBatch_PlaceholderWithData_StaysInBatchColumns()
    {
        using var env = new Env();

        var result = await env.ImportRepo.ReplaceBatchAsync(
            env.ProjectId, DatasetKind.Gl, [new ImportSourceInput(Source("h1.xlsx"),
            ["doc", "COL_2", "amt"],
            ToAsync([RawRow(2, ("doc", "D1"), ("COL_2", "x"), ("amt", "100"))]))],
            CancellationToken.None);

        Assert.Equal(["doc", "COL_2", "amt"], result.Batch.Columns);
    }

    [Fact]
    public async Task ReplaceBatch_PlaceholderWithDataOnlyInSecondSource_FailsAfterStreamingAndKeepsTheOldBatch()
    {
        using var env = new Env();
        await env.ReplaceThreeRowsAsync(); // 先前匯入的批次：q1.csv，3 列

        // 一次取代匯入兩個來源。具名欄相同，所以事前比對通過，但第二個來源自動產生的 COL_8 欄有資料，讀完才發現欄位不同。
        // 訊息和追加時共用同一句，交易還原後先前匯入的批次完全不變。
        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => env.ImportRepo.ReplaceBatchAsync(
                env.ProjectId, DatasetKind.Gl,
                [
                    new ImportSourceInput(Source("h1.csv"), GlColumns, ToAsync([Row(2, "D3", "7", null)])),
                    new ImportSourceInput(Source("h2.csv"), [.. GlColumns, "COL_8"],
                        ToAsync([RawRow(2, ("doc", "D4"), ("COL_8", "孤兒值"))]))
                ],
                CancellationToken.None));

        Assert.Equal(JetErrorCodes.ColumnMismatch, ex.Code);
        Assert.Equal("檔案「h2.csv」的欄位與其他來源不一致（來源多出：COL_8）。本次未匯入，先前匯入的資料不受影響。請先在 Excel 把欄位對齊後再匯入。", ex.Message);
        Assert.Equal(3, await env.ScalarAsync("SELECT COUNT(*) FROM pbc_gl"));
        Assert.Equal(1, await env.ScalarAsync("SELECT COUNT(*) FROM import_batch_source"));
        Assert.Equal(1, await env.ScalarAsync("SELECT COUNT(*) FROM import_batch WHERE source_file_name = 'q1.csv' AND row_count = 3"));
    }

    [Fact]
    public async Task AppendBatch_PhantomPlaceholderInFirstSource_MergesWithPlainSecondSource()
    {
        using var env = new Env();

        // 兩張工作表：前一張的標頭中間有一格空白，具名欄是 {A,B,D}，空白的那一格產生沒有資料的 COL_3。後一張的具名欄 {A,B,D} 是連續的。
        // 兩邊的具名欄集合相同，收斂後可以合併成同一個批次
        await env.ImportRepo.ReplaceBatchAsync(
            env.ProjectId, DatasetKind.Gl, [new ImportSourceInput(Source("h1.xlsx", sheetName: "上半年"),
            ["A", "B", "COL_3", "D"],
            ToAsync([RawRow(2, ("A", "a1"), ("B", "b1"), ("D", "d1"))]))],
            CancellationToken.None);

        var result = await env.ImportRepo.AppendToBatchAsync(
            env.ProjectId, DatasetKind.Gl, [new ImportSourceInput(Source("h1.xlsx", sheetName: "下半年"),
            ["A", "B", "D"],
            ToAsync([RawRow(2, ("A", "a2"), ("B", "b2"), ("D", "d2"))]))],
            CancellationToken.None);

        Assert.Equal(["A", "B", "D"], result.Batch.Columns);
        Assert.Equal(2, result.Batch.RowCount);
    }

    [Fact]
    public async Task AppendBatch_PhantomPlaceholderInAppendedSource_MergesIntoPlainBatch()
    {
        using var env = new Env();

        // 反過來，第一個來源沒有自動產生的 COL_n 欄，附加來源帶著沒有資料的 COL_3，仍要能合併成功
        await env.ImportRepo.ReplaceBatchAsync(
            env.ProjectId, DatasetKind.Gl, [new ImportSourceInput(Source("h2.xlsx", sheetName: "下半年"),
            ["A", "B", "D"],
            ToAsync([RawRow(2, ("A", "a1"), ("B", "b1"), ("D", "d1"))]))],
            CancellationToken.None);

        var result = await env.ImportRepo.AppendToBatchAsync(
            env.ProjectId, DatasetKind.Gl, [new ImportSourceInput(Source("h2.xlsx", sheetName: "上半年"),
            ["A", "B", "COL_3", "D"],
            ToAsync([RawRow(2, ("A", "a2"), ("B", "b2"), ("D", "d2"))]))],
            CancellationToken.None);

        Assert.Equal(["A", "B", "D"], result.Batch.Columns);
        Assert.Equal(2, result.Batch.RowCount);
    }

    [Fact]
    public async Task AppendBatch_PlaceholderWithDataOnlyInAppendedSource_FailsAfterStreamingAndRollsBack()
    {
        using var env = new Env();
        await env.ReplaceThreeRowsAsync(); // 批次欄位是 GlColumns 的 7 個具名欄

        // 附加來源自動產生的 COL_8 欄真的有資料。具名欄的快速檢查會通過，但串流讀完後的最終檢查必須拒絕，
        // 因為有資料的欄位不能默默消失。已匯入的批次也要完全不變。
        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => env.ImportRepo.AppendToBatchAsync(
                env.ProjectId, DatasetKind.Gl, [new ImportSourceInput(Source("q2.csv"),
                [.. GlColumns, "COL_8"],
                ToAsync([Row(2, "D3", "7", null), RawRow(3, ("doc", "D4"), ("COL_8", "孤兒值"))]))],
                CancellationToken.None));

        Assert.Equal(JetErrorCodes.ColumnMismatch, ex.Code);
        Assert.Contains("COL_8", ex.Message);

        // 交易還原後，staging 列數、來源紀錄數與批次的 row_count 都回到附加前的值
        Assert.Equal(3, await env.ScalarAsync("SELECT COUNT(*) FROM pbc_gl"));
        Assert.Equal(1, await env.ScalarAsync("SELECT COUNT(*) FROM import_batch_source"));
        Assert.Equal(3, await env.ScalarAsync("SELECT row_count FROM import_batch"));
    }

    [Fact]
    public async Task AppendBatch_BatchHasPlaceholderWithData_SourceWithoutIt_Fails()
    {
        using var env = new Env();

        // 批次的 COL_3 有資料，算是有效的欄位。附加來源完全沒有這一欄，最終檢查要拒絕，並在訊息裡指出缺少這一欄
        await env.ImportRepo.ReplaceBatchAsync(
            env.ProjectId, DatasetKind.Gl, [new ImportSourceInput(Source("h1.xlsx"),
            ["A", "COL_3"],
            ToAsync([RawRow(2, ("A", "a1"), ("COL_3", "x"))]))],
            CancellationToken.None);

        var ex = await Assert.ThrowsAsync<JetActionException>(
            () => env.ImportRepo.AppendToBatchAsync(
                env.ProjectId, DatasetKind.Gl, [new ImportSourceInput(Source("h2.xlsx"),
                ["A"],
                ToAsync([RawRow(2, ("A", "a2"))]))],
                CancellationToken.None));

        Assert.Equal(JetErrorCodes.ColumnMismatch, ex.Code);
        Assert.Contains("COL_3", ex.Message);
        Assert.Equal(1, await env.ScalarAsync("SELECT COUNT(*) FROM pbc_gl"));
    }

    [Fact]
    public async Task GlProjection_BadRowInAppendedSource_ErrorCarriesSourceLabel()
    {
        using var env = new Env();
        var first = await env.ReplaceThreeRowsAsync();

        await env.ImportRepo.AppendToBatchAsync(
            env.ProjectId, DatasetKind.Gl, [new ImportSourceInput(Source("q2.xlsx", sheetName: "Q2"), GlColumns,
            ToAsync([Row(2, "D3", "7", null), Row(3, "D3", "not-a-number", null)]))],
            CancellationToken.None);

        var glRepo = new LocalGlRepository(env.Database);
        var result = await glRepo.ProjectStagingToTargetAsync(
            env.ProjectId, first.Batch.BatchId, DualSpec(), 10_000, DateParseOptions.Default, periodStart: DateOnly.MinValue, periodEnd: DateOnly.MaxValue,
            postingStatusMapped: false, postingStatusPolicy: null, committedUtc: DateTimeOffset.UnixEpoch,
            CancellationToken.None);

        Assert.Equal(0, result.ProjectedRowCount);
        var error = Assert.Single(result.Errors);

        // 多來源批次的錯誤要指回哪個檔案、哪張工作表的第幾列。列號用的是檔內列號 3，而不是批次鍵 6
        Assert.Equal(3, error.SourceRowNumber);
        Assert.Equal("q2.xlsx [Q2]", error.SourceLabel);
    }
}
