using JET.Bridge;

namespace JET;

/// <summary>
/// 管理 <c>AppCompositionRoot</c> 建好的 dispatcher 與資源，從啟動到關閉都由它負責。
/// 啟動工作在背景執行，視窗不必等它完成就能出現。關閉時先取消啟動工作與進行中的請求，預設最多等待 2 秒。
/// 進行中的請求全部結束後才釋放 logger 等資源，請求才不會在安裝程式或測試開始清除資源之後回頭寫入。
/// </summary>
public sealed class JetApplicationRuntime : IDisposable
{
    private static readonly TimeSpan DefaultShutdownJoinTimeout = TimeSpan.FromSeconds(2);

    private readonly IDisposable _ownedResource;
    private readonly TimeSpan _shutdownJoinTimeout;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Lock _gate = new();
    private Task _startupTask = Task.CompletedTask;
    private bool _started;
    private bool _disposed;

    internal JetApplicationRuntime(
        ActionDispatcher dispatcher,
        IDisposable ownedResource,
        TimeSpan? shutdownJoinTimeout = null)
    {
        Dispatcher = dispatcher;
        _ownedResource = ownedResource;
        _shutdownJoinTimeout = shutdownJoinTimeout ?? DefaultShutdownJoinTimeout;
        if (_shutdownJoinTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(shutdownJoinTimeout),
                "Shutdown join timeout must be positive.");
        }
    }

    public ActionDispatcher Dispatcher { get; }

    /// <summary>
    /// 關閉視窗前用來取得共用的執行閘。目前有作業正在執行而取不到時不等待，立刻回傳 null。
    /// 這把閘和 dispatcher、<c>ProjectReleaseLockHandler</c> 用的是同一個。
    /// 真的要關閉視窗時，呼叫端要持有到 <see cref="Dispose"/> 返回才釋放。Windows 詢問能不能關機時，
    /// 只用它確認沒有作業，回答後就釋放。
    /// </summary>
    internal IDisposable? TryAcquireShutdownExecutionLease() =>
        Dispatcher.TryAcquireExecutionLease();

    internal void Start(Func<CancellationToken, Task>? startupWork)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started)
            {
                throw new InvalidOperationException("JET startup work has already been registered.");
            }

            _started = true;
            if (startupWork is not null)
            {
                _startupTask = Task.Run(() => startupWork(_cancellation.Token));
            }
        }
    }

    public void Dispose()
    {
        Task startupTask;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            startupTask = _startupTask;
        }

        var startupCancellation = _cancellation.CancelAsync();
        var requestsDrained = Dispatcher.CancellationRegistry.CancelAll();
        var shutdownWork = Task.WhenAll(startupCancellation, startupTask, requestsDrained);
        try
        {
            shutdownWork.Wait(_shutdownJoinTimeout);
        }
        catch (AggregateException)
        {
            // 啟動探測與請求取消出錯時都不能讓關閉失敗。Wait 已經觀察過這些例外，所以這裡直接略過。
        }
        finally
        {
            // 請求如果沒有在等待時限內自己結束，runtime 可以先讓視窗關閉，
            // 但不能先釋放本機鎖的 handle 與 logger。要等進行中的請求全部結束，才釋放 runtime 擁有的資源。
            // 否則還在寫入的作業會和另一個 JET 程序同時持有同一個案件。
            if (requestsDrained.IsCompleted)
            {
                _ownedResource.Dispose();
            }
            else
            {
                _ = requestsDrained.ContinueWith(
                    static (_, state) => ((IDisposable)state!).Dispose(),
                    _ownedResource,
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }

            if (shutdownWork.IsCompleted)
            {
                _cancellation.Dispose();
            }
            else
            {
                _ = shutdownWork.ContinueWith(
                    static (completed, state) =>
                    {
                        _ = completed.Exception;
                        ((CancellationTokenSource)state!).Dispose();
                    },
                    _cancellation,
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }

        }
    }
}
