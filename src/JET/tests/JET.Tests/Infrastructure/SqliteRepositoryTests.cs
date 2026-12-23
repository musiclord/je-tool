using JET.AuditCore;
using JET.Domain;
using JET.Infrastructure;
using Microsoft.Data.Sqlite;
using Xunit;

namespace JET.Tests.Infrastructure;

public sealed class SqliteRepositoryTests
{
    // 已存結果的產生時間讀不出來時，回報結果過期，請使用者重新執行。
    [Theory]
    [InlineData("validation_result", ResultKind.Validation)]
    [InlineData("prescreen_result", ResultKind.Prescreen)]
    public async Task ResultWithUnreadableGeneratedTime_AsksForRerun(string table, ResultKind kind)
    {
        using var root = new TempProjectRoot();
        var db = new SqliteProjectDatabase(new JetProjectFolder(root.Path));
        const string projectId = "damaged-result-time";
        await db.EnsureCreatedAsync(projectId, CancellationToken.None);
        var repository = new LocalResultStore(db);
        await repository.SaveAsync(projectId, new ResultRecord("synthetic-result", kind, DateTimeOffset.UnixEpoch, "{}"), CancellationToken.None);
        await using (var connection = db.CreateConnection(projectId))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"UPDATE {table} SET generated_utc = 'broken';";
            await command.ExecuteNonQueryAsync();
        }

        var error = await Assert.ThrowsAsync<JetActionException>(() => repository.FindLatestAsync(projectId, kind, CancellationToken.None));

        Assert.Equal(JetErrorCodes.StaleResult, error.Code);
        Assert.Contains("重新執行", error.Message);
    }

    // 預篩選結果的產生時間讀不出來時，訊息和畫面上預篩選結果過期的那一句相同。匯出底稿也會讀這筆結果，所以訊息不提報告。
    [Fact]
    public async Task PrescreenResult_WithUnreadableGeneratedTime_AsksToRerunPrescreenWithoutMentioningAReport()
    {
        using var root = new TempProjectRoot();
        var db = new SqliteProjectDatabase(new JetProjectFolder(root.Path));
        const string projectId = "unreadable-prescreen-time";
        await db.EnsureCreatedAsync(projectId, CancellationToken.None);
        var repository = new LocalResultStore(db);
        await repository.SaveAsync(projectId,
            new ResultRecord("synthetic-result", ResultKind.Prescreen, DateTimeOffset.UnixEpoch, "{}"), CancellationToken.None);
        await using (var connection = db.CreateConnection(projectId))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE prescreen_result SET generated_utc = 'synthetic-unreadable-time';";
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }

        var error = await Assert.ThrowsAsync<JetActionException>(() =>
            repository.FindLatestAsync(projectId, ResultKind.Prescreen, CancellationToken.None));

        Assert.Equal(JetErrorCodes.StaleResult, error.Code);
        Assert.Equal("預篩選結果已過期，請按「重新執行預篩選」。", error.Message);
        Assert.DoesNotContain("報告", error.Message, StringComparison.Ordinal);
    }

    // 已儲存情境的儲存時間、排列位置或編號讀不出來時，回報資料庫損壞。
    [Theory]
    [InlineData("UPDATE filter_scenario SET saved_utc = 'broken';")]
    [InlineData("UPDATE filter_scenario SET position = 2147483648;")]
    [InlineData("UPDATE filter_scenario SET scenario_id = 2147483648;")]
    public async Task ScenarioWithUnreadableColumns_IsReportedAsDatabaseCorruption(string damage)
    {
        using var root = new TempProjectRoot();
        var db = new SqliteProjectDatabase(new JetProjectFolder(root.Path));
        const string projectId = "damaged-scenario-columns";
        await db.EnsureCreatedAsync(projectId, CancellationToken.None);
        var repository = new LocalFilterScenarioStore(db);
        await repository.ReplaceAllAsync(projectId, [new SavedFilterScenario(1, "synthetic", "", "{}", DateTimeOffset.UnixEpoch)], CancellationToken.None);
        await using (var connection = db.CreateConnection(projectId))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = damage;
            await command.ExecuteNonQueryAsync();
        }

        var error = await Assert.ThrowsAsync<JetActionException>(() => repository.ListAsync(projectId, CancellationToken.None));

        Assert.Equal(JetErrorCodes.DatabaseCorrupt, error.Code);
        Assert.Contains("備份", error.Message);
    }

    [Theory]
    [InlineData("UPDATE import_batch SET imported_utc = 'broken';")]
    [InlineData("UPDATE import_batch SET row_count = -1;")]
    [InlineData("UPDATE import_batch SET columns_json = '{}';")]
    [InlineData("UPDATE import_batch SET columns_json = 'null';")]
    [InlineData("UPDATE import_batch_source SET imported_utc = 'broken';")]
    [InlineData("UPDATE import_batch_source SET row_count = -1;")]
    public async Task UnreadableImportBatch_IsReportedAsDatabaseCorruption(string damage)
    {
        using var root = new TempProjectRoot();
        var db = new SqliteProjectDatabase(new JetProjectFolder(root.Path));
        const string projectId = "damaged-import-batch";
        await db.EnsureCreatedAsync(projectId, CancellationToken.None);
        var repository = new LocalImportRepository(db);
        await repository.ReplaceBatchAsync(projectId, DatasetKind.Gl,
            [new ImportSourceInput(Source("synthetic.xlsx"), ["doc"], ToAsync([new StagingRow(2, new Dictionary<string, string> { ["doc"] = "J1" })]))], CancellationToken.None);
        await using (var connection = db.CreateConnection(projectId))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = damage;
            await command.ExecuteNonQueryAsync();
        }

        var error = await Assert.ThrowsAsync<JetActionException>(() => repository.GetLatestBatchAsync(projectId, DatasetKind.Gl, CancellationToken.None));

        Assert.Equal(JetErrorCodes.DatabaseCorrupt, error.Code);
        Assert.Contains("備份", error.Message);
        Assert.DoesNotContain("broken", error.Message);
    }

    [Fact]
    public async Task MissingResultStaleState_IsReportedAsDatabaseCorruption()
    {
        using var root = new TempProjectRoot();
        var db = new SqliteProjectDatabase(new JetProjectFolder(root.Path));
        const string projectId = "missing-result-state";
        await db.EnsureCreatedAsync(projectId, CancellationToken.None);
        await using (var connection = db.CreateConnection(projectId))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM result_stale_state;";
            await command.ExecuteNonQueryAsync();
        }

        var error = await Assert.ThrowsAsync<JetActionException>(() => new LocalResultStaleStateStore(db).ReadAsync(projectId, CancellationToken.None));

        Assert.Equal(JetErrorCodes.DatabaseCorrupt, error.Code);
        Assert.Contains("備份", error.Message);
    }

    [Fact]
    public async Task UnicodeUppercase_IsConsistentOnReopenedAndReadOnlyConnections()
    {
        using var root = new TempProjectRoot();
        var db = new SqliteProjectDatabase(new JetProjectFolder(root.Path));
        const string projectId = "unicode-connection";
        await db.EnsureCreatedAsync(projectId, CancellationToken.None);
        for (var attempt = 0; attempt < 4; attempt++)
        {
            await using var connection = attempt == 3 ? db.CreateReadOnlyConnection(projectId) : db.CreateConnection(projectId);
            if (attempt == 2)
                connection.ConnectionString = new SqliteConnectionStringBuilder(connection.ConnectionString) { Pooling = false }.ConnectionString;
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT UPPER('café'), UPPER('élise'), UPPER('中文'), UPPER('abc'), UPPER(''), UPPER(NULL)";
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal("CAFÉ", reader.GetString(0));
            Assert.Equal("ÉLISE", reader.GetString(1));
            Assert.Equal("中文", reader.GetString(2));
            Assert.Equal("ABC", reader.GetString(3));
            Assert.Equal("", reader.GetString(4));
            Assert.True(reader.IsDBNull(5));
        }
    }

    private static async IAsyncEnumerable<StagingRow> ToAsync(IEnumerable<StagingRow> rows)
    {
        foreach (var row in rows)
        {
            yield return row;
        }

        await Task.CompletedTask;
    }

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

    /// <summary>建立單一來源的描述。路徑刻意指向不存在的檔案，因為 repository 不會讀寫檔案系統。</summary>
    private static ImportSourceDescriptor Source(string fileName) =>
        new($@"C:\{fileName}", fileName, null, null, null);

    private static async Task<long> ScalarAsync(SqliteProjectDatabase db, string projectId, string sql)
    {
        await using var connection = db.CreateConnection(projectId);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var result = await command.ExecuteScalarAsync();
        return result is DBNull or null ? 0L : Convert.ToInt64(result);
    }

    [Fact]
    public async Task SchemaManager_CreatesAllExpectedTables()
    {
        using var root = new TempProjectRoot();
        var db = new SqliteProjectDatabase(new JetProjectFolder(root.Path));
        var projectId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(Path.Combine(root.Path, projectId));

        await db.EnsureCreatedAsync(projectId, CancellationToken.None);

        var inspector = new LocalDevDatabaseInspector(db);
        var overview = await inspector.GetOverviewAsync(projectId, CancellationToken.None);

        var names = overview.Tables.Select(t => t.Name).ToList();
        Assert.Contains("schema_info", names);
        Assert.Contains("import_batch", names);
        Assert.Contains("pbc_gl", names);
        Assert.Contains("pbc_tb", names);
        Assert.Contains("field_mapping", names);
        Assert.Contains("gl", names);
        Assert.Contains("tb", names);
    }

    /// <summary>
    /// 上次確認的配對那一列讀不出來時，當作沒有上次的配對。但案件資料庫本身開不了時，照常回報錯誤，
    /// 和讀取現在有效的配對一樣（見 LocalMappingStateStore.FindPreviousAsync 的註解）。
    /// missing 是資料夾裡沒有資料庫檔，empty 是資料庫檔為 0 位元組。
    /// </summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("empty")]
    public async Task MappingStateStore_PreviousMappingWhenDatabaseCannotBeOpened_ThrowsLikeCurrentMapping(string damage)
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var store = new LocalMappingStateStore(new SqliteProjectDatabase(folder));
        const string projectId = "previous-mapping-database";
        Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
        if (damage == "empty")
        {
            await File.WriteAllBytesAsync(folder.GetDatabasePath(projectId), []);
        }

        var current = await Assert.ThrowsAsync<JetActionException>(() => store.FindAsync(
            projectId,
            DatasetKind.Gl,
            CancellationToken.None));
        var previous = await Assert.ThrowsAsync<JetActionException>(() => store.FindPreviousAsync(
            projectId,
            DatasetKind.Gl,
            CancellationToken.None));

        Assert.Equal(JetErrorCodes.FileReadError, current.Code);
        Assert.Equal(current.Code, previous.Code);
        Assert.Equal(current.Message, previous.Message);
    }

    [Fact]
    public async Task MappingStateStore_RowWithAnEarlierFormatVersion_IsRejectedAsOldProject()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var db = new SqliteProjectDatabase(folder);
        var projectId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
        await db.EnsureCreatedAsync(projectId, CancellationToken.None);

        await using (var connection = db.CreateConnection(projectId))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                INSERT INTO field_mapping
                    (dataset_kind, mapping_json, mode_name, source_batch_id, committed_utc, format_version, options_json)
                VALUES
                    ('gl', '{"approvalDate":"Approval Date"}', 'signed', 'legacy-batch',
                     '1970-01-01T00:00:00.0000000+00:00', 1, NULL);
                """;
            await command.ExecuteNonQueryAsync();
        }

        // 第 1 版格式的配對是較早版本的 JET 存的。讀到這種配對時不照當時的語意解讀，直接告訴使用者要重新建立案件。
        var exception = await Assert.ThrowsAsync<JetActionException>(() => new LocalMappingStateStore(db).FindAsync(
            projectId,
            DatasetKind.Gl,
            CancellationToken.None));

        Assert.Equal(JetErrorCodes.InvalidProjectSchema, exception.Code);
        // 遇到較早版本的 JET 建立的案件時，整個程式都用同一句訊息，寫明要刪除後重新建立。
        Assert.Equal(
            "這個案件是較早版本的 JET 建立的，目前版本無法開啟，請刪除後重新建立案件並匯入資料。",
            exception.Message);
    }

    [Fact]
    public async Task ReplaceBatch_ClearsPriorKindState_LeavesOtherKindAlone()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var db = new SqliteProjectDatabase(folder);
        var importRepo = new LocalImportRepository(db);
        var mappingStore = new LocalMappingStateStore(db);
        var projectId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
        // 案件資料庫只在建立案件時產生，讀寫前的檢查不順便建表，所以照建立案件的做法先建表。
        await db.EnsureCreatedAsync(projectId, CancellationToken.None);

        // 建立批次 A（gl，3 列），投影出 target 資料，並儲存 GL 的配對
        var batchA = (await importRepo.ReplaceBatchAsync(
            projectId, DatasetKind.Gl, [new ImportSourceInput(Source("a.xlsx"),
            ["doc", "date", "acc", "name", "desc", "debit", "credit"],
            ToAsync([Row(2, "D1", "100", null), Row(3, "D1", null, "100"), Row(4, "D2", "5", null)]))],
            CancellationToken.None)).Batch;

        Assert.Equal(3, batchA.RowCount);

        var glRepo = new LocalGlRepository(db);
        var projection = await glRepo.ProjectStagingToTargetAsync(
            projectId, batchA.BatchId, DualSpec(), 10_000, DateParseOptions.Default, periodStart: DateOnly.MinValue, periodEnd: DateOnly.MaxValue,
            postingStatusMapped: false, postingStatusPolicy: null, committedUtc: DateTimeOffset.UnixEpoch,
            CancellationToken.None);
        Assert.Empty(projection.Errors);

        await mappingStore.SaveAsync(
            projectId,
            new CommittedMapping(DatasetKind.Gl, DualSpec().Mapping, "dual", batchA.BatchId, DateTimeOffset.UtcNow),
            CancellationToken.None);

        // TB 也存一筆配對，確認它不受 GL 換批次影響
        await mappingStore.SaveAsync(
            projectId,
            new CommittedMapping(
                DatasetKind.Tb,
                new Dictionary<string, string> { [TbMappingKeys.AccountNumber] = "acc" },
                "direct", "tb-batch", DateTimeOffset.UtcNow),
            CancellationToken.None);

        // 匯入批次 B（gl，2 列）後，批次 A 的 staging、batch、target 與 mapping 都應清除
        var batchB = (await importRepo.ReplaceBatchAsync(
            projectId, DatasetKind.Gl, [new ImportSourceInput(Source("b.xlsx"),
            ["doc", "date", "acc", "name", "desc", "debit", "credit"],
            ToAsync([Row(2, "D9", "1", null), Row(3, "D9", null, "1")]))],
            CancellationToken.None)).Batch;

        Assert.Equal(2, batchB.RowCount);

        Assert.Equal(1, await ScalarAsync(db, projectId, "SELECT COUNT(*) FROM import_batch WHERE dataset_kind='gl'"));
        Assert.Equal(2, await ScalarAsync(db, projectId, "SELECT COUNT(*) FROM pbc_gl"));
        Assert.Equal(0, await ScalarAsync(db, projectId, "SELECT COUNT(*) FROM gl"));
        Assert.Null(await mappingStore.FindAsync(projectId, DatasetKind.Gl, CancellationToken.None));
        Assert.NotNull(await mappingStore.FindAsync(projectId, DatasetKind.Tb, CancellationToken.None));

        var latest = await importRepo.GetLatestBatchAsync(projectId, DatasetKind.Gl, CancellationToken.None);
        Assert.NotNull(latest);
        Assert.Equal(batchB.BatchId, latest.BatchId);
        Assert.Equal(["doc", "date", "acc", "name", "desc", "debit", "credit"], latest.Columns);
    }

    [Fact]
    public async Task GlProjection_InsertsRowsAndBalancedSumIsZero()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var db = new SqliteProjectDatabase(folder);
        var importRepo = new LocalImportRepository(db);
        var projectId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
        // 照建立案件的做法先建表。
        await db.EnsureCreatedAsync(projectId, CancellationToken.None);

        var batch = (await importRepo.ReplaceBatchAsync(
            projectId, DatasetKind.Gl, [new ImportSourceInput(Source("a.xlsx"),
            ["doc", "date", "acc", "name", "desc", "debit", "credit"],
            ToAsync([
                Row(2, "D1", "100.50", null),
                Row(3, "D1", null, "100.50"),
                Row(4, "D2", "0", null)
            ]))],
            CancellationToken.None)).Batch;

        var glRepo = new LocalGlRepository(db);
        var result = await glRepo.ProjectStagingToTargetAsync(
            projectId, batch.BatchId, DualSpec(), 10_000, DateParseOptions.Default, periodStart: DateOnly.MinValue, periodEnd: DateOnly.MaxValue,
            postingStatusMapped: false, postingStatusPolicy: null, committedUtc: DateTimeOffset.UnixEpoch,
            CancellationToken.None);

        Assert.Empty(result.Errors);
        Assert.Equal(3, result.ProjectedRowCount);
        Assert.Equal(3, await ScalarAsync(db, projectId, "SELECT COUNT(*) FROM gl"));
        Assert.Equal(0, await ScalarAsync(db, projectId, "SELECT SUM(amount_scaled) FROM gl"));
        Assert.Equal(1, await ScalarAsync(db, projectId,
            "SELECT COUNT(*) FROM gl WHERE dr_cr='CREDIT' AND credit_amount_scaled=1005000"));
        Assert.Equal(0, await ScalarAsync(db, projectId,
            "SELECT COUNT(*) FROM gl WHERE line_item IS NULL"));
    }

    [Fact]
    public async Task GlProjection_LineItemUnmapped_AutoNumbersPerVoucher()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var db = new SqliteProjectDatabase(folder);
        var importRepo = new LocalImportRepository(db);
        var projectId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
        // 照建立案件的做法先建表。
        await db.EnsureCreatedAsync(projectId, CancellationToken.None);

        // 交錯送入：批次排序鍵 source_row_number 照送入順序排列，D1 在第 1、3、4 位，D2 在第 2、5 位。
        var batch = (await importRepo.ReplaceBatchAsync(
            projectId, DatasetKind.Gl, [new ImportSourceInput(Source("a.xlsx"),
            ["doc", "date", "acc", "name", "desc", "debit", "credit"],
            ToAsync([
                Row(2, "D1", "100", null),
                Row(3, "D2", "5", null),
                Row(4, "D1", null, "100"),
                Row(5, "D1", "1", null),
                Row(6, "D2", null, "5")
            ]))],
            CancellationToken.None)).Batch;

        var glRepo = new LocalGlRepository(db);
        var result = await glRepo.ProjectStagingToTargetAsync(
            projectId, batch.BatchId, DualSpec(), 10_000, DateParseOptions.Default, periodStart: DateOnly.MinValue, periodEnd: DateOnly.MaxValue,
            postingStatusMapped: false, postingStatusPolicy: null, committedUtc: DateTimeOffset.UnixEpoch,
            CancellationToken.None);

        Assert.Empty(result.Errors);
        // 每一列都有編號，沒有 null
        Assert.Equal(0, await ScalarAsync(db, projectId, "SELECT COUNT(*) FROM gl WHERE line_item IS NULL"));
        // 每張傳票各自從 1 開始編號：D1 最後一列（source_row_number 最大）是 "3"，D2 是 "2"
        Assert.Equal(3, await ScalarAsync(db, projectId,
            "SELECT line_item FROM gl WHERE voucher_number='D1' ORDER BY source_row_number DESC LIMIT 1"));
        Assert.Equal(2, await ScalarAsync(db, projectId,
            "SELECT line_item FROM gl WHERE voucher_number='D2' ORDER BY source_row_number DESC LIMIT 1"));
        // D1 第一列是 "1"
        Assert.Equal(1, await ScalarAsync(db, projectId,
            "SELECT line_item FROM gl WHERE voucher_number='D1' ORDER BY source_row_number ASC LIMIT 1"));
    }

    [Fact]
    public async Task GlProjection_LineItemUnmapped_AutoNumbersAfterVoucherNumberFillDown()
    {
        using var root = new TempProjectRoot();
        var db = new SqliteProjectDatabase(new JetProjectFolder(root.Path));
        const string projectId = "voucher-fill-down";
        await db.EnsureCreatedAsync(projectId, CancellationToken.None);
        var batch = (await new LocalImportRepository(db).ReplaceBatchAsync(
            projectId, DatasetKind.Gl, [new ImportSourceInput(Source("a.xlsx"),
            ["doc", "date", "acc", "name", "desc", "debit", "credit"],
            ToAsync([
                Row(2, "A", "100", null),
                Row(3, "", null, "60"),
                Row(4, "B", "50", null),
                Row(5, "", null, "50"),
                Row(6, "A", null, "40")
            ]))],
            CancellationToken.None)).Batch;

        var spec = DualSpec();
        spec = spec with { Options = spec.Options with { FillDownFields = [GlMappingKeys.VoucherNumber] } };
        var result = await new LocalGlRepository(db).ProjectStagingToTargetAsync(
            projectId, batch.BatchId, spec, 10_000, DateParseOptions.Default, DateOnly.MinValue, DateOnly.MaxValue,
            postingStatusMapped: false, postingStatusPolicy: null, committedUtc: DateTimeOffset.UnixEpoch,
            CancellationToken.None);
        Assert.Empty(result.Errors);
        Assert.Equal(2, result.FillDownCellCount);

        await using var connection = db.CreateConnection(projectId);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT source_row_number, voucher_number, line_item FROM gl ORDER BY source_row_number";
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<(long Row, string Voucher, string LineItem)>();
        while (await reader.ReadAsync())
        {
            rows.Add((reader.GetInt64(0), reader.GetString(1), reader.GetString(2)));
        }

        Assert.Equal([(2L, "A", "1"), (3L, "A", "2"), (4L, "B", "1"), (5L, "B", "2"), (6L, "A", "3")], rows);
    }

    /// <summary>
    /// lineItem 未對應時，逐傳票編號必須是冪等的：同一批次投影兩次，
    /// 依 voucher_number 與 source_row_number 讀回的完整編號序列要完全相同。
    /// 投影會先 DELETE target 再重建。編號如果依賴殘留的 rowid 或插入順序，而不是 source_row_number，
    /// 重新投影後編號就會跑掉。這個測試比對兩次投影後的序列字串，確認兩者相等。
    /// </summary>
    [Fact]
    public async Task GlProjection_LineItemUnmapped_RenumberingIsIdempotent()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var db = new SqliteProjectDatabase(folder);
        var importRepo = new LocalImportRepository(db);
        var projectId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
        // 照建立案件的做法先建表。
        await db.EnsureCreatedAsync(projectId, CancellationToken.None);

        // 多傳票交錯送入（無 lineItem）。
        var batch = (await importRepo.ReplaceBatchAsync(
            projectId, DatasetKind.Gl, [new ImportSourceInput(Source("a.xlsx"),
            ["doc", "date", "acc", "name", "desc", "debit", "credit"],
            ToAsync([
                Row(2, "D1", "100", null),
                Row(3, "D2", "5", null),
                Row(4, "D1", null, "100"),
                Row(5, "D1", "1", null),
                Row(6, "D2", null, "5")
            ]))],
            CancellationToken.None)).Batch;

        var glRepo = new LocalGlRepository(db);

        // 第一次投影後讀回編號序列
        var first = await glRepo.ProjectStagingToTargetAsync(
            projectId, batch.BatchId, DualSpec(), 10_000, DateParseOptions.Default, periodStart: DateOnly.MinValue, periodEnd: DateOnly.MaxValue,
            postingStatusMapped: false, postingStatusPolicy: null, committedUtc: DateTimeOffset.UnixEpoch,
            CancellationToken.None);
        Assert.Empty(first.Errors);
        var sequenceAfterFirst = await LineItemSequenceAsync(db, projectId);

        // 同批次第二次投影，序列應與第一次完全相同
        var second = await glRepo.ProjectStagingToTargetAsync(
            projectId, batch.BatchId, DualSpec(), 10_000, DateParseOptions.Default, periodStart: DateOnly.MinValue, periodEnd: DateOnly.MaxValue,
            postingStatusMapped: false, postingStatusPolicy: null, committedUtc: DateTimeOffset.UnixEpoch,
            CancellationToken.None);
        Assert.Empty(second.Errors);
        var sequenceAfterSecond = await LineItemSequenceAsync(db, projectId);

        // 同時確認編號本身正確（交錯輸入時 D1 為 1,2,3、D2 為 1,2），以及重新投影後不變。
        Assert.Equal("1,2,3,1,2", sequenceAfterFirst);
        Assert.Equal(sequenceAfterFirst, sequenceAfterSecond);
    }

    /// <summary>
    /// voucher_number 為 NULL 的邊界情況：逐傳票編號把所有沒有傳票號碼的列當成同一個分區，
    /// 在分區內依 source_row_number 固定編成 1 到 k。真實傳票 "D1" 自己編成 1 與 2，兩邊互不影響。
    /// 要產生 NULL 的 voucher_number，這些列的值字典不能有 doc 鍵，因為有鍵但值為空字串 "" 時不算 null。
    /// 所以這些列直接建構 StagingRow，不用一律帶 doc 的 Row()。
    /// 預期值依規格：編號用 ROW_NUMBER OVER (PARTITION BY voucher_number ...)，SQLite 把 NULL 視為同一分區。
    /// </summary>
    [Fact]
    public async Task GlProjection_LineItemUnmapped_NullVoucherNumber_NumbersWithinNullGroup()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var db = new SqliteProjectDatabase(folder);
        var importRepo = new LocalImportRepository(db);
        var projectId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
        // 照建立案件的做法先建表。
        await db.EnsureCreatedAsync(projectId, CancellationToken.None);

        // 缺少 doc 鍵時，投影後的 voucher_number 為 NULL，有鍵但值為空字串則不算。這些列仍然填入 debit，確保可以投影。
        StagingRow NoDocRow(int n, string debit) => new(n, new Dictionary<string, string>
        {
            ["date"] = "2024-01-01", ["acc"] = "1101", ["name"] = "現金", ["desc"] = "t", ["debit"] = debit
        });

        // 交錯排列：3 列沒有 doc（source_row_number 為 2、4、6），傳票 D1 有兩列（3、5）。
        var batch = (await importRepo.ReplaceBatchAsync(
            projectId, DatasetKind.Gl, [new ImportSourceInput(Source("a.xlsx"),
            ["doc", "date", "acc", "name", "desc", "debit", "credit"],
            ToAsync([
                NoDocRow(2, "10"),
                Row(3, "D1", "100", null),
                NoDocRow(4, "20"),
                Row(5, "D1", null, "100"),
                NoDocRow(6, "30")
            ]))],
            CancellationToken.None)).Batch;

        var glRepo = new LocalGlRepository(db);
        var result = await glRepo.ProjectStagingToTargetAsync(
            projectId, batch.BatchId, DualSpec(), 10_000, DateParseOptions.Default, periodStart: DateOnly.MinValue, periodEnd: DateOnly.MaxValue,
            postingStatusMapped: false, postingStatusPolicy: null, committedUtc: DateTimeOffset.UnixEpoch,
            CancellationToken.None);
        Assert.Empty(result.Errors);

        // 先確認沒有傳票號碼的列確實寫成 voucher_number IS NULL。gl 的 voucher_number 允許 NULL，下面的編號斷言要有這些 NULL 列才有意義。
        Assert.Equal(3, await ScalarAsync(db, projectId,
            "SELECT COUNT(*) FROM gl WHERE voucher_number IS NULL"));

        // 每一列都有編號，包括沒有傳票號碼的列，沒有 null 的 line_item。
        Assert.Equal(0, await ScalarAsync(db, projectId, "SELECT COUNT(*) FROM gl WHERE line_item IS NULL"));

        // NULL 分區內依 source_row_number 依序編成 1 到 3：最後一列（source_row_number 最大）是 "3"，第一列是 "1"。
        Assert.Equal(3, await ScalarAsync(db, projectId,
            "SELECT line_item FROM gl WHERE voucher_number IS NULL ORDER BY source_row_number DESC LIMIT 1"));
        Assert.Equal(1, await ScalarAsync(db, projectId,
            "SELECT line_item FROM gl WHERE voucher_number IS NULL ORDER BY source_row_number ASC LIMIT 1"));

        // D1 自成一個分區，編成 1 與 2，不受 NULL 分區影響。
        Assert.Equal(2, await ScalarAsync(db, projectId,
            "SELECT line_item FROM gl WHERE voucher_number='D1' ORDER BY source_row_number DESC LIMIT 1"));
        Assert.Equal(1, await ScalarAsync(db, projectId,
            "SELECT line_item FROM gl WHERE voucher_number='D1' ORDER BY source_row_number ASC LIMIT 1"));
    }

    /// <summary>讀回 line_item 序列（依 voucher_number 與 source_row_number 排序後以逗號串接，text 欄可直接 group_concat）。</summary>
    private static async Task<string> LineItemSequenceAsync(SqliteProjectDatabase db, string projectId)
    {
        await using var connection = db.CreateConnection(projectId);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT group_concat(line_item, ',') FROM " +
            "(SELECT line_item FROM gl ORDER BY voucher_number, source_row_number)";
        var result = await command.ExecuteScalarAsync();
        return result is DBNull or null ? string.Empty : (string)result;
    }

    [Fact]
    public async Task GlProjection_LineItemMapped_KeepsSourceVerbatim()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var db = new SqliteProjectDatabase(folder);
        var importRepo = new LocalImportRepository(db);
        var projectId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
        // 照建立案件的做法先建表。
        await db.EnsureCreatedAsync(projectId, CancellationToken.None);

        // 來源有項次欄 "ln"，值有跳號（10、20）。對應這一欄後，投影要照原值保留 10、20，不會重新編成 1、2。
        StagingRow LineRow(int n, string doc, string ln, string debit) => new(n, new Dictionary<string, string>
        {
            ["doc"] = doc, ["date"] = "2024-01-01", ["acc"] = "1101", ["name"] = "現金", ["desc"] = "t",
            ["ln"] = ln, ["debit"] = debit
        });

        var batch = (await importRepo.ReplaceBatchAsync(
            projectId, DatasetKind.Gl, [new ImportSourceInput(Source("a.xlsx"),
            ["doc", "date", "acc", "name", "desc", "ln", "debit"],
            ToAsync([LineRow(2, "D1", "10", "100"), LineRow(3, "D1", "20", "200")]))],
            CancellationToken.None)).Batch;

        var spec = new GlMappingSpec(new Dictionary<string, string>
        {
            [GlMappingKeys.VoucherNumber] = "doc",
            [GlMappingKeys.GlDate] = "date",
            [GlMappingKeys.AccountNumber] = "acc",
            [GlMappingKeys.AccountName] = "name",
            [GlMappingKeys.Description] = "desc",
            [GlMappingKeys.LineItem] = "ln",
            [GlMappingKeys.DebitAmount] = "debit"
        }, GlAmountMode.DualAmount);

        var glRepo = new LocalGlRepository(db);
        var result = await glRepo.ProjectStagingToTargetAsync(
            projectId, batch.BatchId, spec, 10_000, DateParseOptions.Default, periodStart: DateOnly.MinValue, periodEnd: DateOnly.MaxValue,
            postingStatusMapped: false, postingStatusPolicy: null, committedUtc: DateTimeOffset.UnixEpoch,
            CancellationToken.None);

        Assert.Empty(result.Errors);
        Assert.Equal(10, await ScalarAsync(db, projectId,
            "SELECT line_item FROM gl ORDER BY source_row_number ASC LIMIT 1"));
        Assert.Equal(20, await ScalarAsync(db, projectId,
            "SELECT line_item FROM gl ORDER BY source_row_number DESC LIMIT 1"));
    }

    [Fact]
    public async Task GlProjection_AllAmountsZero_RollsBackAndThrows()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var db = new SqliteProjectDatabase(folder);
        var importRepo = new LocalImportRepository(db);
        var projectId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
        // 照建立案件的做法先建表。
        await db.EnsureCreatedAsync(projectId, CancellationToken.None);

        // 重現借貸欄都誤配到傳票總額的情況：每列借方等於貸方，DualAmount 算出的逐列淨額都是 0，整批 GL 的金額全部變成 0。
        var batch = (await importRepo.ReplaceBatchAsync(
            projectId, DatasetKind.Gl, [new ImportSourceInput(Source("a.xlsx"),
            ["doc", "date", "acc", "name", "desc", "debit", "credit"],
            ToAsync([Row(2, "D1", "6720", "6720"), Row(3, "D1", "6720", "6720")]))],
            CancellationToken.None)).Batch;

        var glRepo = new LocalGlRepository(db);
        var ex = await Assert.ThrowsAsync<JetActionException>(() => glRepo.ProjectStagingToTargetAsync(
            projectId, batch.BatchId, DualSpec(), 10_000, DateParseOptions.Default, periodStart: DateOnly.MinValue, periodEnd: DateOnly.MaxValue,
            postingStatusMapped: false, postingStatusPolicy: null, committedUtc: DateTimeOffset.UnixEpoch,
            CancellationToken.None));

        Assert.Equal(JetErrorCodes.GlAmountsAllZero, ex.Code);
        // 整批 rollback，gl 仍是空表，這批金額有問題的資料沒有寫入。
        Assert.Equal(0, await ScalarAsync(db, projectId, "SELECT COUNT(*) FROM gl"));
    }

    /// <summary>
    /// 偵測必填文字欄整欄空白。來源如果有兩個同名的「摘要」欄，一欄空白、一欄有值，配到空白那一欄
    /// 會讓 blank_description 每一列都誤命中。這時投影仍然成功，但 description 配到的來源欄整欄空白，
    /// 所以 ProjectionResult 會帶一則不擋下流程的警示，指出是哪個必填欄、配到哪個來源欄。有值的必填欄不會被誤報。
    /// 預期值依 GlMappedColumnAudit 的規格：只有必填文字欄整欄空白才警示，金額與日期欄不在檢查範圍內。
    /// </summary>
    [Fact]
    public async Task GlProjection_RequiredTextColumnAllEmpty_ReturnsActionableWarning()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var db = new SqliteProjectDatabase(folder);
        var importRepo = new LocalImportRepository(db);
        var projectId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
        // 照建立案件的做法先建表。
        await db.EnsureCreatedAsync(projectId, CancellationToken.None);

        // 每一列都有 desc 鍵，但值都是空字串。其餘必填欄正常，金額也不會全是 0（借方、貸方各 100）。
        StagingRow EmptyDescRow(int n, string doc, string? debit, string? credit)
        {
            var v = new Dictionary<string, string>
            {
                ["doc"] = doc, ["date"] = "2024-01-01", ["acc"] = "1101", ["name"] = "現金", ["desc"] = ""
            };
            if (debit is not null) { v["debit"] = debit; }
            if (credit is not null) { v["credit"] = credit; }
            return new StagingRow(n, v);
        }

        var batch = (await importRepo.ReplaceBatchAsync(
            projectId, DatasetKind.Gl, [new ImportSourceInput(Source("a.xlsx"),
            ["doc", "date", "acc", "name", "desc", "debit", "credit"],
            ToAsync([EmptyDescRow(2, "D1", "100", null), EmptyDescRow(3, "D1", null, "100")]))],
            CancellationToken.None)).Batch;

        var glRepo = new LocalGlRepository(db);
        var result = await glRepo.ProjectStagingToTargetAsync(
            projectId, batch.BatchId, DualSpec(), 10_000, DateParseOptions.Default, periodStart: DateOnly.MinValue, periodEnd: DateOnly.MaxValue,
            postingStatusMapped: false, postingStatusPolicy: null, committedUtc: DateTimeOffset.UnixEpoch,
            CancellationToken.None);

        Assert.Empty(result.Errors);                  // 投影成功，空摘要不會擋下投影
        Assert.Equal(2, result.ProjectedRowCount);
        var warning = Assert.Single(result.Warnings); // 只有摘要一欄是空的
        Assert.Contains("傳票摘要", warning);          // 指出是哪個必填欄
        Assert.Contains("desc", warning);             // 指出配到的來源欄
        Assert.DoesNotContain("會計科目編號", warning); // 有值的必填欄不會被誤報
    }

    /// <summary>所有必填欄都有值的正常 GL 不會產生任何空欄警示。</summary>
    [Fact]
    public async Task GlProjection_AllRequiredColumnsPopulated_NoWarnings()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var db = new SqliteProjectDatabase(folder);
        var importRepo = new LocalImportRepository(db);
        var projectId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
        // 照建立案件的做法先建表。
        await db.EnsureCreatedAsync(projectId, CancellationToken.None);

        var batch = (await importRepo.ReplaceBatchAsync(
            projectId, DatasetKind.Gl, [new ImportSourceInput(Source("a.xlsx"),
            ["doc", "date", "acc", "name", "desc", "debit", "credit"],
            ToAsync([Row(2, "D1", "100", null), Row(3, "D1", null, "100")]))],
            CancellationToken.None)).Batch;

        var glRepo = new LocalGlRepository(db);
        var result = await glRepo.ProjectStagingToTargetAsync(
            projectId, batch.BatchId, DualSpec(), 10_000, DateParseOptions.Default, periodStart: DateOnly.MinValue, periodEnd: DateOnly.MaxValue,
            postingStatusMapped: false, postingStatusPolicy: null, committedUtc: DateTimeOffset.UnixEpoch,
            CancellationToken.None);

        Assert.Empty(result.Errors);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task GlProjection_BadRow_RollsBackEntirely()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var db = new SqliteProjectDatabase(folder);
        var importRepo = new LocalImportRepository(db);
        var projectId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
        // 照建立案件的做法先建表。
        await db.EnsureCreatedAsync(projectId, CancellationToken.None);

        var batch = (await importRepo.ReplaceBatchAsync(
            projectId, DatasetKind.Gl, [new ImportSourceInput(Source("a.xlsx"),
            ["doc", "date", "acc", "name", "desc", "debit", "credit"],
            ToAsync([
                Row(2, "D1", "100", null),
                Row(3, "D1", "not-a-number", null),
                Row(4, "D2", "5", null)
            ]))],
            CancellationToken.None)).Batch;

        var glRepo = new LocalGlRepository(db);
        var result = await glRepo.ProjectStagingToTargetAsync(
            projectId, batch.BatchId, DualSpec(), 10_000, DateParseOptions.Default, periodStart: DateOnly.MinValue, periodEnd: DateOnly.MaxValue,
            postingStatusMapped: false, postingStatusPolicy: null, committedUtc: DateTimeOffset.UnixEpoch,
            CancellationToken.None);

        Assert.Equal(0, result.ProjectedRowCount);
        var error = Assert.Single(result.Errors);
        Assert.Equal(3, error.SourceRowNumber);
        Assert.Equal("debit", error.Field);
        Assert.Null(error.SourceLabel); // 單來源批次的錯誤訊息不加來源前綴。
        Assert.Equal(0, await ScalarAsync(db, projectId, "SELECT COUNT(*) FROM gl"));
    }

    [Fact]
    public async Task TbProjection_DebitCreditMode()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var db = new SqliteProjectDatabase(folder);
        var importRepo = new LocalImportRepository(db);
        var projectId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
        // 照建立案件的做法先建表。
        await db.EnsureCreatedAsync(projectId, CancellationToken.None);

        var rows = new List<StagingRow>
        {
            new(2, new Dictionary<string, string>
            {
                ["acc"] = "110201", ["name"] = "現金-台幣", ["dr"] = "418509", ["cr"] = "418509"
            }),
            new(3, new Dictionary<string, string>
            {
                ["acc"] = "110202", ["name"] = "現金-美元", ["dr"] = "107228", ["cr"] = "108719"
            })
        };

        var batch = (await importRepo.ReplaceBatchAsync(
            projectId, DatasetKind.Tb, [new ImportSourceInput(Source("tb.xlsx"),
            ["acc", "name", "dr", "cr"],
            ToAsync(rows))],
            CancellationToken.None)).Batch;

        var spec = new TbMappingSpec(
            new Dictionary<string, string>
            {
                [TbMappingKeys.AccountNumber] = "acc",
                [TbMappingKeys.AccountName] = "name",
                [TbMappingKeys.DebitAmount] = "dr",
                [TbMappingKeys.CreditAmount] = "cr"
            },
            TbChangeMode.DebitCredit);

        var tbRepo = new LocalTbRepository(db);
        var result = await tbRepo.ProjectStagingToTargetAsync(
            projectId, batch.BatchId, spec, 10_000, committedUtc: DateTimeOffset.UnixEpoch, CancellationToken.None);

        Assert.Empty(result.Errors);
        Assert.Equal(2, result.ProjectedRowCount);
        Assert.Equal(-14_910_000, await ScalarAsync(db, projectId,
            "SELECT change_amount_scaled FROM tb WHERE account_number='110202'"));
    }

    /// <summary>
    /// 控制總數的失效範圍：存入筆數與合計核對用的控制總數 gl_control_total 只來自 GL，
    /// 由 GL 投影和 gl 一起寫入。TB 投影，以及科目配對、行事曆與授權清單的匯入，都和 GL 無關，所以不能連帶把它清掉。
    /// 畫面上最常見的順序是先確認 GL、再確認 TB。如果 TB 投影清掉控制總數，GL 投影剛寫入的值就不見了，
    /// 存入筆數與合計核對會全部變成 null，等於沒有核對。
    /// 這個測試先投影 GL 寫入 gl_control_total，再投影 TB，確認控制總數仍在而且數值不變。
    /// 預期值依規格：gl_control_total 的上游只有 GL 的 target 資料，ResultReset 處理 TB 時不會動到它。
    /// </summary>
    [Fact]
    public async Task TbProjection_DoesNotClearGlControlTotal()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var db = new SqliteProjectDatabase(folder);
        var importRepo = new LocalImportRepository(db);
        var projectId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
        // 照建立案件的做法先建表。
        await db.EnsureCreatedAsync(projectId, CancellationToken.None);

        // 1) 照畫面上的順序先匯入 GL 與 TB，再投影 GL，寫入 gl_control_total（stored_row_count=2）。
        var glBatch = (await importRepo.ReplaceBatchAsync(
            projectId, DatasetKind.Gl, [new ImportSourceInput(Source("gl.xlsx"),
            ["doc", "date", "acc", "name", "desc", "debit", "credit"],
            ToAsync([Row(2, "D1", "100", null), Row(3, "D1", null, "100")]))],
            CancellationToken.None)).Batch;

        var tbBatch = (await importRepo.ReplaceBatchAsync(
            projectId, DatasetKind.Tb, [new ImportSourceInput(Source("tb.xlsx"),
            ["acc", "name", "dr", "cr"],
            ToAsync([new StagingRow(2, new Dictionary<string, string>
            {
                ["acc"] = "1101", ["name"] = "現金", ["dr"] = "100", ["cr"] = "0"
            })]))],
            CancellationToken.None)).Batch;

        var glRepo = new LocalGlRepository(db);
        await glRepo.ProjectStagingToTargetAsync(
            projectId, glBatch.BatchId, DualSpec(), 10_000, DateParseOptions.Default, periodStart: DateOnly.MinValue, periodEnd: DateOnly.MaxValue,
            postingStatusMapped: false, postingStatusPolicy: null, committedUtc: DateTimeOffset.UnixEpoch,
            CancellationToken.None);

        Assert.Equal(1, await ScalarAsync(db, projectId, "SELECT COUNT(*) FROM gl_control_total"));
        Assert.Equal(2, await ScalarAsync(db, projectId,
            "SELECT stored_row_count FROM gl_control_total WHERE singleton = 1"));

        // 2) 接著才投影 TB，也就是最常見的順序：先確認 GL，再確認 TB。
        var tbSpec = new TbMappingSpec(
            new Dictionary<string, string>
            {
                [TbMappingKeys.AccountNumber] = "acc",
                [TbMappingKeys.AccountName] = "name",
                [TbMappingKeys.DebitAmount] = "dr",
                [TbMappingKeys.CreditAmount] = "cr"
            },
            TbChangeMode.DebitCredit);
        var tbRepo = new LocalTbRepository(db);
        await tbRepo.ProjectStagingToTargetAsync(
            projectId, tbBatch.BatchId, tbSpec, 10_000, committedUtc: DateTimeOffset.UnixEpoch, CancellationToken.None);

        // TB 投影不能清掉 GL 的控制總數。被清掉的話，這裡的 COUNT 會是 0，存入筆數與合計核對也會全部是 null。
        Assert.Equal(1, await ScalarAsync(db, projectId, "SELECT COUNT(*) FROM gl_control_total"));
        Assert.Equal(2, await ScalarAsync(db, projectId,
            "SELECT stored_row_count FROM gl_control_total WHERE singleton = 1"));
    }

    /// <summary>
    /// 借貸不平明細查詢要回傳每張不平傳票的借方合計、貸方合計與差額，依差額絕對值由大到小排列。
    /// 測試資料：U1（借 300、貸 100，差額 +200）、U2（借 50、貸 50，平衡）、U3（借 0、貸 30，差額 -30）。
    /// 預期值依規格：SUM(amount_scaled) != 0 的傳票算不平，差額就是 SUM(amount_scaled)，依 ABS(diff) DESC 排序。
    /// </summary>
    [Fact]
    public async Task Validation_UnbalancedDetail_ListsPerVoucherDebitCreditDiff_OrderedByAbsDiff()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var db = new SqliteProjectDatabase(folder);
        var importRepo = new LocalImportRepository(db);
        var projectId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
        // 照建立案件的做法先建表。
        await db.EnsureCreatedAsync(projectId, CancellationToken.None);

        // 建立測試資料：U1（借 300、貸 100，不平 +200）、U2（借 50、貸 50，平衡）、U3（借 0、貸 30，不平 -30）
        // amount_scaled：DEBIT 為正，CREDIT 為負。
        var batch = (await importRepo.ReplaceBatchAsync(
            projectId, DatasetKind.Gl, [new ImportSourceInput(Source("u.xlsx"),
            ["doc", "date", "acc", "name", "desc", "debit", "credit"],
            ToAsync([
                Row(2, "U1", "300", null),    // U1 借 300
                Row(3, "U1", null, "100"),    // U1 貸 100，差額為 +200
                Row(4, "U2", "50", null),     // U2 借 50
                Row(5, "U2", null, "50"),     // U2 貸 50，差額為 0（平衡）
                Row(6, "U3", null, "30")      // U3 貸 30，差額為 -30
            ]))],
            CancellationToken.None)).Batch;

        var glRepo = new LocalGlRepository(db);
        await glRepo.ProjectStagingToTargetAsync(
            projectId, batch.BatchId, DualSpec(), 10_000, DateParseOptions.Default, periodStart: DateOnly.MinValue, periodEnd: DateOnly.MaxValue,
            postingStatusMapped: false, postingStatusPolicy: null, committedUtc: DateTimeOffset.UnixEpoch,
            CancellationToken.None);

        var repo = new LocalValidationRunRepository(db);
        var plan = JetAuditProgram.Plan(new ValidationRequest(
            ProjectId: projectId,
            HasGlMapping: true,
            HasTbMapping: false,
            PeriodStart: "2024-01-01",
            PeriodEnd: "2024-12-31",
            MoneyScale: 10_000,
            SampleSeed: 1,
            ResultId: Guid.NewGuid().ToString("N"),
            GeneratedUtc: DateTimeOffset.UnixEpoch,
            SampleSize: 10));

        var result = await ValidationExecutionTestData.ExecuteForFactsAsync(repo, plan, CancellationToken.None);

        // 只有 U1、U3 不平，U2 不會出現
        Assert.Equal(2, result.UnbalancedVoucherCount);
        Assert.Equal(2, result.UnbalancedVouchers.Count);

        // 第一筆：U1，|diff| 最大（200 > 30）
        const long Scale = 10_000;
        var first = result.UnbalancedVouchers[0];
        Assert.Equal("U1", first.VoucherNumber);
        Assert.Equal(300 * Scale, first.DebitScaled);
        Assert.Equal(100 * Scale, first.CreditScaled);
        Assert.Equal(200 * Scale, first.DiffScaled);

        // 第二筆：U3，diff 為負（-30）
        var second = result.UnbalancedVouchers[1];
        Assert.Equal("U3", second.VoucherNumber);
        Assert.Equal(-30 * Scale, second.DiffScaled);
        Assert.DoesNotContain(result.UnbalancedVouchers, d => d.VoucherNumber == "U2");
    }

    /// <summary>
    /// 資料缺漏輔助檢視的明細查詢會在每一列標出命中的旗標，一列可以同時命中多項，而且只回傳至少命中一項的列。
    /// 測試資料有三列。第一列科目與摘要都空白，會有兩個旗標。第二列核准日超出期間，但過帳日在期內。第三列完全正常，不會出現在結果裡。
    /// 預期值依規格：旗標的判定和 ReadBlankRecordsAsync 的計數一致，「核准日不在期間」以核准日判定，完全正常的列不會出現，最多回傳 50 筆。
    /// </summary>
    [Fact]
    public async Task Validation_BlankDetail_FlagsEachIssuePerRow_AndCaps()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var db = new SqliteProjectDatabase(folder);
        var importRepo = new LocalImportRepository(db);
        var projectId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
        // 照建立案件的做法先建表。
        await db.EnsureCreatedAsync(projectId, CancellationToken.None);

        // 「核准日不在期間」以核准日 approval_date 判定，配對鍵是 approvalDate，和舊版 JET 的「Approval date out of period」相同。
        // 所以這裡把 approvalDate 配到 approval 欄，並讓 NR2 的過帳日在期內、核准日在期外，確認這個旗標只看核准日，不看過帳日。
        // 借貸欄沿用 DualSpec 的配法，另外加上 approvalDate。
        // StagingRow 的值字典缺少某個鍵時，投影後那個欄位會是 NULL。
        var spec = new GlMappingSpec(new Dictionary<string, string>
        {
            [GlMappingKeys.VoucherNumber] = "doc",
            [GlMappingKeys.GlDate] = "date",
            [GlMappingKeys.ApprovalDate] = "approval",
            [GlMappingKeys.AccountNumber] = "acc",
            [GlMappingKeys.AccountName] = "name",
            [GlMappingKeys.Description] = "desc",
            [GlMappingKeys.DebitAmount] = "debit",
            [GlMappingKeys.CreditAmount] = "credit"
        }, GlAmountMode.DualAmount);

        StagingRow NullAccNoDesc(int n) => new(n, new Dictionary<string, string>
        {
            ["doc"] = "NR1", ["date"] = "2024-06-01", ["approval"] = "2024-06-01",
            /* acc 故意不填，投影後 account_number 為 NULL */
            ["name"] = "無科目無摘要",
            /* desc 故意不填，投影後 description 為 NULL */
            ["debit"] = "10"
        });
        StagingRow OutOfRange(int n) => new(n, new Dictionary<string, string>
        {
            ["doc"] = "NR2", ["date"] = "2024-06-01",       // 過帳日在期內
            ["approval"] = "2023-12-31",                     // 核准日早於 periodStart 2024-01-01，應命中旗標
            ["acc"] = "1101", ["name"] = "現金", ["desc"] = "核准日早於期間", ["debit"] = "20"
        });
        StagingRow Normal(int n) => new(n, new Dictionary<string, string>
        {
            ["doc"] = "NR3", ["date"] = "2024-06-01", ["approval"] = "2024-06-01",
            ["acc"] = "1101", ["name"] = "現金", ["desc"] = "正常列", ["debit"] = "30"
        });

        var batch = (await importRepo.ReplaceBatchAsync(
            projectId, DatasetKind.Gl, [new ImportSourceInput(Source("nr.xlsx"),
            ["doc", "date", "approval", "acc", "name", "desc", "debit", "credit"],
            ToAsync([NullAccNoDesc(2), OutOfRange(3), Normal(4)]))],
            CancellationToken.None)).Batch;

        var glRepo = new LocalGlRepository(db);
        await glRepo.ProjectStagingToTargetAsync(
            projectId, batch.BatchId, spec, 10_000, DateParseOptions.Default, periodStart: DateOnly.MinValue, periodEnd: DateOnly.MaxValue,
            postingStatusMapped: false, postingStatusPolicy: null, committedUtc: DateTimeOffset.UnixEpoch,
            CancellationToken.None);

        var repo = new LocalValidationRunRepository(db);
        var plan = JetAuditProgram.Plan(new ValidationRequest(
            ProjectId: projectId,
            HasGlMapping: true,
            HasTbMapping: false,
            PeriodStart: "2024-01-01",
            PeriodEnd: "2024-12-31",
            MoneyScale: 10_000,
            SampleSeed: 1,
            ResultId: Guid.NewGuid().ToString("N"),
            GeneratedUtc: DateTimeOffset.UnixEpoch,
            SampleSize: 10));

        var result = await ValidationExecutionTestData.ExecuteForFactsAsync(repo, plan, CancellationToken.None);

        // 只有 NR1（科目與摘要都空白）與 NR2（核准日超出期間）會出現，NR3 完全正常，不會出現
        Assert.Equal(2, result.BlankRecordRows.Count);

        // NR1：空科目（BlankAccountNumber=true）與空摘要（BlankDescription=true），傳票號碼不是空的
        var nr1 = result.BlankRecordRows.Single(r => r.VoucherNumber == "NR1");
        Assert.True(nr1.BlankAccountNumber);
        Assert.False(nr1.BlankVoucherNumber);
        Assert.True(nr1.BlankDescription);
        Assert.False(nr1.ApprovalDateNotInPeriod);

        // NR2：核准日超出期間（ApprovalDateNotInPeriod=true），科目、傳票號碼與摘要都正常
        var nr2 = result.BlankRecordRows.Single(r => r.VoucherNumber == "NR2");
        Assert.False(nr2.BlankAccountNumber);
        Assert.False(nr2.BlankVoucherNumber);
        Assert.False(nr2.BlankDescription);
        Assert.True(nr2.ApprovalDateNotInPeriod);

        // NR3 完全正常，不會出現
        Assert.DoesNotContain(result.BlankRecordRows, r => r.VoucherNumber == "NR3");
    }

    [Fact]
    public async Task DevInspector_WhitelistsTableNames_AndPages()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var db = new SqliteProjectDatabase(folder);
        var importRepo = new LocalImportRepository(db);
        var inspector = new LocalDevDatabaseInspector(db);
        var projectId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
        // 照建立案件的做法先建表。
        await db.EnsureCreatedAsync(projectId, CancellationToken.None);

        await importRepo.ReplaceBatchAsync(
            projectId, DatasetKind.Gl, [new ImportSourceInput(Source("a.xlsx"),
            ["doc", "date", "acc", "name", "desc", "debit", "credit"],
            ToAsync(Enumerable.Range(2, 5).Select(i => Row(i, $"D{i}", "1", null))))],
            CancellationToken.None);

        var overview = await inspector.GetOverviewAsync(projectId, CancellationToken.None);
        Assert.True(overview.FileSizeBytes > 0);
        Assert.NotEmpty(overview.EngineVersion);
        Assert.Equal(5, overview.Tables.Single(t => t.Name == "pbc_gl").RowCount);

        // 白名單外：sqlite_master 被排除，不存在的表回傳 null
        Assert.Null(await inspector.GetTablePageAsync(projectId, "sqlite_master", 10, 0, CancellationToken.None));
        Assert.Null(await inspector.GetTablePageAsync(projectId, "nope; DROP TABLE x", 10, 0, CancellationToken.None));

        var page = await inspector.GetTablePageAsync(projectId, "pbc_gl", 2, 2, CancellationToken.None);
        Assert.NotNull(page);
        Assert.Equal(5, page.TotalCount);
        Assert.Equal(2, page.Rows.Count);
        Assert.Contains("row_json", page.Columns);

        // NULL 欄位讀回 null（import_batch 無 NULL 欄，改用 gl 驗證）
        var glRepo = new LocalGlRepository(db);
        var batch = await importRepo.GetLatestBatchAsync(projectId, DatasetKind.Gl, CancellationToken.None);
        await glRepo.ProjectStagingToTargetAsync(projectId, batch!.BatchId, DualSpec(), 10_000, DateParseOptions.Default, periodStart: DateOnly.MinValue, periodEnd: DateOnly.MaxValue,
        postingStatusMapped: false, postingStatusPolicy: null, committedUtc: DateTimeOffset.UnixEpoch,
        CancellationToken.None);

        var targetPage = await inspector.GetTablePageAsync(projectId, "gl", 1, 0, CancellationToken.None);
        var nullColIndex = targetPage!.Columns.ToList().IndexOf("source_module");
        Assert.Null(targetPage.Rows[0][nullColIndex]);
    }
}
