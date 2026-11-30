using System.Runtime.InteropServices;
using JET.Application;
using JET.Bridge;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace JET
{
    internal partial class Form1 : Form, IHostShell, IProjectAwareHostShell
    {
        private const string AppHostName = "app.jet.local";

        // 作業還在進行、不能關閉 JET 時的說明。畫面上的提示與 Windows 關機畫面列出的原因都用這一句。
        private const string BusyExitMessage = "作業還在進行，請等它完成後再試一次。";

        // Windows 結束關機詢問時送來的訊息；wParam 為 0 表示這次關機被取消。
        private const int WmEndSession = 0x0016;

        private readonly ActionDispatcher _dispatcher;
        private readonly JetApplicationRuntime? _runtime;
        private readonly WebViewEventPublisher _eventPublisher = new();
        private readonly string _webViewUserDataFolder;
        private WebView2? _webView;
        private JetWebMessageBridge? _bridge;
        private IDisposable? _shutdownExecutionLease;
        private bool _hostExitRequested;
        private bool _frontendExitDispatchPending;
        private bool _webViewUnusable;
        private bool _webViewUnresponsiveNoticeShown;
        internal const string WebViewInitializationFailureMessage =
            "JET 畫面無法啟動。請關閉後重新開啟 JET。";
        internal const string WebViewInitializationFailureSource = "Form1.WebViewInitialization";
        internal const string WebViewProcessFailureMessage =
            "JET 畫面的程序已中止，進行中的作業會取消，視窗將關閉。請重新開啟 JET，並確認最近一次操作的結果；尚未儲存的畫面輸入不會保留。";

        internal static bool BrowserAcceleratorsEnabled
        {
            get
            {
#if DEBUG
                return true;
#else
                return false;
#endif
            }
        }

        internal static bool RequiresWebViewRestart(CoreWebView2ProcessFailedKind kind) =>
            kind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited;

        public Form1()
        {
            // 不能改成用 this(...) 呼叫另一個建構子：建構子的初始設定式裡不能引用 this
            _runtime = AppCompositionRoot.CreateRuntime(this, _eventPublisher);
            _dispatcher = _runtime.Dispatcher;
            _webViewUserDataFolder = GetDefaultWebViewUserDataFolder();

            InitializeComponent();
            ConfigureWindowChrome();
            InitializeWebViewHost();
        }

        public Form1(ActionDispatcher dispatcher)
        {
            _dispatcher = dispatcher;
            _webViewUserDataFolder = GetDefaultWebViewUserDataFolder();

            InitializeComponent();
            ConfigureWindowChrome();
            InitializeWebViewHost();
        }

        /// <summary>
        /// 視窗外觀屬於 host chrome。designer 檔不手動修改，所以在這裡改掉預設的 800×450，
        /// 因為前端的三欄版面至少需要約 1000px 寬。
        /// </summary>
        private void ConfigureWindowChrome()
        {
            Text = "JE Tool";

            var workArea = Screen.PrimaryScreen?.WorkingArea
                ?? new Rectangle(0, 0, 1280, 800);

            ClientSize = new Size(
                Math.Min(1280, workArea.Width - 80),
                Math.Min(800, workArea.Height - 80));
            MinimumSize = new Size(1024, 640);
            StartPosition = FormStartPosition.CenterScreen;
        }

        /// <summary>
        /// host.selectFile 的原生能力：開啟 OpenFileDialog。
        /// 這裡只提供 host 的原生能力，不含業務邏輯。
        /// </summary>
        public Task<string?> PickOpenFileAsync(
            string title,
            IReadOnlyList<string> extensions,
            CancellationToken cancellationToken)
            => PickOpenFileAsync(title, extensions, initialDirectory: null, cancellationToken);

        Task<string?> IProjectAwareHostShell.PickOpenFileAsync(
            string title,
            IReadOnlyList<string> extensions,
            string? initialDirectory,
            CancellationToken cancellationToken)
            => PickOpenFileAsync(title, extensions, initialDirectory, cancellationToken);

        private Task<string?> PickOpenFileAsync(
            string title,
            IReadOnlyList<string> extensions,
            string? initialDirectory,
            CancellationToken cancellationToken)
        {
            return ShowDialogDeferredAsync<string?>(() =>
            {
                using var dialog = new OpenFileDialog
                {
                    Title = title,
                    Filter = BuildFilter(extensions),
                    CheckFileExists = true
                };

                ConfigureInitialDirectory(dialog, initialDirectory);

                return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
            }, cancellationToken);
        }

        /// <summary>
        /// host.selectFiles 的原生能力：開啟可以多選的檔案對話框，給匯入精靈用。使用者取消時回傳空清單。
        /// </summary>
        public Task<IReadOnlyList<string>> PickOpenFilesAsync(
            string title,
            IReadOnlyList<string> extensions,
            CancellationToken cancellationToken)
            => PickOpenFilesAsync(title, extensions, initialDirectory: null, cancellationToken);

        Task<IReadOnlyList<string>> IProjectAwareHostShell.PickOpenFilesAsync(
            string title,
            IReadOnlyList<string> extensions,
            string? initialDirectory,
            CancellationToken cancellationToken)
            => PickOpenFilesAsync(title, extensions, initialDirectory, cancellationToken);

        private Task<IReadOnlyList<string>> PickOpenFilesAsync(
            string title,
            IReadOnlyList<string> extensions,
            string? initialDirectory,
            CancellationToken cancellationToken)
        {
            return ShowDialogDeferredAsync<IReadOnlyList<string>>(() =>
            {
                using var dialog = new OpenFileDialog
                {
                    Title = title,
                    Filter = BuildFilter(extensions),
                    CheckFileExists = true,
                    Multiselect = true
                };

                ConfigureInitialDirectory(dialog, initialDirectory);

                return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileNames : [];
            }, cancellationToken);
        }

        /// <summary>
        /// host.exitApp 的原生能力：關閉應用程式視窗。
        /// BeginInvoke 讓關閉動作排在目前 WebMessage 處理之後，避免在 bridge 回應途中拆掉 WebView。
        /// </summary>
        public void RequestExit()
        {
            BeginInvoke((Action)(() =>
            {
                _hostExitRequested = true;
                Close();
            }));
        }

        /// <summary>
        /// host.openFolder 的原生能力：資料夾直接開啟，檔案則開啟所在目錄並選取。
        /// 啟動檔案總管後立刻返回，action 的回應不必等檔案總管的視窗開好。
        /// </summary>
        public Task RevealInExplorerAsync(string path, CancellationToken cancellationToken)
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = Directory.Exists(path) ? $"\"{path}\"" : $"/select,\"{path}\"",
                UseShellExecute = true
            });
            return Task.CompletedTask;
        }

        private static string BuildFilter(IReadOnlyList<string> extensions)
        {
            if (extensions.Count == 0)
            {
                return "所有檔案 (*.*)|*.*";
            }

            var patterns = string.Join(";", extensions.Select(e => $"*{e}"));
            return $"支援的檔案 ({patterns})|{patterns}|所有檔案 (*.*)|*.*";
        }

        private static void ConfigureInitialDirectory(FileDialog dialog, string? initialDirectory)
        {
            if (string.IsNullOrWhiteSpace(initialDirectory) || !Directory.Exists(initialDirectory))
            {
                return;
            }

            dialog.InitialDirectory = initialDirectory;
            dialog.RestoreDirectory = true;
        }

        /// <summary>
        /// 等 WebView2 的事件處理常式返回之後，在 UI 訊息迴圈的下一輪才開啟對話框，避免重入造成崩潰。
        ///
        /// WebView2 不支援在它的事件處理常式裡同步開啟強制回應的對話框或巢狀訊息迴圈，例如
        /// <c>OpenFileDialog.ShowDialog</c>；bridge 就是從 <c>WebMessageReceived</c> 這個事件處理常式進來的。
        /// 這麼做會造成重入，瀏覽器程序以 <c>0x80000003</c> 崩潰，整個程式直接關閉，也看不到 .NET 例外。
        /// WebView2 文件「Threading model」的 Reentrancy 一節寫明「請把工作排到事件處理常式完成之後再執行」；
        /// WebView2Feedback 的 #2946、#4648、#3028 是同一種崩潰的回報。
        ///
        /// 作法是用 <see cref="System.Windows.Forms.Control.BeginInvoke(Delegate)"/> 把對話框排進 UI 訊息迴圈的下一輪。
        /// bridge 端 <c>await</c> 這個還沒完成的 Task 時，<c>WebMessageReceived</c> 會先返回，原生回呼也跟著結束，
        /// 排進去的對話框才在最外層執行，不再是重入；結果經 Task 傳回。效果和官方範例的
        /// <c>SynchronizationContext.Current.Post</c> 相同，但 <c>BeginInvoke</c> 不需要 <c>SynchronizationContext.Current</c>
        /// 有值，從任何執行緒都能轉回 UI 執行緒，也和本檔 <see cref="RequestExit"/> 延後執行的作法一致。
        /// </summary>
        private Task<T> ShowDialogDeferredAsync<T>(
            Func<T> showDialog,
            CancellationToken cancellationToken)
        {
            return RunDialogDeferredAsync(
                callback => BeginInvoke(callback),
                showDialog,
                cancellationToken);
        }

        internal static async Task<T> RunDialogDeferredAsync<T>(
            Action<Action> schedule,
            Func<T> showDialog,
            CancellationToken cancellationToken)
        {
            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var cancellationRegistration = cancellationToken.Register(
                () => completion.TrySetCanceled(cancellationToken));

            if (!completion.Task.IsCompleted)
            {
                try
                {
                    schedule(() =>
                    {
                        if (completion.Task.IsCompleted)
                        {
                            return;
                        }

                        try
                        {
                            completion.TrySetResult(showDialog());
                        }
                        catch (Exception exception)
                        {
                            completion.TrySetException(exception);
                        }
                    });
                }
                catch (Exception exception)
                {
                    completion.TrySetException(exception);
                }
            }

            return await completion.Task.ConfigureAwait(false);
        }

        private void InitializeWebViewHost()
        {
            _webView = new WebView2
            {
                Dock = DockStyle.Fill
            };

            Controls.Add(_webView);
            _webView.BringToFront();

            Load += OnFormLoad;
        }

        private async void OnFormLoad(object? sender, EventArgs e)
        {
            try
            {
                await InitializeWebViewAsync();
            }
            catch (Exception exception)
            {
                // 接住的失敗不會進到全域例外後盾，這裡寫一筆到同一個檔案，事後才查得到原因。
                Program.FallbackLog?.Write(WebViewInitializationFailureSource, exception);
                MessageBox.Show(
                    this,
                    WebViewInitializationFailureMessage,
                    "JET 畫面無法啟動",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // 按視窗標題列的關閉鈕，也要走前端的離開流程：先儲存，再 releaseLock，最後才是 host.exitApp。
            // 作業還在進行時 exitApp 會留在原畫面，並在訊息區提示先取消作業再試一次。
            if (!_hostExitRequested && !_webViewUnusable && e.CloseReason == CloseReason.UserClosing && _runtime is not null)
            {
                e.Cancel = true;
                RequestFrontendExitAsync();
                base.OnFormClosing(e);
                return;
            }

            if (_runtime is not null && _shutdownExecutionLease is null)
            {
                _shutdownExecutionLease = _runtime.TryAcquireShutdownExecutionLease();
                if (_shutdownExecutionLease is null)
                {
                    e.Cancel = true;
                    _hostExitRequested = false;
                    if (e.CloseReason == CloseReason.WindowsShutDown)
                    {
                        // Windows 關機或登出時作業還在進行：拒絕關機，把原因登記給 Windows，由關機畫面列出 JET 和這句話。
                        // 回覆 Windows 之前不跳出對話框，以免對話框擋住這次回覆。
                        ShutdownBlockReasonCreate(Handle, BusyExitMessage);
                    }
                    else if (_webViewUnusable)
                    {
                        MessageBox.Show(this, "JET 正在停止進行中的作業，完成後會關閉視窗。請稍候再重新開啟 JET。", "JET 正在停止作業");
                    }
                    else
                    {
                        NotifyBusyNativeExitAsync();
                    }
                    base.OnFormClosing(e);
                    return;
                }
            }

            try
            {
                // 已經可以關閉：先前關機時登記給 Windows 的原因撤回；沒有登記過時不影響。
                if (IsHandleCreated)
                {
                    ShutdownBlockReasonDestroy(Handle);
                }

                _runtime?.Dispose();
            }
            finally
            {
                _shutdownExecutionLease?.Dispose();
                _shutdownExecutionLease = null;
                base.OnFormClosing(e);
            }
        }

        /// <summary>
        /// 關機被取消時，例如使用者在關機畫面按了取消，或別的程式擋下關機，撤回先前登記的不能關機原因。
        /// 其他訊息照常交給 WinForms 處理。
        /// </summary>
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmEndSession && m.WParam == IntPtr.Zero)
            {
                ShutdownBlockReasonDestroy(m.HWnd);
            }

            base.WndProc(ref m);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShutdownBlockReasonCreate(IntPtr hWnd, string pwszReason);

        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShutdownBlockReasonDestroy(IntPtr hWnd);

        private async void RequestFrontendExitAsync()
        {
            if (_frontendExitDispatchPending)
            {
                return;
            }

            _frontendExitDispatchPending = true;
            try
            {
                if (_webView?.CoreWebView2 is null)
                {
                    RequestExit();
                    return;
                }

                var invoked = await _webView.CoreWebView2.ExecuteScriptAsync(
                    "(function () { if (window.JetUi && window.JetApi && window.JetApi.isReady && window.JetApi.isReady()) { window.JetUi.exitApp(); return true; } return false; })();");
                if (!string.Equals(invoked, "true", StringComparison.Ordinal))
                {
                    // 前端還沒準備好時，沒有案件的 action 會和關閉交錯，所以直接關閉。下一次 OnFormClosing
                    // 仍會先取共用的閘，runtime 也會等進行中的請求結束。
                    RequestExit();
                }
            }
            catch (Exception)
            {
                // WebView 已經拆除或初始化失敗時，只能由 host 直接關閉；真正 Close 之前仍要先取得共用的閘。
                RequestExit();
            }
            finally
            {
                _frontendExitDispatchPending = false;
            }
        }

        private async void NotifyBusyNativeExitAsync()
        {
            // 和忙碌畫面注入的提示同一句。
            const string fallbackMessage = BusyExitMessage;
            try
            {
                if (_webView?.CoreWebView2 is null)
                {
                    throw new InvalidOperationException("WebView is unavailable.");
                }

                var notified = await _webView.CoreWebView2.ExecuteScriptAsync(
                    "(function () { if (!window.JetStore) { return false; } var state = window.JetStore.getState(); var message = state.activeRequestId ? '作業還在進行。請先按「取消作業」，等取消完成後再試一次。' : '作業還在進行，請等它完成後再試一次。'; if (state.busy) { window.JetStore.setBusyDetail(message); } window.JetStore.addMessage(message, 'warn'); return true; })();");
                if (!string.Equals(notified, "true", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("JET store is unavailable.");
                }
            }
            catch (Exception)
            {
                MessageBox.Show(
                    this,
                    fallbackMessage,
                    "JET",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
        }

        private async Task InitializeWebViewAsync()
        {
            if (_webView is null)
            {
                throw new InvalidOperationException("WebView2 host was not initialized.");
            }

            var userDataFolder = _webViewUserDataFolder;

            Directory.CreateDirectory(userDataFolder);

            var environment = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: userDataFolder,
                options: null);

            await _webView.EnsureCoreWebView2Async(environment);

            var wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            if (!Directory.Exists(wwwroot))
            {
                throw new DirectoryNotFoundException($"JET wwwroot was not found: {wwwroot}");
            }

            _webView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                AppHostName,
                wwwroot,
                CoreWebView2HostResourceAccessKind.DenyCors);

            var settings = _webView.CoreWebView2.Settings;
            settings.AreHostObjectsAllowed = false;
            settings.AreBrowserAcceleratorKeysEnabled = BrowserAcceleratorsEnabled;
#if DEBUG
            settings.AreDevToolsEnabled = true;
            settings.AreDefaultContextMenusEnabled = true;
#else
            settings.AreDevToolsEnabled = false;
            settings.AreDefaultContextMenusEnabled = false;
#endif

            _webView.CoreWebView2.NavigationStarting += (_, args) =>
            {
                args.Cancel = !IsAppNavigationAllowed(args.Uri);
            };
            _webView.CoreWebView2.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
            };
            _webView.CoreWebView2.ProcessFailed += OnWebViewProcessFailed;

            _bridge = new JetWebMessageBridge(_webView.CoreWebView2, _dispatcher);
            _bridge.Attach();

            // 綁定從 host 推給前端的事件：在 UI 執行緒記下 SynchronizationContext，
            // 背景執行緒呼叫 Publish 時才能轉回 UI 執行緒呼叫 PostWebMessageAsJson
            if (SynchronizationContext.Current is { } uiContext)
            {
                _eventPublisher.Bind(_webView.CoreWebView2, uiContext);
            }

            _webView.CoreWebView2.Navigate($"https://{AppHostName}/index.html");
        }

        private void OnWebViewProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs args)
        {
            if (IsDisposed || Disposing || !IsHandleCreated || _webViewUnusable) return;
            if (RequiresWebViewRestart(args.ProcessFailedKind))
            {
                _webViewUnusable = true;
                var requestsStopped = _dispatcher.CancellationRegistry.CancelAll();
                // Leave the WebView callback before showing a native dialog; do not reload into an orphan session.
                BeginInvoke(new Action(async () =>
                {
                    if (IsDisposed || Disposing) return;
                    MessageBox.Show(this, WebViewProcessFailureMessage, "JET 畫面已中止", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    try { await requestsStopped; }
                    catch (Exception) { /* CancelAll also waits for all request scopes; callback faults must not prevent closing. */ }
                    _hostExitRequested = true;
                    if (!IsDisposed && !Disposing) Close();
                }));
            }
            else if (args.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive
                     && !_webViewUnresponsiveNoticeShown)
            {
                // This notification can repeat while the renderer is busy. Do not discard recoverable drafts or show a dialog every few seconds.
                _webViewUnresponsiveNoticeShown = true;
                BeginInvoke(new Action(() => MessageBox.Show(this,
                    "JET 畫面暫時沒有回應。請先稍候；若持續無法操作，請關閉後重新開啟 JET，並確認最近一次操作的結果。",
                    "JET 畫面暫時沒有回應", MessageBoxButtons.OK, MessageBoxIcon.Warning)));
            }
            // GPU and subframe failures can recover automatically; they do not end the application's session.
        }

        private static string GetDefaultWebViewUserDataFolder() =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "JET",
                "WebView2");

        internal static bool IsAppNavigationAllowed(string? rawUri)
        {
            return Uri.TryCreate(rawUri, UriKind.Absolute, out var uri)
                && uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                && uri.Host.Equals(AppHostName, StringComparison.OrdinalIgnoreCase)
                && uri.Port == 443
                && string.IsNullOrEmpty(uri.UserInfo);
        }
    }
}
