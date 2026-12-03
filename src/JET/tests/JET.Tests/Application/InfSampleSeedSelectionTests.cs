using System.Globalization;
using System.Text.Json;
using JET.AuditCore;
using JET.Infrastructure;
using JET.Tests.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 資料可靠性測試抽到哪幾筆由案件的隨機種子決定：樣本是納入測試的分錄裡排序鍵最小的那幾筆，換一個種子就換一組樣本。
/// 排序鍵函式本身另有固定答案的測試，這裡核對的是抽樣真的照這個排序鍵取樣。
/// </summary>
public sealed class InfSampleSeedSelectionTests
{
    private const int SampleSize = 20;
    private const long FirstSeed = 48_271;
    private const long SecondSeed = 20_260_801;

    [Fact]
    public async Task Sample_IsTheRowsWithTheSmallestOrderingKeysForTheSeed_AndChangesWithTheSeed()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host, databaseProvider: "sqlite");
        var population = await ReadIncludedRowsAsync(host, context.ProjectId);
        Assert.True(population.Count >= SampleSize * 3,
            $"納入測試的分錄要遠多於樣本數，才分得出抽的是哪幾筆，實得 {population.Count} 筆。");

        var first = await SampleWithSeedAsync(host, context.ProjectId, FirstSeed);
        Assert.Equal(ExpectedSample(population, FirstSeed), first);

        var second = await SampleWithSeedAsync(host, context.ProjectId, SecondSeed);
        Assert.Equal(ExpectedSample(population, SecondSeed), second);

        // 兩個種子抽出的樣本不同，也都不是檔案最前面的那幾筆。
        Assert.NotEqual(first, second);
        var firstRowsInFile = population.Select(row => row.EntryId).Order().Take(SampleSize).ToArray();
        Assert.NotEqual(firstRowsInFile, first);
        Assert.NotEqual(firstRowsInFile, second);
    }

    /// <summary>
    /// 預期的樣本：每一筆納入測試的分錄用種子與來源列號算出排序鍵，取排序鍵最小的幾筆，排序鍵相同時分錄編號小的在前。
    /// 回傳的分錄編號由小到大排列，只比對抽中哪幾筆。
    /// </summary>
    private static long[] ExpectedSample(IReadOnlyList<(long EntryId, long SourceRowNumber)> population, long seed) =>
        population
            .OrderBy(row => InfSamplingPrf.ComputeOrderingKey(seed, row.SourceRowNumber))
            .ThenBy(row => row.EntryId)
            .Take(SampleSize)
            .Select(row => row.EntryId)
            .Order()
            .ToArray();

    private static async Task<long[]> SampleWithSeedAsync(HandlerTestHost host, string projectId, long seed)
    {
        await ProtectedSettingEdits.ApplyAsync(host.ProjectsRoot, projectId, document => document with
        {
            SampleSeed = seed,
            SampleSeedVersion = JetAuditProgram.CurrentInfSamplingAlgorithmVersion
        });
        var validation = await host.DispatchAsync("validate.run", JsonSerializer.Serialize(new { sampleSize = SampleSize }));
        Assert.Equal(seed, validation.GetProperty("infSamplingTest").GetProperty("seed").GetInt64());
        Assert.Equal(SampleSize, validation.GetProperty("infSamplingTest").GetProperty("sampleSize").GetInt32());
        var resultId = validation.GetProperty("resultRef").GetProperty("resultId").GetString()!;

        var sample = new List<long>();
        await using var connection = OpenCaseDatabase(host, projectId);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT entry_id FROM inf_sample WHERE result_id = @resultId ORDER BY entry_id;";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@resultId";
        parameter.Value = resultId;
        command.Parameters.Add(parameter);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            sample.Add(reader.GetInt64(0));
        }

        return sample.ToArray();
    }

    private static async Task<List<(long EntryId, long SourceRowNumber)>> ReadIncludedRowsAsync(
        HandlerTestHost host, string projectId)
    {
        var rows = new List<(long, long)>();
        await using var connection = OpenCaseDatabase(host, projectId);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT entry_id, source_row_number FROM gl WHERE is_excluded = 0;";
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add((
                Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture)));
        }

        return rows;
    }

    private static System.Data.Common.DbConnection OpenCaseDatabase(HandlerTestHost host, string projectId) =>
        new SqliteProjectDatabase(new JetProjectFolder(host.ProjectsRoot)).CreateConnection(projectId);
}
