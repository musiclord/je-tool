using System.Globalization;
using System.Text;
using System.Text.Json;
using JET.Application;
using JET.Domain;
using JET.Infrastructure;
using JET.Tests.Infrastructure;
using Microsoft.Data.Sqlite;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// SQLite 先把資料寫進記錄檔再併回資料庫檔。如果不併回，一百萬筆的匯入後記錄檔會一直有幾百 MB，
/// JET 開著時只複製資料庫檔也會拿到不完整的副本。所以每項改資料的作業結束後併回並清空記錄檔，
/// 離開案件、開啟案件失敗與結束 JET 時關閉這個案件的連線（見 IProjectDatabaseCheckpoint）。
/// </summary>
/// <remarks>
/// SQLite 的測試會另外開一條不進連線池的連線，測試期間一直開著。其他測試清空全部連線池時，最後一條連線關閉也會併回並刪掉記錄檔。
/// 有這條連線開著，記錄檔被清空就只可能是作業結束後的併回造成的。這條連線沒有開交易，所以不會擋住併回。
/// </remarks>
public sealed class ProjectDatabaseCheckpointTests
{
    private const int GlRows = 5_000;

    // 列數比第一次送出匯入進度時的兩萬列多，所以取消時交易一定還在寫入。
    private const int CancelledGlRows = 30_000;

    [Theory]
    [InlineData(ProjectDocument.DefaultDatabaseProvider)]
    public async Task AfterEachWrite_TheLogIsEmpty_AndTheDatabaseFileAloneHasTheData(string provider)
    {
        using var workspace = new TempProjectRoot();
        var projects = Path.Combine(workspace.Path, "projects");
        Directory.CreateDirectory(projects);
        var name = $"checkpoint-write-{provider}";
        var gl = WriteGl(workspace.Path, "gl.csv", GlRows);

        using var host = new HandlerTestHost(projectsRootPath: projects);
        await host.DispatchAsync("project.create", CreatePayload(name, provider));
        var databasePath = DatabasePath(projects, name, provider);
        using var guard = OpenGuard(databasePath, provider);

        await ImportAsync(host, gl);
        Assert.Equal(0, LogLength(databasePath, provider));
        Assert.Equal(GlRows, await CountInCopyAsync(databasePath, workspace.Path, "after-import", name, provider, "pbc_gl"));

        await CommitGlAsync(host);
        Assert.Equal(0, LogLength(databasePath, provider));
        Assert.Equal(GlRows, await CountInCopyAsync(databasePath, workspace.Path, "after-mapping", name, provider, "gl"));
    }

    [Theory]
    [InlineData(ProjectDocument.DefaultDatabaseProvider)]
    public async Task AfterACancelledLargeImport_TheLogIsEmpty_AndTheEarlierDataStays(string provider)
    {
        using var workspace = new TempProjectRoot();
        var projects = Path.Combine(workspace.Path, "projects");
        Directory.CreateDirectory(projects);
        var name = $"checkpoint-cancel-{provider}";
        var small = WriteGl(workspace.Path, "small.csv", 3);
        var large = WriteGl(workspace.Path, "large.csv", CancelledGlRows);

        using var cancellation = new CancellationTokenSource();
        var canceller = new CancelAtFirstEvent("import.progress", cancellation);
        using var host = new HandlerTestHost(projectsRootPath: projects, eventPublisher: canceller);
        await host.DispatchAsync("project.create", CreatePayload(name, provider));
        var databasePath = DatabasePath(projects, name, provider);
        using var guard = OpenGuard(databasePath, provider);
        await ImportAsync(host, small);

        // 匯入大檔寫到兩萬列時取消：不清空記錄檔的話，沒提交的資料會一直留在記錄檔裡。
        canceller.Armed = true;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ImportAsync(host, large, cancellation.Token));
        Assert.True(canceller.Fired, "前置條件：取消應發生在匯入寫到一半時");

        Assert.Equal(0, LogLength(databasePath, provider));
        Assert.Equal(3, await CountInCopyAsync(databasePath, workspace.Path, "after-cancel", name, provider, "pbc_gl"));
    }

    [Theory]
    [InlineData(ProjectDocument.DefaultDatabaseProvider)]
    public async Task AfterLeavingTheCase_JetNoLongerHoldsTheDatabaseFile(string provider)
    {
        using var workspace = new TempProjectRoot();
        var projects = Path.Combine(workspace.Path, "projects");
        Directory.CreateDirectory(projects);
        var name = $"checkpoint-leave-{provider}";
        var gl = WriteGl(workspace.Path, "gl.csv", GlRows);

        using var host = new HandlerTestHost(projectsRootPath: projects);
        await host.DispatchAsync("project.create", CreatePayload(name, provider));
        await ImportAsync(host, gl);
        await CommitGlAsync(host);
        await host.DispatchAsync("project.releaseLock");

        // JET 還開著，只是回到案件清單：記錄檔與共用記憶體檔都已刪掉，資料庫檔沒有被任何程式開著。
        var databasePath = DatabasePath(projects, name, provider);
        AssertNoSideFiles(databasePath, provider);
        Assert.True(CanOpenExclusively(databasePath), "離開案件後 JET 不應再開著案件資料庫");

        // 再開同一個案件照常可以讀寫。
        await host.DispatchAsync("project.load", JsonSerializer.Serialize(new { projectId = name }));
        await CommitGlAsync(host);
        Assert.Equal(GlRows, await CountInCopyAsync(databasePath, workspace.Path, "after-reload", name, provider, "gl"));
    }

    [Theory]
    [InlineData(ProjectDocument.DefaultDatabaseProvider)]
    public async Task OpeningAnotherCase_ClosesThePreviousCaseDatabase(string provider)
    {
        using var workspace = new TempProjectRoot();
        var projects = Path.Combine(workspace.Path, "projects");
        Directory.CreateDirectory(projects);
        var first = $"checkpoint-switch-load-first-{provider}";
        var second = $"checkpoint-switch-load-second-{provider}";
        var gl = WriteGl(workspace.Path, "gl.csv", GlRows);

        using var host = new HandlerTestHost(projectsRootPath: projects);
        await host.DispatchAsync("project.create", CreatePayload(second, provider));
        await host.DispatchAsync("project.releaseLock");
        await host.DispatchAsync("project.create", CreatePayload(first, provider));
        await ImportAsync(host, gl);
        await CommitGlAsync(host);

        // 沒有先離開案件就開另一個案件：前一個案件的連線要關閉，記錄檔併回資料庫檔。
        await host.DispatchAsync("project.load", JsonSerializer.Serialize(new { projectId = second }));

        var databasePath = DatabasePath(projects, first, provider);
        try
        {
            AssertNoSideFiles(databasePath, provider);
            Assert.True(CanOpenExclusively(databasePath), "換案件後 JET 不應再開著前一個案件的資料庫");
            Assert.Equal(GlRows, await ScalarDirectAsync(databasePath, provider, "SELECT COUNT(*) FROM gl;"));
        }
        finally
        {
            // 斷言不成立時，前一個案件的連線還留在連線池，暫存資料夾會刪不掉，刪除失敗的錯誤會蓋掉斷言本身的失敗。
            // 所以先清掉這裡的連線池。
            SqliteTestPool.ClearAllUnder(projects);
        }
    }

    [Theory]
    [InlineData(ProjectDocument.DefaultDatabaseProvider)]
    public async Task CreatingAnotherCase_ClosesThePreviousCaseDatabase(string provider)
    {
        using var workspace = new TempProjectRoot();
        var projects = Path.Combine(workspace.Path, "projects");
        Directory.CreateDirectory(projects);
        var first = $"checkpoint-switch-create-first-{provider}";
        var second = $"checkpoint-switch-create-second-{provider}";
        var gl = WriteGl(workspace.Path, "gl.csv", GlRows);

        using var host = new HandlerTestHost(projectsRootPath: projects);
        await host.DispatchAsync("project.create", CreatePayload(first, provider));
        await ImportAsync(host, gl);
        await CommitGlAsync(host);

        // 沒有先離開案件就建立另一個案件：前一個案件的連線要關閉，記錄檔併回資料庫檔。
        await host.DispatchAsync("project.create", CreatePayload(second, provider));

        var databasePath = DatabasePath(projects, first, provider);
        try
        {
            AssertNoSideFiles(databasePath, provider);
            Assert.True(CanOpenExclusively(databasePath), "建立另一個案件後 JET 不應再開著前一個案件的資料庫");
            Assert.Equal(GlRows, await ScalarDirectAsync(databasePath, provider, "SELECT COUNT(*) FROM gl;"));
        }
        finally
        {
            // 斷言不成立時，前一個案件的連線還留在連線池，暫存資料夾會刪不掉，刪除失敗的錯誤會蓋掉斷言本身的失敗。
            // 所以先清掉這裡的連線池。
            SqliteTestPool.ClearAllUnder(projects);
        }
    }

    [Theory]
    [InlineData(ProjectDocument.DefaultDatabaseProvider)]
    public async Task AFailedLoad_LeavesTheDatabaseFileClosed(string provider)
    {
        using var workspace = new TempProjectRoot();
        var projects = Path.Combine(workspace.Path, "projects");
        Directory.CreateDirectory(projects);
        var name = $"checkpoint-failed-load-{provider}";
        using (var creator = new HandlerTestHost(projectsRootPath: projects))
        {
            await creator.DispatchAsync("project.create", CreatePayload(name, provider));
            await creator.DispatchAsync("project.releaseLock");
        }

        // 刪掉一張不能補上的資料表：開啟案件會在讀過資料庫之後被拒絕。
        var databasePath = DatabasePath(projects, name, provider);
        await ExecuteDirectAsync(databasePath, provider, "DROP TABLE calendar_day;");

        using var host = new HandlerTestHost(projectsRootPath: projects);
        var rejected = await Assert.ThrowsAsync<JetActionException>(
            () => host.DispatchAsync("project.load", JsonSerializer.Serialize(new { projectId = name })));
        Assert.Equal(JetErrorCodes.InvalidProjectSchema, rejected.Code);

        // 沒有進入這個案件，開啟案件途中開過的連線也要關掉，使用者才能在 JET 開著時搬移或刪除這個資料夾。
        AssertNoSideFiles(databasePath, provider);
        Assert.True(CanOpenExclusively(databasePath), "開啟案件被拒後 JET 不應再開著案件資料庫");
    }

    [Fact]
    public async Task DeleteThenRecreateSameName_NewCaseStartsEmpty()
    {
        // 同名重建後不能沿用舊案件的資料庫。
        const string provider = ProjectDocument.DefaultDatabaseProvider;
        using var workspace = new TempProjectRoot();
        var projects = Path.Combine(workspace.Path, "projects");
        Directory.CreateDirectory(projects);
        const string name = "同名重建";
        var gl = WriteGl(workspace.Path, "gl.csv", GlRows);

        using var host = new HandlerTestHost(projectsRootPath: projects);
        await host.DispatchAsync("project.create", CreatePayload(name, provider));
        await ImportAsync(host, gl);
        var databasePath = DatabasePath(projects, name, provider);
        Assert.Equal(GlRows, await CountInCopyAsync(databasePath, workspace.Path, "before-delete", name, provider, "pbc_gl"));

        await host.DispatchAsync("project.delete", JsonSerializer.Serialize(new { projectId = name }));
        Assert.False(File.Exists(databasePath));

        // 同名重建後若沿用舊的資料庫，會讀到上一個案件匯入的 GL。離開案件後再直接讀資料庫檔，建立案件寫入的內容已經併回。
        await host.DispatchAsync("project.create", CreatePayload(name, provider));
        await host.DispatchAsync("project.releaseLock");
        Assert.Equal(0, await ScalarDirectAsync(databasePath, provider, "SELECT COUNT(*) FROM pbc_gl;"));
        Assert.Equal(0, await ScalarDirectAsync(databasePath, provider, "SELECT COUNT(*) FROM import_batch;"));
    }

    [Theory]
    [InlineData(ProjectDocument.DefaultDatabaseProvider)]
    public async Task EndingJetWithoutLeavingTheCase_ClosesTheDatabaseFile(string provider)
    {
        using var workspace = new TempProjectRoot();
        var projects = Path.Combine(workspace.Path, "projects");
        Directory.CreateDirectory(projects);
        var name = $"checkpoint-exit-{provider}";
        var gl = WriteGl(workspace.Path, "gl.csv", GlRows);

        // 畫面已經無法使用時，主機會不經過離開案件就直接關閉視窗，所以 runtime 釋放時要關閉目前案件的資料庫。
        using (var host = new HandlerTestHost(projectsRootPath: projects))
        {
            await host.DispatchAsync("project.create", CreatePayload(name, provider));
            await ImportAsync(host, gl);
        }

        var databasePath = DatabasePath(projects, name, provider);
        AssertNoSideFiles(databasePath, provider);
        Assert.True(CanOpenExclusively(databasePath), "結束 JET 後不應再開著案件資料庫");
        Assert.Equal(GlRows, await CountInCopyAsync(databasePath, workspace.Path, "after-exit", name, provider, "pbc_gl"));
    }

    [Theory]
    [InlineData(ProjectDocument.DefaultDatabaseProvider)]
    public async Task RecalculatingFilterHitsInAQuery_AlsoEmptiesTheLog(string provider)
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host, databaseProvider: provider);
        var databasePath = DatabasePath(host.ProjectsRoot, context.ProjectId, provider);
        using var guard = OpenGuard(databasePath, provider);
        await host.DispatchAsync("filter.commit", ScenarioPayload());

        // 用開啟案件時規則升版的整批取代，把結果標成過期。這次寫入不經過 dispatcher，所以記錄檔裡會留著沒併回的資料。
        await SavedScenarioReplay.ReplaceLikeRuleUpgradeAsync(host, context.ProjectId, provider);
        if (provider == ProjectDocument.DefaultDatabaseProvider)
        {
            Assert.True(LogLength(databasePath, provider) > 0, "前置條件：記錄檔裡應有還沒併回的資料");
        }

        // 查詢會先補算過期的命中結果再回傳。補算是在查詢裡寫入資料，所以查詢結束時同樣要併回。
        var scenarios = await host.DispatchAsync(
            "query.highRiskSummaryScenarios", JsonSerializer.Serialize(new { scenarioPosition = (int?)null, pageSize = 20, search = (string?)null }));
        Assert.True(Assert.Single(scenarios.GetProperty("scenarios").EnumerateArray()).GetProperty("rowHitCount").GetInt64() > 0);
        Assert.Equal(0, await ScalarDirectAsync(databasePath, provider, "SELECT filter_stale FROM result_stale_state WHERE singleton = 1;"));
        Assert.Equal(0, LogLength(databasePath, provider));
    }

    [Fact]
    public async Task CheckpointAndClose_DoNotCreateAMissingDatabase()
    {
        using var workspace = new TempProjectRoot();
        var database = new SqliteProjectDatabase(new JetProjectFolder(workspace.Path));

        await database.CheckpointAsync("missing-case", CancellationToken.None);
        await database.CloseAsync("missing-case", CancellationToken.None);

        Assert.False(Directory.Exists(Path.Combine(workspace.Path, "missing-case")), "收尾不應替不存在的案件建資料夾或資料庫");
    }

    /// <summary>開始等待後，第一次收到指定的進度事件時就要求取消，這時交易還在寫入。</summary>
    private sealed class CancelAtFirstEvent(string eventName, CancellationTokenSource cancellation) : IJetEventPublisher
    {
        public volatile bool Armed;
        public volatile bool Fired;

        public void Publish(string name, object payload)
        {
            if (Armed && !Fired && name == eventName)
            {
                Fired = true;
                cancellation.Cancel();
            }
        }
    }

    private static string CreatePayload(string name, string provider) =>
        JsonSerializer.Serialize(new { projectName = name, periodStart = "2025-01-01", periodEnd = "2025-12-31", databaseProvider = provider });

    private static Task<JsonElement> ImportAsync(HandlerTestHost host, string path, CancellationToken cancellationToken = default) =>
        host.DispatchAsync("import.gl.fromFile", JsonSerializer.Serialize(new
        {
            mode = "replace",
            sources = new[] { new { filePath = path, fileName = Path.GetFileName(path), encoding = "utf-8", delimiter = "," } },
        }), cancellationToken);

    private static Task<JsonElement> CommitGlAsync(HandlerTestHost host) =>
        host.DispatchAsync("mapping.commit.gl", JsonSerializer.Serialize(new
        {
            mapping = new Dictionary<string, string>
            {
                ["voucherNumber"] = "Document", ["glDate"] = "Date", ["accountNumber"] = "Account", ["accountName"] = "Name",
                ["description"] = "Description", ["amount"] = "Amount",
            },
            amountMode = "signed",
            rdeFields = Array.Empty<object>(),
        }));

    private static string ScenarioPayload() => JsonSerializer.Serialize(new
    {
        scenarios = new[] { new
        {
            name = "併回記錄檔", rationale = "合成資料的補算測試",
            groups = new[] { new { conditions = new[] { new { type = "fieldValue", field = "amount", @operator = "greaterThanOrEqual", value = "1", amountBasis = "absolute" } } } }
        } }
    });

    /// <summary>合成的 GL：每張傳票一借一貸。</summary>
    private static string WriteGl(string directory, string fileName, int rows)
    {
        var text = new StringBuilder("Document,Date,Account,Name,Description,Amount\n");
        for (var index = 0; index < rows; index++)
        {
            var debit = index % 2 == 0;
            text.Append(CultureInfo.InvariantCulture, $"V{index / 2:000000},2025-03-05,{(debit ? "1101" : "4101")},")
                .Append(debit ? "Synthetic cash" : "Synthetic revenue")
                .Append(CultureInfo.InvariantCulture, $",Synthetic entry {index},{(debit ? "10.00" : "-10.00")}\n");
        }

        var path = Path.Combine(directory, fileName);
        File.WriteAllText(path, text.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    private static ILocalProjectDatabase Database(string projects, string provider)
    {
        var folder = new JetProjectFolder(projects);
        return new SqliteProjectDatabase(folder);
    }

    private static string DatabasePath(string projects, string name, string provider) =>
        Database(projects, provider).GetDatabasePath(name);

    /// <summary>SQLite 的記錄檔是 jet.db-wal，檔案不存在時大小算 0。</summary>
    private static long LogLength(string databasePath, string provider)
    {
        var path = databasePath + "-wal";
        return File.Exists(path) ? new FileInfo(path).Length : 0;
    }

    private static void AssertNoSideFiles(string databasePath, string provider)
    {
        var suffixes = new[] { "-wal", "-shm" };
        foreach (var suffix in suffixes)
        {
            Assert.False(File.Exists(databasePath + suffix), $"關閉後不應留下 {Path.GetFileName(databasePath + suffix)}");
        }
    }

    /// <summary>SQLite 測試期間維持開啟的連線，用途見類別說明。</summary>
    private static SqliteConnection? OpenGuard(string databasePath, string provider)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
        }.ToString());
        connection.Open();
        return connection;
    }

    /// <summary>
    /// 只複製資料庫檔、不帶記錄檔，再計算副本裡的列數。JET 還開著案件時複製資料夾，拿到的副本要和 JET 看到的內容相同。
    /// </summary>
    private static async Task<long> CountInCopyAsync(
        string databasePath, string workspace, string copyName, string name, string provider, string table)
    {
        var copyRoot = Path.Combine(workspace, copyName);
        var copyPath = Database(copyRoot, provider).GetDatabasePath(name);
        Directory.CreateDirectory(Path.GetDirectoryName(copyPath)!);
        await using (var source = new FileStream(databasePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        await using (var target = new FileStream(copyPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await source.CopyToAsync(target);
        }

        // 表名只會是上面呼叫時寫死的幾個值，沒有外部輸入，所以可以直接組進 SQL。
        return await ScalarDirectAsync(copyPath, provider, $"SELECT COUNT(*) FROM {table};");
    }

    /// <summary>
    /// 檔案能不能用獨占方式開啟：JET 或其他程式還開著這個檔時開不了。
    /// </summary>
    private static bool CanOpenExclusively(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>不經過 JET 的連線池直接讀一個值，讀完就關閉連線，避免留下開著的檔案。</summary>
    private static async Task<long> ScalarDirectAsync(string databasePath, string provider, string sql)
    {
        await using var connection = DirectConnection(databasePath, provider);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    private static async Task ExecuteDirectAsync(string databasePath, string provider, string sql)
    {
        await using var connection = DirectConnection(databasePath, provider);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static System.Data.Common.DbConnection DirectConnection(string databasePath, string provider) =>
        new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false,
            }.ToString());
}
