using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using JET.AuditCore;
using JET.Domain;

namespace JET.Infrastructure;

public sealed class LocalMappingStateStore(ILocalProjectDatabase database) : IMappingStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = JetJsonStorage.Options;

    public async Task SaveAsync(string projectId, CommittedMapping mapping, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(projectId, cancellationToken);

        await using var connection = database.CreateConnection(projectId);
        await connection.OpenAsync(cancellationToken);

        await SaveWithinAsync(connection, transaction: null, mapping, cancellationToken);
    }

    internal static async Task SaveWithinAsync(
        DbConnection connection,
        DbTransaction? transaction,
        CommittedMapping mapping,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(mapping);

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            INSERT INTO field_mapping
                (dataset_kind, mapping_json, mode_name, source_batch_id, committed_utc, format_version, options_json)
            VALUES
                (@kind, @mappingJson, @modeName, @sourceBatchId, @committedUtc, @formatVersion, @optionsJson)
            ON CONFLICT(dataset_kind) DO UPDATE SET
                mapping_json = excluded.mapping_json,
                mode_name = excluded.mode_name,
                source_batch_id = excluded.source_batch_id,
                committed_utc = excluded.committed_utc,
                format_version = excluded.format_version,
                options_json = excluded.options_json;
            """;

        command.AddWithValue("@kind", mapping.Kind.ToStorageName());
        command.AddWithValue("@mappingJson", JsonSerializer.Serialize(mapping.Mapping, JsonOptions));
        command.AddWithValue("@modeName", mapping.ModeName);
        command.AddWithValue("@sourceBatchId", mapping.SourceBatchId);
        command.AddWithValue("@committedUtc", mapping.CommittedUtc.ToString("O"));
        command.AddWithValue("@formatVersion", mapping.FormatVersion);
        command.AddWithValue("@optionsJson", MappingStateSerialization.EncodeOptions(mapping));

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// 確認 GL 配對時存下的日期提醒放在 <c>schema_info</c> 的這一列，值是日期提醒清單的 JSON。
    /// 日期提醒只是讓使用者回頭看的說明，不參與任何計算，也不寫進報告與底稿，所以放在 schema_info，沒有另建資料表。
    /// </summary>
    internal const string GlDateNoticesKey = "gl_date_notices";

    /// <summary>
    /// 在確認 GL 配對的交易裡寫下這次的日期提醒，沒有提醒時寫空清單。之後重新確認配對時整份換掉。
    /// 值含有來源的原文，所以不經過會把參數值寫進診斷日誌的執行方式。
    /// </summary>
    internal static async Task SaveGlDateNoticesWithinAsync(
        DbConnection connection,
        DbTransaction transaction,
        IReadOnlyList<GlDateNotice> notices,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(notices);

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            $"""
            INSERT INTO schema_info (key, value) VALUES ('{GlDateNoticesKey}', @notices)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        command.AddWithValue("@notices", JsonSerializer.Serialize(notices, JsonOptions));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// 重新匯入時，把目前已確認的配對搬到 <c>field_mapping_previous</c> 再刪除，兩步在匯入的同一個交易裡。
    /// 目前沒有已確認的配對時（例如連續匯入兩次都還沒確認）不覆蓋，留著更早那一次確認的配對。
    /// SELECT 帶 WHERE，SQLite 才不會把 ON CONFLICT 讀成 join 的一部分。
    /// 重新匯入 GL 時，確認配對時存下的日期提醒一起刪掉，因為提醒說的是舊的 PBC-GL，和已確認的配對同時失效。
    /// 上次確認的配對當草稿帶回時不帶提醒。
    /// </summary>
    internal const string RetireCommittedMappingSql =
        $"""
        INSERT INTO field_mapping_previous
            (dataset_kind, mapping_json, mode_name, source_batch_id, committed_utc, format_version, options_json)
        SELECT dataset_kind, mapping_json, mode_name, source_batch_id, committed_utc, format_version, options_json
        FROM field_mapping
        WHERE dataset_kind = @kind
        ON CONFLICT(dataset_kind) DO UPDATE SET
            mapping_json = excluded.mapping_json,
            mode_name = excluded.mode_name,
            source_batch_id = excluded.source_batch_id,
            committed_utc = excluded.committed_utc,
            format_version = excluded.format_version,
            options_json = excluded.options_json;
        DELETE FROM field_mapping WHERE dataset_kind = @kind;
        DELETE FROM schema_info WHERE key = '{GlDateNoticesKey}' AND @kind = 'gl';
        """;

    public async Task<IReadOnlyList<GlDateNotice>> FindGlDateNoticesAsync(
        string projectId,
        CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(projectId, cancellationToken);

        await using var connection = database.CreateConnection(projectId);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT value FROM schema_info WHERE key = '{GlDateNoticesKey}';";
        var stored = await command.ExecuteScalarAsync(cancellationToken);
        if (stored is null or DBNull)
        {
            // 沒有這一列時，例如還沒確認過 GL 配對，或重新匯入 GL 後還沒重新確認，和沒有提醒一樣回空清單。
            return [];
        }

        return ReadGlDateNotices(Convert.ToString(stored, System.Globalization.CultureInfo.InvariantCulture) ?? "");
    }

    // 存下的清單缺了欄位、元素是 null 或根本不是清單時，和 JSON 壞掉一樣丟 JsonException，
    // 呼叫端會當成沒有提醒。讀得出來的每一則提醒，欄位都和確認配對時回應的相同。
    private static IReadOnlyList<GlDateNotice> ReadGlDateNotices(string json)
    {
        using var document = JetJsonStorage.Parse(json);
        var notices = document.RootElement.Deserialize<GlDateNotice[]>(JsonOptions);
        if (notices is null || !notices.All(IsComplete))
        {
            throw new JsonException("Stored GL date notices are incomplete.");
        }

        return notices;
    }

    private static bool IsComplete(GlDateNotice? notice) =>
        notice is { Field: not null, Label: not null, SourceColumn: not null, Kind: not null, Handling: not null, Values: not null }
        && notice.Values.All(static value =>
            value is { Value: not null, Rows: not null } && value.Rows.All(static row => row is not null));

    public Task<CommittedMapping?> FindAsync(
        string projectId,
        DatasetKind kind,
        CancellationToken cancellationToken) =>
        ReadAsync(projectId, kind, previous: false, cancellationToken);

    // 上次確認的配對只用來帶回草稿。那一列讀不出來時（例如格式版本不是現行版本）當作沒有，不能因此擋住開啟案件，
    // 也不擋住確認 GL 配對，見 TryReadRow。開不了資料庫這類錯誤照常往外丟，和讀目前配對的 FindAsync 一樣。
    // 目前配對那一列讀不出來時也照常往外丟。
    public Task<CommittedMapping?> FindPreviousAsync(
        string projectId,
        DatasetKind kind,
        CancellationToken cancellationToken) =>
        ReadAsync(projectId, kind, previous: true, cancellationToken);

    private async Task<CommittedMapping?> ReadAsync(
        string projectId,
        DatasetKind kind,
        bool previous,
        CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(projectId, cancellationToken);

        await using var connection = database.CreateConnection(projectId);
        await connection.OpenAsync(cancellationToken);

        var committed = await ReadRowWithinAsync(connection, kind, previous, cancellationToken);

        if (committed is null || previous)
        {
            return committed;
        }

        if (kind == DatasetKind.Tb)
        {
            await using var count = connection.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM tb;";
            return committed with { ProjectedRowCount = Convert.ToInt64(await count.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture) };
        }

        // 目前已確認的 GL 配對和控制總數在同一個交易寫下，這裡一起讀出。
        // TrailingZeroThreshold 用這份控制總數算出預篩選「分錄金額中有連續 0 的尾數」要比對幾個 0。
        await using var totals = connection.CreateCommand();
        totals.CommandText = MappingStateSerialization.GlTotalsQuery(JetSchemaCatalog.GlControlTotalTableName);
        await using var totalsReader = await totals.ExecuteReaderAsync(cancellationToken);
        var glTotals = await MappingStateSerialization.ReadGlTotalsAsync(totalsReader, cancellationToken);
        return committed with { GlTotals = glTotals, ProjectedRowCount = glTotals?.PbcRowCount };
    }

    /// <summary>
    /// 用呼叫端已開好的連線讀目前已確認的配對，不讀控制總數。讀取配對後欄位定義的程式用這個方法，讓配對和欄位定義在同一條連線上讀出。
    /// </summary>
    internal static Task<CommittedMapping?> FindCommittedWithinAsync(
        DbConnection connection,
        DatasetKind kind,
        CancellationToken cancellationToken) =>
        ReadRowWithinAsync(connection, kind, previous: false, cancellationToken);

    private static async Task<CommittedMapping?> ReadRowWithinAsync(
        DbConnection connection,
        DatasetKind kind,
        bool previous,
        CancellationToken cancellationToken)
    {
        var table = previous ? JetSchemaCatalog.FieldMappingPreviousTableName : JetSchemaCatalog.FieldMappingTableName;
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"""
            SELECT mapping_json, mode_name, source_batch_id, committed_utc, format_version, options_json
            FROM {table}
            WHERE dataset_kind = @kind
            LIMIT 1;
            """;
        command.AddWithValue("@kind", kind.ToStorageName());

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return previous ? TryReadRow(reader, kind) : ReadRow(reader, kind);
    }

    private static CommittedMapping ReadRow(DbDataReader reader, DatasetKind kind)
    {
        var mapping = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(0), JsonOptions)
            ?? [];

        return MappingStateSerialization.Read(
            kind,
            mapping,
            reader.GetString(1),
            reader.GetString(2),
            DateTimeOffset.Parse(reader.GetString(3)),
            reader.GetInt32(4),
            reader.IsDBNull(5) ? null : reader.GetString(5));
    }

    // 上次確認的配對那一列讀不出來時回 null。讀不出來的情形：格式版本不是現行版本（JetActionException，EnsureReadableVersion）、
    // 配對 JSON 壞掉（JsonException）、缺少選項或含不成對的代理字元（InvalidOperationException）、確認時間不是日期
    // （FormatException）、選項 JSON 壞掉或有認不得的設定（MappingMetadataFormatException，GlMappingOptionsJsonCodec.Decode），
    // 以及格式版本超過整數範圍（OverflowException）。這裡只解讀已經讀到的那一列，不碰資料庫本身。
    private static CommittedMapping? TryReadRow(DbDataReader reader, DatasetKind kind)
    {
        try
        {
            return ReadRow(reader, kind);
        }
        catch (Exception exception) when (
            exception is JetActionException
                or JsonException
                or InvalidOperationException
                or FormatException
                or MappingMetadataFormatException
                or OverflowException)
        {
            return null;
        }
    }
}

internal static class MappingStateSerialization
{
    internal static string? EncodeOptions(CommittedMapping mapping)
    {
        if (mapping.FormatVersion != MappingMetadataFormat.CurrentVersion)
        {
            throw new InvalidOperationException($"mapping state format_version '{mapping.FormatVersion}' 不受支援。");
        }

        if (mapping.Kind != DatasetKind.Gl)
        {
            return null;
        }

        var options = mapping.GlOptions ?? GlMappingOptions.NormalizeLegacy(mapping.Mapping);
        return GlMappingOptionsJsonCodec.Encode(options, mapping.Mapping);
    }

    internal static CommittedMapping Read(
        DatasetKind kind,
        IReadOnlyDictionary<string, string> mapping,
        string modeName,
        string sourceBatchId,
        DateTimeOffset committedUtc,
        int formatVersion,
        string? optionsJson)
    {
        EnsureReadableVersion(formatVersion);
        GlMappingOptions? options = null;
        if (kind == DatasetKind.Gl)
        {
            options = !string.IsNullOrWhiteSpace(optionsJson)
                ? GlMappingOptionsJsonCodec.Decode(optionsJson, mapping)
                : throw new InvalidOperationException("mapping v2 GL 狀態缺少 options_json。");
        }

        return new CommittedMapping(
            kind,
            mapping,
            modeName,
            sourceBatchId,
            committedUtc,
            formatVersion,
            options);
    }

    /// <summary>控制總數只有一列。</summary>
    internal static string GlTotalsQuery(string table) =>
        $"""
        SELECT pbc_row_count, gl_row_count, excluded_by_period_count, excluded_by_posting_status_count,
               gl_debit_scaled, gl_credit_scaled
        FROM {table}
        WHERE singleton = 1;
        """;

    /// <summary>
    /// 讀不到控制總數或其中有空值時回傳 null，用到 0 的個數的地方會明確丟出，不會默默換成別的個數。
    /// 目前版本的資料庫在確認 GL 配對時一定寫下整列。
    /// </summary>
    internal static async Task<GlTotals?> ReadGlTotalsAsync(DbDataReader reader, CancellationToken cancellationToken)
    {
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        for (var ordinal = 0; ordinal < 6; ordinal++)
        {
            if (reader.IsDBNull(ordinal))
            {
                return null;
            }
        }

        return new GlTotals(
            reader.GetInt64(0),
            reader.GetInt64(1),
            reader.GetInt64(2),
            reader.GetInt64(3),
            reader.GetInt64(4),
            reader.GetInt64(5));
    }

    // 目前版本只寫入第 2 版。其他版本是較早版本的 JET 儲存的配對，不照當時的語意讀取，一律回報成較早版本的案件。
    private static void EnsureReadableVersion(int formatVersion)
    {
        if (formatVersion != MappingMetadataFormat.CurrentVersion)
        {
            throw new JetActionException(JetErrorCodes.InvalidProjectSchema, ProjectFolderMessages.OldVersionProject());
        }
    }
}
