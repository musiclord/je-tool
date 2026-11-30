using System.Text.Json;
using System.Text.Json.Nodes;
using JET.Application;
using JET.Domain;
using JET.Infrastructure;
using JET.Tests.Architecture;
using JET.Tests.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 測試 prescreen.run 回傳的集中度分析欄位，也就是流程總覽的集中度分析區塊。測試 GL 刻意讓編製人員數（52）
/// 超過彙總列上限（50），所以期間分錄總筆數與期間相異編製人員數這兩個值如果誤用前 50 名的合計，測試就會失敗：
/// 期間分錄總筆數 118 不等於已列出 50 位的 116，期間相異編製人員 52 也不等於 50。
/// 累積占比、其他彙總與前五占比都由後端算好，前端只照樣顯示，所以這裡用手算值核對。
/// </summary>
public sealed class PrescreenConcentrationTests
{
    // 手算測試 GL：C01..C12 依序為 12、11 … 1 列（78 列），C13..C52 各 1 列（40 列）。
    private const int ExpectedPreparerCount = 52;
    private const int ExpectedEntryCount = 118;
    private const int ExpectedListedPreparers = 50;      // 既有彙總上限
    private const int ExpectedListedEntryCount = 116;   // 上限內 50 位的合計（刻意小於全部 GL）
    private const int ExpectedAccountCount = 25;

    [Fact]
    public async Task PrescreenRun_Concentration_PreparerTotalsCoverWholePopulationNotTopFifty()
    {
        using var host = new HandlerTestHost();
        await InlineWorkbookProject.SetupAsync(
            host,
            BuildConcentrationGl,
            validateForDownstream: true);

        var data = await host.DispatchAsync("prescreen.run");

        AssertConcentration(data);
    }

    [Fact]
    public async Task PrescreenRun_Concentration_EmitsExactlyTheDeclaredWireKeys()
    {
        // 這個測試和前端的對應檢查共用同一份欄位名稱清單（JET.Tests.Architecture.ConcentrationWireKeys）。
        // 後端新增欄位卻沒更新清單時，這個測試會失敗。清單更新了、前端卻沒跟著改時，前端的檢查會失敗。
        using var host = new HandlerTestHost();
        await InlineWorkbookProject.SetupAsync(
            host,
            BuildConcentrationGl,
            validateForDownstream: true);

        var data = await host.DispatchAsync("prescreen.run");
        var concentration = data.GetProperty("concentration");

        AssertPropertyNames(ConcentrationWireKeys.Block, concentration);
        AssertPropertyNames(ConcentrationWireKeys.Preparers, concentration.GetProperty("preparers"));
        AssertPropertyNames(
            ConcentrationWireKeys.TopRow,
            concentration.GetProperty("preparers").GetProperty("top").EnumerateArray().First());
        AssertPropertyNames(
            ConcentrationWireKeys.RareAccountRow,
            concentration.GetProperty("rareAccounts").EnumerateArray().First());
    }

    [Fact]
    public async Task PrescreenRun_Concentration_RareAccountsAreLowestTwentyAscending()
    {
        using var host = new HandlerTestHost();
        await InlineWorkbookProject.SetupAsync(
            host,
            BuildConcentrationGl,
            validateForDownstream: true);

        var data = await host.DispatchAsync("prescreen.run");
        var concentration = data.GetProperty("concentration");

        Assert.Equal(ExpectedAccountCount, concentration.GetProperty("distinctAccountCount").GetInt64());

        var rare = concentration.GetProperty("rareAccounts").EnumerateArray().ToList();
        Assert.Equal(20, rare.Count);

        var counts = rare.Select(a => a.GetProperty("entryCount").GetInt64()).ToList();
        Assert.Equal(counts.OrderBy(c => c).ToList(), counts);

        // 集中度的較少使用科目直接取既有彙總的前 20 列。既有彙總已依筆數升冪排序、上限 50 列，這裡不另外查詢，也不重新排序。
        var existing = data.GetProperty("rareAccounts").GetProperty("accounts").EnumerateArray().Take(20)
            .Select(a => a.GetProperty("accountNumber").GetString()).ToList();
        Assert.Equal(existing, rare.Select(a => a.GetProperty("accountNumber").GetString()).ToList());
    }

    [Fact]
    public async Task PrescreenRun_Concentration_WithoutPreparerMapping_IsNotApplicableWithoutNumbers()
    {
        // 未配對「建立人員」時，preparer_summary 與整塊集中度分析皆為 na，且不得回傳任何數值欄位。
        using var host = new HandlerTestHost();
        await InlineWorkbookProject.SetupAsync(
            host,
            builder => builder
                .WithColumns("傳票號碼", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標")
                .AddRow("JV-001", "2025-03-05", "1101", "現金", "一般分錄", "100.00", 1)
                .AddRow("JV-001", "2025-03-05", "4101", "銷貨收入", "一般分錄", "100.00", 0),
            validateForDownstream: true);

        var data = await host.DispatchAsync("prescreen.run");
        var concentration = data.GetProperty("concentration");

        Assert.Equal("na", concentration.GetProperty("status").GetString());
        Assert.Equal(
            data.GetProperty("preparerSummary").GetProperty("naReason").GetString(),
            concentration.GetProperty("naReason").GetString());
        Assert.False(string.IsNullOrWhiteSpace(concentration.GetProperty("naReason").GetString()));
        Assert.Equal(JsonValueKind.Null, concentration.GetProperty("preparers").ValueKind);
        Assert.Equal(JsonValueKind.Null, concentration.GetProperty("rareAccounts").ValueKind);
        Assert.Equal(JsonValueKind.Null, concentration.GetProperty("distinctAccountCount").ValueKind);
    }

    [Fact]
    public async Task ProjectLoad_SummaryWithoutConcentration_ReplaysWithoutFabricatingIt()
    {
        // 開啟沒有集中度欄位的已存 summary_json 時，後端不會補上 0 或空物件假裝有統計結果，
        // 已存的不適用原因也照原樣回傳。
        using var host = new HandlerTestHost();
        var projectId = await InlineWorkbookProject.SetupAsync(host, BuildConcentrationGl);

        await SavePrescreenSummaryWithoutConcentrationAsync(host, projectId);

        var loaded = await host.DispatchAsync(
            "project.load", JsonSerializer.Serialize(new { projectId }));

        var resumed = loaded.GetProperty("prescreenResult");
        Assert.Equal(7, resumed.GetProperty("suspiciousKeywords").GetProperty("count").GetInt64());
        Assert.Equal(
            "GL 未配對核准日欄位（approvalDate）。",
            resumed.GetProperty("prepPeriodApproval").GetProperty("naReason").GetString());
        Assert.False(resumed.TryGetProperty("concentration", out _));
    }

    [Theory]
    [InlineData("sqlite")]
    public async Task ProjectLoad_RefreshesPrescreenGuidanceWithoutChangingStoredResults(string provider)
    {
        using var host = new HandlerTestHost();
        var projectId = await InlineWorkbookProject.SetupAsync(host, BuildConcentrationGl, databaseProvider: provider);
        var folder = new JetProjectFolder(host.ProjectsRoot);
        ILocalProjectDatabase database = new SqliteProjectDatabase(folder);
        var store = new LocalResultStore(database);
        var resultId = Guid.NewGuid().ToString("N");
        var generatedUtc = DateTimeOffset.UtcNow;
        var savedJson = JsonSerializer.Serialize(new
        {
            resultRef = new { resultId, generatedUtc, logicVersion = RuleLogicVersions.Prescreen },
            suspiciousKeywords = new { status = "V", count = 7 },
            rulePeriod = new { population = 12, rules = new[] { new { key = "suspiciousKeywords", hitLines = 7 } } },
            auditNote = "合成保留文字",
            positioning = new { aggregateGuidance = "先看依分錄編製者與較少使用科目的全期彙總；這兩項是常用的母體判讀面。" }
        });
        await store.SaveAsync(projectId, new ResultRecord(resultId, ResultKind.Prescreen, generatedUtc, savedJson), CancellationToken.None);

        var loaded = await host.DispatchAsync("project.load", JsonSerializer.Serialize(new { projectId }));
        var resumed = loaded.GetProperty("prescreenResult");
        var guidance = resumed.GetProperty("positioning");
        Assert.Equal("查看編製人員與較少使用科目的分錄筆數及金額。", guidance.GetProperty("aggregateGuidance").GetString());
        Assert.Equal("預設一併產出預篩選報告；取消勾選不影響其他報告及底稿內容。", guidance.GetProperty("exportDefaultGuidance").GetString());
        var expected = JsonNode.Parse(savedJson)!.AsObject();
        var actual = JsonNode.Parse(resumed.GetRawText())!.AsObject();
        expected.Remove("positioning");
        actual.Remove("positioning");
        Assert.Equal(expected.ToJsonString(), actual.ToJsonString());
        var persisted = await store.FindLatestAsync(projectId, ResultKind.Prescreen, CancellationToken.None);
        Assert.NotNull(persisted);
        Assert.Equal(savedJson, persisted!.SummaryJson);
    }

    private static void AssertPropertyNames(IReadOnlyList<string> expected, JsonElement element)
    {
        Assert.Equal(
            expected.OrderBy(name => name, StringComparer.Ordinal).ToArray(),
            element.EnumerateObject().Select(p => p.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray());
    }

    private static void AssertConcentration(JsonElement data)
    {
        var concentration = data.GetProperty("concentration");
        Assert.Equal("V", concentration.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, concentration.GetProperty("naReason").ValueKind);

        var preparers = concentration.GetProperty("preparers");
        Assert.Equal(ExpectedPreparerCount, preparers.GetProperty("totalPreparerCount").GetInt64());
        Assert.Equal(ExpectedEntryCount, preparers.GetProperty("totalEntryCount").GetInt64());

        // 先確認預篩選的人員彙總確實被 50 列上限截斷，所以上面兩個值不可能由它加總得到。
        var listed = data.GetProperty("preparerSummary").GetProperty("preparers").EnumerateArray().ToList();
        Assert.Equal(ExpectedListedPreparers, listed.Count);
        Assert.Equal(ExpectedListedEntryCount, listed.Sum(c => c.GetProperty("entryCount").GetInt64()));

        var top = preparers.GetProperty("top").EnumerateArray().ToList();
        Assert.Equal(10, top.Count);
        Assert.Equal("C01", top[0].GetProperty("createdBy").GetString());
        Assert.Equal(12, top[0].GetProperty("entryCount").GetInt64());
        Assert.Equal(1, top[0].GetProperty("manualCount").GetInt64());

        // 累積占比要除以全部 GL 的 118 列，前 10 名的合計不能當分母：12/118、50/118、75/118。
        Assert.Equal(10.2m, top[0].GetProperty("cumulativePct").GetDecimal());
        Assert.Equal(42.4m, top[4].GetProperty("cumulativePct").GetDecimal());
        Assert.Equal("C10", top[9].GetProperty("createdBy").GetString());
        Assert.Equal(63.6m, top[9].GetProperty("cumulativePct").GetDecimal());

        // 其他 = 全部 GL 118 − 前 10 名 75，前五占比 = 50/118。
        Assert.Equal(43, preparers.GetProperty("othersEntryCount").GetInt64());
        Assert.Equal(42.4m, preparers.GetProperty("top5SharePct").GetDecimal());
    }

    /// <summary>
    /// 建立測試 GL：C01..C12 依序有 12、11 … 1 列，C13..C52 各 1 列，共 52 位、118 列。
    /// 科目輪流使用 A01..A25，共 25 個不同科目，超過集中度的 20 列上限。
    /// </summary>
    private static void BuildConcentrationGl(InlineGlWorkbookBuilder builder)
    {
        builder.WithColumns(
            "傳票號碼", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標", "建立人員", "人工傳票");

        var row = 0;
        for (var k = 1; k <= 12; k++)
        {
            for (var i = 0; i < 13 - k; i++)
            {
                AddConcentrationRow(builder, ref row, $"C{k:00}", manual: i == 0);
            }
        }

        for (var k = 13; k <= 52; k++)
        {
            AddConcentrationRow(builder, ref row, $"C{k:00}", manual: false);
        }
    }

    private static void AddConcentrationRow(
        InlineGlWorkbookBuilder builder,
        ref int row,
        string preparer,
        bool manual)
    {
        var account = $"A{(row % ExpectedAccountCount) + 1:00}";
        builder.AddRow(
            $"JV-{row:000}",
            "2025-03-05",
            account,
            $"科目 {account}",
            "一般分錄",
            "100.00",
            1,
            preparer,
            manual ? "1" : "0");
        row++;
    }

    /// <summary>
    /// 透過和 prescreen_result 相同的儲存方式，直接寫入一份沒有集中度欄位的 prescreen summary，
    /// 模擬已存的預篩選摘要缺少集中度欄位的情形。
    /// </summary>
    private static async Task SavePrescreenSummaryWithoutConcentrationAsync(HandlerTestHost host, string projectId)
    {
        var resultId = Guid.NewGuid().ToString("N");
        var generatedUtc = DateTimeOffset.UtcNow;
        var summaryJson = JsonSerializer.Serialize(new
        {
            prepPeriodApproval = new
            {
                status = "na",
                naReason = "GL 未配對核准日欄位（approvalDate）。",
                count = 0
            },
            suspiciousKeywords = new { status = "V", count = 7 },
            preparerSummary = new
            {
                status = "V",
                naReason = (string?)null,
                preparers = new[]
                {
                    new { createdBy = "C01", entryCount = 12, debitTotal = 1200.0, creditTotal = 0.0, manualCount = 1 }
                }
            },
            rareAccounts = new
            {
                status = "V",
                distinctAccountCount = 25,
                accounts = new[]
                {
                    new { accountNumber = "A01", accountName = "科目 A01", entryCount = 4, debitTotal = 400.0, creditTotal = 0.0 }
                }
            },
            // 集中度欄位只用於顯示，不影響規則判定與命中集合，所以 prescreen 的 logicVersion 不變。
            // 沒有這些欄位的摘要仍算目前版本，會照樣回傳，只是少了顯示用的彙總。
            resultRef = new
            {
                resultId,
                generatedUtc,
                logicVersion = RuleLogicVersions.Prescreen
            }
        });

        var resultStore = new LocalResultStore(new SqliteProjectDatabase(new JetProjectFolder(host.ProjectsRoot)));
        await resultStore.SaveAsync(
            projectId,
            new ResultRecord(resultId, ResultKind.Prescreen, generatedUtc, summaryJson),
            CancellationToken.None);
    }
}
