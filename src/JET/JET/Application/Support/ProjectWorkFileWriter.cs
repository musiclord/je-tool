using JET.Domain;

namespace JET.Application;

/// <summary>
/// 寫出案件資料夾裡給使用者編輯的工作檔，也就是科目配對與行事曆範本。先寫進暫存檔，寫完再改名蓋過同名檔。
/// 這類檔案不列入報告清單，JET 也不核對內容；使用者用 Excel 開啟、填寫、存回原檔再匯回，都是預期中的用法。
/// </summary>
internal static class ProjectWorkFileWriter
{
    internal sealed record WriteResult(string FilePath, bool Created);

    public static async Task<WriteResult> WriteAsync(
        IProjectExportLocator projectLocator,
        IExportOutputFiles outputFiles,
        string projectId,
        string fileName,
        Func<Stream, CancellationToken, Task> writeAsync,
        CancellationToken cancellationToken,
        Action? publishing = null,
        bool onlyIfMissing = false)
    {
        ArgumentNullException.ThrowIfNull(projectLocator);
        ArgumentNullException.ThrowIfNull(outputFiles);
        ArgumentNullException.ThrowIfNull(writeAsync);
        if (string.IsNullOrWhiteSpace(fileName)
            || !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal))
        {
            throw new JetActionException(JetErrorCodes.InvalidPayload, "工作檔名稱無效。");
        }

        var directory = Path.GetFullPath(projectLocator.GetProjectDirectory(projectId));
        if (!Directory.Exists(directory))
        {
            throw new JetActionException(JetErrorCodes.ProjectNotFound, "找不到案件資料夾，無法寫入工作檔。");
        }

        var finalPath = Path.GetFullPath(Path.Combine(directory, fileName));
        if (!finalPath.StartsWith(
                Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new JetActionException(JetErrorCodes.InvalidPayload, "工作檔名稱無效。");
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (onlyIfMissing && File.Exists(finalPath))
        {
            return new WriteResult(finalPath, Created: false);
        }

        var temporaryPath = Path.Combine(
            directory,
            $".{Path.GetFileNameWithoutExtension(fileName)}-{Guid.NewGuid():N}.tmp");
        try
        {
            SupportOperationStage.Enter("work_file_write");
            var stream = outputFiles.CreateNew(temporaryPath, FileOptions.Asynchronous);
            try
            {
                await writeAsync(stream, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.FlushToDisk();
            }
            catch
            {
                await stream.CloseAfterFailedWriteAsync().ConfigureAwait(false);
                throw;
            }

            await stream.DisposeAsync().ConfigureAwait(false);

            publishing?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            SupportOperationStage.Enter("work_file_publish");
            try
            {
                File.Move(temporaryPath, finalPath, overwrite: !onlyIfMissing);
            }
            catch (IOException) when (onlyIfMissing && File.Exists(finalPath))
            {
                // 內容產生之後，如果另一個程序才把工作檔放進來，也要保留那個檔案，所以不會先刪除再改名。
                return new WriteResult(finalPath, Created: false);
            }
            catch (UnauthorizedAccessException exception)
            {
                throw new JetActionException(
                    JetErrorCodes.FileReadError,
                    $"{fileName} 無法寫入。請先關閉 Excel 或其他開啟檔案的程式，並確認檔案不是唯讀且有寫入權限，再產生一次。",
                    innerException: exception);
            }
            return new WriteResult(finalPath, Created: true);
        }
        catch (IOException exception) when ((exception.HResult & 0xFFFF) is 32 or 33)
        {
            throw new JetActionException(
                JetErrorCodes.FileReadError,
                $"{fileName} 正被其他程式開著，通常是 Excel。關閉後再產生一次即可。",
                innerException: exception);
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
