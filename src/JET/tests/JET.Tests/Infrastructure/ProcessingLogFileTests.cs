using JET.Domain;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Infrastructure;

public sealed class ProcessingLogFileTests
{
    /// <summary>
    /// 其他程式開著案件記錄並允許共用讀寫時，JET 不能換掉這個檔案，那個程式讀到的仍是舊內容。
    /// 那個程式在 JET 重試期間關閉檔案後，JET 要能寫進這次的紀錄。
    /// </summary>
    [Fact]
    public async Task CaseRecordOpenedElsewhere_IsRetriedUntilTheOtherProgramClosesIt()
    {
        using var root = new TempProjectRoot();
        Directory.CreateDirectory(root.Path);
        var path = Path.Combine(root.Path, "案件記錄.txt");
        await File.WriteAllTextAsync(path, "", System.Text.Encoding.UTF8);
        var entry = new ProcessingLogEntry(ProcessingLogTarget.Gl, "匯入 PBC-GL", ["合成內容"]);
        var opened = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var write = ProcessingLogFile.WriteAsync(root.Path, "synthetic",
            [new ProcessingLogRecord(entry, new DateOnly(2025, 1, 1), "合成人員")], checkPapers: false, history: null);
        await Task.Delay(50);
        Assert.Equal("", await new StreamReader(opened).ReadToEndAsync());
        await opened.DisposeAsync();

        await write;

        Assert.Contains("合成內容", await File.ReadAllTextAsync(path), StringComparison.Ordinal);
        Assert.Equal(path, Assert.Single(Directory.GetFiles(root.Path)));
    }
}
