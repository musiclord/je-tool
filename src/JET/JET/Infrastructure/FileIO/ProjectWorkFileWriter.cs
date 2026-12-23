using JET.Domain;

namespace JET.Infrastructure;

/// <summary>
/// 在本機的案件資料夾寫出工作檔。先寫進同一個資料夾的暫存檔，寫完再改成正式檔名，所以中途失敗不會留下半份檔案，也不會動到原檔。
/// </summary>
public sealed class ProjectWorkFileWriter(
    IProjectExportLocator projectLocator,
    IExportOutputFiles outputFiles) : IProjectWorkFileWriter
{
    public async Task<ProjectWorkFile> WriteAsync(
        string projectId,
        string fileName,
        Func<Stream, CancellationToken, Task> writeAsync,
        CancellationToken cancellationToken,
        Action? publishing = null,
        bool onlyIfMissing = false)
    {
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
            return new ProjectWorkFile(finalPath, Created: false);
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
                return new ProjectWorkFile(finalPath, Created: false);
            }
            catch (UnauthorizedAccessException exception)
            {
                throw new JetActionException(
                    JetErrorCodes.FileReadError,
                    $"{fileName} 無法寫入，請關閉開啟這個檔案的程式，並確認檔案不是唯讀且有寫入權限。",
                    innerException: exception);
            }
            return new ProjectWorkFile(finalPath, Created: true);
        }
        catch (IOException exception) when ((exception.HResult & 0xFFFF) is 32 or 33)
        {
            throw new JetActionException(
                JetErrorCodes.FileReadError,
                $"{fileName} 正被其他程式開啟，請關閉後再產生一次。",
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
