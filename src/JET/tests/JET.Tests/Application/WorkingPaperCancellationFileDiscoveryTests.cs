using Xunit;

namespace JET.Tests.Application;

public sealed class WorkingPaperCancellationFileDiscoveryTests
{
    // 底稿檔名帶有時間尾碼，取消後的檢查必須找得到這種殘留檔案。
    [Fact]
    public void CancellationFileDiscovery_FindsTimestampedWorkingPaperInProjectSubdirectory()
    {
        var folder = Path.Combine(Path.GetTempPath(), "jet-cancel-discovery-" + Guid.NewGuid().ToString("N"));
        try
        {
            var output = Directory.CreateDirectory(Path.Combine(folder, "reports")).FullName;
            var path = Path.Combine(output, "Synthetic_20250101-20251231_WorkingPaper_20261007120000.xlsx");
            File.WriteAllText(path, "synthetic filename probe, not a workbook");
            Assert.Equal([path], WorkingPaperExportTestSupport.FindWorkingPapers(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
