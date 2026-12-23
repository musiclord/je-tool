using JET.Domain;

namespace JET.Infrastructure;

/// <summary>
/// 在本機寫出日誌檔。先寫進同一個資料夾的暫存檔，寫完再改成正式檔名。
/// <c>logDirectory</c> 是不屬於任何案件的日誌要寫到的資料夾。
/// </summary>
public sealed class ProjectLogFileWriter(
    IProjectExportLocator projectLocator,
    string logDirectory) : IProjectLogFileWriter
{
    public async Task<string> WriteAsync(
        string projectId,
        ProjectLogFile log,
        IAsyncEnumerable<string> lines,
        CancellationToken cancellationToken)
    {
        // 診斷匯出必須能處理尚未成功載入的案件。只透過既有定位器檢查 projectId 與目的地，
        // 不讀取 project.json，也不讓其中儲存的 id 改變輸出位置或繞過連結目錄檢查。
        var projectDirectory = Path.GetFullPath(projectLocator.GetProjectDirectory(projectId));
        if (!Directory.Exists(projectDirectory))
        {
            throw new JetActionException(
                JetErrorCodes.ProjectNotFound,
                $"找不到案件資料夾，無法輸出{log.Name}。");
        }

        var attributes = File.GetAttributes(projectDirectory);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new JetActionException(
                JetErrorCodes.SupportLogExportFailed,
                $"案件資料夾連結到其他位置，未輸出{log.Name}。");
        }

        return await WriteFileAsync(
                projectDirectory,
                log.Prefix,
                lines,
                $"{log.Name}無法寫入案件資料夾，請確認磁碟空間與資料夾權限。",
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// 不屬於任何案件的日誌（例如全部支援紀錄）寫到 JET 的日誌資料夾。資料夾不存在時建立，檔名規則與案件資料夾相同。
    /// </summary>
    public async Task<string> WriteToLogDirectoryAsync(
        ProjectLogFile log,
        IAsyncEnumerable<string> lines,
        CancellationToken cancellationToken)
    {
        var fullDirectory = Path.GetFullPath(logDirectory);
        // 無法寫入資料夾時顯示的錯誤訊息，不包含底層例外型別。
        var writeFailure = $"{log.Name}無法寫入 JET 的日誌資料夾，請確認磁碟空間與資料夾權限。";
        try
        {
            Directory.CreateDirectory(fullDirectory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new JetActionException(
                JetErrorCodes.SupportLogExportFailed,
                writeFailure,
                innerException: exception);
        }

        return await WriteFileAsync(fullDirectory, log.Prefix, lines, writeFailure, cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<string> WriteFileAsync(
        string projectDirectory,
        string prefix,
        IAsyncEnumerable<string> lines,
        string writeFailureMessage,
        CancellationToken cancellationToken)
    {
        var token = Guid.NewGuid().ToString("N");
        var fileName = $"{prefix}-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmssfff}-{token[..8]}.txt";
        var destinationPath = Path.Combine(projectDirectory, fileName);
        var temporaryPath = Path.Combine(projectDirectory, $".{prefix}-{token}.tmp");
        // 失敗分成兩種處理：讀取來源時發生錯誤（例如逐行讀取的診斷日誌檔無法開啟或讀取失敗）會照原樣往外丟，
        // 讓呼叫端依例外型別決定是否改用其他來源。只有寫入輸出檔失敗時才會包裝成 support_log_export_failed。
        var sourceFaulted = false;
        try
        {
            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 64 * 1024,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            await using (var writer = new StreamWriter(stream))
            {
                await using var source = lines.GetAsyncEnumerator(cancellationToken);
                while (true)
                {
                    bool hasLine;
                    try
                    {
                        hasLine = await source.MoveNextAsync().ConfigureAwait(false);
                    }
                    catch
                    {
                        sourceFaulted = true;
                        throw;
                    }

                    if (!hasLine)
                    {
                        break;
                    }

                    var line = source.Current;
                    if (line.AsSpan().IndexOfAny('\r', '\n') >= 0)
                    {
                        throw new InvalidDataException("Diagnostic NDJSON line contains a newline.");
                    }

                    await writer.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
                }

                await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporaryPath, destinationPath);
            return destinationPath;
        }
        catch (Exception exception) when (
            !sourceFaulted
            && exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            DeleteTemporaryBestEffort(temporaryPath);
            throw new JetActionException(
                JetErrorCodes.SupportLogExportFailed,
                writeFailureMessage,
                innerException: exception);
        }
        catch
        {
            // 讀來源失敗（包含日誌檔開啟或讀取的 I/O 例外）與其他沒預期到的例外：先刪掉同一個資料夾裡的暫存檔，
            // 不留下半份輸出，再照原樣丟出。
            DeleteTemporaryBestEffort(temporaryPath);
            throw;
        }
    }

    private static void DeleteTemporaryBestEffort(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
