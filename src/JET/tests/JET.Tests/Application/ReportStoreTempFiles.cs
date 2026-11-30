using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 報告清單寫到一半時，案件資料夾裡會有暫存的報告、暫存的清單與原清單的備份。
/// 寫入完成、取消，或失敗後還原成功時，這三種檔案都不能留下。只有還原失敗時才保留備份。
/// </summary>
internal static class ReportStoreTempFiles
{
    private static readonly string[] Prefixes = [".report-stage-", ".report-manifest-", ".report-backup-"];

    internal static void AssertNoneLeft(string projectDirectory)
    {
        foreach (var prefix in Prefixes)
        {
            Assert.Empty(Directory.GetFiles(projectDirectory, prefix + "*"));
        }
    }
}
