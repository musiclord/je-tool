using JET.Infrastructure;

namespace JET.Tests.Application;

/// <summary>
/// 上游修改會連同已儲存情境一起清掉，所以不能用來製造
/// 「情境還在、命中已清空」的狀態。保留情境又清掉命中的正式流程只有開啟案件時的規則升版，
/// 這個流程透過情境儲存區的整批取代完成。測試也從同一個入口重寫原有的情境，再驗證惰性補算與版本判斷。
/// </summary>
internal static class SavedScenarioReplay
{
    internal static async Task ReplaceLikeRuleUpgradeAsync(HandlerTestHost host, string projectId, string provider = "sqlite")
    {
        var folder = new JetProjectFolder(host.ProjectsRoot);
        ILocalProjectDatabase database = new SqliteProjectDatabase(folder);
        var store = new LocalFilterScenarioStore(database);
        var scenarios = await store.ListAsync(projectId, CancellationToken.None);
        await store.ReplaceAllAsync(projectId, scenarios, CancellationToken.None);
    }
}
