using System.Text.Json;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 刪除案件時本機資料夾清理失敗的端到端測試。
/// </summary>
public sealed class ProjectLeaseLockTests
{
    [Fact]
    public async Task Delete_FolderCleanupFails_StillReportsSuccessWithMessage()
    {
        using var host = new HandlerTestHost();

        var created = await host.DispatchAsync(
            "project.create",
            """
            { "projectCode": "LOCAL-DEL", "clientName": "E", "operatorId": "op",
              "periodStart": "2024-01-01", "periodEnd": "2024-12-31" }
            """);
        var projectId = created.GetProperty("projectId").GetString()!;
        var projectDir = Path.Combine(host.ProjectsRoot, projectId);

        // 在案件資料夾裡建立一個檔案，以 FileShare.None 獨占開著，讓 Directory.Delete(recursive) 一定丟出例外，
        // 用來模擬資料庫已經刪除成功、本機資料夾卻清不掉的情形。
        var blockerPath = Path.Combine(projectDir, "cleanup-blocker.tmp");
        using (var blocker = new FileStream(blockerPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await blocker.WriteAsync(new byte[] { 1, 2, 3 });
            await blocker.FlushAsync();

            var deleted = await host.DispatchAsync("project.delete", $$"""{ "projectId": "{{projectId}}" }""");

            // 資料夾清理失敗仍回 ok（資料庫刪除已 commit），並附 message 供前端寫進訊息面板。
            Assert.True(deleted.GetProperty("ok").GetBoolean());
            Assert.Equal(projectId, deleted.GetProperty("projectId").GetString());
            Assert.Equal(JsonValueKind.String, deleted.GetProperty("message").ValueKind);
            Assert.Equal(
                // 訊息稱「案件資料夾」，因為資料夾裡可能還有報告與底稿。
                                "案件已刪除，但案件資料夾未能完全刪除，請自行確認並刪除剩餘的檔案。",
                deleted.GetProperty("message").GetString());
            // 資料庫確實已經刪除：jet.db 在清理資料夾之前就刪掉，交易也已 commit。
            Assert.False(File.Exists(Path.Combine(projectDir, "jet.db")));
        }
    }
}
