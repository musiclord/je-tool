using JET.Domain;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Infrastructure;

public sealed class MappingValueProfileConnectionLifetimeTests
{
    [Theory]
    [InlineData("sqlite")]
    public async Task ProfileAndExistence_AfterConnectionDisposalGcAndDatabaseReopen_KeepFixedUnicodeAnswers(string provider)
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var database = Database(provider, folder);
        var projectId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
        // 案件資料庫只在建立案件時產生，讀寫前的檢查不順便建表，所以照建立案件的做法先建表。
        await database.EnsureCreatedAsync(projectId, CancellationToken.None);
        var batch = (await new LocalImportRepository(database).ReplaceBatchAsync(
            projectId, DatasetKind.Gl,
            [new ImportSourceInput(new ImportSourceDescriptor("synthetic-lifetime.xlsx", "synthetic-lifetime.xlsx", null, null, null),
            ["Mode"], Rows())], CancellationToken.None)).Batch;

        // anchor 連線只用來讓底層的原生資料庫保持開啟。profile 與 existence 各自開的連線都在 repository 回傳前關閉。
        await using (var anchor = database.CreateConnection(projectId))
        {
            await anchor.OpenAsync();
            await AssertFixedAnswersAsync(database, projectId, batch.BatchId);
            CollectDelegates();
            await AssertFixedAnswersAsync(database, projectId, batch.BatchId);
        }

        // 關閉最後一條連線後，重新建立連線工廠，確認重新註冊與讀取仍使用相同答案。
        CollectDelegates();
        await AssertFixedAnswersAsync(Database(provider, folder), projectId, batch.BatchId);
    }

    private static ILocalProjectDatabase Database(string provider, JetProjectFolder folder) => provider switch
    {
        "sqlite" => new SqliteProjectDatabase(folder),
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    };

    private static async Task AssertFixedAnswersAsync(ILocalProjectDatabase database, string projectId, string batchId)
    {
        var repository = new LocalMappingValueProfileRepository(database);
        // 這裡照原樣計數，往下填補參數帶 false。
        var profile = await repository.GetAsync(projectId, batchId, "Mode", 10, false, CancellationToken.None);
        Assert.Equal(0, profile.BlankCount);
        Assert.Equal(2, profile.DistinctCount);
        Assert.False(profile.Truncated);
        Assert.Equal(new[] { new MappingValueProfileValue("Σ", 3), new MappingValueProfileValue("\U00010400", 2) }, profile.Values);
        var missing = await repository.FindMissingValuesAsync(projectId, batchId, "Mode",
            ["σ", "Σ", "\U00010428", "\U00010429", "missing"], CancellationToken.None);
        Assert.Equal(new[] { "\U00010429", "missing" }, missing);
    }

    private static void CollectDelegates()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private static async IAsyncEnumerable<StagingRow> Rows()
    {
        var values = new[] { "Σ", "ς", "σ", "\U00010400", "\U00010428" };
        for (var index = 0; index < values.Length; index++)
            yield return new StagingRow(index + 2, new Dictionary<string, string> { ["Mode"] = values[index] });
        await Task.CompletedTask;
    }
}
