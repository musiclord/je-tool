using System.Text.Json;
using JET.Application;
using JET.Bridge;
using JET.Domain;
using JET.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 共用的示範案件建置流程，依序送出 loadDemo、create、匯出 xlsx、import.*.fromFile、calendar、mapping commit 與 validate 等 action。
/// 示範 action 在正式程式裡只有 Debug 組建才註冊，所以改由這裡測試專用的 dispatcher 提供。
/// 其他正式流程的 action 仍送進 <c>AppCompositionRoot</c> 組裝的 dispatcher。
/// 測試以這份內容固定的示範案件為核對對象，並用 QueryScalarAsync 直接查資料庫，做獨立的 SQL 重算。
/// 同一組參數在一個測試程序裡只建一次，之後每個測試複製一份（<see cref="CaseTemplates"/>）。
/// </summary>
internal static class DemoProjectPipeline
{
    private static readonly JsonSerializerOptions WireJson = new(JsonSerializerDefaults.Web);
    private static readonly ActionDispatcher DemoFixtureDispatcher = CreateDemoFixtureDispatcher();

    public sealed record Context(string ProjectId, JsonElement Demo);

    /// <summary>
    /// 測試專用的示範 action 入口。Release 組建的測試也能照樣建出固定的測試案件，
    /// 正式 <c>AppCompositionRoot</c> 的 dispatcher 不會因此重新註冊示範 action。
    /// </summary>
    internal static async Task<JsonElement> DispatchDemoFixtureAsync(
        string action,
        CancellationToken cancellationToken = default)
    {
        using var payload = JsonDocument.Parse("{}");
        var data = await DemoFixtureDispatcher.DispatchAsync(
            action,
            payload.RootElement,
            cancellationToken);
        return JsonSerializer.SerializeToElement(data, WireJson);
    }

    /// <param name="fromScratch">
    /// true 時在這個 host 上照順序送出每個 action。要檢查建立案件的過程本身（進度事件、稽核紀錄、日誌）的測試才需要。
    /// </param>
    public static async Task<Context> SetupAsync(
        HandlerTestHost host,
        bool commitGl = true,
        bool commitTb = true,
        bool importCalendar = true,
        bool importAccountMapping = true,
        bool importAuthorizedPreparer = true,
        bool runValidation = true,
        string databaseProvider = "sqlite",
        bool fromScratch = false)
    {
        if (fromScratch || !CaseTemplates.CanCopy(databaseProvider))
        {
            return await BuildAsync(
                host, commitGl, commitTb, importCalendar, importAccountMapping, importAuthorizedPreparer, runValidation, databaseProvider);
        }

        var key = $"demo:{commitGl}:{commitTb}:{importCalendar}:{importAccountMapping}:{importAuthorizedPreparer}:{runValidation}:{databaseProvider}";
        var copied = await CaseTemplates.CopyIntoAsync(host, key, async templateHost =>
        {
            var built = await BuildAsync(
                templateHost, commitGl, commitTb, importCalendar, importAccountMapping, importAuthorizedPreparer, runValidation, databaseProvider);
            return (built.ProjectId, built.Demo);
        });
        return new Context(copied.ProjectId, copied.State);
    }

    private static async Task<Context> BuildAsync(
        HandlerTestHost host,
        bool commitGl,
        bool commitTb,
        bool importCalendar,
        bool importAccountMapping,
        bool importAuthorizedPreparer,
        bool runValidation,
        string databaseProvider)
    {
        var demo = await DispatchDemoFixtureAsync("project.loadDemo");
        var project = demo.GetProperty("project");

        var created = await host.DispatchAsync("project.create", JsonSerializer.Serialize(new
        {
            projectCode = project.GetProperty("projectCode").GetString(),
            clientName = project.GetProperty("clientName").GetString(),
            operatorId = project.GetProperty("operatorId").GetString(),
            periodStart = project.GetProperty("periodStart").GetString(),
            periodEnd = project.GetProperty("periodEnd").GetString(),
            prepStartDate = project.GetProperty("prepStartDate").GetString(),
            databaseProvider
        }));
        var projectId = created.GetProperty("projectId").GetString()!;

        var glFile = await DispatchDemoFixtureAsync("demo.exportGlFile");
        await host.DispatchAsync("import.gl.fromFile", JsonSerializer.Serialize(new
        {
            filePath = glFile.GetProperty("filePath").GetString(),
            fileName = glFile.GetProperty("fileName").GetString()
        }));

        var tbFile = await DispatchDemoFixtureAsync("demo.exportTbFile");
        await host.DispatchAsync("import.tb.fromFile", JsonSerializer.Serialize(new
        {
            filePath = tbFile.GetProperty("filePath").GetString(),
            fileName = tbFile.GetProperty("fileName").GetString()
        }));

        if (importCalendar)
        {
            var holidays = demo.GetProperty("holidays").EnumerateArray().Select(h => h.GetString()).ToList();
            await host.DispatchAsync("import.holiday", JsonSerializer.Serialize(new { dates = holidays }));

            var makeupDays = demo.GetProperty("makeupDays").EnumerateArray().Select(h => h.GetString()).ToList();
            await host.DispatchAsync("import.makeupDay", JsonSerializer.Serialize(new { dates = makeupDays }));
        }

        if (importAuthorizedPreparer)
        {
            var apFile = await DispatchDemoFixtureAsync("demo.exportAuthorizedPreparerFile");
            await host.DispatchAsync("import.authorizedPreparer.fromFile", JsonSerializer.Serialize(new
            {
                filePath = apFile.GetProperty("filePath").GetString(),
                fileName = apFile.GetProperty("fileName").GetString(),
                // 匯入人員清單必須指定 sourceColumn。
                sourceColumn = "姓名"
            }));
        }

        if (commitGl)
        {
            await host.DispatchAsync("mapping.commit.gl", JsonSerializer.Serialize(new
            {
                mapping = JsonSerializer.Deserialize<Dictionary<string, string>>(
                    demo.GetProperty("gl").GetProperty("mapping").GetRawText()),
                amountMode = demo.GetProperty("gl").GetProperty("amountMode").GetString()
            }));
        }

        if (commitTb)
        {
            await host.DispatchAsync("mapping.commit.tb", JsonSerializer.Serialize(new
            {
                mapping = JsonSerializer.Deserialize<Dictionary<string, string>>(
                    demo.GetProperty("tb").GetProperty("mapping").GetRawText()),
                changeMode = demo.GetProperty("tb").GetProperty("changeMode").GetString()
            }));
        }

        // GL 與 TB 確認配對會清除科目配對，所以示範分類在兩者之後建立。
        if (importAccountMapping)
        {
            var amFile = await DispatchDemoFixtureAsync("demo.exportAccountMappingFile");
            await host.DispatchAsync("import.accountMapping.fromFile", JsonSerializer.Serialize(new
            {
                filePath = amFile.GetProperty("filePath").GetString(),
                fileName = amFile.GetProperty("fileName").GetString()
            }));
        }

        if (runValidation && commitGl && commitTb)
        {
            await host.DispatchAsync("validate.run");
        }

        return new Context(projectId, demo);
    }

    private static ActionDispatcher CreateDemoFixtureDispatcher()
    {
        var writer = new DemoWorkbookWriter();
        return new ActionDispatcher(
            [
                new ProjectLoadDemoHandler(),
                new DemoExportGlFileHandler(writer),
                new DemoExportTbFileHandler(writer),
                new DemoExportAccountMappingFileHandler(writer),
                new DemoExportAuthorizedPreparerFileHandler(writer)
            ],
            NullLogger<ActionDispatcher>.Instance,
            new ProjectSession());
    }

    /// <summary>獨立的參數化 SQL 重算：不經 handler，直接查詢案件資料庫。</summary>
    public static async Task<long> QueryScalarAsync(
        HandlerTestHost host,
        string projectId,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        var database = new SqliteProjectDatabase(new JetProjectFolder(host.ProjectsRoot));
        await using var connection = database.CreateConnection(projectId);
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.AddWithValue(name, value);
        }

        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? 0L : Convert.ToInt64(result);
    }

    /// <summary>獨立的參數化 SQL 單欄列表重算：不經 handler，直接查詢案件資料庫，回傳第一欄字串（NULL 轉成 null）。</summary>
    public static async Task<List<string?>> QueryStringListAsync(
        HandlerTestHost host,
        string projectId,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        var database = new SqliteProjectDatabase(new JetProjectFolder(host.ProjectsRoot));
        await using var connection = database.CreateConnection(projectId);
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.AddWithValue(name, value);
        }

        var rows = new List<string?>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(reader.IsDBNull(0) ? null : reader.GetValue(0).ToString());
        }

        return rows;
    }
}

/// <summary>
/// xUnit class fixture：同類別測試共用一個已建置完成的示範案件。
/// 約定：共用這個 fixture 的測試只能呼叫規則執行 action 並斷言該次呼叫自身的回應
/// （或固定不變的資料內容），不得依賴跨測試的執行順序。
/// </summary>
public sealed class DemoProjectFixture : IAsyncLifetime
{
    internal HandlerTestHost Host { get; private set; } = null!;

    internal string ProjectId { get; private set; } = string.Empty;

    internal JsonElement Demo { get; private set; }

    public async ValueTask InitializeAsync()
    {
        Host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(Host);
        ProjectId = context.ProjectId;
        Demo = context.Demo;
    }

    public ValueTask DisposeAsync()
    {
        Host.Dispose();
        return ValueTask.CompletedTask;
    }
}
