using JET.Domain;
using JET.Infrastructure;
using Microsoft.Extensions.Logging;
using Xunit;

namespace JET.Tests.Infrastructure;

/// <summary>
/// 篩選 repository 的診斷日誌測試，日誌要記下完整 SQL、參數值、duration、rows_affected 與 provider。
/// PreviewAsync 會對 gl 執行 COUNT 與預覽用的 SELECT。動態 WHERE 由 WhereBuilder 組出，使用者輸入的值用參數綁定，
/// 所以兩者都應出現在 sql.executed 的 sql 與 parameters 欄位。
/// 斷言檢查 SQL 內容與實際綁定的值，不以事件筆數判斷。
/// </summary>
public sealed class FilterHitLoggingTests
{
    // 篩選範圍只由 AuditCore「只看納入測試的分錄」的 predicate 決定。
    private const string SqliteSnapshotDigest = "9DECDF0EBE15762DFE21E88F02A808E544665A4CEB318821FDA2FC8A9893F46C";

    private const long DistinctiveAmount = 123_456L; // 可辨識的下限值，應原樣出現在 parameters

    // 單一欄位值條件：金額絕對值大於或等於 1,234.56。這個值用參數綁定，所以 parameters 應包含 DistinctiveAmount。
    private static FilterScenarioSpec AmountFromScenario() =>
        new("logging", "amount lower bound",
        [
            new FilterGroupSpec(FilterJoin.And,
            [
                new FilterConditionSpec(FilterJoin.And, FilterConditionType.FieldValue, null, "amount", [], null, null)
                {
                    TypedOperator = "greaterThanOrEqual", TypedValue = "1234.56", AmountBasis = TypedAmountBasisNames.Absolute
                }
            ])
        ]);

    private static FilterConditionContext Context => new(100, "2025-12-31", "2025-01-01", "2025-12-31");

    private static (RingBufferLoggerProvider Diagnostic, ILoggerFactory Factory) NewDiagnostic()
    {
        var diagnostic = new RingBufferLoggerProvider(5000);
        var factory = LoggerFactory.Create(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Trace);
            builder.AddProvider(diagnostic);
        });
        return (diagnostic, factory);
    }

    private static void AssertFilterSql(
        RingBufferLoggerProvider diagnostic, string expectedProvider, string schemaPrefix = "")
    {
        var sql = diagnostic.Snapshot().Where(e => e.EventName == "sql.executed").ToList();
        Assert.NotEmpty(sql);
        Assert.All(sql, e => Assert.Equal(expectedProvider, e.Fields["provider"]?.ToString()));
        Assert.All(sql, e => Assert.True(Convert.ToInt64(e.Fields["duration_ms"]) >= 0));
        Assert.All(sql, e => Assert.Equal(-1, Convert.ToInt32(e.Fields["rows_affected"]))); // SELECT 不寫入資料，所以 rows_affected 是 -1
        // 預覽會執行 COUNT 與逐欄預覽兩種 SELECT，都查詢 gl
        Assert.Contains(sql, e => e.Fields["sql"]!.ToString()!.Contains($"FROM {schemaPrefix}gl"));
        Assert.Contains(sql, e => e.Fields["sql"]!.ToString()!.Contains("voucher_number"));
        Assert.All(sql, e =>
        {
            Assert.Contains("g.is_excluded = 0", e.Fields["sql"]!.ToString()!, StringComparison.Ordinal);
            Assert.DoesNotContain("@periodStart", e.Fields["sql"]!.ToString()!, StringComparison.Ordinal);
        });
        // WhereBuilder 產生的動態 WHERE 用參數綁定使用者輸入的值，所以 parameters 應包含可辨識的下限值
        Assert.Contains(sql, e => e.Fields["parameters"]!.ToString()!.Contains(DistinctiveAmount.ToString()));

        var expectedDigest = expectedProvider switch
        {
            "sqlite" => SqliteSnapshotDigest,
            _ => throw new InvalidOperationException(
                $"未登錄 provider '{expectedProvider}' 的 filter SQL snapshot。")
        };
        SqlExecutionSnapshot.AssertDigest(diagnostic.Snapshot(), expectedDigest, schemaPrefix);
    }

    [Fact]
    public async Task Preview_Sqlite_LogsSql_WithDynamicWhereAndBoundParameterValue()
    {
        using var root = new TempProjectRoot();
        var folder = new JetProjectFolder(root.Path);
        var database = new SqliteProjectDatabase(folder);
        var projectId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
        // 案件資料庫只在建立案件時產生，讀寫前的檢查不順便建表，所以照建立案件的做法先建表。
        await database.EnsureCreatedAsync(projectId, CancellationToken.None);

        var (diagnostic, factory) = NewDiagnostic();
        using (factory)
        {
            var repo = new LocalFilterHitRepository(database, factory.CreateLogger<LocalFilterHitRepository>());
            await repo.PreviewAsync(projectId, AmountFromScenario(), Context, CancellationToken.None);
        }

        AssertFilterSql(diagnostic, "sqlite");
    }
}
