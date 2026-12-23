using System.Collections.Concurrent;
using JET.Domain;

namespace JET.Infrastructure;

/// <summary>
/// 記住本程序內哪些本機資料庫檔已完成建表與結構核對。repository 每次讀寫前呼叫
/// <see cref="ILocalProjectDatabase.EnsureReadyAsync"/>，只有第一次會真的開連線檢查，之後只確認檔案仍在。
/// 建立案件時呼叫的 <see cref="IProjectDatabaseInitializer.EnsureCreatedAsync(string, ProtectedProjectSettings, CancellationToken)"/> 與開啟案件時呼叫的
/// <see cref="IProjectDatabaseInitializer.EnsureExistingAsync(string, Func{CancellationToken, Task{ProtectedProjectSettings}}, CancellationToken)"/> 一律重新檢查，
/// 刪除案件時也會清掉紀錄。所以程式開著時如果用舊的備份檔覆蓋已關閉的案件，下次載入時會重新核對結構，
/// 能補齊的就補上，補不齊的就拒絕開啟。
/// 只有建立案件會建立新的資料庫。開啟案件與讀寫遇到資料庫不見或沒有內容時會回報錯誤，不會默默建出一個空的資料庫。
/// 同一個檔案的檢查一次只跑一個，避免兩個作業同時建表。
/// </summary>
internal sealed class LocalSchemaReadiness
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _ready = new(StringComparer.OrdinalIgnoreCase);

    internal Task EnsureReadyAsync(
        string databasePath,
        Func<CancellationToken, Task> ensureCreated,
        CancellationToken cancellationToken) =>
        IsReady(databasePath)
            ? Task.CompletedTask
            : RunAsync(databasePath, ensureCreated, force: false, cancellationToken);

    internal Task EnsureCreatedAsync(
        string databasePath,
        Func<CancellationToken, Task> ensureCreated,
        CancellationToken cancellationToken) =>
        RunAsync(databasePath, ensureCreated, force: true, cancellationToken);

    /// <summary>
    /// 開啟既有案件時呼叫，一律重新檢查。「建立中」標記還在，表示上一次建立案件在完成前中斷，使用者沒有拿到這個案件，
    /// 資料庫裡不會有資料，所以照建立案件的做法把初始化做完，再刪掉標記。標記不在時，資料庫必須已經建好，
    /// 這裡不會建立新的資料庫。<paramref name="ensureCreated"/> 的第一個參數是可不可以建立資料庫。
    /// </summary>
    internal async Task EnsureExistingAsync(
        string databasePath,
        string creationMarkerPath,
        Func<bool, CancellationToken, Task> ensureCreated,
        CancellationToken cancellationToken)
    {
        var finishCreation = File.Exists(creationMarkerPath);
        await RunAsync(databasePath, ct => ensureCreated(finishCreation, ct), force: true, cancellationToken)
            .ConfigureAwait(false);
        if (!finishCreation)
        {
            return;
        }

        try
        {
            File.Delete(creationMarkerPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 資料庫已經建好。標記刪不掉時，下次開啟案件再確認一次。
        }
    }

    internal void Forget(string databasePath) => _ready.TryRemove(databasePath, out _);

    /// <summary>
    /// 開啟案件與讀寫前確認資料庫檔還在而且不是 0 位元組，在開連線之前檢查，讓連線不會替缺檔的案件建出新檔。
    /// </summary>
    internal static void RequireDatabaseFile(string projectId, string databasePath)
    {
        var file = new FileInfo(databasePath);
        if (!file.Exists)
        {
            throw new JetActionException(JetErrorCodes.FileReadError, ProjectFolderMessages.DatabaseMissing(projectId));
        }

        if (file.Length == 0)
        {
            throw EmptyDatabase(projectId);
        }
    }

    /// <summary>資料庫檔是 0 位元組，或有檔案但沒有任何資料表。</summary>
    internal static JetActionException EmptyDatabase(string projectId) =>
        new(JetErrorCodes.FileReadError, ProjectFolderMessages.DatabaseEmpty(projectId));

    internal static bool IsEmptyFile(string path)
    {
        var file = new FileInfo(path);
        return file.Exists && file.Length == 0;
    }

    private bool IsReady(string databasePath) =>
        _ready.ContainsKey(databasePath) && File.Exists(databasePath);

    private async Task RunAsync(
        string databasePath,
        Func<CancellationToken, Task> ensureCreated,
        bool force,
        CancellationToken cancellationToken)
    {
        var gate = _gates.GetOrAdd(databasePath, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!force && IsReady(databasePath))
            {
                return;
            }

            _ready.TryRemove(databasePath, out _);
            await ensureCreated(cancellationToken).ConfigureAwait(false);
            _ready[databasePath] = 0;
        }
        finally
        {
            gate.Release();
        }
    }
}
