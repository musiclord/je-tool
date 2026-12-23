using System.Data.Common;
using JET.Domain;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Infrastructure;

/// <summary>
/// 篩選情境 replace-all 不會留下新舊版混在一起的資料。情境定義換版時，舊的
/// filter_hit 必須在同一個交易裡清除。新情境寫入失敗時，兩張表都要回到舊版。
/// </summary>
public sealed class FilterScenarioStoreTests
{
    private static readonly DateTimeOffset FixedUtc =
        new(2026, 7, 10, 3, 4, 5, TimeSpan.Zero);

    [Fact]
    public Task ReplaceAll_Sqlite_ClearsPreviousFilterHits() =>
        ReplaceAllClearsPreviousFilterHitsAsync(
            static folder => new SqliteProjectDatabase(folder));

    [Fact]
    public Task ReplaceAll_Sqlite_InsertFailureRollsBackDefinitionsAndHits() =>
        InsertFailureRollsBackDefinitionsAndHitsAsync(
            static folder => new SqliteProjectDatabase(folder));

    private static async Task ReplaceAllClearsPreviousFilterHitsAsync(
        Func<JetProjectFolder, ILocalProjectDatabase> databaseFactory)
    {
        // 狀態轉換：原本有舊定義與舊命中，經過 replace-all 後變成新定義與空命中。
        using var root = new TempProjectRoot();
        var projectId = Guid.NewGuid().ToString("N");
        var database = databaseFactory(new JetProjectFolder(root.Path));
        // 案件資料庫只在建立案件時產生，讀寫前的檢查不順便建表，所以照建立案件的做法先建表。
        await database.EnsureCreatedAsync(projectId, CancellationToken.None);
        var store = new LocalFilterScenarioStore(database);
        await store.ReplaceAllAsync(
            projectId, [Scenario(1, "舊情境")], CancellationToken.None);
        await SeedHitAsync(database.CreateConnection(projectId), "filter_hit");

        await store.ReplaceAllAsync(
            projectId, [Scenario(1, "新情境")], CancellationToken.None);

        Assert.Equal(0, await ScalarAsync(
            database.CreateConnection(projectId),
            "SELECT COUNT(*) FROM filter_hit;"));
        var current = Assert.Single(await store.ListAsync(projectId, CancellationToken.None));
        Assert.Equal("新情境", current.Name);
    }

    private static async Task InsertFailureRollsBackDefinitionsAndHitsAsync(
        Func<JetProjectFolder, ILocalProjectDatabase> databaseFactory)
    {
        // 原子性檢查：刻意以重複 position 讓第二筆 INSERT 失敗，兩張表都必須回復交易前的狀態。
        using var root = new TempProjectRoot();
        var projectId = Guid.NewGuid().ToString("N");
        var database = databaseFactory(new JetProjectFolder(root.Path));
        // 照建立案件的做法先建表。
        await database.EnsureCreatedAsync(projectId, CancellationToken.None);
        var store = new LocalFilterScenarioStore(database);
        await store.ReplaceAllAsync(
            projectId, [Scenario(1, "舊情境")], CancellationToken.None);
        await SeedHitAsync(database.CreateConnection(projectId), "filter_hit");

        await Assert.ThrowsAnyAsync<Exception>(() => store.ReplaceAllAsync(
            projectId,
            [Scenario(1, "新情境一"), Scenario(1, "新情境二")],
            CancellationToken.None));

        var current = Assert.Single(await store.ListAsync(projectId, CancellationToken.None));
        Assert.Equal("舊情境", current.Name);
        Assert.Equal(1, await ScalarAsync(
            database.CreateConnection(projectId),
            "SELECT COUNT(*) FROM filter_hit;"));
    }

    private static SavedFilterScenario Scenario(int position, string name) =>
        new(position, name, "測試動機", "{}", FixedUtc);

    private static async Task SeedHitAsync(DbConnection connection, string table)
    {
        await using (connection)
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"INSERT INTO {table} (scenario_id, entry_id) VALUES (1, 101);";
            await command.ExecuteNonQueryAsync();
        }
    }

    private static async Task<long> ScalarAsync(DbConnection connection, string sql)
    {
        await using (connection)
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            var result = await command.ExecuteScalarAsync();
            return result is null or DBNull ? 0 : Convert.ToInt64(result);
        }
    }
}
