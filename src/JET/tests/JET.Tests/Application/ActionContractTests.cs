using System.Text.Json;
using JET.Application;
using JET.Domain;
using JET.Tests.Architecture;
using JET.Tests.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 這組回應契約測試用手寫的語意斷言，把各 action 的回應形狀寫成可執行的測試。
/// 欄位被改名、拿掉、改型別或多出新欄位時，測試會失敗，由維護者確認這個變動是否預期，
/// 前端與 C# 之間的介面就不會在沒人察覺時改變。
///
/// 測試檢查欄位集合、型別與巢狀結構，不檢查屬性順序與實際數值。
/// validationResult 與 prescreenResult 內部的巢狀執行結果由各自 action 的契約測試檢查，project.load 只檢查外層結構。
/// 陣列元素的形狀只在陣列有資料時檢查，所以明細陣列（unbalancedVouchers、blankRows）另外用固定的 seed 確保有資料，元素形狀一定檢查得到。
/// </summary>
public sealed class ActionContractTests(DemoProjectFixture fixture) : IClassFixture<DemoProjectFixture>
{
    [Fact]
    public async Task ValidateRun_ResponseShape_IsLocked()
    {
        var data = await fixture.Host.DispatchAsync("validate.run");

        // 根層及巢狀都檢查精確形狀，包含有界的同號多日期摘要。
        JsonShape.HasExactKeys(data,
            "stats", "amountDistribution", "completenessTest", "voucherBalanceTest",
            "infSamplingTest", "blankRecordsTest", "populationSummary", "sourceQuality", "voucherNumberAcrossGlDates", "resultRef");

        var stats = JsonShape.Obj(data, "stats");
        JsonShape.HasExactKeys(stats,
            "glRowCount", "voucherCount", "totalDebit", "totalCredit", "net", "periodStart", "periodEnd");
        JsonShape.Number(stats, "glRowCount");
        JsonShape.Number(stats, "voucherCount");
        JsonShape.Number(stats, "totalDebit");
        JsonShape.Number(stats, "totalCredit");
        JsonShape.Number(stats, "net");
        JsonShape.Str(stats, "periodStart");
        JsonShape.Str(stats, "periodEnd");

        var populationSummary = JsonShape.Obj(data, "populationSummary");
        JsonShape.HasExactKeys(populationSummary, "raw", "gl", "excluded");
        var rawPopulation = JsonShape.Obj(populationSummary, "raw");
        JsonShape.HasExactKeys(rawPopulation, "rowCount", "totalDebit", "totalCredit");
        JsonShape.Number(rawPopulation, "rowCount");
        JsonShape.Number(rawPopulation, "totalDebit");
        JsonShape.Number(rawPopulation, "totalCredit");
        var glPopulation = JsonShape.Obj(populationSummary, "gl");
        JsonShape.HasExactKeys(
            glPopulation,
            "rowCount", "voucherCount", "totalDebit", "totalCredit", "net");
        JsonShape.Number(glPopulation, "rowCount");
        JsonShape.Number(glPopulation, "voucherCount");
        JsonShape.Number(glPopulation, "totalDebit");
        JsonShape.Number(glPopulation, "totalCredit");
        JsonShape.Number(glPopulation, "net");
        var excludedPopulation = JsonShape.Obj(populationSummary, "excluded");
        JsonShape.HasExactKeys(
            excludedPopulation,
            "rowCount", "byPeriodCount", "byPostingStatusCount");
        JsonShape.Number(excludedPopulation, "rowCount");
        JsonShape.Number(excludedPopulation, "byPeriodCount");
        JsonShape.Number(excludedPopulation, "byPostingStatusCount");

        var amountDistribution = JsonShape.Obj(data, "amountDistribution");
        JsonShape.HasExactKeys(amountDistribution, AmountDistributionWireKeys.Block);
        var amountBins = JsonShape.Arr(amountDistribution, "bins");
        Assert.Equal(AmountDistributionWireKeys.BinKeys.Length, amountBins.GetArrayLength());
        Assert.Equal(
            AmountDistributionWireKeys.BinKeys,
            amountBins.EnumerateArray()
                .Select(bin => bin.GetProperty("key").GetString())
                .ToArray());
        JsonShape.Element(amountBins, bin =>
        {
            JsonShape.HasExactKeys(bin, AmountDistributionWireKeys.BinRow);
            JsonShape.Str(bin, "key");
            JsonShape.Number(bin, "count");
            JsonShape.Number(bin, "ecdfPct", nullable: true);
        });

        var completeness = JsonShape.Obj(data, "completenessTest");
        JsonShape.HasExactKeys(
            completeness,
            "status", "naReason", "diffAccountCount", "diffAccounts", "storedTotals", "eligibility");
        JsonShape.Str(completeness, "status");
        JsonShape.Str(completeness, "naReason", nullable: true);
        JsonShape.Number(completeness, "diffAccountCount");
        JsonShape.Element(JsonShape.Arr(completeness, "diffAccounts"), e =>
        {
            JsonShape.HasExactKeys(e, "accountNumber", "accountName", "tbAmount", "glAmount", "diff", "notInTb");
            JsonShape.Str(e, "accountNumber");
            JsonShape.Str(e, "accountName", nullable: true);
            JsonShape.Number(e, "tbAmount");
            JsonShape.Number(e, "glAmount");
            JsonShape.Number(e, "diff");
            Assert.Contains(e.GetProperty("notInTb").ValueKind, new[] { JsonValueKind.True, JsonValueKind.False });
        });

        // 存入筆數與合計核對的 eligibleSource 與 gl 一律是固定的子物件，沒有這組數字時，所有欄位（含 match）都是 null。
        var storedTotals = JsonShape.Obj(completeness, "storedTotals");
        JsonShape.HasExactKeys(
            storedTotals,
            "eligibleSource", "gl", "rowCountMatch", "amountMatch");
        foreach (var population in new[]
                 {
                     JsonShape.Obj(storedTotals, "eligibleSource"),
                     JsonShape.Obj(storedTotals, "gl")
                 })
        {
            JsonShape.HasExactKeys(population, "rowCount", "totalDebit", "totalCredit");
            JsonShape.Number(population, "rowCount", nullable: true);
            JsonShape.Number(population, "totalDebit", nullable: true);
            JsonShape.Number(population, "totalCredit", nullable: true);
        }
        Assert.Contains(
            storedTotals.GetProperty("rowCountMatch").ValueKind,
            new[] { JsonValueKind.True, JsonValueKind.False, JsonValueKind.Null });
        Assert.Contains(
            storedTotals.GetProperty("amountMatch").ValueKind,
            new[] { JsonValueKind.True, JsonValueKind.False, JsonValueKind.Null });

        var eligibility = JsonShape.Obj(completeness, "eligibility");
        JsonShape.HasExactKeys(eligibility, "isEligible", "reason", "warning");
        Assert.Contains(
            eligibility.GetProperty("isEligible").ValueKind,
            new[] { JsonValueKind.True, JsonValueKind.False });
        JsonShape.Str(eligibility, "reason", nullable: true);
        JsonShape.Str(eligibility, "warning", nullable: true);

        var voucherBalance = JsonShape.Obj(data, "voucherBalanceTest");
        JsonShape.HasExactKeys(voucherBalance, "status", "unbalancedVoucherCount", "unbalancedVouchers");
        JsonShape.Str(voucherBalance, "status");
        JsonShape.Number(voucherBalance, "unbalancedVoucherCount");
        JsonShape.Arr(voucherBalance, "unbalancedVouchers"); // 元素形狀見 ValidateRun_DetailArrays

        var inf = JsonShape.Obj(data, "infSamplingTest");
        // 回應會帶回抽樣設定。
        JsonShape.HasExactKeys(inf, "status", "sampleSize", "requestedSampleSize", "seed");
        JsonShape.Str(inf, "status");
        JsonShape.Number(inf, "sampleSize");
        JsonShape.Number(inf, "seed");

        var blankRecords = JsonShape.Obj(data, "blankRecordsTest");
        // 傳票核准日不可用時「核准日不在期間」無法執行，回應帶一個原因欄。
        // 這個示範案件有配對傳票核准日，筆數仍是數字、原因是 null。
        JsonShape.HasExactKeys(blankRecords,
            "status", "blankAccountNumberCount", "blankVoucherNumberCount", "blankDescriptionCount", "approvalDateNotInPeriodCount",
            "approvalDateNotInPeriodNaReason", "blankRows");
        JsonShape.Str(blankRecords, "status");
        JsonShape.Number(blankRecords, "blankAccountNumberCount");
        JsonShape.Number(blankRecords, "blankVoucherNumberCount");
        JsonShape.Number(blankRecords, "blankDescriptionCount");
        JsonShape.Number(blankRecords, "approvalDateNotInPeriodCount");
        Assert.Equal(JsonValueKind.Null, blankRecords.GetProperty("approvalDateNotInPeriodNaReason").ValueKind);
        JsonShape.Arr(blankRecords, "blankRows"); // 元素形狀見 ValidateRun_DetailArrays

        var sourceQuality = JsonShape.Obj(data, "sourceQuality");
        JsonShape.HasExactKeys(sourceQuality, "findingCount", "sampleRows");
        JsonShape.Number(sourceQuality, "findingCount");
        JsonShape.Arr(sourceQuality, "sampleRows");

        var voucherNumberAcrossGlDates = JsonShape.Obj(data, "voucherNumberAcrossGlDates");
        JsonShape.HasExactKeys(voucherNumberAcrossGlDates, "voucherNumberCount", "entryCount");
        JsonShape.Number(voucherNumberAcrossGlDates, "voucherNumberCount");
        JsonShape.Number(voucherNumberAcrossGlDates, "entryCount");

        var resultRef = JsonShape.Obj(data, "resultRef");
        JsonShape.HasExactKeys(resultRef, "resultId", "generatedUtc", "logicVersion");
        JsonShape.Str(resultRef, "resultId");
        JsonShape.Str(resultRef, "generatedUtc");
        JsonShape.Str(resultRef, "logicVersion");
    }

    /// <summary>明細陣列以固定 seed 確保有資料，確實檢查借貸不平與空值明細的元素形狀。</summary>
    [Fact]
    public async Task ValidateRun_DetailArrays_ElementShapeIsLocked()
    {
        using var host = new HandlerTestHost();
        await InlineWorkbookProject.SetupAsync(host, builder => builder
            .WithColumns("傳票號碼", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標")
            .AddRow("JV-001", "2025-03-05", "1101", "現金", "借方", "300.00", 1)
            .AddRow("JV-001", "2025-03-05", "4101", "銷貨收入", "貸方", "100.00", 0)
            .AddRow("JV-003", "2025-03-07", null, null, "空科目", "10.00", 1)
            .AddRow("JV-003", "2025-03-07", "4101", "銷貨收入", "對方", "10.00", 0));

        var data = await host.DispatchAsync("validate.run");

        var unbalanced = JsonShape.Arr(data.GetProperty("voucherBalanceTest"), "unbalancedVouchers");
        Assert.True(unbalanced.GetArrayLength() >= 1, "seed 應產生不平傳票");
        JsonShape.Element(unbalanced, e =>
        {
            JsonShape.HasExactKeys(e, "voucherNumber", "debit", "credit", "diff");
            JsonShape.Str(e, "voucherNumber", nullable: true);
            JsonShape.Number(e, "debit");
            JsonShape.Number(e, "credit");
            JsonShape.Number(e, "diff");
        });

        var blankRows = JsonShape.Arr(data.GetProperty("blankRecordsTest"), "blankRows");
        Assert.True(blankRows.GetArrayLength() >= 1, "seed 應產生空值列");
        JsonShape.Element(blankRows, e =>
        {
            // 空值明細的每一列都帶傳票核准日，第四步「核准日不在期間」的明細才顯示得出來。
            JsonShape.HasExactKeys(e, "voucherNumber", "accountNumber", "glDate", "approvalDate", "description", "issues");
            JsonShape.Str(e, "voucherNumber", nullable: true);
            JsonShape.Str(e, "accountNumber", nullable: true);
            JsonShape.Str(e, "glDate", nullable: true);
            JsonShape.Str(e, "approvalDate", nullable: true);
            JsonShape.Str(e, "description", nullable: true);
            var issues = JsonShape.Arr(e, "issues");
            JsonShape.Element(issues, i => Assert.Equal(JsonValueKind.String, i.ValueKind));
        });
    }

    [Fact]
    public async Task PrescreenRun_ResponseShape_IsLocked()
    {
        var data = await fixture.Host.DispatchAsync("prescreen.run");

        JsonShape.HasExactKeys(data,
            "prepPeriodApproval", "suspiciousKeywords", "unexpectedAccountPair", "trailingZeros",
            "preparerSummary", "rareAccounts", "weekendActivity", "holidayActivity", "blankDescription",
            // 回溯過帳（backdatedPosting）是已停用的條件，回應沒有這一項。
            // 第四步照舊版沒有編製分錄較少的人員與使用較少的科目這兩條規則，回應沒有 rarePreparer、rareAccount 與 rareAccounts.rareAccountCount。
            "nonAuthorizedPreparer",
            "rulePeriod", "concentration", "positioning", "resultRef");

        foreach (var key in new[] { "prepPeriodApproval", "unexpectedAccountPair", "nonAuthorizedPreparer" })
        {
            var rule = JsonShape.Obj(data, key);
            JsonShape.HasExactKeys(rule, "status", "naReason", "count");
            JsonShape.Str(rule, "status");
            JsonShape.Str(rule, "naReason", nullable: true);
            JsonShape.Number(rule, "count");
        }

        foreach (var key in new[] { "suspiciousKeywords", "blankDescription" })
        {
            var rule = JsonShape.Obj(data, key);
            JsonShape.HasExactKeys(rule, "status", "count");
            JsonShape.Str(rule, "status");
            JsonShape.Number(rule, "count");
        }

        var trailing = JsonShape.Obj(data, "trailingZeros");
        JsonShape.HasExactKeys(trailing, "status", "count", "zerosThreshold");
        JsonShape.Str(trailing, "status");
        JsonShape.Number(trailing, "count");
        JsonShape.Number(trailing, "zerosThreshold");

        var preparerSummary = JsonShape.Obj(data, "preparerSummary");
        // preparers 最多 50 列，畫面與報告的人數用完整人數，所以回應帶 totalPreparerCount。
        JsonShape.HasExactKeys(preparerSummary, "status", "naReason", "totalPreparerCount", "preparers");
        JsonShape.Str(preparerSummary, "status");
        JsonShape.Str(preparerSummary, "naReason", nullable: true);
        JsonShape.Number(preparerSummary, "totalPreparerCount", nullable: true);
        JsonShape.Element(JsonShape.Arr(preparerSummary, "preparers"), e =>
        {
            JsonShape.HasExactKeys(e, "createdBy", "entryCount", "debitTotal", "creditTotal", "manualCount");
            JsonShape.Str(e, "createdBy", nullable: true);
            JsonShape.Number(e, "entryCount");
            JsonShape.Number(e, "debitTotal");
            JsonShape.Number(e, "creditTotal");
            JsonShape.Number(e, "manualCount");
        });

        var rareAccounts = JsonShape.Obj(data, "rareAccounts");
        // 回應不帶以整份 GL 計算的較少使用科目數，只帶全科目數與命中分錄列數。
        // 這裡檢查完整的欄位集合。
        JsonShape.HasExactKeys(rareAccounts, "status", "distinctAccountCount", "accounts");
        JsonShape.Str(rareAccounts, "status");
        JsonShape.Number(rareAccounts, "distinctAccountCount");
        JsonShape.Element(JsonShape.Arr(rareAccounts, "accounts"), e =>
        {
            JsonShape.HasExactKeys(e, "accountNumber", "accountName", "entryCount", "debitTotal", "creditTotal");
            JsonShape.Str(e, "accountNumber", nullable: true);
            JsonShape.Str(e, "accountName", nullable: true);
            JsonShape.Number(e, "entryCount");
            JsonShape.Number(e, "debitTotal");
            JsonShape.Number(e, "creditTotal");
        });

        // 週末與假日卡分開「整張卡無法執行」與「只檢查了總帳日期」，
        // 回應因此帶 approvalNaReason。
        foreach (var key in new[] { "weekendActivity", "holidayActivity" })
        {
            var rule = JsonShape.Obj(data, key);
            JsonShape.HasExactKeys(rule, "status", "naReason", "approvalNaReason", "postingCount", "approvalCount");
            JsonShape.Str(rule, "status");
            JsonShape.Str(rule, "naReason", nullable: true);
            JsonShape.Str(rule, "approvalNaReason", nullable: true);
            JsonShape.Number(rule, "postingCount");
            JsonShape.Number(rule, "approvalCount", nullable: true);
        }

        // rulePeriod 是預篩選規則的全期命中分布，列出每一條逐筆規則在整個查核期間的命中分錄數、命中傳票數與符合比例。
        // 規則無法執行時用 naReason 與可為 null 的數值表示，不另外加欄位，以免和既有的 status='na' 混淆。
        var rulePeriod = JsonShape.Obj(data, "rulePeriod");
        JsonShape.HasExactKeys(rulePeriod, RulePeriodWireKeys.Block);
        JsonShape.Number(rulePeriod, "population");
        JsonShape.Element(JsonShape.Arr(rulePeriod, "rules"), rule =>
        {
            JsonShape.HasExactKeys(rule, RulePeriodWireKeys.RuleRow);
            JsonShape.Str(rule, "key");
            JsonShape.Str(rule, "naReason", nullable: true);
            JsonShape.Number(rule, "hitLines", nullable: true);
            JsonShape.Number(rule, "hitVouchers", nullable: true);
            JsonShape.Number(rule, "ratePct", nullable: true);
        });

        // 集中度分析不適用時，preparers、rareAccounts、distinctAccountCount 都是 null，所以三者的型別都允許 null。
        // 示範案件有配對編製人員，這裡測的是有值的情形。
        var concentration = JsonShape.Obj(data, "concentration");
        JsonShape.HasExactKeys(
            concentration, "status", "naReason", "preparers", "rareAccounts", "distinctAccountCount");
        JsonShape.Str(concentration, "status");
        JsonShape.Str(concentration, "naReason", nullable: true);
        JsonShape.Number(concentration, "distinctAccountCount", nullable: true);

        var preparers = JsonShape.Obj(concentration, "preparers", nullable: true);
        JsonShape.HasExactKeys(
            preparers, "top", "othersEntryCount", "totalPreparerCount", "totalEntryCount", "top5SharePct");
        JsonShape.Number(preparers, "othersEntryCount");
        JsonShape.Number(preparers, "totalPreparerCount");
        JsonShape.Number(preparers, "totalEntryCount");
        JsonShape.Number(preparers, "top5SharePct", nullable: true);
        JsonShape.Element(JsonShape.Arr(preparers, "top"), e =>
        {
            JsonShape.HasExactKeys(e, "createdBy", "entryCount", "manualCount", "cumulativePct");
            JsonShape.Str(e, "createdBy", nullable: true);
            JsonShape.Number(e, "entryCount");
            JsonShape.Number(e, "manualCount");
            JsonShape.Number(e, "cumulativePct", nullable: true);
        });
        JsonShape.Element(JsonShape.Arr(concentration, "rareAccounts"), e =>
        {
            JsonShape.HasExactKeys(e, "accountNumber", "accountName", "entryCount");
            JsonShape.Str(e, "accountNumber", nullable: true);
            JsonShape.Str(e, "accountName", nullable: true);
            JsonShape.Number(e, "entryCount");
        });

        var positioning = JsonShape.Obj(data, "positioning");
        JsonShape.HasExactKeys(
            positioning,
            "aggregateGuidance",
            "signalGuidance",
            "reportGuidance");
        Assert.Equal(
            "查看編製人員與較少使用科目的分錄筆數及金額。",
            positioning.GetProperty("aggregateGuidance").GetString());
        Assert.Equal(
            "符合條件的分錄供初步查核",
            positioning.GetProperty("signalGuidance").GetString());
        Assert.Equal(
            "可在此產生預篩選報告，或在匯出底稿時一併產生。",
            positioning.GetProperty("reportGuidance").GetString());

        var resultRef = JsonShape.Obj(data, "resultRef");
        JsonShape.HasExactKeys(resultRef, "resultId", "generatedUtc", "logicVersion");
        JsonShape.Str(resultRef, "resultId");
        JsonShape.Str(resultRef, "generatedUtc");
        JsonShape.Str(resultRef, "logicVersion");
    }

    [Fact]
    public async Task FilterPreview_ResponseShape_IsLocked()
    {
        // 廣域條件（|金額| ≥ 0）一定有命中，previewRows 不會是空的，才檢查得到元素形狀。
        var payload = JsonSerializer.Serialize(new
        {
            scenario = new
            {
                name = "契約鎖預覽",
                rationale = "契約鎖測試用情境",
                groups = new[]
                {
                    new { join = "AND", conditions = new[] { new { join = "AND", type = "fieldValue", field = "amount", @operator = "greaterThanOrEqual", value = "0", amountBasis = "absolute" } } }
                }
            }
        });

        var data = await fixture.Host.DispatchAsync("filter.preview", payload);

        JsonShape.HasExactKeys(data, "scenario");
        var scenario = JsonShape.Obj(data, "scenario");
        // 畫面要分開顯示傳票數量與分錄筆數，並和條件篩選報告同一個口徑，所以每個情境另回
        // summaryRowCount 與 countsWholeVoucherRows。
        JsonShape.HasExactKeys(scenario, "name", "populationScope", "count", "voucherCount", "summaryRowCount", "countsWholeVoucherRows", "previewRows");
        JsonShape.Str(scenario, "name");
        JsonShape.Str(scenario, "populationScope");
        Assert.Equal(GlPopulationScopeValues.AuditPeriod, scenario.GetProperty("populationScope").GetString());
        JsonShape.Number(scenario, "count");
        JsonShape.Number(scenario, "voucherCount");
        JsonShape.Number(scenario, "summaryRowCount");
        // 這個情境不是只用「未預期借貸組合」，分錄筆數就是直接符合條件的列數。
        Assert.Equal(JsonValueKind.False, scenario.GetProperty("countsWholeVoucherRows").ValueKind);
        Assert.Equal(scenario.GetProperty("count").GetInt64(), scenario.GetProperty("summaryRowCount").GetInt64());
        var previewRows = JsonShape.Arr(scenario, "previewRows");
        Assert.True(previewRows.GetArrayLength() >= 1, "廣域條件應命中至少一列");
        JsonShape.Element(previewRows, e =>
        {
            JsonShape.HasExactKeys(e,
                "voucherNumber", "lineItem", "glDate", "accountNumber", "accountName",
                "description", "amount", "drCr");
            JsonShape.Str(e, "voucherNumber", nullable: true);
            JsonShape.Str(e, "lineItem", nullable: true);
            JsonShape.Str(e, "glDate", nullable: true);
            JsonShape.Str(e, "accountNumber", nullable: true);
            JsonShape.Str(e, "accountName", nullable: true);
            JsonShape.Str(e, "description", nullable: true);
            JsonShape.Number(e, "amount");
            JsonShape.Str(e, "drCr");
        });
    }

    [Fact]
    public async Task FilterCommit_ResponseShape_IsLocked()
    {
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host);

        var data = await host.DispatchAsync("filter.commit", JsonSerializer.Serialize(new
        {
            scenarios = new[]
            {
                new
                {
                    name = "契約鎖情境",
                    rationale = "確認 revision 回應契約",
                    groups = new[]
                    {
                        new
                        {
                            join = "AND",
                            conditions = new[] { new { join = "AND", type = "drCrOnly", drCr = "debit" } }
                        }
                    }
                }
            }
        }));

        JsonShape.HasExactKeys(data, "ok", "savedCount", "scenarios", "resultRef");
        Assert.Equal(JsonValueKind.True, data.GetProperty("ok").ValueKind);
        JsonShape.Number(data, "savedCount");
        JsonShape.Element(JsonShape.Arr(data, "scenarios"), scenario =>
        {
            JsonShape.HasExactKeys(
                scenario,
                "source", "name", "rationale", "groups", "populationScope", "savedUtc");
            JsonShape.Str(scenario, "source", nullable: true);
            JsonShape.Str(scenario, "name");
            JsonShape.Str(scenario, "rationale");
            JsonShape.Arr(scenario, "groups");
            JsonShape.Str(scenario, "populationScope");
            JsonShape.Str(scenario, "savedUtc");
        });
        var resultRef = JsonShape.Obj(data, "resultRef");
        JsonShape.HasExactKeys(resultRef, "revision", "generatedUtc", "logicVersion", "populationScope");
        JsonShape.Str(resultRef, "revision");
        JsonShape.Str(resultRef, "generatedUtc");
        JsonShape.Str(resultRef, "logicVersion");
        JsonShape.Str(resultRef, "populationScope");
        Assert.Equal(GlPopulationScopeValues.AuditPeriod, resultRef.GetProperty("populationScope").GetString());
    }

    [Fact]
    public async Task QueryDataPreview_ResponseShape_IsLocked()
    {
        // 資料預覽的 wire key 與型別名稱用同一套資料名稱。
        var data = await fixture.Host.DispatchAsync(
            "query.dataPreview", JsonSerializer.Serialize(new { dataset = "gl" }));

        // 資料預覽依欄位配對列出欄位，欄名和報告上的配對後欄位名稱相同。回應另帶 columnDetails，
        // 依 columns 的順序寫出每欄的名稱與型別。
        JsonShape.HasExactKeys(data, "dataset", "columns", "columnDetails", "rows", "totalCount", "stats");
        JsonShape.Str(data, "dataset");
        JsonShape.Number(data, "totalCount");
        JsonShape.Element(JsonShape.Arr(data, "columns"), c => Assert.Equal(JsonValueKind.String, c.ValueKind));
        JsonShape.Element(JsonShape.Arr(data, "columnDetails"), detail =>
        {
            JsonShape.HasExactKeys(detail, "key", "label", "valueType");
            JsonShape.Str(detail, "key");
            JsonShape.Str(detail, "label");
            Assert.Contains(detail.GetProperty("valueType").GetString(), new[] { "text", "date", "amount" });
        });
        Assert.Equal(
            data.GetProperty("columns").EnumerateArray().Select(column => column.GetString()),
            data.GetProperty("columnDetails").EnumerateArray().Select(detail => detail.GetProperty("key").GetString()));
        JsonShape.Element(JsonShape.Arr(data, "rows"), r => Assert.Equal(JsonValueKind.Array, r.ValueKind));

        // gl（GL）一律帶 stats（不為 null）。
        // 資料預覽的金額固定顯示四位小數，所以統計列的金額照存下的值用字串傳送，畫面補足四位小數時不經過浮點數。
        var stats = JsonShape.Obj(data, "stats");
        JsonShape.HasExactKeys(stats, "amountAbsMin", "amountAbsMax", "glDateMin", "glDateMax", "voucherCount");
        JsonShape.Str(stats, "amountAbsMin");
        JsonShape.Str(stats, "amountAbsMax");
        JsonShape.Str(stats, "glDateMin", nullable: true);
        JsonShape.Str(stats, "glDateMax", nullable: true);
        JsonShape.Number(stats, "voucherCount");
    }

    [Fact]
    public async Task QueryDataPreview_GlExcludedResponseShape_IsLocked()
    {
        var data = await fixture.Host.DispatchAsync(
            "query.dataPreview", JsonSerializer.Serialize(new { dataset = "glExcluded", limit = 1 }));

        // 資料預覽依欄位配對列出欄位。示範案件配對了傳票核准日、傳票建立人員與人工或自動分錄，
        // 沒有配對過帳狀態，所以列出核心八欄、這三欄與未納入原因，共十二欄，回應另帶 columnDetails。
        JsonShape.HasExactKeys(data, "dataset", "columns", "columnDetails", "rows", "totalCount", "stats");
        Assert.Equal(
            [
                "voucherNumber", "lineItem", "glDate", "accountNumber", "accountName",
                "description", "amount", "drCr", "approvalDate", "createdBy", "manualAuto", "exclusionReason"
            ],
            data.GetProperty("columns").EnumerateArray().Select(column => column.GetString()!).ToArray());
        JsonShape.Number(data, "totalCount");
        JsonShape.Element(JsonShape.Arr(data, "rows"), row =>
        {
            Assert.Equal(JsonValueKind.Array, row.ValueKind);
            Assert.Equal(12, row.GetArrayLength());
            Assert.All(
                row.EnumerateArray(),
                cell => Assert.True(cell.ValueKind is JsonValueKind.String or JsonValueKind.Null));
        });

        // 日期不符分成四種原因，統計共五個計數。
        var stats = JsonShape.Obj(data, "stats");
        JsonShape.HasExactKeys(
            stats, "blankGlDateCount", "unrecognizedGlDateCount", "beforePeriodCount", "afterPeriodCount", "postingStatusCount");
        JsonShape.Number(stats, "blankGlDateCount");
        JsonShape.Number(stats, "unrecognizedGlDateCount");
        JsonShape.Number(stats, "beforePeriodCount");
        JsonShape.Number(stats, "afterPeriodCount");
        JsonShape.Number(stats, "postingStatusCount");
    }

    [Fact]
    public async Task ProjectLoad_EnvelopeShape_IsLocked()
    {
        using var host = new HandlerTestHost();
        var context = await DemoProjectPipeline.SetupAsync(host);
        // 先執行一次 validate 與 prescreen，讓 validationResult 與 prescreenResult 都是物件而非 null。
        var validation = await host.DispatchAsync("validate.run");
        await host.DispatchAsync("prescreen.run");
        // 先產生至少一筆正式報告，project.load 的報告元素形狀（含 fileState）才檢查得到。
        // 科目配對範本是工作檔，不會出現在 reports。
        await host.DispatchAsync(
            "export.validationReports",
            JsonSerializer.Serialize(new
            {
                resultId = validation.GetProperty("resultRef").GetProperty("resultId").GetString()
            }));
        await host.DispatchAsync("filter.commit", JsonSerializer.Serialize(new
        {
            scenarios = new[]
            {
                new
                {
                    name = "project.load 契約鎖情境",
                    rationale = "鎖定情境摘要元素形狀",
                    groups = new[]
                    {
                        new
                        {
                            join = "AND",
                            conditions = new[] { new { join = "AND", type = "drCrOnly", drCr = "debit" } }
                        }
                    }
                }
            }
        }));

        var data = await host.DispatchAsync(
            "project.load", JsonSerializer.Serialize(new { projectId = context.ProjectId }));

        // previousMapping 在重新匯入後還沒重新確認時，帶回上次確認的配對當草稿。
        JsonShape.HasExactKeys(data,
            "project", "mapping", "previousMapping", "accountCategory", "staleState",
            "importState", "validationResult", "prescreenResult", "filterScenarios",
            "filterResultRef", "filterScenarioCheck", "reports", "settingsRestored",
            "infSampling", "suspiciousKeywordDefaults", "fieldValueOptions");
        JsonShape.Obj(data, "project");
        // 設定檔沒有在 JET 以外被改過，沒有要改回的項目。
        Assert.Empty(JsonShape.Arr(data, "settingsRestored").EnumerateArray());
        // 第四步的抽樣筆數與第五步預填的摘要關鍵字由後端提供，畫面不另存一份。
        var infSampling = JsonShape.Obj(data, "infSampling");
        JsonShape.HasExactKeys(infSampling, "defaultSampleSize", "maximumSampleSize");
        Assert.Equal(59, infSampling.GetProperty("defaultSampleSize").GetInt32());
        Assert.Equal(1048524, infSampling.GetProperty("maximumSampleSize").GetInt32());
        Assert.Equal(
            SuspiciousKeywordDefaults.Defaults,
            JsonShape.Arr(data, "suspiciousKeywordDefaults").EnumerateArray().Select(static word => word.GetString()!).ToArray());
        // 前端合成案件與正式開啟案件使用相同的比較方式、提示和金額基準。
        var options = JsonShape.Obj(data, "fieldValueOptions");
        var expected = JsonElement.Parse(File.ReadAllText(TestRepositoryPaths.Fixture("field-value-options.json")));
        Assert.True(JsonElement.DeepEquals(expected, options), "第五步比較規則與前端測試夾具不同。");
        // 兩側都有有效配對時不帶上次的配對。
        var previousMapping = JsonShape.Obj(data, "previousMapping");
        JsonShape.HasExactKeys(previousMapping, "gl", "tb");
        Assert.Equal(JsonValueKind.Null, previousMapping.GetProperty("gl").ValueKind);
        Assert.Equal(JsonValueKind.Null, previousMapping.GetProperty("tb").ValueKind);
        var mapping = JsonShape.Obj(data, "mapping");
        var glMapping = JsonShape.Obj(mapping, "gl");
        // availableGlFields：前端依後端算好的可用欄位停用第五步的入口。
        // fillDownFields 與 fillDownCount：確認配對時往下填補空白的欄位與格數，跟著配對一起儲存，重開案件後第三步摘要也列得出來。
        JsonShape.HasExactKeys(
            glMapping,
            "mapping", "amountMode", "approvalDateMode", "postingStatusPolicy",
            "manualAutoPolicy", "projectedRowCount", "rdeFields", "fillDownFields", "fillDownCount", "sourceBatchId", "committedUtc", "availableGlFields",
            // neverBlankGlFields：第五步依後端算好的清單，不替 GL 中一定有值的欄位提供「空白」的比較方式。
            "neverBlankGlFields",
            // zerosThreshold：尾數 0 的個數照舊版由 GL 算出，第四步卡片與第五步「尾數連續多個 0」的預設讀這裡。
            "zerosThreshold",
            // dateNotices：確認配對時的日期提醒隨配對存在案件資料庫，重開案件後第三步也列得出來。
            "dateNotices");
        Assert.Equal(JsonValueKind.Array, glMapping.GetProperty("dateNotices").ValueKind);
        JsonShape.Element(JsonShape.Arr(glMapping, "fillDownFields"), field =>
            Assert.Equal(JsonValueKind.String, field.ValueKind));
        Assert.Equal(JsonValueKind.Number, glMapping.GetProperty("fillDownCount").ValueKind);
        Assert.Equal(JsonValueKind.Number, glMapping.GetProperty("zerosThreshold").ValueKind);
        JsonShape.Element(JsonShape.Arr(glMapping, "availableGlFields"), field =>
            Assert.Equal(JsonValueKind.String, field.ValueKind));
        Assert.Contains("amount", JsonShape.Arr(glMapping, "neverBlankGlFields").EnumerateArray().Select(static field => field.GetString()));
        Assert.Contains("glDate", JsonShape.Arr(glMapping, "neverBlankGlFields").EnumerateArray().Select(static field => field.GetString()));
        var tbMapping = JsonShape.Obj(mapping, "tb");
        JsonShape.HasExactKeys(
            tbMapping, "mapping", "changeMode", "projectedRowCount", "sourceBatchId", "committedUtc");
        // projectedRowCount：重新開啟案件後，第三步摘要照樣顯示 GL 與 TB 的筆數。
        Assert.Equal(JsonValueKind.Number, glMapping.GetProperty("projectedRowCount").ValueKind);
        Assert.Equal(JsonValueKind.Number, tbMapping.GetProperty("projectedRowCount").ValueKind);

        var categorySnapshot = JsonShape.Obj(data, "accountCategory");
        JsonShape.HasExactKeys(categorySnapshot, "revision", "categories");
        Assert.Equal(1, categorySnapshot.GetProperty("revision").GetInt32());
        JsonShape.Element(JsonShape.Arr(categorySnapshot, "categories"), category =>
            JsonShape.HasExactKeys(
                category, "categoryId", "label", "ordinal", "semanticRole", "isBuiltIn", "parentCategoryId"));
        var staleState = JsonShape.Obj(data, "staleState");
        JsonShape.HasExactKeys(staleState, "validation", "prescreen", "filter");
        Assert.Equal(JsonValueKind.False, staleState.GetProperty("validation").ValueKind);
        Assert.Equal(JsonValueKind.False, staleState.GetProperty("prescreen").ValueKind);
        Assert.Equal(JsonValueKind.False, staleState.GetProperty("filter").ValueKind);
        var importState = JsonShape.Obj(data, "importState");
        var calendar = JsonShape.Obj(importState, "calendar");
        JsonShape.HasExactKeys(
            calendar,
            "holidayCount", "makeupDayCount", "calendarImported",
            "nonWorkingDays", "nonWorkingDaysConfigured");
        JsonShape.Number(calendar, "holidayCount");
        JsonShape.Number(calendar, "makeupDayCount");
        JsonShape.Arr(calendar, "nonWorkingDays");
        Assert.Equal(JsonValueKind.True, calendar.GetProperty("calendarImported").ValueKind);
        Assert.Equal(JsonValueKind.False, calendar.GetProperty("nonWorkingDaysConfigured").ValueKind);
        JsonShape.Element(JsonShape.Arr(data, "filterScenarios"), scenario =>
        {
            JsonShape.HasExactKeys(
                scenario,
                "source", "name", "rationale", "groups", "populationScope", "savedUtc");
            JsonShape.Str(scenario, "source", nullable: true);
            JsonShape.Str(scenario, "name");
            JsonShape.Str(scenario, "rationale");
            JsonShape.Arr(scenario, "groups");
            JsonShape.Str(scenario, "populationScope");
            JsonShape.Str(scenario, "savedUtc");
        });
        var reports = JsonShape.Arr(data, "reports");
        Assert.True(reports.GetArrayLength() >= 1, "契約鎖 seed 應有正式報告");
        JsonShape.Element(reports, report =>
        {
            JsonShape.HasExactKeys(
                report,
                "reportId", "kind", "fileName", "fullPath", "generatedUtc", "bytes", "fileState", "sourceRef", "stale");
            JsonShape.Str(report, "fileState");
            var sourceRef = JsonShape.Obj(report, "sourceRef");
            JsonShape.HasExactKeys(
                sourceRef, "validationResultId", "prescreenResultId", "scenarioRevision", "scenarioPositions", "filterDataRevision");
        });
        var filterResultRef = data.GetProperty("filterResultRef");
        Assert.Contains(filterResultRef.ValueKind, new[] { JsonValueKind.Null, JsonValueKind.Object });
        // 開啟案件時用目前規則檢查已儲存情境的結果。這個 seed 已是目前版本，所以是 current。
        var scenarioCheck = JsonShape.Obj(data, "filterScenarioCheck");
        JsonShape.HasExactKeys(scenarioCheck, "status", "recalculatedCount", "problems");
        Assert.Equal("current", scenarioCheck.GetProperty("status").GetString());
        Assert.Equal(0, scenarioCheck.GetProperty("recalculatedCount").GetInt32());
        Assert.Equal(0, JsonShape.Arr(scenarioCheck, "problems").GetArrayLength());

        // validationResult 與 prescreenResult 各自是 null 或物件，內部的執行結果形狀由各自 action 的契約測試檢查。
        JsonShape.Obj(data, "validationResult", nullable: true);
        JsonShape.Obj(data, "prescreenResult", nullable: true);
    }

    [Fact]
    public async Task ProjectListLocal_ResponseShape_IsLocked()
    {
        // 用獨立的 host 建立單一 SQLite 案件，檢查 project.listLocal 的外層結構與本機案件條目的形狀。
        // 頂層只有 projects，每個條目有九個鍵。
        using var host = new HandlerTestHost();
        await host.DispatchAsync("project.create", """
            { "projectCode": "CONTRACT-1", "clientName": "E", "operatorId": "op",
              "periodStart": "2024-01-01", "periodEnd": "2024-12-31" }
            """);

        var data = await host.DispatchAsync("project.listLocal");

        JsonShape.HasExactKeys(data, "projects");

        // 本機案件條目恰有九個鍵。
        var projects = JsonShape.Arr(data, "projects");
        Assert.True(projects.GetArrayLength() >= 1);
        JsonShape.Element(projects, e => JsonShape.HasExactKeys(e,
            "projectId", "projectCode", "clientName", "periodStart", "periodEnd",
            "createdUtc", "currentStep", "databaseProvider", "lastOpenedUtc"));
    }

    [Fact]
    public async Task SystemWhoAmI_ResponseShape_IsLocked()
    {
        // 身分徽章的回應恰好有兩個鍵，principal 與 shortName 都是字串。
        using var host = new HandlerTestHost();

        var data = await host.DispatchAsync("system.whoAmI");

        JsonShape.HasExactKeys(data, "principal", "shortName");
        JsonShape.Str(data, "principal");
        JsonShape.Str(data, "shortName");
    }

    [Fact]
    public async Task QueryCompletenessDiffPage_ResponseShape_IsLocked()
    {
        var data = await fixture.Host.DispatchAsync("query.completenessDiffPage",
            JsonSerializer.Serialize(new { pageSize = 200 }));
        // 每一頁都要回傳完整的查詢總數，畫面才算得出頁數。
        JsonShape.HasExactKeys(data, "rows", "nextCursor", "totalCount");
        JsonShape.Number(data, "totalCount");
        JsonShape.Element(JsonShape.Arr(data, "rows"), e =>
            JsonShape.HasExactKeys(e, "accountNumber", "accountName", "tbAmount", "glAmount", "diff", "notInTb"));
    }

    [Fact]
    public async Task QueryVoucherBalancePage_ResponseShape_IsLocked()
    {
        var data = await fixture.Host.DispatchAsync("query.voucherBalancePage",
            JsonSerializer.Serialize(new { pageSize = 200 }));
        // 每一頁都要回傳完整的查詢總數，畫面才算得出頁數。
        JsonShape.HasExactKeys(data, "rows", "nextCursor", "totalCount");
        JsonShape.Number(data, "totalCount");
        JsonShape.Element(JsonShape.Arr(data, "rows"), e =>
            JsonShape.HasExactKeys(e, "voucherNumber", "debit", "credit", "diff"));
    }

    [Fact]
    public async Task QueryBlankRecordsPage_ResponseShape_IsLocked()
    {
        var data = await fixture.Host.DispatchAsync("query.blankRecordsPage",
            JsonSerializer.Serialize(new { category = "blankDescription", pageSize = 200 }));
        // 每一頁都要回傳完整的查詢總數，畫面才算得出頁數。
        JsonShape.HasExactKeys(data, "rows", "nextCursor", "totalCount");
        JsonShape.Number(data, "totalCount");
        // 每一列都帶傳票核准日。
        JsonShape.Element(JsonShape.Arr(data, "rows"), e =>
            // 「核准日不在期間」裡讀不成日期的核准日另帶來源原文 approvalDateRawValue，其他類別是 null。
            JsonShape.HasExactKeys(e, "voucherNumber", "accountNumber", "glDate", "approvalDate", "approvalDateRawValue", "description"));
    }

    [Fact]
    public async Task QueryFilterHitsPage_ResponseShape_IsLocked()
    {
        // 先提交一個示範 GL 確有命中的情境（nonAuthorizedPreparer），確保 rows 非空且能檢查元素鍵集合。
        await fixture.Host.DispatchAsync("filter.commit", JsonSerializer.Serialize(new
        {
            scenarios = new[] { new {
                name = "非授權編製人員", rationale = "contract",
                groups = new[] { new { join = "and", conditions = new[] {
                    // 用示範資料裡整張傳票兩列皆命中的非授權編製人員。
                    new { join = "and", type = "prescreen", prescreenKey = "nonAuthorizedPreparer" } } } } } }
        }));

        var data = await fixture.Host.DispatchAsync("query.filterHitsPage",
            JsonSerializer.Serialize(new { scenarioPosition = 1, pageSize = 200 }));
        // 每一頁都要回傳完整的查詢總數，畫面才算得出頁數。
        JsonShape.HasExactKeys(data, "columns", "rows", "nextCursor", "totalCount");
        JsonShape.Number(data, "totalCount");
        var columns = JsonShape.Arr(data, "columns");
        Assert.Equal(
            ["voucherNumber", "lineItem", "glDate", "accountNumber", "accountName", "amount", "drCr", "description"],
            columns.EnumerateArray().Select(column => column.GetProperty("key").GetString()!).ToArray());
        JsonShape.Element(columns, column =>
        {
            // 固定欄位都帶 sortable。
            JsonShape.HasExactKeys(column, "key", "label", "valueType", "isCustom", "sortable");
            JsonShape.Str(column, "key");
            JsonShape.Str(column, "label");
            JsonShape.Str(column, "valueType");
            Assert.False(column.GetProperty("isCustom").GetBoolean());
            Assert.True(column.GetProperty("sortable").GetBoolean());
        });
        JsonShape.Element(JsonShape.Arr(data, "rows"), e =>
            JsonShape.HasExactKeys(
                e, "voucherNumber", "lineItem", "glDate", "accountNumber",
                "accountName", "amount", "drCr", "description", "customValues"));
    }

    [Fact]
    public async Task QueryHighRiskSummaryScenarios_ResponseShape_IsLocked()
    {
        // 先提交一個示範 GL 確有命中的情境（nonAuthorizedPreparer），確保 scenarios 非空且能檢查元素鍵集合。
        await fixture.Host.DispatchAsync("filter.commit", JsonSerializer.Serialize(new
        {
            scenarios = new[] { new {
                name = "非授權編製人員", rationale = "contract",
                groups = new[] { new { join = "and", conditions = new[] {
                    // 用示範資料裡整張傳票兩列皆命中的非授權編製人員。
                    new { join = "and", type = "prescreen", prescreenKey = "nonAuthorizedPreparer" } } } } } }
        }));

        var data = await fixture.Host.DispatchAsync("query.highRiskSummaryScenarios");
        JsonShape.HasExactKeys(data, "scenarios");
        var scenarios = JsonShape.Arr(data, "scenarios");
        Assert.True(scenarios.GetArrayLength() >= 1, "已 commit 情境,scenarios 應非空");
        JsonShape.Element(scenarios, e =>
        {
            // 每個情境另回 summaryRowCount 與 countsWholeVoucherRows，原因同 filter.preview。
            JsonShape.HasExactKeys(e, "position", "name", "voucherHitCount", "rowHitCount", "summaryRowCount", "countsWholeVoucherRows");
            JsonShape.Number(e, "position");
            JsonShape.Str(e, "name");
            JsonShape.Number(e, "voucherHitCount");
            JsonShape.Number(e, "rowHitCount");
            JsonShape.Number(e, "summaryRowCount");
            // 非授權編製人員不是只用「未預期借貸組合」的情境，分錄筆數就是直接命中列數。
            Assert.Equal(JsonValueKind.False, e.GetProperty("countsWholeVoucherRows").ValueKind);
            Assert.Equal(e.GetProperty("rowHitCount").GetInt64(), e.GetProperty("summaryRowCount").GetInt64());
        });
    }

    [Fact]
    public async Task QueryHighRiskSummaryVoucherPage_ResponseShape_IsLocked()
    {
        // 先提交一個示範 GL 確有命中的情境（nonAuthorizedPreparer），確保 rows 非空且能檢查元素鍵集合。
        await fixture.Host.DispatchAsync("filter.commit", JsonSerializer.Serialize(new
        {
            scenarios = new[] { new {
                name = "非授權編製人員", rationale = "contract",
                groups = new[] { new { join = "and", conditions = new[] {
                    // 用示範資料裡整張傳票兩列皆命中的非授權編製人員。
                    new { join = "and", type = "prescreen", prescreenKey = "nonAuthorizedPreparer" } } } } } }
        }));

        var data = await fixture.Host.DispatchAsync("query.highRiskSummaryVoucherPage",
            JsonSerializer.Serialize(new { pageSize = 200 }));
        // 每一頁都要回傳完整的查詢總數，畫面才算得出頁數。
        JsonShape.HasExactKeys(data, "rows", "nextCursor", "totalCount");
        JsonShape.Number(data, "totalCount");
        var rows = JsonShape.Arr(data, "rows");
        Assert.True(rows.GetArrayLength() >= 1, "已 commit 命中情境,rows 應非空");
        JsonShape.Element(rows, e =>
        {
            JsonShape.HasExactKeys(
                e, "voucherNumber", "glDate", "createdBy", "voucherTotal", "matchedPositions");
            JsonShape.Number(e, "voucherTotal");
            var positions = JsonShape.Arr(e, "matchedPositions");
            JsonShape.Element(positions, p => Assert.Equal(JsonValueKind.Number, p.ValueKind));
        });
    }

    [Fact]
    public async Task QueryInfSamplePage_ResponseShape_IsLocked()
    {
        // 先執行 validate.run 寫入 INF 樣本，確保 rows 非空且能檢查元素鍵集合。
        await fixture.Host.DispatchAsync("validate.run");

        var data = await fixture.Host.DispatchAsync("query.infSamplePage",
            JsonSerializer.Serialize(new { pageSize = 200 }));
        // 每一頁都要回傳完整的查詢總數，畫面才算得出頁數。
        JsonShape.HasExactKeys(data, "columns", "rows", "nextCursor", "totalCount");
        JsonShape.Number(data, "totalCount");
        var columns = JsonShape.Arr(data, "columns");
        Assert.Equal(
            ["voucherNumber", "accountNumber", "accountName", "debit", "credit", "glDate",
                "approvalDate", "createdBy", "approvedBy", "description"],
            columns.EnumerateArray().Select(column => column.GetProperty("key").GetString()!).ToArray());
        JsonShape.Element(columns, column =>
        {
            // 固定欄位都帶 sortable。
            JsonShape.HasExactKeys(column, "key", "label", "valueType", "isCustom", "sortable");
            JsonShape.Str(column, "key");
            JsonShape.Str(column, "label");
            JsonShape.Str(column, "valueType");
            Assert.False(column.GetProperty("isCustom").GetBoolean());
            Assert.True(column.GetProperty("sortable").GetBoolean());
        });
        JsonShape.Element(JsonShape.Arr(data, "rows"), e =>
            JsonShape.HasExactKeys(
                e, "voucherNumber", "accountNumber", "accountName", "debit", "credit",
                "glDate", "approvalDate", "createdBy", "approvedBy", "description", "customValues"));
    }

    [Fact]
    public async Task ExportWorkingPaperStream_ResponseShape_IsLocked()
    {
        // 匯出會寫出實體檔案，也會把命中結果寫入 filter_hit，所以用獨立的 host，以免影響共用的 fixture。
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host);
        var validation = await host.DispatchAsync("validate.run");
        var filter = await host.DispatchAsync("filter.commit", JsonSerializer.Serialize(new
        {
            scenarios = new[] { new {
                name = "契約情境", rationale = "contract",
                groups = new[] { new { join = "and", conditions = new[] {
                    new { join = "and", type = "drCrOnly", drCr = "debit" } } } } } }
        }));
        var validationResultId = validation.GetProperty("resultRef").GetProperty("resultId").GetString();
        var scenarioRevision = filter.GetProperty("resultRef").GetProperty("revision").GetString();
        await host.DispatchAsync(
            "export.criteriaSelectionReport",
            JsonSerializer.Serialize(new
            {
                validationResultId,
                revision = scenarioRevision
            }));
        var data = await host.DispatchAsync(
            "export.workingPaperStream", JsonSerializer.Serialize(new
            {
                validationResultId,
                scenarioRevision,
                scenarioPositions = new[] { 1 }
            }));

            // 回應分開列出所選底稿是否成功、全案結果狀態與清單更新提醒。
            // 這裡選了全部情境，清單也讀得到，所以 filterResultsCurrent 與 reportWarning 有固定答案。
            // 產生報告時如果寫不進操作紀錄，仍會回報成功，並在 warnings 帶出提醒。
            // 這裡寫得進操作紀錄，所以 warnings 是空陣列。
            JsonShape.HasExactKeys(data, "ok", "publishedReport", "sheetStats", "reports", "filterResultsCurrent", "reportWarning", "warnings");
            Assert.True(data.GetProperty("filterResultsCurrent").GetBoolean());
            Assert.Equal(JsonValueKind.Null, data.GetProperty("reportWarning").ValueKind);
            Assert.Empty(JsonShape.Arr(data, "warnings").EnumerateArray());
            Assert.Equal(JsonValueKind.True, data.GetProperty("ok").ValueKind);
            var report = JsonShape.Obj(data, "publishedReport");
            JsonShape.HasExactKeys(report,
                "reportId", "kind", "fileName", "fullPath", "generatedUtc", "bytes", "fileState", "sourceRef", "stale");
            JsonShape.Str(report, "fileState");
            JsonShape.Str(report, "reportId");
            JsonShape.Str(report, "kind");
            JsonShape.Str(report, "fileName");
            JsonShape.Number(report, "bytes");
            var catalog = JsonShape.Arr(data, "reports");
            Assert.Equal(new[] { "criteriaSelectionReport", "workingPaper" }, catalog.EnumerateArray()
                .Select(item => item.GetProperty("kind").GetString()).Order(StringComparer.Ordinal));
            JsonShape.Element(catalog, item => JsonShape.HasExactKeys(item,
                "reportId", "kind", "fileName", "fullPath", "generatedUtc", "bytes", "fileState", "sourceRef", "stale"));
            var published = Assert.Single(catalog.EnumerateArray(), item =>
                item.GetProperty("reportId").GetString() == report.GetProperty("reportId").GetString());
            Assert.Equal(report.GetRawText(), published.GetRawText());
            var sheetStats = JsonShape.Arr(data, "sheetStats");
            Assert.True(sheetStats.GetArrayLength() >= 1, "至少應有封面等工作表的統計");
            JsonShape.Element(sheetStats, e =>
            {
                JsonShape.HasExactKeys(e, "sheetName", "rowsWritten");
                JsonShape.Str(e, "sheetName");
                JsonShape.Number(e, "rowsWritten");
            });
    }

    [Fact]
    public async Task DemoExportAuthorizedPreparerFile_ResponseShape_IsLocked()
    {
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host);

        var data = await DemoProjectPipeline.DispatchDemoFixtureAsync(
            "demo.exportAuthorizedPreparerFile");

        JsonShape.HasExactKeys(data, "filePath", "fileName");
        JsonShape.Str(data, "filePath");
        JsonShape.Str(data, "fileName");
    }

    [Fact]
    public async Task ExportAccountMappingTemplate_ResponseShape_IsLocked()
    {
        // 範本是工作檔，所以回應帶完整路徑讓前端顯示，不帶報告物件，也不會列進報告清單。
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host);
        var validation = await host.DispatchAsync("validate.run");
        var data = await host.DispatchAsync(
            "export.accountMappingTemplate",
            JsonSerializer.Serialize(new
            {
                resultId = validation.GetProperty("resultRef").GetProperty("resultId").GetString()
            }));

        JsonShape.HasExactKeys(data, "ok", "filePath", "fileName", "rowCount", "validationResultId", "disposition");
        Assert.Equal(JsonValueKind.True, data.GetProperty("ok").ValueKind);
        JsonShape.Str(data, "filePath");
        JsonShape.Str(data, "fileName");
        JsonShape.Number(data, "rowCount");
        JsonShape.Str(data, "validationResultId");
        Assert.Equal("created", data.GetProperty("disposition").GetString());
        Assert.Equal(validation.GetProperty("resultRef").GetProperty("resultId").GetString(),
            data.GetProperty("validationResultId").GetString());
        Assert.True(Path.IsPathFullyQualified(data.GetProperty("filePath").GetString()!));
        Assert.Equal(
            Path.GetFileName(data.GetProperty("filePath").GetString()!),
            data.GetProperty("fileName").GetString());
        var original = await File.ReadAllBytesAsync(data.GetProperty("filePath").GetString()!);
        var kept = await host.DispatchAsync("export.accountMappingTemplate", JsonSerializer.Serialize(new
        {
            resultId = data.GetProperty("validationResultId").GetString(),
            onlyIfMissing = true
        }));
        JsonShape.HasExactKeys(kept, "ok", "filePath", "fileName", "rowCount", "validationResultId", "disposition");
        Assert.Equal(JsonValueKind.True, kept.GetProperty("ok").ValueKind);
        Assert.Equal("kept", kept.GetProperty("disposition").GetString());
        Assert.Equal(JsonValueKind.Null, kept.GetProperty("rowCount").ValueKind);
        foreach (var field in new[] { "filePath", "fileName", "validationResultId" })
        {
            JsonShape.Str(kept, field);
            Assert.Equal(data.GetProperty(field).GetString(), kept.GetProperty(field).GetString());
        }
        Assert.Equal(original, await File.ReadAllBytesAsync(kept.GetProperty("filePath").GetString()!));
    }

    [Fact]
    public async Task HostOpenFolder_ResponseShape_IsLocked()
    {
        using var host = new HandlerTestHost();
        await DemoProjectPipeline.SetupAsync(host);
        var validation = await host.DispatchAsync("validate.run");
        var exported = await host.DispatchAsync(
            "export.validationReports",
            JsonSerializer.Serialize(new
            {
                resultId = validation.GetProperty("resultRef").GetProperty("resultId").GetString()
            }));
        var data = await host.DispatchAsync(
            "host.openFolder",
            JsonSerializer.Serialize(new
            {
                reportId = exported.GetProperty("publishedReports")[0].GetProperty("reportId").GetString()
            }));

        JsonShape.HasExactKeys(data, "ok");
        Assert.Equal(JsonValueKind.True, data.GetProperty("ok").ValueKind);
    }

    [Fact]
    public async Task QueryHighRiskSummaryRowPage_ResponseShape_IsLocked()
    {
        // 先提交一個示範 GL 確有命中的情境（nonAuthorizedPreparer），確保命中傳票存在、
        // 整張傳票的所有分錄都有列出，並確實檢查元素鍵集合（含 matchedPositions）。
        await fixture.Host.DispatchAsync("filter.commit", JsonSerializer.Serialize(new
        {
            scenarios = new[] { new {
                name = "非授權編製人員", rationale = "contract",
                groups = new[] { new { join = "and", conditions = new[] {
                    // 用示範資料裡整張傳票兩列皆命中的非授權編製人員。
                    new { join = "and", type = "prescreen", prescreenKey = "nonAuthorizedPreparer" } } } } } }
        }));

        var data = await fixture.Host.DispatchAsync("query.highRiskSummaryRowPage",
            JsonSerializer.Serialize(new { pageSize = 200 }));
        // 每一頁都要回傳完整的查詢總數，畫面才算得出頁數。
        JsonShape.HasExactKeys(data, "rows", "nextCursor", "totalCount");
        JsonShape.Number(data, "totalCount");
        var rows = JsonShape.Arr(data, "rows");
        Assert.True(rows.GetArrayLength() >= 1, "已 commit 命中情境,命中傳票之所有行 rows 應非空");
        JsonShape.Element(rows, e =>
        {
            JsonShape.HasExactKeys(
                e, "voucherNumber", "lineItem", "glDate", "approvalDate", "createdBy",
                "approvedBy", "accountNumber", "accountName", "amount", "matchedPositions", "description");
            JsonShape.Number(e, "amount");
            var positions = JsonShape.Arr(e, "matchedPositions");
            JsonShape.Element(positions, p => Assert.Equal(JsonValueKind.Number, p.ValueKind));
        });
    }
}

/// <summary>
/// 檢查 JSON 形狀的斷言小工具，只比對鍵集合與型別，不管鍵的順序與實際數值。
/// 每個 action 都用同樣的寫法，不替單一 action 另寫特例。
/// </summary>
internal static class JsonShape
{
    /// <summary>斷言 obj 是物件且鍵集合恰等於 expectedKeys，能同時抓出遺漏與多出的欄位。</summary>
    public static void HasExactKeys(JsonElement obj, params string[] expectedKeys)
    {
        Assert.Equal(JsonValueKind.Object, obj.ValueKind);
        var actual = obj.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        var expected = expectedKeys.OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(expected, actual);
    }

    public static void Number(JsonElement obj, string key, bool nullable = false) => Kind(obj, key, JsonValueKind.Number, nullable);

    public static void Str(JsonElement obj, string key, bool nullable = false) => Kind(obj, key, JsonValueKind.String, nullable);

    /// <summary>斷言鍵的值是物件並回傳，方便繼續檢查。允許 null 且值是 null 時，直接回傳這個 null 元素。</summary>
    public static JsonElement Obj(JsonElement obj, string key, bool nullable = false)
    {
        var v = obj.GetProperty(key);
        if (nullable && v.ValueKind == JsonValueKind.Null) { return v; }
        Assert.Equal(JsonValueKind.Object, v.ValueKind);
        return v;
    }

    /// <summary>斷言鍵的值是陣列並回傳。</summary>
    public static JsonElement Arr(JsonElement obj, string key)
    {
        var v = obj.GetProperty(key);
        Assert.Equal(JsonValueKind.Array, v.ValueKind);
        return v;
    }

    /// <summary>陣列有資料時才檢查第一個元素的形狀，空陣列直接通過。</summary>
    public static void Element(JsonElement array, Action<JsonElement> assertElement)
    {
        if (array.GetArrayLength() > 0) { assertElement(array[0]); }
    }

    private static void Kind(JsonElement obj, string key, JsonValueKind kind, bool nullable)
    {
        var v = obj.GetProperty(key);
        if (nullable && v.ValueKind == JsonValueKind.Null) { return; }
        Assert.Equal(kind, v.ValueKind);
    }
}
