using System.Text.Json;
using JET.Application;
using JET.Domain;
using Xunit;

namespace JET.Tests.Application;

public sealed class MappingValueProfileHandlerTests
{
    [Theory]
    [InlineData("ß", "SS", false)]
    [InlineData("ı", "I", false)]
    [InlineData("ſ", "S", false)]
    [InlineData("K", "K", false)]
    [InlineData("ΐ", "ΐ", false)]
    [InlineData("Σ", "ς", true)]
    [InlineData("é", "É", true)]
    [InlineData("ᾀ", "ᾈ", true)]
    [InlineData("\u0085M\u0085", "m", true)]
    [InlineData("\uFEFFM\uFEFF", "M", false)]
    public async Task ComparisonOnly_UsesBackendEqualityWithoutReadingAnyImportedData(string left, string right, bool equal)
    {
        var repository = new RecordingProfileRepository();
        // 資料庫組刻意不放匯入 repository，讓它維持 null，用來確認只比較時不會讀取任何匯入資料。
        var session = new ProjectSession();
        session.Enter(
            "project",
            TestProjectRepositories.Unconfigured(ProjectDocument.DefaultDatabaseProvider) with
            {
                MappingValueProfiles = repository,
            });
        var handler = new MappingValueProfileHandler(session);
        var response = await ExecuteAsync(handler, JsonSerializer.Serialize(new
        { dataset = "gl", sourceColumn = "Mode", comparisonOnly = true, comparisonValues = new[] { left, right } }));
        // 回應帶跨請求等價鍵，避免兩頁非來源代碼無法接上。
        Assert.Equal(["comparisonGroups", "comparisonKeys", "sourceColumn"], response.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        var groups = response.GetProperty("comparisonGroups");
        Assert.Equal(equal ? 1 : 2, groups.GetArrayLength());
        Assert.Equal(new[] { left, right }, groups.EnumerateArray().SelectMany(group => group.EnumerateArray()).Select(v => v.GetString()).ToArray());
        Assert.Equal(0, repository.Calls);
    }

    [Fact]
    public async Task ProfileWithComparisonValues_AddsEqualityGroupsWithoutChangingRawCounts()
    {
        var repository = new RecordingProfileRepository();
        var response = await ExecuteAsync(CreateHandler(Batch(["Status"]), repository),
            """{"dataset":"gl","sourceColumn":"Status","comparisonValues":[" A ","ß","SS"]}""");
        Assert.Equal(2, response.GetProperty("blankCount").GetInt64());
        Assert.Equal(3, response.GetProperty("distinctCount").GetInt64());
        var groups = response.GetProperty("comparisonGroups");
        Assert.Equal(3, groups.GetArrayLength());
        Assert.Equal(new[] { "A", "a", " A " }, groups[0].EnumerateArray().Select(v => v.GetString()).ToArray());
        Assert.Equal(1, repository.Calls);
    }

    [Fact]
    public async Task ComparisonMetadata_HasTheExistingHundredValuePageBoundButDoesNotLimitSavedPolicies()
    {
        var repository = new RecordingProfileRepository();
        var handler = CreateHandler(null, repository);
        var values = Enumerable.Range(0, 100).Select(i => "value-" + i).ToArray();
        var response = await ExecuteAsync(handler, JsonSerializer.Serialize(new
        { dataset = "gl", sourceColumn = "Mode", comparisonOnly = true, comparisonValues = values }));
        Assert.Equal(100, response.GetProperty("comparisonGroups").GetArrayLength());
        var failure = await Assert.ThrowsAsync<JetActionException>(() => ExecuteAsync(handler, JsonSerializer.Serialize(new
        { dataset = "gl", sourceColumn = "Mode", comparisonOnly = true, comparisonValues = values.Append("overflow") })));
        Assert.Equal(JetErrorCodes.InvalidPayload, failure.Code);
        Assert.Equal(0, repository.Calls);
    }

    [Theory]
    [InlineData("{\"dataset\":\"gl\",\"sourceColumn\":\"Mode\",\"comparisonOnly\":true}")]
    [InlineData("{\"dataset\":\"gl\",\"sourceColumn\":\"Mode\",\"comparisonOnly\":\"true\"}")]
    [InlineData("{\"dataset\":\"gl\",\"sourceColumn\":\"Mode\",\"comparisonValues\":[1]}")]
    public async Task InvalidComparisonMetadata_NeverReadsSourceData(string payload)
    {
        var repository = new RecordingProfileRepository();
        var exception = await Assert.ThrowsAsync<JetActionException>(() => ExecuteAsync(CreateHandler(null, repository), payload));
        Assert.Equal(JetErrorCodes.InvalidPayload, exception.Code);
        Assert.Equal(0, repository.Calls);
    }

    [Fact]
    public void ActionExecutionPolicy_ClassifiesValueProfileAsConcurrentRead()
    {
        Assert.True(ActionExecutionPolicy.IsClassified("mapping.valueProfile"));
        Assert.False(ActionExecutionPolicy.IsExclusive("mapping.valueProfile"));
        Assert.False(ActionExecutionPolicy.RequiresConditionalGate("mapping.valueProfile"));
    }

    [Fact]
    public async Task ValidPayload_DefaultsLimitAndReturnsExactOuterShape()
    {
        var batch = Batch(["Status"]);
        var repository = new RecordingProfileRepository();
        var handler = CreateHandler(batch, repository);

        var response = await ExecuteAsync(
            handler,
            """{ "dataset": "gl", "sourceColumn": "Status" }""");

        Assert.Equal(
            ["blankCount", "distinctCount", "sourceColumn", "truncated", "values"],
            response.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("Status", response.GetProperty("sourceColumn").GetString());
        Assert.Equal(2, response.GetProperty("blankCount").GetInt64());
        Assert.Equal(3, response.GetProperty("distinctCount").GetInt64());
        Assert.True(response.GetProperty("truncated").GetBoolean());

        var values = response.GetProperty("values").EnumerateArray().ToArray();
        Assert.Equal(2, values.Length);
        Assert.All(values, value => Assert.Equal(
            ["count", "value"],
            value.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal).ToArray()));
        Assert.Equal("A", values[0].GetProperty("value").GetString());
        Assert.Equal(2, values[0].GetProperty("count").GetInt64());

        Assert.Equal(1, repository.Calls);
        Assert.Equal("project", repository.ProjectId);
        Assert.Equal(batch.BatchId, repository.BatchId);
        Assert.Equal("Status", repository.SourceColumn);
        Assert.Equal(50, repository.Limit);
    }

    // 「讀取來源值」依往下填補的勾選先填補再計數；沒帶時照原樣，帶了才交給資料庫實作。
    [Theory]
    [InlineData("""{ "dataset": "gl", "sourceColumn": "Status" }""", false)]
    [InlineData("""{ "dataset": "gl", "sourceColumn": "Status", "fillDown": false }""", false)]
    [InlineData("""{ "dataset": "gl", "sourceColumn": "Status", "fillDown": true }""", true)]
    [InlineData("""{ "dataset": "gl", "sourceColumn": "Status", "fillDown": true, "comparisonValues": ["A"], "checkSourceValues": true }""", true)]
    public async Task FillDown_IsForwardedToTheRepository(string payload, bool expected)
    {
        var repository = new RecordingProfileRepository();

        await ExecuteAsync(CreateHandler(Batch(["Status"]), repository), payload);

        Assert.Equal(1, repository.Calls);
        Assert.Equal(expected, repository.FillDown);
    }

    // 只比對文字時不會讀取來源，帶了往下填補沒有意義，所以會被擋下。值不是布林值時也會擋下。這兩種情況都不會讀取來源。
    [Theory]
    [InlineData("""{ "dataset": "gl", "sourceColumn": "Status", "fillDown": "true" }""")]
    [InlineData("""{ "dataset": "gl", "sourceColumn": "Status", "fillDown": 1 }""")]
    [InlineData("""{ "dataset": "gl", "sourceColumn": "Status", "fillDown": true, "comparisonOnly": true, "comparisonValues": ["A"] }""")]
    public async Task InvalidFillDown_NeverReadsSourceData(string payload)
    {
        var repository = new RecordingProfileRepository();

        var exception = await Assert.ThrowsAsync<JetActionException>(() =>
            ExecuteAsync(CreateHandler(Batch(["Status"]), repository), payload));

        Assert.Equal(JetErrorCodes.InvalidPayload, exception.Code);
        Assert.Equal(0, repository.Calls);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public async Task LimitBoundaries_AreForwarded(int limit)
    {
        var repository = new RecordingProfileRepository();
        var handler = CreateHandler(Batch(["Status"]), repository);

        await ExecuteAsync(
            handler,
            JsonSerializer.Serialize(new { dataset = "gl", sourceColumn = "Status", limit }));

        Assert.Equal(limit, repository.Limit);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{ \"dataset\": \"tb\", \"sourceColumn\": \"Status\" }")]
    [InlineData("{ \"dataset\": \"gl\" }")]
    [InlineData("{ \"dataset\": \"gl\", \"sourceColumn\": \"Status\", \"limit\": 0 }")]
    [InlineData("{ \"dataset\": \"gl\", \"sourceColumn\": \"Status\", \"limit\": 101 }")]
    [InlineData("{ \"dataset\": \"gl\", \"sourceColumn\": \"Status\", \"limit\": \"50\" }")]
    [InlineData("{ \"dataset\": \"gl\", \"sourceColumn\": \"Status\", \"limit\": 1.5 }")]
    public async Task InvalidPayload_UsesStableErrorCode(string payload)
    {
        var repository = new RecordingProfileRepository();
        var handler = CreateHandler(Batch(["Status"]), repository);

        var exception = await Assert.ThrowsAsync<JetActionException>(() =>
            ExecuteAsync(handler, payload));

        Assert.Equal(JetErrorCodes.InvalidPayload, exception.Code);
        Assert.Equal(0, repository.Calls);
    }

    [Fact]
    public async Task MissingActiveGlBatch_UsesNoImportBatch()
    {
        var repository = new RecordingProfileRepository();
        var handler = CreateHandler(null, repository);

        var exception = await Assert.ThrowsAsync<JetActionException>(() => ExecuteAsync(
            handler,
            """{ "dataset": "gl", "sourceColumn": "Status" }"""));

        Assert.Equal(JetErrorCodes.NoImportBatch, exception.Code);
        Assert.Equal(0, repository.Calls);
    }

    [Fact]
    public async Task SourceColumnMustExistByExactOrdinalIdentity()
    {
        var repository = new RecordingProfileRepository();
        var handler = CreateHandler(Batch(["Status"]), repository);

        var exception = await Assert.ThrowsAsync<JetActionException>(() => ExecuteAsync(
            handler,
            """{ "dataset": "gl", "sourceColumn": "status" }"""));

        Assert.Equal(JetErrorCodes.MappingColumnNotFound, exception.Code);
        Assert.Equal(0, repository.Calls);
    }

    private static MappingValueProfileHandler CreateHandler(
        ImportBatchInfo? batch,
        RecordingProfileRepository repository)
    {
        // handler 從作用中案件的資料庫組取匯入與欄位值統計 repository，替身放進資料庫組。
        var session = new ProjectSession();
        session.Enter(
            "project",
            TestProjectRepositories.Unconfigured(ProjectDocument.DefaultDatabaseProvider) with
            {
                Imports = new StubImportRepository(batch),
                MappingValueProfiles = repository,
            });
        return new MappingValueProfileHandler(session);
    }

    private static async Task<JsonElement> ExecuteAsync(
        MappingValueProfileHandler handler,
        string payload)
    {
        using var document = JsonDocument.Parse(payload);
        var result = await handler.HandleAsync(document.RootElement, CancellationToken.None);
        return JsonSerializer.SerializeToElement(result);
    }

    private static ImportBatchInfo Batch(IReadOnlyList<string> columns) => new(
        "batch",
        DatasetKind.Gl,
        "synthetic.xlsx",
        new DateTimeOffset(2026, 8, 14, 0, 0, 0, TimeSpan.Zero),
        7,
        columns,
        []);

    private sealed class RecordingProfileRepository : IMappingValueProfileRepository
    {
        public int Calls { get; private set; }
        public string? ProjectId { get; private set; }
        public string? BatchId { get; private set; }
        public string? SourceColumn { get; private set; }
        public int Limit { get; private set; }
        public bool FillDown { get; private set; }

        // 替身把往下填補參數記下來，回傳不受它影響。
        public Task<MappingValueProfile> GetAsync(
            string projectId,
            string batchId,
            string sourceColumn,
            int limit,
            bool fillDown,
            CancellationToken cancellationToken)
        {
            Calls++;
            ProjectId = projectId;
            BatchId = batchId;
            SourceColumn = sourceColumn;
            Limit = limit;
            FillDown = fillDown;
            return Task.FromResult(new MappingValueProfile(
                sourceColumn,
                2,
                3,
                [new MappingValueProfileValue("A", 2), new MappingValueProfileValue("a", 2)],
                true));
        }

        // 替身把要核對的值都當成存在於來源，回傳空清單。Calls 只記值概況的呼叫次數，所以這個方法不計入。
        public Task<IReadOnlyList<string>> FindMissingValuesAsync(
            string projectId,
            string batchId,
            string sourceColumn,
            IReadOnlyList<string> comparisonValues,
            CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);

        // 一起算時依序呼叫上面兩個方法，所以 Calls 也只記一次值概況。
        public async Task<CheckedMappingValueProfile> GetWithSourceValueCheckAsync(
            string projectId,
            string batchId,
            string sourceColumn,
            int limit,
            bool fillDown,
            IReadOnlyList<string> comparisonValues,
            CancellationToken cancellationToken) =>
            new(
                await GetAsync(projectId, batchId, sourceColumn, limit, fillDown, cancellationToken),
                await FindMissingValuesAsync(projectId, batchId, sourceColumn, comparisonValues, cancellationToken));
    }

    private sealed class StubImportRepository(ImportBatchInfo? batch) : IImportRepository
    {
        public Task<ImportBatchResult> ReplaceBatchAsync(
            string projectId,
            DatasetKind kind,
            IReadOnlyList<ImportSourceInput> sources,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ImportBatchResult> AppendToBatchAsync(
            string projectId,
            DatasetKind kind,
            IReadOnlyList<ImportSourceInput> sources,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ImportBatchInfo?> GetLatestBatchAsync(
            string projectId,
            DatasetKind kind,
            CancellationToken cancellationToken) => Task.FromResult(batch);
    }
}
