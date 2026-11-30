using System.Text.Json;

namespace JET
{
    internal static class Program
    {
        /// <summary>
        /// Main 建立的例外後盾。WebView2 初始化失敗這類已接住、不會成為未處理例外的錯誤，也寫到同一個檔案。
        /// </summary>
        internal static GlobalExceptionFallbackLog? FallbackLog { get; private set; }

        /// <summary>
        ///  The main entry point for the application.
        /// </summary>
        [STAThread]
        static void Main()
        {
            ProcessCulture.UseGregorianCalendar();
            Run(GlobalExceptionFallbackLog.CreateDefault(), () => new Form1());
        }

        /// <summary>
        /// 先掛上例外後盾再建立主視窗，主視窗建立時丟出的例外也會寫進後盾的檔案。
        /// </summary>
        internal static void Run(GlobalExceptionFallbackLog fallbackLog, Func<Form> createMainForm)
        {
            FallbackLog = fallbackLog;
            System.Windows.Forms.Application.ThreadException += (_, eventArgs) =>
                fallbackLog.Write("Application.ThreadException", eventArgs.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
                fallbackLog.Write(
                    "AppDomain.UnhandledException",
                    eventArgs.ExceptionObject as Exception
                        ?? new InvalidOperationException($"Unhandled non-exception object: {eventArgs.ExceptionObject}"),
                    eventArgs.IsTerminating);
            TaskScheduler.UnobservedTaskException += (_, eventArgs) =>
            {
                fallbackLog.Write("TaskScheduler.UnobservedTaskException", eventArgs.Exception);
                eventArgs.SetObserved();
            };

            // To customize application configuration such as set high DPI settings or default font,
            // see https://aka.ms/applicationconfiguration.
            ApplicationConfiguration.Initialize();
            System.Windows.Forms.Application.Run(createMainForm());
        }
    }

    /// <summary>
    /// Release 組建也會啟用的最後一道例外後盾。它不依賴只在 Debug 開啟的診斷日誌，寫入失敗時會直接忽略例外，
    /// 避免診斷動作在程序已不穩定時造成第二次崩潰。
    /// </summary>
    internal sealed class GlobalExceptionFallbackLog
    {
        private readonly Lock _writeGate = new();

        internal GlobalExceptionFallbackLog(string directory)
        {
            FilePath = Path.Combine(
                directory,
                $"jet-unhandled-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Environment.ProcessId}.ndjson");
        }

        internal string FilePath { get; }

        internal static GlobalExceptionFallbackLog CreateDefault() =>
            new(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "JET",
                "logs"));

        internal void Write(string source, Exception exception, bool isTerminating = false)
        {
            try
            {
                var entry = new GlobalExceptionFallbackEntry(
                    DateTimeOffset.UtcNow,
                    source,
                    isTerminating,
                    exception.GetType().FullName ?? exception.GetType().Name,
                    exception.Message,
                    exception.ToString());
                var line = JsonSerializer.Serialize(entry, GlobalExceptionFallbackJsonContext.Default.GlobalExceptionFallbackEntry);

                lock (_writeGate)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                    File.AppendAllText(FilePath, line + '\n');
                }
            }
            catch
            {
                // 例外後盾不能再影響主程式。磁碟已滿、ACL 權限不足或關閉時 I/O 失敗，都只放棄這一行紀錄。
            }
        }
    }

    internal sealed record GlobalExceptionFallbackEntry(
        DateTimeOffset TimestampUtc,
        string Source,
        bool IsTerminating,
        string ExceptionType,
        string Message,
        string Exception);

    [System.Text.Json.Serialization.JsonSerializable(typeof(GlobalExceptionFallbackEntry))]
    internal sealed partial class GlobalExceptionFallbackJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
}
