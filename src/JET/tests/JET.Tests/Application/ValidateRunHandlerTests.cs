using System.Text.Json;
using System.Text.Json.Nodes;
using JET.Application;
using JET.AuditCore;
using JET.Domain;
using Xunit;
using JET.Tests.Infrastructure;

namespace JET.Tests.Application;

/// <summary>
/// validate.run 黑箱測試，透過 dispatcher 執行並斷言回應的 wire shape。
/// 共用 DemoProjectFixture 的測試只斷言自己這次呼叫的 response，或示範 GL 中不會變的事實。
/// 需要不同前置條件的測試各自建立 host。
/// </summary>
public sealed class ValidateRunHandlerTests(DemoProjectFixture fixture) : IClassFixture<DemoProjectFixture>
{
    [Fact]
    public async Task ValidateRun_WithoutProject_ThrowsNoActiveProject()
    {
        using var host = new HandlerTestHost();

        var ex = await Assert.ThrowsAsync<JetActionException>(() => host.DispatchAsync("validate.run"));

        Assert.Equal("no_active_project", ex.Code);
    }

    [Fact]
    public async Task ValidateRun_BeforeMappingCommit_ThrowsGlMappingNotConfirmed()
    {
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host, commitGl: false, commitTb: false);

        var ex = await Assert.ThrowsAsync<JetActionException>(() => host.DispatchAsync("validate.run"));

        Assert.Equal("gl_mapping_not_confirmed", ex.Code);
        Assert.Equal(
            "尚未確認 GL 欄位配對，請先到「欄位配對」按「確認配對」。",
            ex.Message);
    }

    [Fact]
    public async Task ValidateRun_DemoFixture_StatsAreBalanced()
    {
        var data = await fixture.Host.DispatchAsync("validate.run");

        var rawRowCount = (long)DemoDataFactory.GlVoucherCount * DemoDataFactory.LinesPerVoucher;
        var excludedByPeriod = (long)DemoDataFactory.OutOfPeriodVouchers * DemoDataFactory.LinesPerVoucher;
        var glRowCount = rawRowCount - excludedByPeriod;
        var stats = data.GetProperty("stats");
        Assert.Equal(glRowCount, stats.GetProperty("glRowCount").GetInt64());
        Assert.Equal(0m, stats.GetProperty("net").GetDecimal());

        // 示範資料排除的四列全部來自刻意設計的兩張期外傳票，沒有因為過帳日空白或過帳狀態而排除的列。
        // raw 等於 gl 加 excluded，這個關係要直接用回應裡的摘要數字核對。
        var population = data.GetProperty("populationSummary");
        var raw = population.GetProperty("raw");
        var effective = population.GetProperty("gl");
        var excluded = population.GetProperty("excluded");
        Assert.Equal(rawRowCount, raw.GetProperty("rowCount").GetInt64());
        Assert.Equal(glRowCount, effective.GetProperty("rowCount").GetInt64());
        Assert.Equal(excludedByPeriod, excluded.GetProperty("rowCount").GetInt64());
        Assert.Equal(excludedByPeriod, excluded.GetProperty("byPeriodCount").GetInt64());
        Assert.Equal(0, excluded.GetProperty("byPostingStatusCount").GetInt64());
        Assert.Equal(
            raw.GetProperty("rowCount").GetInt64(),
            effective.GetProperty("rowCount").GetInt64() + excluded.GetProperty("rowCount").GetInt64());
        Assert.Equal(0, data.GetProperty("sourceQuality").GetProperty("findingCount").GetInt64());
    }

    [Fact]
    public async Task ValidateRun_DemoFixture_VoucherCountMatchesDistinctDocuments()
    {
        var data = await fixture.Host.DispatchAsync("validate.run");

        var recount = await DemoProjectPipeline.QueryScalarAsync(
            fixture.Host, fixture.ProjectId,
            "SELECT COUNT(DISTINCT voucher_number) FROM gl WHERE is_excluded = 0;");

        Assert.Equal(recount, data.GetProperty("stats").GetProperty("voucherCount").GetInt64());
    }

    [Fact]
    public async Task ValidateRun_DemoFixture_CompletenessHasNoDifferences()
    {
        var data = await fixture.Host.DispatchAsync("validate.run");

        Assert.Equal(0, data.GetProperty("completenessTest").GetProperty("diffAccountCount").GetInt64());
    }

    [Fact]
    public async Task ValidateRun_WithoutTbMapping_CompletenessIsNa()
    {
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host, commitTb: false);

        var data = await host.DispatchAsync("validate.run");

        Assert.Equal("na", data.GetProperty("completenessTest").GetProperty("status").GetString());
    }

    [Fact]
    public async Task ValidateRun_DemoFixture_VoucherBalanceHasNoUnbalancedVouchers()
    {
        var data = await fixture.Host.DispatchAsync("validate.run");

        Assert.Equal(0, data.GetProperty("voucherBalanceTest").GetProperty("unbalancedVoucherCount").GetInt64());
    }

    [Fact]
    public async Task ValidateRun_UnbalancedWorkbook_VoucherBalanceCountsDocument()
    {
        using var host = new HandlerTestHost();
        await InlineWorkbookProject.SetupAsync(host, builder => builder
            .WithColumns("傳票號碼", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標")
            .AddRow("JV-001", "2025-03-05", "1101", "現金", "正常分錄", "100.00", 1)
            .AddRow("JV-001", "2025-03-05", "4101", "銷貨收入", "正常分錄", "99.99", 0)
            .AddRow("JV-002", "2025-03-06", "1101", "現金", "平衡分錄", "50.00", 1)
            .AddRow("JV-002", "2025-03-06", "4101", "銷貨收入", "平衡分錄", "50.00", 0));

        var data = await host.DispatchAsync("validate.run");

        Assert.Equal(1, data.GetProperty("voucherBalanceTest").GetProperty("unbalancedVoucherCount").GetInt64());
    }

    /// <summary>
    /// 存入筆數與合計核對：投影沒有遺失資料、每列都成功插入時，寫入的控制總數
    /// （來源列數、GL 借方與貸方總額）會和 target 的現值相符，rowCountMatch 與 amountMatch 都是 true。
    /// 預期值來自手算的小型 GL：2 列都成功投影，所以來源列數等於 GL 列數，金額也逐筆寫入。
    /// </summary>
    [Fact]
    public async Task ValidateRun_StoredTotals_MatchesWhenProjectionLossless()
    {
        using var host = new HandlerTestHost();
        await InlineWorkbookProject.SetupAsync(host, builder => builder
            .WithColumns("傳票號碼", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標")
            .AddRow("JV-001", "2025-03-05", "1101", "現金", "借方", "100.00", 1)
            .AddRow("JV-001", "2025-03-05", "4101", "銷貨收入", "貸方", "100.00", 0));

        var data = await host.DispatchAsync("validate.run");

        var storedTotals = data.GetProperty("completenessTest").GetProperty("storedTotals");
        Assert.True(storedTotals.GetProperty("rowCountMatch").GetBoolean());
        Assert.True(storedTotals.GetProperty("amountMatch").GetBoolean());
        // 兩列都完整投影，所以來源列數與 GL 列數都是 2。
        Assert.Equal(2, storedTotals.GetProperty("eligibleSource").GetProperty("rowCount").GetInt64());
        Assert.Equal(2, storedTotals.GetProperty("gl").GetProperty("rowCount").GetInt64());
    }

    /// <summary>
    /// notInTb 標記：GL 有科目 9999 而 TB 沒有時，這筆差異的 notInTb 是 true。
    /// TB 與 GL 都有、只是金額不符的科目，notInTb 是 false。
    /// 手算預期值：GL 的 9999 在 TB CTE 的 LEFT JOIN 找不到對應，UNION 的第二段標成 1。
    /// 1101 兩邊都有，但 TB 變動 50 不等於 GL 100，屬於金額差異，標成 0。
    /// </summary>
    [Fact]
    public async Task ValidateRun_NotInTb_FlagsGlAccountAbsentFromTb()
    {
        using var host = new HandlerTestHost();
        await InlineWorkbookProject.SetupAsync(
            host,
            builder => builder
                .WithColumns("傳票號碼", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標")
                // 1101：GL 借方淨額 +100（TB 也有，但金額不符，屬於金額差異而非 not-in-tb）
                .AddRow("JV-001", "2025-03-05", "1101", "現金", "借方", "100.00", 1)
                // 9999：GL 借方淨額 +30，TB 不含此科目，應標記為 not-in-tb
                .AddRow("JV-001", "2025-03-05", "9999", "暫付款", "借方", "30.00", 1)
                .AddRow("JV-001", "2025-03-05", "4101", "銷貨收入", "貸方", "130.00", 0),
            configureTb: tb => tb
                // TB 只列出 1101（金額 50 不等於 GL 100）與 4101，不含 9999。
                .AddRow("1101", "現金", "50.00")
                .AddRow("4101", "銷貨收入", "-130.00"));

        var data = await host.DispatchAsync("validate.run");

        var diffs = data.GetProperty("completenessTest").GetProperty("diffAccounts");

        var notInTb = diffs.EnumerateArray()
            .First(e => e.GetProperty("accountNumber").GetString() == "9999");
        Assert.True(notInTb.GetProperty("notInTb").GetBoolean());

        var amountDiff = diffs.EnumerateArray()
            .First(e => e.GetProperty("accountNumber").GetString() == "1101");
        Assert.False(amountDiff.GetProperty("notInTb").GetBoolean());
    }

    /// <summary>
    /// GL 已投影、TB 還沒配對時，存入筆數與合計核對仍會出現並通過，因為它比對的是 GL 控制總數與 GL 現值，
    /// 和 TB 是否存在無關。completeness 整段雖然是 na，storedTotals 子物件仍會在 na 的回應形狀裡回報。
    /// 示範 GL 的投影沒有遺失資料，所以 rowCountMatch 與 amountMatch 都是 true。
    /// </summary>
    [Fact]
    public async Task ValidateRun_StoredTotals_PresentEvenWhenCompletenessNa()
    {
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host, commitTb: false);

        var data = await host.DispatchAsync("validate.run");
        var completeness = data.GetProperty("completenessTest");

        Assert.Equal("na", completeness.GetProperty("status").GetString());
        var storedTotals = completeness.GetProperty("storedTotals");
        Assert.True(storedTotals.GetProperty("rowCountMatch").GetBoolean());
        Assert.True(storedTotals.GetProperty("amountMatch").GetBoolean());
    }

    /// <summary>
    /// 失效範圍：gl_control_total 是存入筆數與合計核對用的控制總數，上游只有 GL。
    /// 它由 GL 投影（mapping.commit.gl）和 gl 一起寫入或更新，所以兩者一直一致。與 GL 無關的
    /// 資料變動，例如行事曆、授權清單、TB 投影與科目配對匯入，雖然會在同一筆交易裡經過 ResultReset 清掉規則結果，
    /// 但不能連帶清掉 gl_control_total。否則在常見的「先確認 GL 配對、再做其他匯入」順序下，
    /// 存入筆數與合計核對會全部變成 null，等於控制總數核對沒有執行。
    /// 這裡用與 GL 無關的 import.holiday 走清除路徑，確認 gl_control_total 仍然保留。
    /// 預期值依規格：gl_control_total 的上游只有 GL target，ResultReset 不會清它。
    /// </summary>
    [Fact]
    public async Task GlControlTotal_SurvivesGlUnrelatedDataChange()
    {
        using var host = new HandlerTestHost();
        var projectId = await InlineWorkbookProject.SetupAsync(
            host,
            builder => builder
                .WithColumns("傳票號碼", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標")
                .AddRow("JV-001", "2025-03-05", "1101", "現金", "借方", "100.00", 1)
                .AddRow("JV-001", "2025-03-05", "4101", "銷貨收入", "貸方", "100.00", 0));

        // GL 投影已經寫入控制總數，所以剛好 1 列。這裡只建立 GL，佈置的最後一步就是 mapping.commit.gl。
        var before = await DemoProjectPipeline.QueryScalarAsync(
            host, projectId, "SELECT COUNT(*) FROM gl_control_total;");
        Assert.Equal(1, before);

        // 執行與 GL 無關的匯入：import.holiday 會在 LocalCalendarStore 裡呼叫 ClearWithinAsync 清掉規則結果。
        await host.DispatchAsync("import.holiday", JsonSerializer.Serialize(new
        {
            dates = new[] { "2025-03-10" }
        }));

        // gl_control_total 不受行事曆匯入影響，仍然存在，所以存入筆數與合計仍可核對。
        var after = await DemoProjectPipeline.QueryScalarAsync(
            host, projectId, "SELECT COUNT(*) FROM gl_control_total;");
        Assert.Equal(1, after);
    }

    [Fact]
    public async Task ValidateRun_DemoFixture_InfSamplingPersistsFiftyNineSampleRows()
    {
        var data = await fixture.Host.DispatchAsync("validate.run");
        var resultId = data.GetProperty("resultRef").GetProperty("resultId").GetString()!;

        var persisted = await DemoProjectPipeline.QueryScalarAsync(
            fixture.Host, fixture.ProjectId,
            "SELECT COUNT(*) FROM inf_sample WHERE result_id = @resultId;",
            ("@resultId", resultId));

        Assert.Equal(59, persisted);
    }

    /// <summary>
    /// 每個案件有自己的種子：validate.run 回應的 seed 必須等於這個案件 project.json 存下的 sampleSeed，而不是全域常數。
    /// 種子在建立案件時產生後就不再改變，所以同一案件執行兩次的 seed 也要相等，抽樣結果才能重現。
    /// 預期值直接讀 project.json 核對。
    /// </summary>
    [Fact]
    public async Task ValidateRun_SeedMatchesPersistedProjectSeed_AndIsStableAcrossRuns()
    {
        var first = await fixture.Host.DispatchAsync("validate.run");
        var second = await fixture.Host.DispatchAsync("validate.run");

        var persistedSeed = ReadSampleSeed(fixture.Host.ProjectsRoot, fixture.ProjectId);

        Assert.Equal(persistedSeed, first.GetProperty("infSamplingTest").GetProperty("seed").GetInt64());
        Assert.Equal(persistedSeed, second.GetProperty("infSamplingTest").GetProperty("seed").GetInt64());
    }

    /// <summary>
    /// sampleSeed 欄位出現之前建立的舊案件，validate.run 要明確拒絕，不能改用固定種子繼續執行。
    /// 佈置方式：建立正常的 inline 案件後，移除 project.json 的 sampleSeed 欄位，並把設定檔版本改回第 1 版。
    /// </summary>
    [Fact]
    public async Task ValidateRun_LegacyProjectWithoutSampleSeed_RejectsAsOldProject()
    {
        using var host = new HandlerTestHost();
        var projectId = await InlineWorkbookProject.SetupAsync(host, builder => builder
            .WithColumns("傳票號碼", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標")
            .AddRow("JV-001", "2025-03-05", "1101", "現金", "借方", "100.00", 1)
            .AddRow("JV-001", "2025-03-05", "4101", "銷貨收入", "貸方", "100.00", 0));

        // 模擬較早版本的 JET 建立的案件：把 project.json 的 sampleSeed 與版本欄位一併移除。
        // 這種案件靠設定檔版本判斷。版本是現行版本卻缺抽樣欄位的設定檔算損壞，
        // 所以這裡另外把設定檔版本改成第 1 版。
        var path = Path.Combine(host.ProjectsRoot, projectId, "project.json");
        var node = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
        node.Remove("sampleSeed");
        node.Remove("sampleSeedVersion");
        node["schemaVersion"] = 1;
        await ProjectJsonEdits.WriteAllTextAsync(path, node.ToJsonString());

        var exception = await Assert.ThrowsAsync<JetActionException>(() =>
            host.DispatchAsync("validate.run"));

        Assert.Equal(JetErrorCodes.InvalidProjectSchema, exception.Code);
        // 訊息不寫檔名，也不寫缺了哪個設定，但要寫明刪除後重新建立。
        Assert.Equal(
            $"案件「{projectId}」是較早版本的 JET 建立的，目前版本無法開啟，請刪除後重新建立案件並匯入資料。",
            exception.Message);
    }

    [Theory]
    [InlineData(0L, 2)]
    [InlineData(10_000_000_000L, 2)]
    [InlineData(123_456L, 99)]
    public async Task ValidateRun_CorruptSeedValueOrVersionFailsWithoutRegeneration(
        long seed,
        int version)
    {
        using var host = new HandlerTestHost();
        var projectId = await InlineWorkbookProject.SetupAsync(host, builder => builder
            .WithColumns("傳票號碼", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標")
            .AddRow("JV-001", "2025-03-05", "1101", "現金", "借方", "100.00", 1)
            .AddRow("JV-001", "2025-03-05", "4101", "銷貨收入", "貸方", "100.00", 0));
        var path = Path.Combine(host.ProjectsRoot, projectId, "project.json");
        var node = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
        node["sampleSeed"] = seed;
        node["sampleSeedVersion"] = version;
        await ProjectJsonEdits.WriteAllTextAsync(path, node.ToJsonString());
        var damaged = await File.ReadAllTextAsync(path);

        var exception = await Assert.ThrowsAsync<JetActionException>(() =>
            host.DispatchAsync("validate.run"));

        Assert.Equal(JetErrorCodes.FileReadError, exception.Code);
        Assert.Equal(
            $"案件「{projectId}」設定檔中的抽樣設定已損壞，請從備份還原案件資料夾。",
            exception.Message);
        // 失敗後不重新產生抽樣種子，設定檔一字不改。
        Assert.Equal(damaged, await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task ValidateRun_VersionMarkerWithoutSeedFailsWithoutRegeneration()
    {
        using var host = new HandlerTestHost();
        var projectId = await InlineWorkbookProject.SetupAsync(host, builder => builder
            .WithColumns("傳票號碼", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標")
            .AddRow("JV-001", "2025-03-05", "1101", "現金", "借方", "100.00", 1)
            .AddRow("JV-001", "2025-03-05", "4101", "銷貨收入", "貸方", "100.00", 0));
        var path = Path.Combine(host.ProjectsRoot, projectId, "project.json");
        var node = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
        node.Remove("sampleSeed");
        node["sampleSeedVersion"] = JetAuditProgram.CurrentInfSamplingAlgorithmVersion;
        await ProjectJsonEdits.WriteAllTextAsync(path, node.ToJsonString());
        var damaged = await File.ReadAllTextAsync(path);

        var exception = await Assert.ThrowsAsync<JetActionException>(() =>
            host.DispatchAsync("validate.run"));

        Assert.Equal(JetErrorCodes.FileReadError, exception.Code);
        Assert.Equal(
            $"案件「{projectId}」設定檔中的抽樣設定已損壞，請從備份還原案件資料夾。",
            exception.Message);
        // 失敗後不補上抽樣種子，設定檔一字不改。
        Assert.Equal(damaged, await File.ReadAllTextAsync(path));
    }

    private static long ReadSampleSeed(string projectsRoot, string projectId)
    {
        using var doc = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(projectsRoot, projectId, "project.json")));
        return doc.RootElement.GetProperty("sampleSeed").GetInt64();
    }

    [Fact]
    public async Task ValidateRun_RunTwice_SamplesIdenticalKeys()
    {
        var first = await fixture.Host.DispatchAsync("validate.run");
        var second = await fixture.Host.DispatchAsync("validate.run");

        var firstResultId = first.GetProperty("resultRef").GetProperty("resultId").GetString()!;
        var secondResultId = second.GetProperty("resultRef").GetProperty("resultId").GetString()!;
        Assert.NotEqual(firstResultId, secondResultId);

        // 兩次執行抽中的 (voucher_number, line_item) 集合必須完全一致，抽樣才算可重現。
        var differing = await DemoProjectPipeline.QueryScalarAsync(
            fixture.Host, fixture.ProjectId,
            """
            SELECT COUNT(*) FROM (
                SELECT voucher_number, line_item FROM inf_sample WHERE result_id = @first
                EXCEPT
                SELECT voucher_number, line_item FROM inf_sample WHERE result_id = @second
            );
            """,
            ("@first", firstResultId), ("@second", secondResultId));

        Assert.Equal(0, differing);
    }

    [Fact]
    public async Task ValidateRun_DemoFixture_BlankRecordsBlankDescriptionsAndOutOfPeriodApproval()
    {
        // 示範 GL 刻意安排了兩種空值與期外情境：
        // (1)「空白摘要」種子的借方行摘要是空白，所以 blankDescription 命中數剛好等於這組種子的張數。
        // (2)「期末後核准」種子有 20 張，核准日 2026-01-15 在期末 2025-12-31 之後，每張 2 列，共 40 列核准日不在期間。
        // 科目編號與傳票號碼都完整，所以另外兩類空值都是 0。
        // 「核准日不在期間」以核准日判定，與舊版 JET 相同。
        var data = await fixture.Host.DispatchAsync("validate.run");

        var blankRecords = data.GetProperty("blankRecordsTest");
        Assert.Equal(DemoDataFactory.BlankDescriptionVouchers, blankRecords.GetProperty("blankDescriptionCount").GetInt64());
        Assert.Equal(0, blankRecords.GetProperty("blankAccountNumberCount").GetInt64()
            + blankRecords.GetProperty("blankVoucherNumberCount").GetInt64());
        // 核准日不在期間的列數，等於期末後核准種子的張數乘以每張 2 列。
        Assert.Equal(
            2L * DemoDataFactory.PrepPeriodApprovalVouchers,
            blankRecords.GetProperty("approvalDateNotInPeriodCount").GetInt64());
    }

    [Fact]
    public async Task ValidateRun_PersistsLatestResultForResume()
    {
        await fixture.Host.DispatchAsync("validate.run");

        var loaded = await fixture.Host.DispatchAsync(
            "project.load", JsonSerializer.Serialize(new { projectId = fixture.ProjectId }));

        var resumed = loaded.GetProperty("validationResult");
        var glRowCount =
            ((long)DemoDataFactory.GlVoucherCount - DemoDataFactory.OutOfPeriodVouchers)
            * DemoDataFactory.LinesPerVoucher;
        Assert.Equal(glRowCount, resumed.GetProperty("stats").GetProperty("glRowCount").GetInt64());
    }

    /// <summary>
    /// 回應的 voucherBalanceTest.unbalancedVouchers 與 blankRecordsTest.blankRows 要出現在 wire JSON，
    /// 內容與計數欄位（counts）都要和測試 GL 一致。
    /// </summary>
    [Fact]
    public async Task ValidateRun_WithUnbalancedAndBlankRows_ResponseContainsDetailLists()
    {
        using var host = new HandlerTestHost();
        await InlineWorkbookProject.SetupAsync(host, builder => builder
            // 欄：傳票號碼、傳票日期、科目代號、科目名稱、摘要、金額、借方旗標
            .WithColumns("傳票號碼", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標")
            // JV-001：借 300、貸 100，借貸不平，差額為 200（正值）
            .AddRow("JV-001", "2025-03-05", "1101", "現金",     "借方",   "300.00", 1)
            .AddRow("JV-001", "2025-03-05", "4101", "銷貨收入", "貸方",   "100.00", 0)
            // JV-002：借 50、貸 50，借貸平衡（不應出現在 unbalancedVouchers）
            .AddRow("JV-002", "2025-03-06", "1101", "現金",     "借方",   "50.00",  1)
            .AddRow("JV-002", "2025-03-06", "4101", "銷貨收入", "貸方",   "50.00",  0)
            // JV-003：科目編號空白，應出現在 blankRows 且 BlankAccountNumber=true
            .AddRow("JV-003", "2025-03-07", null,   null,       "空科目分錄", "10.00", 1)
            .AddRow("JV-003", "2025-03-07", "4101", "銷貨收入", "對方",   "10.00",  0));

        var data = await host.DispatchAsync("validate.run");

        // --- voucherBalanceTest ---
        var voucherBalance = data.GetProperty("voucherBalanceTest");
        // 純量欄位：不平傳票 1 張
        Assert.Equal(1, voucherBalance.GetProperty("unbalancedVoucherCount").GetInt64());
        // 明細清單：JV-001 出現在第 0 筆
        var unbalancedDocs = voucherBalance.GetProperty("unbalancedVouchers");
        Assert.True(unbalancedDocs.GetArrayLength() >= 1, "unbalancedVouchers 應至少有 1 筆");
        var firstDoc = unbalancedDocs[0];
        Assert.Equal("JV-001", firstDoc.GetProperty("voucherNumber").GetString());
        // debit=300.00, credit=100.00; scaled values are 3_000_000 and 1_000_000 (DefaultMoneyScale=10_000)
        // ToDisplay: 3_000_000/10_000=300.00, 1_000_000/10_000=100.00, diff=2_000_000/10_000=200.00
        Assert.Equal(300.00m, firstDoc.GetProperty("debit").GetDecimal());
        Assert.Equal(100.00m, firstDoc.GetProperty("credit").GetDecimal());
        Assert.Equal(200.00m, firstDoc.GetProperty("diff").GetDecimal());

        // --- blankRecordsTest ---
        var blankRecords = data.GetProperty("blankRecordsTest");
        // 純量欄位：科目空白至少 1 列（JV-003 那列）
        Assert.True(blankRecords.GetProperty("blankAccountNumberCount").GetInt64() >= 1);
        // 明細清單：至少 1 筆
        var blankRows = blankRecords.GetProperty("blankRows");
        Assert.True(blankRows.GetArrayLength() >= 1, "blankRows 應至少有 1 筆");
        var firstRow = blankRows[0];
        // blankRows 依 source_row_number、entry_id 排序。測試資料裡 JV-003 科目編號空白的那一列
        // 是工作簿第 6 列（標題列後第 5 筆），排在 JV-003 第 7 列之前，所以第一筆是 JV-003。
        Assert.Equal("JV-003", firstRow.GetProperty("voucherNumber").GetString());
        Assert.True(firstRow.TryGetProperty("accountNumber", out _),    "應有 accountNumber");
        Assert.True(firstRow.TryGetProperty("glDate", out _),       "應有 glDate");
        Assert.True(firstRow.TryGetProperty("description", out _),    "應有 description");
        // issues 是陣列，且包含 "accountNumber"（因為科目是空的）
        var issues = firstRow.GetProperty("issues");
        Assert.Equal(JsonValueKind.Array, issues.ValueKind);
        var issueValues = Enumerable.Range(0, issues.GetArrayLength())
            .Select(i => issues[i].GetString()!)
            .ToArray();
        Assert.Contains("accountNumber", issueValues);
    }
}
