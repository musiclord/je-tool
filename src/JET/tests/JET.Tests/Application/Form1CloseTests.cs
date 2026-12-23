using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using JET.Application;
using JET.Bridge;
using JET.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 視窗關閉與 Windows 關機時，後端在什麼時候釋放。測試建立真正的 <see cref="Form1"/> 但不顯示出來，
/// 只把訊息送給自己建立的視窗，不會真的關機，也不會啟動 WebView2。
/// </summary>
public sealed class Form1CloseTests
{
    private const int WmClose = 0x0010;
    private const int WmQueryEndSession = 0x0011;
    private const int WmEndSession = 0x0016;

    [Fact]
    public void WindowsShutdown_CancelledAfterJetAgreed_LeavesJetUsable()
    {
        RunWithHiddenForm((form, handle, backend) =>
        {
            Assert.Equal(1, SendMessage(handle, WmQueryEndSession, 0, 0));

            // Windows 還沒決定，後端不能先釋放。
            Assert.Equal(0, backend.ReleaseCount);

            SendMessage(handle, WmEndSession, 0, 0);

            Assert.False(form.IsDisposed);
            Assert.Equal(0, backend.ReleaseCount);
            AssertAcceptsNewRequests(backend);
        });
    }

    /// <summary>
    /// JET 太久沒有回覆時，Windows 不一定會再通知關機成立或取消。JET 同意關機後不能靠下一個通知才恢復。
    /// </summary>
    [Fact]
    public void WindowsShutdown_AgreedButNoResultFollows_LeavesJetUsable()
    {
        RunWithHiddenForm((form, handle, backend) =>
        {
            Assert.Equal(1, SendMessage(handle, WmQueryEndSession, 0, 0));

            Assert.False(form.IsDisposed);
            Assert.Equal(0, backend.ReleaseCount);
            AssertAcceptsNewRequests(backend);
        });
    }

    [Fact]
    public void WindowsShutdown_Confirmed_ReleasesTheBackendOnceWhileHoldingTheGate()
    {
        RunWithHiddenForm((form, handle, backend) =>
        {
            Assert.Equal(1, SendMessage(handle, WmQueryEndSession, 0, 0));
            Assert.Equal(0, backend.ReleaseCount);

            SendMessage(handle, WmEndSession, 1, 0);

            Assert.True(form.IsDisposed);
            Assert.Equal(1, backend.ReleaseCount);
            Assert.True(backend.GateWasHeldDuringRelease);
            using var gate = backend.Gate.TryAcquire();
            Assert.NotNull(gate);
        });
    }

    [Fact]
    public void WindowsShutdown_CancelledOnceThenConfirmed_ReleasesTheBackend()
    {
        RunWithHiddenForm((form, handle, backend) =>
        {
            SendMessage(handle, WmQueryEndSession, 0, 0);
            SendMessage(handle, WmEndSession, 0, 0);

            Assert.Equal(1, SendMessage(handle, WmQueryEndSession, 0, 0));
            Assert.Equal(0, backend.ReleaseCount);
            SendMessage(handle, WmEndSession, 1, 0);

            Assert.True(form.IsDisposed);
            Assert.Equal(1, backend.ReleaseCount);
        });
    }

    /// <summary>
    /// 關機被取消後，WinForms 保留的關閉原因仍是 Windows 關機。這時由其他程式直接要求關閉視窗，
    /// 不會再收到確定關機的訊息，後端也要釋放。
    /// </summary>
    [Fact]
    public void WindowCloseMessage_AfterACancelledShutdown_ReleasesTheBackend()
    {
        RunWithHiddenForm((form, handle, backend) =>
        {
            SendMessage(handle, WmQueryEndSession, 0, 0);
            SendMessage(handle, WmEndSession, 0, 0);
            CloseReason? reason = null;
            form.FormClosed += (_, e) => reason = e.CloseReason;

            SendMessage(handle, WmClose, 0, 0);

            Assert.Equal(CloseReason.WindowsShutDown, reason);
            Assert.True(form.IsDisposed);
            Assert.Equal(1, backend.ReleaseCount);
            Assert.True(backend.GateWasHeldDuringRelease);
        });
    }

    [Fact]
    public void WindowsShutdown_WhileAnOperationRuns_IsRefusedAndKeepsTheBackend()
    {
        RunWithHiddenForm((form, handle, backend) =>
        {
            using (Assert.IsAssignableFrom<IDisposable>(backend.Gate.TryAcquire()))
            {
                Assert.Equal(0, SendMessage(handle, WmQueryEndSession, 0, 0));
                SendMessage(handle, WmEndSession, 0, 0);
                // 進行中的作業仍持有執行閘，不會因為關機被取消而放開。
                Assert.Null(backend.Gate.TryAcquire());
            }

            Assert.False(form.IsDisposed);
            Assert.Equal(0, backend.ReleaseCount);
            AssertAcceptsNewRequests(backend);
        });
    }

    [Fact]
    public void WindowsShutdown_ForcedAfterJetRefused_StillReleasesTheBackend()
    {
        RunWithHiddenForm((form, handle, backend) =>
        {
            using (Assert.IsAssignableFrom<IDisposable>(backend.Gate.TryAcquire()))
            {
                Assert.Equal(0, SendMessage(handle, WmQueryEndSession, 0, 0));
                SendMessage(handle, WmEndSession, 1, 0);
            }

            Assert.True(form.IsDisposed);
            Assert.Equal(1, backend.ReleaseCount);
        });
    }

    [Fact]
    public void UserClose_ReleasesTheBackendBeforeTheFormClosingEventIsRaised()
    {
        RunWithHiddenForm((form, _, backend) =>
        {
            var releaseCountAtClosing = new List<(bool Cancelled, int ReleaseCount)>();
            form.FormClosing += (_, e) => releaseCountAtClosing.Add((e.Cancel, backend.ReleaseCount));

            // 前端還沒載入時，第一次關閉會先取消，再由視窗排定直接關閉。
            form.Close();
            System.Windows.Forms.Application.DoEvents();

            Assert.Equal([(true, 0), (false, 1)], releaseCountAtClosing);
            Assert.True(form.IsDisposed);
            Assert.Equal(1, backend.ReleaseCount);
            Assert.True(backend.GateWasHeldDuringRelease);
        });
    }

    [Theory]
    [InlineData(null, false, false)]
    [InlineData(null, true, false)]
    [InlineData(0.3, false, false)]
    [InlineData(0.3, true, false)]
    [InlineData(4.9, true, false)]
    [InlineData(60.0, false, false)]
    [InlineData(5.0, true, true)]
    [InlineData(60.0, true, true)]
    public void PressingCloseAgain_ClosesWithoutTheFrontendOnlyWhenItIsStuckAndTheUserWasTold(
        double? waitedSeconds, bool noticeShown, bool expected)
    {
        TimeSpan? waited = waitedSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null;

        Assert.Equal(expected, Form1.CanCloseWithoutFrontendReply(waited, noticeShown));
    }

    private static void AssertAcceptsNewRequests(Backend backend)
    {
        using (var gate = backend.Gate.TryAcquire())
        {
            Assert.NotNull(gate);
        }

        using var request = backend.Runtime.Dispatcher.CancellationRegistry.Begin("after-shutdown-cancelled");
        Assert.False(request.Token.IsCancellationRequested);
    }

    private static void RunWithHiddenForm(Action<Form1, IntPtr, Backend> test)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var backend = new Backend();
                using var form = new Form1(backend.Runtime);
                test(form, form.Handle, backend);
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
            }
        })
        {
            IsBackground = true
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "視窗的測試沒有在時限內結束。");
        failure?.Throw();
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(IntPtr window, int message, nint wParam, nint lParam);

    /// <summary>只有執行閘與釋放次數的後端，不讀寫任何案件資料夾。</summary>
    private sealed class Backend : IDisposable
    {
        public Backend()
        {
            Runtime = new JetApplicationRuntime(
                new ActionDispatcher(
                    [],
                    NullLogger<ActionDispatcher>.Instance,
                    new ProjectSession(),
                    executionGate: Gate),
                this);
            Runtime.Start(startupWork: null);
        }

        public ActionExecutionGate Gate { get; } = new();

        public JetApplicationRuntime Runtime { get; }

        public int ReleaseCount { get; private set; }

        public bool GateWasHeldDuringRelease { get; private set; }

        public void Dispose()
        {
            ReleaseCount++;
            using var gate = Gate.TryAcquire();
            GateWasHeldDuringRelease = gate is null;
        }
    }
}
