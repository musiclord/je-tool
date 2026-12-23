using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Infrastructure;

/// <summary>
/// message_log 超過保留數量時刪掉最舊的訊息，每個案件只保留最近 500 則。
/// 這裡寫入比上限多 3 則，確認最舊的 3 則被刪掉。測試直接連真正的 SQLite 資料庫，沒有用 mock 替代。
/// </summary>
public sealed class SqliteMessageLogStoreTests
{
    [Fact]
    public async Task Append_BeyondRetainedCount_TrimsOldestKeepsNewest()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var database = new SqliteProjectDatabase(folder);
        var store = new LocalMessageLogStore(database);
        var projectId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
        // 案件資料庫只在建立案件時產生，讀寫前的檢查不順便建表，所以照建立案件的做法先建表。
        await database.EnsureCreatedAsync(projectId, CancellationToken.None);

        var total = LocalMessageLogStore.RetainedCount + 3;
        for (var i = 1; i <= total; i++)
        {
            await store.AppendAsync(projectId, "info", $"訊息 {i}", CancellationToken.None);
        }

        var recent = await store.GetRecentAsync(projectId, limit: LocalMessageLogStore.RetainedCount + 10, CancellationToken.None);

        // 只留最近 500 則：最新的是「訊息 503」，最舊的是「訊息 4」，訊息 1 到 3 已被刪掉
        Assert.Equal(LocalMessageLogStore.RetainedCount, recent.Count);
        Assert.Equal($"訊息 {total}", recent[0].Text);
        Assert.Equal("訊息 4", recent[^1].Text);
    }
}
