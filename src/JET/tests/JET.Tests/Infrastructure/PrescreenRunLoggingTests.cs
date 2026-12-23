using JET.AuditCore;
using JET.Domain;
using JET.Infrastructure;
using Microsoft.Extensions.Logging;
using Xunit;

namespace JET.Tests.Infrastructure;

/// <summary>
/// 預篩選 repository 的診斷日誌測試，日誌要記下完整 SQL、參數值、duration 與 provider。
/// facts 介面會對 gl 執行多條動態組出 WHERE 的 row-tag COUNT(*)，以及編製者與科目彙總，
/// 「期末財報準備日起核准之分錄」的述詞則綁定期末財報準備日的值。斷言檢查 SQL 內容與實際綁定的值。
/// 因為沒有逐列執行的語句，事件數是很小的固定數量，不隨 GL 列數增加。
/// </summary>
public sealed class PrescreenRunLoggingTests
{
    // SQLite 的指紋是用實際執行時記下的完整命令序列（14 條命令）算出的。
    private const string SqliteSnapshotDigest = "2005C9DE55FCB5DA4B51DA0FE754C85B3B14BCFDDA240F152443BFCCC5D6221E";

    private const string PeriodStart = "2025-09-30"; // 可辨識的期末財報準備日。「期末財報準備日起核准之分錄」的述詞綁定這個值後，它應出現在 parameters

    // 全部規則都適用的計畫：核准日、建立人員、假日、科目配對、授權清單都有。
    private static PrescreenPlan FullPlan(string projectId) =>
        JetAuditProgram.Plan(new PrescreenRequest(
            ProjectId: projectId,
            HasGlMapping: true,
            PeriodStart: "2025-01-01",
            PeriodEnd: "2025-12-31",
            MoneyScale: 100,
            SampleSeed: 0,
            ResultId: "logging-run",
            GeneratedUtc: DateTimeOffset.UnixEpoch,
            PrepStartDate: PeriodStart,
            // 不帶可用欄位清單就不檢查欄位，等同核准日與建立人員兩欄都可用。
            AvailableGlFields: null,
            HasHolidays: true,
            HasAccountMapping: true,
            HasRevenue: true,
            HasCounterpart: true,
            HasAuthorizedPreparers: true,
            NonWorkingDays: null)
        {
            // 0 的個數照舊版由 GL 算出，請求要帶 0 的個數。這個測試只核對日誌，帶 6 不影響結果。
            ZerosThreshold = 6
        });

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

    private static void AssertPrescreenSql(
        RingBufferLoggerProvider diagnostic, string expectedProvider, string schemaPrefix = "")
    {
        var sql = diagnostic.Snapshot().Where(e => e.EventName == "sql.executed").ToList();
        Assert.NotEmpty(sql);
        Assert.All(sql, e => Assert.Equal(expectedProvider, e.Fields["provider"]?.ToString()));
        Assert.All(sql, e => Assert.True(Convert.ToInt64(e.Fields["duration_ms"]) >= 0));
        // FullPlan 的每一條 row-tag 述詞各自只跑一次，同一個查詢同時回傳命中列數與
        // voucher_number 不是 null 的不重複傳票數，而且每一條都只讀 is_excluded = 0，也就是納入測試的分錄。
        var pairedRuleCounts = sql
            .Where(e =>
                e.Fields["sql"]!.ToString()!.Contains(
                    $"FROM {schemaPrefix}gl g",
                    StringComparison.Ordinal)
                && e.Fields["sql"]!.ToString()!.Contains(
                    "DISTINCT g.voucher_number",
                    StringComparison.Ordinal))
            .ToList();
        Assert.Equal(PrescreenRuleKeys.FilterableKeys.Count, pairedRuleCounts.Count);
        Assert.All(pairedRuleCounts, entry =>
        {
            var text = entry.Fields["sql"]!.ToString()!;
            Assert.Contains("COUNT(*)", text, StringComparison.Ordinal);
            Assert.Contains(
                "COUNT(DISTINCT g.voucher_number)",
                text,
                StringComparison.Ordinal);

            Assert.Contains("g.is_excluded = 0", text, StringComparison.Ordinal);
            Assert.DoesNotContain("g.gl_date >= @periodStart", text, StringComparison.Ordinal);
            Assert.DoesNotContain("g.gl_date <= @periodEnd", text, StringComparison.Ordinal);
        });
        Assert.Contains(sql, e => e.Fields["sql"]!.ToString()!.Contains("GROUP BY UPPER(TRIM(COALESCE(created_by, '')"));
        // 「期末財報準備日起核准之分錄」的述詞綁定期末財報準備日，所以 parameters 應包含這個可辨識的日期
        Assert.Contains(sql, e => e.Fields["parameters"]!.ToString()!.Contains(PeriodStart));
        // 沒有逐列執行的語句，事件數是很小的固定數量，遠低於實際 GL 的列數
        Assert.True(sql.Count < 40);

        var expectedDigest = expectedProvider switch
        {
            "sqlite" => SqliteSnapshotDigest,
            _ => throw new InvalidOperationException(
                $"未登錄 provider '{expectedProvider}' 的 prescreen SQL snapshot。")
        };
        SqlExecutionSnapshot.AssertDigest(
            diagnostic.Snapshot(),
            expectedDigest,
            schemaPrefix);
    }

    [Fact]
    public async Task Run_Sqlite_LogsSql_WithPredicatesAndBoundParameterValue()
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
            var repo = new LocalPrescreenRunRepository(database, factory.CreateLogger<LocalPrescreenRunRepository>());
            await ((IPrescreenFactsPort)repo).ExecuteAsync(FullPlan(projectId), CancellationToken.None);
        }

        AssertPrescreenSql(diagnostic, "sqlite");
    }
}
