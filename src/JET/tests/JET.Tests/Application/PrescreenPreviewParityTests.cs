using System.Text.Json;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 預篩選的命中預覽重用 filter.preview，
/// 所以每個預篩選鍵在 filter.preview 的筆數，都必須等於 prescreen.run 同一個鍵的筆數。
/// 兩者共用同一套判斷條件，這個測試確認這件事一直成立。
/// 只要有任何一個鍵的筆數不相等，就表示兩邊的判斷條件不一致，例如門檻值或 context 不同。
/// </summary>
public sealed class PrescreenPreviewParityTests
{
    /// <summary>
    /// 為單一 prescreenKey 組出「單條件情境」的 filter.preview payload。
    /// 結構和第五步「預篩選」分頁加入一條規則後送出的預覽相同（filter-step-sources.js 的 addPrescreenCondition）。
    /// </summary>
    private static string PreviewPayload(string prescreenKey) =>
        JsonSerializer.Serialize(new
        {
            scenario = new
            {
                name = "(預覽)",
                rationale = "預篩選命中預覽",
                groups = new object[]
                {
                    new
                    {
                        join = "AND",
                        conditions = new object[]
                        {
                            new { join = "AND", type = "prescreen", prescreenKey }
                        }
                    }
                }
            }
        });

    /// <summary>
    /// 涵蓋：suspiciousKeywords、trailingZeros、blankDescription、weekendPosting、
    /// weekendApproval、prepPeriodApproval、holidayPosting。
    ///
    /// 測試資料（prepStartDate = 2025-12-31）：
    ///   JV-001  過帳 2025-01-01（週三）  核准 2026-01-10（期末後）  摘要＝調整分錄（關鍵字）  金額 5000000（6 個尾數 0 = 固定預設門檻）
    ///   JV-002  過帳 2025-01-04（週六）  核准 2025-01-06（週一）  摘要＝進貨            金額 999
    ///   JV-003  過帳 2025-01-08（週三）  核准 2025-01-11（週六週末核准）  摘要＝（空白）  金額 500
    ///   JV-004  過帳 2025-01-27（假日）  核准 2025-01-28（假日）  摘要＝假日過帳測試  金額 200
    ///
    /// 每張傳票各有借貸兩列，讓傳票保持平衡。
    /// </summary>
    [Fact]
    public async Task PrescreenPreviewParity_SeededPopulation_AllKeysMatch()
    {
        using var host = new HandlerTestHost();

        // 用 InlineWorkbookProject 建立測試資料，並設定 prepStartDate 與 holidays。
        // 使用「核准日期」欄位（InlineGlWorkbookBuilder 的 "核准日期" 會配對到 approvalDate）。
        // 借方旗標欄的 1 代表借方。
        await InlineWorkbookProject.SetupAsync(
            host,
            builder => builder
                .WithColumns(
                    "傳票號碼", "傳票日期", "核准日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標")
                // JV-001：週三過帳、期末後核准（2026-01-10）、摘要含關鍵字「調整分錄」、金額 6 個尾數 0（5000000 = 固定預設門檻）
                .AddRow("JV-001", "2025-01-01", "2026-01-10", "1101", "現金",     "調整分錄",   "5000000.00", 1)
                .AddRow("JV-001", "2025-01-01", "2026-01-10", "4101", "銷貨收入", "調整分錄",   "5000000.00", 0)
                // JV-002：週六過帳（weekendPosting）、週一核准、金額 999（尾數沒有 0）
                .AddRow("JV-002", "2025-01-04", "2025-01-06", "1101", "現金",     "進貨",       "999.00",  1)
                .AddRow("JV-002", "2025-01-04", "2025-01-06", "4101", "銷貨收入", "進貨",       "999.00",  0)
                // JV-003：週三過帳、週六核准（weekendApproval）、摘要空白（blankDescription）、金額 500
                .AddRow("JV-003", "2025-01-08", "2025-01-11", "1101", "現金",     "",           "500.00",  1)
                .AddRow("JV-003", "2025-01-08", "2025-01-11", "4101", "銷貨收入", "",           "500.00",  0)
                // JV-004：假日過帳（2025-01-27 台灣農曆年前假日）、假日核准（2025-01-28）、金額 200
                .AddRow("JV-004", "2025-01-27", "2025-01-28", "1101", "現金",     "假日過帳測試", "200.00", 1)
                .AddRow("JV-004", "2025-01-27", "2025-01-28", "4101", "銷貨收入", "假日過帳測試", "200.00", 0),
            prepStartDate: "2025-12-31",
            holidays: ["2025-01-27", "2025-01-28"],
            validateForDownstream: true);

        // 跑一次 prescreen.run，取各規則命中數。
        var prescreen = await host.DispatchAsync("prescreen.run");

        // --- 1. suspiciousKeywords ---
        var skCount = prescreen.GetProperty("suspiciousKeywords").GetProperty("count").GetInt64();
        var skPreview = await host.DispatchAsync("filter.preview", PreviewPayload("suspiciousKeywords"));
        Assert.Equal(skCount, skPreview.GetProperty("scenario").GetProperty("count").GetInt64());

        // --- 2. trailingZeros ---
        // 門檻固定為預設的 6。prescreen.run 與 filter.preview 用的是同一套條件，所以 count 應該相等。
        var tzCount = prescreen.GetProperty("trailingZeros").GetProperty("count").GetInt64();
        var tzPreview = await host.DispatchAsync("filter.preview", PreviewPayload("trailingZeros"));
        Assert.Equal(tzCount, tzPreview.GetProperty("scenario").GetProperty("count").GetInt64());

        // --- 3. blankDescription ---
        var bdCount = prescreen.GetProperty("blankDescription").GetProperty("count").GetInt64();
        var bdPreview = await host.DispatchAsync("filter.preview", PreviewPayload("blankDescription"));
        Assert.Equal(bdCount, bdPreview.GetProperty("scenario").GetProperty("count").GetInt64());

        // --- 4. weekendPosting ---
        var wpCount = prescreen.GetProperty("weekendActivity").GetProperty("postingCount").GetInt64();
        var wpPreview = await host.DispatchAsync("filter.preview", PreviewPayload("weekendPosting"));
        Assert.Equal(wpCount, wpPreview.GetProperty("scenario").GetProperty("count").GetInt64());

        // --- 5. weekendApproval ---
        // weekendApproval 需有核准日欄位（"核准日期" 已配對）。
        var waCount = prescreen.GetProperty("weekendActivity").GetProperty("approvalCount").GetInt64();
        var waPreview = await host.DispatchAsync("filter.preview", PreviewPayload("weekendApproval"));
        Assert.Equal(waCount, waPreview.GetProperty("scenario").GetProperty("count").GetInt64());

        // --- 6. prepPeriodApproval ---
        // 需要先設定 prepStartDate，這裡已在 project.create 傳入 "2025-12-31"。
        var ppCount = prescreen.GetProperty("prepPeriodApproval").GetProperty("count").GetInt64();
        var ppPreview = await host.DispatchAsync("filter.preview", PreviewPayload("prepPeriodApproval"));
        Assert.Equal(ppCount, ppPreview.GetProperty("scenario").GetProperty("count").GetInt64());

        // --- 7. holidayPosting ---
        var hpCount = prescreen.GetProperty("holidayActivity").GetProperty("postingCount").GetInt64();
        var hpPreview = await host.DispatchAsync("filter.preview", PreviewPayload("holidayPosting"));
        Assert.Equal(hpCount, hpPreview.GetProperty("scenario").GetProperty("count").GetInt64());

        // 額外的基本檢查：確保各項命中數都大於零，避免兩邊都是 0 時誤判通過。
        Assert.True(skCount > 0, "suspiciousKeywords 應有命中（「調整分錄」是關鍵字）");
        Assert.True(tzCount > 0, "trailingZeros 應有命中，否則等式為 0==0 無意義（JV-001 金額 5000000 = 6 個尾數 0）");
        Assert.True(bdCount > 0, "blankDescription 應有命中（JV-003 摘要為空白）");
        Assert.True(wpCount > 0, "weekendPosting 應有命中（JV-002 過帳日 2025-01-04 週六）");
        Assert.True(waCount > 0, "weekendApproval 應有命中，否則等式為 0==0 無意義（JV-003 核准日 2025-01-11 週六）");
        Assert.True(ppCount > 0, "prepPeriodApproval 應有命中（JV-001 核准日 2026-01-10）");
        Assert.True(hpCount > 0, "holidayPosting 應有命中（JV-004 過帳日 2025-01-27 假日）");
    }

    /// <summary>
    /// 涵蓋 unexpectedAccountPair。
    /// 這條規則要先有科目配對，配對裡要有 Revenue，以及 Receivables 或 Cash 這類對方分類，才會適用。
    /// 所以這裡使用含科目配對匯入的 demo 管線。
    /// </summary>
    [Fact]
    public async Task PrescreenPreviewParity_UnexpectedAccountPair_MatchesPrescreenRunCount()
    {
        using var host = new HandlerTestHost();

        // demo 管線有 Revenue（4101、4201）、Cash（1101、1102）與 Receivables 科目，滿足前置條件。
        await DemoProjectPipeline.SetupAsync(host);
        var accountFile = await DemoProjectPipeline.DispatchDemoFixtureAsync(
            "demo.exportAccountMappingFile");
        await host.DispatchAsync("import.accountMapping.fromFile", JsonSerializer.Serialize(new
        {
            filePath = accountFile.GetProperty("filePath").GetString()
        }));

        var prescreen = await host.DispatchAsync("prescreen.run");

        var uapCount = prescreen.GetProperty("unexpectedAccountPair").GetProperty("count").GetInt64();
        var uapPreview = await host.DispatchAsync("filter.preview", PreviewPayload("unexpectedAccountPair"));

        // 未預期借貸組合照舊版 R3，在第四步列出整張命中的傳票。所以第四步的筆數要等於第五步只用這個條件時
        // 畫面上的分錄筆數（summaryRowCount），兩邊的傳票張數也要相同。
        Assert.Equal(uapCount, uapPreview.GetProperty("scenario").GetProperty("summaryRowCount").GetInt64());
        var uapPeriod = prescreen.GetProperty("rulePeriod").GetProperty("rules").EnumerateArray()
            .Single(rule => rule.GetProperty("key").GetString() == "unexpectedAccountPair");
        Assert.Equal(uapPeriod.GetProperty("hitVouchers").GetInt64(), uapPreview.GetProperty("scenario").GetProperty("voucherCount").GetInt64());
        Assert.True(uapCount > 0, "unexpectedAccountPair 應有命中（demo 含 Revenue 對方分類科目組合）");
    }
}
