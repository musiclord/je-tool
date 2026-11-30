using JET.AuditCore;
using JET.Domain;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Infrastructure;

public sealed class JsonFileProjectStoreTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopiedOrRenamedFolder_IsUnreadable_AndDeletingItDoesNotDeleteTheOriginal(bool renameCopy)
    {
        using var host = new JET.Tests.Application.HandlerTestHost();
        const string original = "synthetic-original";
        var copied = renameCopy ? "synthetic-renamed" : "synthetic-copy";
        await host.DispatchAsync("project.create", "{\"projectName\":\"synthetic-original\",\"periodStart\":\"2025-01-01\",\"periodEnd\":\"2025-12-31\"}");
        await host.DispatchAsync("project.releaseLock");
        var source = Path.Combine(host.ProjectsRoot, original);
        var temporaryCopy = Path.Combine(host.ProjectsRoot, "synthetic-copy");
        Directory.CreateDirectory(temporaryCopy);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(temporaryCopy, Path.GetFileName(file)));
        }
        if (renameCopy) Directory.Move(temporaryCopy, Path.Combine(host.ProjectsRoot, copied));

        var listed = await host.DispatchAsync("project.listLocal");
        var row = Assert.Single(listed.GetProperty("projects").EnumerateArray(), item => item.GetProperty("projectId").GetString() == copied);
        Assert.Equal(JetErrorCodes.FileReadError, row.GetProperty("loadError").GetProperty("code").GetString());
        var loadError = await Assert.ThrowsAsync<JetActionException>(() => host.DispatchAsync("project.load", System.Text.Json.JsonSerializer.Serialize(new { projectId = copied })));
        Assert.Equal(JetErrorCodes.FileReadError, loadError.Code);
        var deleted = await host.DispatchAsync("project.delete", System.Text.Json.JsonSerializer.Serialize(new { projectId = copied }));
        Assert.True(deleted.GetProperty("ok").GetBoolean());
        Assert.False(Directory.Exists(Path.Combine(host.ProjectsRoot, copied)));
        Assert.True(Directory.Exists(source));
        var loaded = await host.DispatchAsync("project.load", System.Text.Json.JsonSerializer.Serialize(new { projectId = original }));
        Assert.Equal(original, loaded.GetProperty("project").GetProperty("projectId").GetString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task MoneyScaleMissingOrNotPositive_IsUnreadableWithoutChangingTheDocument(int? scale)
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var store = new JsonFileProjectStore(folder);
        var document = NewDocument();
        await store.CreateAsync(document, CancellationToken.None);
        var path = folder.GetProjectJsonPath(document.ProjectId);
        var json = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
        if (scale is null) json.Remove("moneyScale");
        else json["moneyScale"] = scale.Value;
        var damaged = json.ToJsonString();
        await ProjectJsonEdits.WriteAllTextAsync(path, damaged);

        var error = await Assert.ThrowsAsync<JetActionException>(() => store.FindAsync(document.ProjectId, CancellationToken.None));

        Assert.Equal(JetErrorCodes.FileReadError, error.Code);
        Assert.Contains("設定檔無法讀取", error.Message);
        Assert.Equal(damaged, await File.ReadAllTextAsync(path));
        var entry = Assert.Single(await store.ListEntriesAsync(CancellationToken.None));
        Assert.Null(entry.Document);
        Assert.Equal(document.ProjectId, entry.ProjectId);
    }

    private static ProjectDocument NewDocument(string? id = null, DateTimeOffset? createdUtc = null) => new(
        id ?? Guid.NewGuid().ToString("N"),
        "ENG-2024-001",
        "範例股份有限公司",
        "auditor01",
        "2024-01-01",
        "2024-12-31",
        "2024-12-31",
        ProjectDocument.DefaultMoneyScale,
        createdUtc ?? DateTimeOffset.UtcNow,
        CurrentStep: 1,
        ProjectDocument.CurrentSchemaVersion,
        // 目前版本建案時一定寫入 INF 抽樣種子與版本，缺這些欄位的文件會被當成設定檔損壞而拒絕。
        SampleSeed: 1_234_567,
        SampleSeedVersion: JetAuditProgram.CurrentInfSamplingAlgorithmVersion);

    // project.json 寫到磁碟後才換檔。斷電無法在自動測試裡重現，
    // 所以這裡核對寫出的內容和 File.WriteAllTextAsync 寫出的一模一樣（UTF-8 不加 BOM），建案與之後的儲存都一樣，也沒有留下暫存檔。
    [Fact]
    public async Task ProjectJson_WrittenToDiskBeforePublishing_KeepsTheSameBytes()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var store = new JsonFileProjectStore(folder);
        var document = NewDocument();
        var encoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var path = folder.GetProjectJsonPath(document.ProjectId);

        await store.CreateAsync(document, CancellationToken.None);
        Assert.Equal(
            encoding.GetBytes(System.Text.Json.JsonSerializer.Serialize(document, JetJsonStorage.IndentedOptions)),
            await File.ReadAllBytesAsync(path));

        var saved = document with { ProjectCode = "SYNTHETIC-SAVED" };
        await store.SaveAsync(saved, CancellationToken.None);
        Assert.Equal(
            encoding.GetBytes(System.Text.Json.JsonSerializer.Serialize(saved, JetJsonStorage.IndentedOptions)),
            await File.ReadAllBytesAsync(path));
        Assert.Empty(Directory.EnumerateFiles(folder.GetProjectDirectory(document.ProjectId), ".project-json-*.tmp"));
    }

    [Fact]
    public async Task CreateListFindRoundTrip()
    {
        using var root = new TempProjectRoot();
        var store = new JsonFileProjectStore(new JetProjectFolder(root.Path));

        var older = NewDocument(createdUtc: DateTimeOffset.UtcNow.AddHours(-1));
        var newer = NewDocument(createdUtc: DateTimeOffset.UtcNow);

        await store.CreateAsync(older, CancellationToken.None);
        await store.CreateAsync(newer, CancellationToken.None);

        var listed = await store.ListAsync(CancellationToken.None);
        Assert.Equal(2, listed.Count);
        Assert.Equal(newer.ProjectId, listed[0].ProjectId); // createdUtc desc

        var found = await store.FindAsync(older.ProjectId, CancellationToken.None);
        Assert.NotNull(found);
        Assert.Equal(older.ProjectCode, found.ProjectCode);
        Assert.Equal(older.ClientName, found.ClientName);
        Assert.Equal(older.MoneyScale, found.MoneyScale);
        Assert.Equal(older.PeriodStart, found.PeriodStart);
        Assert.Equal(older.LastAccountingPeriodDate, found.LastAccountingPeriodDate);
    }

    [Fact]
    public async Task CreateAsync_WhenCanceledDuringStaging_LeavesNoPublishedFolderOrStagingResidue()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var store = new JsonFileProjectStore(folder);
        var document = NewDocument();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => store.CreateAsync(document, cancellation.Token));

        Assert.False(Directory.Exists(folder.GetProjectDirectory(document.ProjectId)));
        Assert.Empty(Directory.EnumerateDirectories(
            root.Path,
            ".project-create-*.tmp",
            SearchOption.TopDirectoryOnly));
    }

    [Fact]
    public async Task CreateAsync_ConcurrentSameId_PublishesOneCompleteDirectoryWithoutStagingResidue()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var store = new JsonFileProjectStore(folder);
        var projectId = Guid.NewGuid().ToString("N");
        var first = NewDocument(projectId) with { ProjectCode = "SYNTHETIC-FIRST" };
        var second = NewDocument(projectId) with { ProjectCode = "SYNTHETIC-SECOND" };

        var errors = await Task.WhenAll(
            Record.ExceptionAsync(() => store.CreateAsync(first, CancellationToken.None)).AsTask(),
            Record.ExceptionAsync(() => store.CreateAsync(second, CancellationToken.None)).AsTask());

        Assert.Equal(1, errors.Count(error => error is null));
        var collision = Assert.Single(errors.OfType<ProjectStoreCollisionException>());
        Assert.Equal(projectId, collision.ProjectId);
        var published = await store.FindAsync(projectId, CancellationToken.None);
        Assert.NotNull(published);
        Assert.Contains(
            published.ProjectCode,
            new[] { "SYNTHETIC-FIRST", "SYNTHETIC-SECOND" });
        // 建案中的標記和 project.json 一起發布，資料庫建好、建案完成後才刪，所以剛發布的資料夾裡有這兩個檔。
        var publishedFiles = Directory.GetFiles(folder.GetProjectDirectory(projectId))
            .Select(path => Path.GetFileName(path))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            new[] { JetProjectFolder.CreationMarkerFileName, JetProjectFolder.ProjectJsonFileName }.Order(StringComparer.Ordinal),
            publishedFiles);
        Assert.Empty(Directory.EnumerateDirectories(
            root.Path,
            ".project-create-*.tmp",
            SearchOption.TopDirectoryOnly));
    }

    [Fact]
    public async Task CalendarImportedMarker_RoundTripsThroughProjectDocument()
    {
        using var root = new TempProjectRoot();
        var store = new JsonFileProjectStore(new JetProjectFolder(root.Path));
        var document = NewDocument() with { CalendarImported = true };

        await store.CreateAsync(document, CancellationToken.None);

        var found = await store.FindAsync(document.ProjectId, CancellationToken.None);
        Assert.NotNull(found);
        Assert.True(found.CalendarImported);
    }

    [Fact]
    public async Task CorruptJson_SkippedByList_FindReportsFileReadError()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var store = new JsonFileProjectStore(folder);

        var good = NewDocument();
        await store.CreateAsync(good, CancellationToken.None);

        var corruptId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.GetProjectDirectory(corruptId));
        await File.WriteAllTextAsync(folder.GetProjectJsonPath(corruptId), "{ not valid json");

        var listed = await store.ListAsync(CancellationToken.None);
        Assert.Single(listed);
        Assert.Equal(good.ProjectId, listed[0].ProjectId);

        var exception = await Assert.ThrowsAsync<JetActionException>(
            () => store.FindAsync(corruptId, CancellationToken.None));
        Assert.Equal(JetErrorCodes.FileReadError, exception.Code);
    }

    [Theory]
    [InlineData("\"broken\"")]
    [InlineData("999999999999999999999999999999")]
    public async Task CorruptSampleSeedFormatOrLength_FindReportsExplicitSeedError(string corruptJsonValue)
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var store = new JsonFileProjectStore(folder);
        var document = NewDocument() with { SampleSeed = 7, SampleSeedVersion = 2 };
        await store.CreateAsync(document, CancellationToken.None);
        var path = folder.GetProjectJsonPath(document.ProjectId);
        var json = await File.ReadAllTextAsync(path);
        await ProjectJsonEdits.WriteAllTextAsync(
            path,
            json.Replace("\"sampleSeed\": 7", $"\"sampleSeed\": {corruptJsonValue}"));

        var exception = await Assert.ThrowsAsync<JetActionException>(() =>
            store.FindAsync(document.ProjectId, CancellationToken.None));

        Assert.Equal(JetErrorCodes.FileReadError, exception.Code);
        // 訊息裡不能出現鍵名與種子值。
        Assert.Equal(
            $"案件「{document.ProjectId}」設定檔中的抽樣設定已損壞。為避免改變抽樣結果，JET 不會重新產生，請從備份還原案件資料夾。",
            exception.Message);
    }

    // 抽樣種子的值壞到不合 JSON 語法時，同樣回報抽樣設定已損壞。先看設定檔版本的那道檢查也不會改變這個訊息。
    [Fact]
    public async Task SampleSeedWithBrokenJsonSyntax_FindReportsExplicitSeedError()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var store = new JsonFileProjectStore(folder);
        var document = NewDocument() with { SampleSeed = 7, SampleSeedVersion = 2 };
        await store.CreateAsync(document, CancellationToken.None);
        var path = folder.GetProjectJsonPath(document.ProjectId);
        var json = await File.ReadAllTextAsync(path);
        await ProjectJsonEdits.WriteAllTextAsync(path, json.Replace("\"sampleSeed\": 7", "\"sampleSeed\": 7x"));

        var exception = await Assert.ThrowsAsync<JetActionException>(() =>
            store.FindAsync(document.ProjectId, CancellationToken.None));

        Assert.Equal(JetErrorCodes.FileReadError, exception.Code);
        Assert.Equal(
            $"案件「{document.ProjectId}」設定檔中的抽樣設定已損壞。為避免改變抽樣結果，JET 不會重新產生，請從備份還原案件資料夾。",
            exception.Message);
    }

    // 是不是較早版本的 JET 建立的案件，只看 project.json 的設定檔版本判斷，不從 databaseProvider 沒有出現、
    // sampleSeedVersion 缺漏或小於 2 來推斷。這則用設定檔版本是第 1 版的案件，那三種欄位情況由下一則測試當成設定檔損壞。
    [Theory]
    [InlineData("schemaVersion", 1)]
    public async Task LegacyProjectJson_FindRejectsAsOldProject_ListSkipsIt(
        string propertyName,
        int? legacyValue)
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var store = new JsonFileProjectStore(folder);
        var good = NewDocument();
        var legacy = NewDocument();
        await store.CreateAsync(good, CancellationToken.None);
        await store.CreateAsync(legacy, CancellationToken.None);
        var path = folder.GetProjectJsonPath(legacy.ProjectId);
        var node = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
        Assert.True(node.ContainsKey(propertyName));
        if (legacyValue is null)
        {
            // 較早版本的 JET 建立的 project.json 沒有這個欄位。
            node.Remove(propertyName);
        }
        else
        {
            node[propertyName] = legacyValue.Value;
        }
        await ProjectJsonEdits.WriteAllTextAsync(path, node.ToJsonString());

        var exception = await Assert.ThrowsAsync<JetActionException>(() =>
            store.FindAsync(legacy.ProjectId, CancellationToken.None));
        Assert.Equal(JetErrorCodes.InvalidProjectSchema, exception.Code);
        // 訊息裡不寫檔名，也不寫缺了哪個設定，但要寫明刪除後重建。
        Assert.Equal(
            $"案件「{legacy.ProjectId}」是較早版本的 JET 建立的，目前版本無法開啟。請在案件清單刪除這個案件，再用目前版本重新建立並匯入資料。",
            exception.Message);
        Assert.DoesNotContain(propertyName, exception.Message, StringComparison.Ordinal);
        Assert.Contains("請在案件清單刪除這個案件", exception.Message, StringComparison.Ordinal);

        var listed = await store.ListAsync(CancellationToken.None);
        Assert.Equal(good.ProjectId, Assert.Single(listed).ProjectId);
    }

    /// <summary>首次發布的 JET 寫的設定檔，案件名稱是 first-release。</summary>
    private const string FirstReleasedProjectJson = """
        {
          "projectId": "first-release",
          "projectCode": "SYNTHETIC",
          "clientName": "合成工業股份有限公司",
          "operatorId": "auditor",
          "periodStart": "2025-01-01",
          "periodEnd": "2025-12-31",
          "lastAccountingPeriodDate": "2026-01-12",
          "moneyScale": 10000,
          "roundingMode": "AwayFromZero",
          "createdUtc": "2026-11-20T06:38:52.1783553+00:00",
          "currentStep": 4,
          "schemaVersion": 2,
          "databaseProvider": "sqlite",
          "rocDateEnabled": true,
          "lastOpenedUtc": "2026-11-20T06:39:16.0549379+00:00",
          "nonWorkingDays": [0, 6],
          "sampleSeed": 1940292176,
          "sampleSeedVersion": 2,
          "calendarImported": true
        }
        """;

    // 首次發布的設定檔是第 2 版。之後的版本即使改了設定檔的格式，也要讀得出這一版寫的設定檔，使用者才不必刪除案件。
    [Fact]
    public async Task FirstReleasedProjectJson_CanStillBeRead()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var store = new JsonFileProjectStore(folder);
        const string projectId = "first-release";
        Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
        await ProjectJsonEdits.WriteAllTextAsync(folder.GetProjectJsonPath(projectId), FirstReleasedProjectJson);

        var found = await store.FindAsync(projectId, CancellationToken.None);

        Assert.NotNull(found);
        Assert.Equal("SYNTHETIC", found.ProjectCode);
        Assert.Equal("合成工業股份有限公司", found.ClientName);
        Assert.Equal("2025-01-01", found.PeriodStart);
        Assert.Equal("2025-12-31", found.PeriodEnd);
        Assert.Equal(10_000, found.MoneyScale);
        Assert.True(found.RocDateEnabled);
        Assert.Equal([0, 6], found.NonWorkingDays);
        Assert.Equal("2026-01-12", found.LastAccountingPeriodDate);
        Assert.Equal(4, found.CurrentStep);
        Assert.Equal(1940292176L, found.SampleSeed);
        Assert.Equal(2, found.SampleSeedVersion);
        Assert.True(found.CalendarImported);
    }

    // 首次發布的設定檔另外有進位方式 roundingMode。金額的進位方式是固定的，不屬於案件設定，所以再存檔時不寫這一欄。
    // 設定檔版本仍是第 2 版，其他設定照舊讀得出來。
    [Fact]
    public async Task FirstReleasedProjectJson_SavedAgain_DropsRoundingMode()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var store = new JsonFileProjectStore(folder);
        const string projectId = "first-release";
        Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
        var path = folder.GetProjectJsonPath(projectId);
        await ProjectJsonEdits.WriteAllTextAsync(path, FirstReleasedProjectJson);
        var found = await store.FindAsync(projectId, CancellationToken.None);
        Assert.NotNull(found);

        await store.SaveAsync(found, CancellationToken.None);

        using (var saved = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(path)))
        {
            Assert.False(saved.RootElement.TryGetProperty("roundingMode", out _));
            Assert.Equal(2, saved.RootElement.GetProperty("schemaVersion").GetInt32());
        }

        var reread = await store.FindAsync(projectId, CancellationToken.None);
        Assert.NotNull(reread);
        Assert.Equal(10_000, reread.MoneyScale);
        Assert.Equal(1940292176L, reread.SampleSeed);
    }

    // 設定檔沒有 roundingMode 時照常讀出案件。現行版本存的設定檔本來就沒有這一欄，所以設定檔版本維持第 2 版，沒有提高的必要。
    [Fact]
    public async Task ProjectJsonWithoutRoundingMode_CanBeRead()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var store = new JsonFileProjectStore(folder);
        var document = NewDocument();
        await store.CreateAsync(document, CancellationToken.None);
        var path = folder.GetProjectJsonPath(document.ProjectId);
        var node = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
        node.Remove("roundingMode");
        await ProjectJsonEdits.WriteAllTextAsync(path, node.ToJsonString());

        var found = await store.FindAsync(document.ProjectId, CancellationToken.None);

        Assert.NotNull(found);
        Assert.Equal("2024-01-01", found.PeriodStart);
        Assert.Equal("2024-12-31", found.PeriodEnd);
        Assert.Equal(10_000, found.MoneyScale);
        Assert.Equal(1_234_567L, found.SampleSeed);
    }

    // 設定檔版本比現行版本新，代表案件被較新版本的 JET 寫過。訊息要請使用者改用較新版本，而不是叫他刪除案件。
    [Fact]
    public async Task NewerProjectJson_IsRejectedWithTheNewerVersionMessage()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var store = new JsonFileProjectStore(folder);
        var newer = NewDocument();
        await store.CreateAsync(newer, CancellationToken.None);
        var path = folder.GetProjectJsonPath(newer.ProjectId);
        var node = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
        node["schemaVersion"] = ProjectDocument.CurrentSchemaVersion + 1;
        await ProjectJsonEdits.WriteAllTextAsync(path, node.ToJsonString());
        var expected =
            $"案件「{newer.ProjectId}」是較新版本的 JET 建立或開啟過的，目前版本無法開啟。請改用較新版本的 JET 開啟這個案件。";

        var exception = await Assert.ThrowsAsync<JetActionException>(() =>
            store.FindAsync(newer.ProjectId, CancellationToken.None));

        Assert.Equal(JetErrorCodes.InvalidProjectSchema, exception.Code);
        Assert.Equal(expected, exception.Message);
        Assert.DoesNotContain("刪除", exception.Message, StringComparison.Ordinal);
    }

    // 較新版本的 JET 可能改了欄位的格式。先看設定檔版本再讀其他欄位，訊息才會請使用者改用較新版本，而不是說設定檔損壞。
    [Fact]
    public async Task NewerProjectJson_WithAChangedFieldFormat_IsStillRejectedWithTheNewerVersionMessage()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var store = new JsonFileProjectStore(folder);
        var newer = NewDocument();
        await store.CreateAsync(newer, CancellationToken.None);
        var path = folder.GetProjectJsonPath(newer.ProjectId);
        var node = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
        node["schemaVersion"] = ProjectDocument.CurrentSchemaVersion + 1;
        node["nonWorkingDays"] = "saturday-and-sunday";
        node["moneyScale"] = "ten-thousand";
        await ProjectJsonEdits.WriteAllTextAsync(path, node.ToJsonString());

        var exception = await Assert.ThrowsAsync<JetActionException>(() =>
            store.FindAsync(newer.ProjectId, CancellationToken.None));

        Assert.Equal(JetErrorCodes.InvalidProjectSchema, exception.Code);
        Assert.Equal(
            $"案件「{newer.ProjectId}」是較新版本的 JET 建立或開啟過的，目前版本無法開啟。請改用較新版本的 JET 開啟這個案件。",
            exception.Message);
    }

    // 設定檔版本是現行版本，卻缺了必要欄位或抽樣版本不對時，代表設定檔損壞。訊息請使用者從備份還原，不把它當成較早版本的案件。
    [Theory]
    [InlineData("schemaVersion", null)]
    [InlineData("sampleSeedVersion", null)]
    [InlineData("sampleSeedVersion", 1)]
    [InlineData("databaseProvider", null)]
    public async Task CurrentProjectJson_WithMissingOrOldField_IsCorruptionNotOldProject(
        string propertyName,
        int? value)
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var store = new JsonFileProjectStore(folder);
        var document = NewDocument();
        await store.CreateAsync(document, CancellationToken.None);
        var path = folder.GetProjectJsonPath(document.ProjectId);
        var node = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
        Assert.True(node.ContainsKey(propertyName));
        if (value is null)
        {
            node.Remove(propertyName);
        }
        else
        {
            node[propertyName] = value.Value;
        }
        await ProjectJsonEdits.WriteAllTextAsync(path, node.ToJsonString());

        var exception = await Assert.ThrowsAsync<JetActionException>(() =>
            store.FindAsync(document.ProjectId, CancellationToken.None));
        Assert.Equal(JetErrorCodes.FileReadError, exception.Code);
        Assert.DoesNotContain("舊版", exception.Message, StringComparison.Ordinal);
        Assert.Contains("請從備份還原案件資料夾", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Save_OpenReaderKeepsOriginalSnapshot_AndPathContainsCompleteReplacement()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var store = new JsonFileProjectStore(folder);
        var original = NewDocument();
        await store.CreateAsync(original, CancellationToken.None);
        var path = folder.GetProjectJsonPath(original.ProjectId);

        await using var openReader = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(openReader, leaveOpen: true);

        var replacement = original with { ClientName = "原子取代後的公司" };
        await store.SaveAsync(replacement, CancellationToken.None);

        openReader.Position = 0;
        var readerSnapshot = await reader.ReadToEndAsync(CancellationToken.None);
        var currentPathContent = await File.ReadAllTextAsync(path, CancellationToken.None);
        Assert.Contains(original.ClientName, readerSnapshot, StringComparison.Ordinal);
        Assert.DoesNotContain(replacement.ClientName, readerSnapshot, StringComparison.Ordinal);
        Assert.Contains(replacement.ClientName, currentPathContent, StringComparison.Ordinal);
        Assert.DoesNotContain(original.ClientName, currentPathContent, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(folder.GetProjectDirectory(original.ProjectId), "*.tmp"));
    }

    /// <summary>
    /// 交錯操作的檢查。切換步驟時寫入 project.json（project.saveProgress），同時資料預覽在讀 project.json
    /// （query.dataPreview，可以併行的 action），這時讀取不能被誤報成「無法讀取或解析」。
    /// 寫入型 action 由 dispatcher 排隊依序執行，但唯讀查詢可以和它們同時執行，所以讀寫必須互不干擾。
    /// </summary>
    [Fact]
    public async Task FindDuringConcurrentSaves_AlwaysReturnsACompleteDocument()
    {
        using var root = new TempProjectRoot();
        var store = new JsonFileProjectStore(new JetProjectFolder(root.Path));
        var original = NewDocument();
        await store.CreateAsync(original, CancellationToken.None);
        var names = new[] { "交錯寫入甲公司", "交錯寫入乙公司" };
        using var stop = new CancellationTokenSource();

        var writer = Task.Run(async () =>
        {
            for (var i = 0; i < 400; i++)
            {
                await store.SaveAsync(original with { ClientName = names[i % 2], CurrentStep = i % 6 }, CancellationToken.None);
            }

            stop.Cancel();
        });
        var readers = Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            var reads = 0;
            while (!stop.IsCancellationRequested)
            {
                var found = await store.FindAsync(original.ProjectId, CancellationToken.None);
                Assert.NotNull(found);
                Assert.Contains(found.ClientName, names.Append(original.ClientName));
                reads++;
            }

            return reads;
        })).ToArray();

        await writer;
        var totalReads = (await Task.WhenAll(readers)).Sum();
        Assert.True(totalReads > 0);
    }

    /// <summary>
    /// 換檔不是一步完成的。<c>File.Replace</c> 進行中，正式檔名會有一小段時間不存在。
    /// 讀取如果在等寫入完成之前就判斷檔案在不在，會把存在的案件讀成找不到。
    /// 這裡拿著寫入用的同一把鎖把檔案暫時移開，就能穩定重現換到一半的狀態，用不著靠時機碰運氣。
    /// </summary>
    [Fact]
    public async Task Find_WhileASaveIsSwappingTheFile_WaitsAndReturnsTheDocument()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var store = new JsonFileProjectStore(folder);
        var original = NewDocument();
        await store.CreateAsync(original, CancellationToken.None);

        var found = await WhileSwappingAsync(
            folder,
            original.ProjectId,
            () => store.FindAsync(original.ProjectId, CancellationToken.None));

        Assert.NotNull(found);
        Assert.Equal(original.ClientName, found.ClientName);
    }

    /// <summary>
    /// 案件清單也一樣，正在儲存的案件不能因為換檔的一瞬間就從清單上消失。
    /// 名稱合法、卻沒有 project.json 的資料夾，仍然不列為案件。
    /// </summary>
    [Fact]
    public async Task List_WhileASaveIsSwappingTheFile_KeepsTheProjectListed()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var store = new JsonFileProjectStore(folder);
        var original = NewDocument();
        await store.CreateAsync(original, CancellationToken.None);
        Directory.CreateDirectory(folder.GetProjectDirectory(Guid.NewGuid().ToString("N")));

        var listed = await WhileSwappingAsync(
            folder,
            original.ProjectId,
            () => store.ListAsync(CancellationToken.None));

        Assert.Equal(original.ProjectId, Assert.Single(listed).ProjectId);
    }

    /// <summary>
    /// 拿著寫入用的同一把鎖把 project.json 暫時移開，並在這段期間開始 <paramref name="action"/>。
    /// 放回檔案、放開鎖之後，再等它完成。讀取如果不等鎖，會在檔案移開時就直接回傳。
    /// </summary>
    private static async Task<T> WhileSwappingAsync<T>(
        JetProjectFolder folder,
        string projectId,
        Func<Task<T>> action)
    {
        var path = folder.GetProjectJsonPath(projectId);
        var aside = path + ".swapping";
        var gate = JsonFileProjectStore.GateFor(path);
        await gate.WaitAsync(CancellationToken.None);
        Task<T> pending;
        try
        {
            File.Move(path, aside);
            pending = action();
            File.Move(aside, path);
        }
        finally
        {
            gate.Release();
        }

        return await pending;
    }

    /// <summary>
    /// 其他程式短暫開著 project.json 而且沒有允許刪除時，例如另一個 JET 視窗正在讀案件清單，換檔會遇到共用違規。
    /// 對方很快就會關檔，所以儲存應該在短暫重試後完成，不要直接告訴使用者檔案被鎖住。
    /// </summary>
    [Fact]
    public async Task Save_WhenAnotherReaderBrieflyHoldsTheFile_SucceedsAfterTheReaderCloses()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var store = new JsonFileProjectStore(folder);
        var original = NewDocument();
        await store.CreateAsync(original, CancellationToken.None);
        var path = folder.GetProjectJsonPath(original.ProjectId);

        var holder = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var release = Task.Run(async () =>
        {
            await Task.Delay(60);
            await holder.DisposeAsync();
        });
        var replacement = original with { ClientName = "對方關檔後寫入的公司" };

        await store.SaveAsync(replacement, CancellationToken.None);
        await release;

        var found = await store.FindAsync(original.ProjectId, CancellationToken.None);
        Assert.Equal(replacement.ClientName, found!.ClientName);
        Assert.Empty(Directory.GetFiles(folder.GetProjectDirectory(original.ProjectId), "*.tmp"));
    }

    [Fact]
    public async Task Find_OrphanedTemporaryFileExists_LoadsIntactOfficialDocument()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var store = new JsonFileProjectStore(folder);
        var document = NewDocument();
        await store.CreateAsync(document, CancellationToken.None);
        await File.WriteAllTextAsync(
            Path.Combine(folder.GetProjectDirectory(document.ProjectId), ".project-json-interrupted.tmp"),
            "{\"projectId\":",
            CancellationToken.None);

        var found = await store.FindAsync(document.ProjectId, CancellationToken.None);

        Assert.NotNull(found);
        Assert.Equal(document.ProjectId, found.ProjectId);
        Assert.Equal(document.ClientName, found.ClientName);
    }

    [Fact]
    public async Task InvalidProjectId_FindReturnsNull()
    {
        using var root = new TempProjectRoot();
        var store = new JsonFileProjectStore(new JetProjectFolder(root.Path));

        Assert.Null(await store.FindAsync(@"..\..\evil", CancellationToken.None));
        Assert.Null(await store.FindAsync("not-a-guid", CancellationToken.None));
    }

    // project.json 是唯讀的，其他程式修改後存檔時會被擋下。JET 建案與儲存時照常寫入，寫完再設回唯讀。
    [Fact]
    public async Task CreateAndSave_LeaveProjectJsonReadOnly_SoOtherProgramsCannotOverwriteIt()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var store = new JsonFileProjectStore(folder);
        var document = NewDocument();
        var path = folder.GetProjectJsonPath(document.ProjectId);

        await store.CreateAsync(document, CancellationToken.None);

        Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly));
        Assert.Throws<UnauthorizedAccessException>(() => File.WriteAllText(path, "{}"));

        var saved = document with { ClientName = "儲存後的合成公司" };
        await store.SaveAsync(saved, CancellationToken.None);

        Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly));
        Assert.Equal(saved.ClientName, (await store.FindAsync(document.ProjectId, CancellationToken.None))!.ClientName);
        Assert.Empty(Directory.GetFiles(folder.GetProjectDirectory(document.ProjectId), "*.tmp"));
    }

    // 以前的版本建立的案件，設定檔不是唯讀。下一次儲存時，例如開案時記下開啟時間，就會設成唯讀。
    [Fact]
    public async Task Save_ProjectJsonWithoutReadOnly_SetsItReadOnlyAfterSaving()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var store = new JsonFileProjectStore(folder);
        var document = NewDocument();
        var path = folder.GetProjectJsonPath(document.ProjectId);
        await store.CreateAsync(document, CancellationToken.None);
        ProjectJsonEdits.ReleaseReadOnly(path);

        await store.SaveAsync(document with { LastOpenedUtc = DateTimeOffset.UtcNow }, CancellationToken.None);

        Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly));
    }

    // 換檔一直失敗時，原本的設定檔會留著，而且仍然是唯讀。JET 為了換檔暫時取消唯讀，失敗後也要設回去。
    [Fact]
    public async Task Save_WhenTheReplacementKeepsFailing_LeavesTheOldProjectJsonReadOnly()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var store = new JsonFileProjectStore(folder);
        var original = NewDocument();
        var path = folder.GetProjectJsonPath(original.ProjectId);
        await store.CreateAsync(original, CancellationToken.None);
        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = await Assert.ThrowsAsync<JetActionException>(() =>
                store.SaveAsync(original with { ClientName = "換檔失敗的合成公司" }, CancellationToken.None));
            Assert.Equal(JetErrorCodes.FileReadError, error.Code);
        }

        Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly));
        Assert.Equal(original.ClientName, (await store.FindAsync(original.ProjectId, CancellationToken.None))!.ClientName);
    }

    // 刪除案件時，唯讀的設定檔和資料夾裡其他檔案一起刪掉。
    [Fact]
    public async Task Delete_ReadOnlyProjectJson_RemovesTheCaseFolder()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var store = new JsonFileProjectStore(folder);
        var document = NewDocument();
        var path = folder.GetProjectJsonPath(document.ProjectId);
        await store.CreateAsync(document, CancellationToken.None);
        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);

        await store.DeleteAsync(document.ProjectId, CancellationToken.None);

        Assert.False(Directory.Exists(folder.GetProjectDirectory(document.ProjectId)));
    }
}
