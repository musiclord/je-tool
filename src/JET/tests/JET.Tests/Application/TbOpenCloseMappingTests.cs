using System.Linq;
using System.Text.Json;
using JET.Application;
using JET.Domain;
using JET.Tests.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// TB 金額模式 OpenClose 與 OpenCloseBySide 的小範圍流程測試：
/// 匯入 TB，用這兩種模式執行 mapping.commit.tb，再讀回 tb.change_amount_scaled。
/// 預期值依舊版 JET 的換算式，對固定的資料手算。
/// 斷言核對每個科目編號的變動 scaled 值，scale 是 HandlerTestHost 預設的 10000。
/// </summary>
public sealed class TbOpenCloseMappingTests
{
    private const string CreatePayload =
        """
        {
          "projectCode": "ENG-2025-TB",
          "clientName": "範例股份有限公司",
          "operatorId": "auditor01",
          "periodStart": "2025-01-01",
          "periodEnd": "2025-12-31"
        }
        """;

    /// <summary>期初與期末兩欄的寬表，相當於舊版先用科目碼把兩張表合併成的一張表。</summary>
    private static string WriteOpenCloseWorkbook()
    {
        return TestWorkbookBuilder.WriteWorkbook(ws =>
        {
            string[] headers = ["會計科目編號", "會計科目名稱", "期初餘額", "期末餘額"];
            for (var i = 0; i < headers.Length; i++)
            {
                ws.Cell(1, i + 1).Value = headers[i];
            }

            // 1101：期末 1500 減期初 1000 等於 +500，換算 scaled 為 +5,000,000
            ws.Cell(2, 1).Value = "1101";
            ws.Cell(2, 2).Value = "現金";
            ws.Cell(2, 3).Value = 1000;
            ws.Cell(2, 4).Value = 1500;

            // 1102：期末 300 減期初 800 等於 −500，換算 scaled 為 −5,000,000（負變動）
            ws.Cell(3, 1).Value = "1102";
            ws.Cell(3, 2).Value = "銀行存款";
            ws.Cell(3, 3).Value = 800;
            ws.Cell(3, 4).Value = 300;
        });
    }

    /// <summary>「設定借方貸方之期初期末金額」的四欄寬表。</summary>
    private static string WriteOpenCloseBySideWorkbook()
    {
        return TestWorkbookBuilder.WriteWorkbook(ws =>
        {
            string[] headers = ["會計科目編號", "會計科目名稱", "期初借", "期初貸", "期末借", "期末貸"];
            for (var i = 0; i < headers.Length; i++)
            {
                ws.Cell(1, i + 1).Value = headers[i];
            }

            // 1101（借方科目）：(1500−0) − (1000−0) = +500，換算 scaled 為 +5,000,000
            ws.Cell(2, 1).Value = "1101";
            ws.Cell(2, 2).Value = "現金";
            ws.Cell(2, 3).Value = 1000; // 期初借
            ws.Cell(2, 4).Value = 0;    // 期初貸
            ws.Cell(2, 5).Value = 1500; // 期末借
            ws.Cell(2, 6).Value = 0;    // 期末貸

            // 2101（貸方科目）：(0−300) − (0−800) = +500，換算 scaled 為 +5,000,000（借貸交叉）
            ws.Cell(3, 1).Value = "2101";
            ws.Cell(3, 2).Value = "應付帳款";
            ws.Cell(3, 3).Value = 0;    // 期初借
            ws.Cell(3, 4).Value = 800;  // 期初貸
            ws.Cell(3, 5).Value = 0;    // 期末借
            ws.Cell(3, 6).Value = 300;  // 期末貸
        });
    }

    private static async Task<long> ChangeScaledAsync(HandlerTestHost host, string accountNumber)
    {
        var table = await host.DispatchAsync(
            "dev.db.tableData",
            """{ "tableName": "tb", "limit": 50 }""");

        var columns = table.GetProperty("columns").EnumerateArray().Select(c => c.GetString()).ToList();
        var accIndex = columns.IndexOf("account_number");
        var changeIndex = columns.IndexOf("change_amount_scaled");

        var row = table.GetProperty("rows").EnumerateArray()
            .Single(r => r[accIndex].GetString() == accountNumber);
        return long.Parse(row[changeIndex].GetString()!);
    }

    [Fact]
    public async Task CommitTb_OpenCloseMode_ProjectsClosingMinusOpening()
    {
        using var host = new HandlerTestHost();
        var tbPath = WriteOpenCloseWorkbook();

        try
        {
            await host.DispatchAsync("project.create", CreatePayload);
            await host.DispatchAsync("import.tb.fromFile", JsonSerializer.Serialize(new { filePath = tbPath }));

            var commit = await host.DispatchAsync(
                "mapping.commit.tb",
                """
                {
                  "mapping": {
                    "accountNumber": "會計科目編號", "accountName": "會計科目名稱",
                    "openingBalance": "期初餘額", "closingBalance": "期末餘額"
                  },
                  "changeMode": "openClose"
                }
                """);

            Assert.Equal(2, commit.GetProperty("projectedRowCount").GetInt32());
            Assert.Equal("openClose", commit.GetProperty("changeMode").GetString());

            Assert.Equal(5_000_000L, await ChangeScaledAsync(host, "1101"));   // +500
            Assert.Equal(-5_000_000L, await ChangeScaledAsync(host, "1102"));  // −500
        }
        finally
        {
            TestWorkbookBuilder.Delete(tbPath);
        }
    }

    [Fact]
    public async Task CommitTb_OpenCloseBySideMode_ProjectsNetSideChange()
    {
        using var host = new HandlerTestHost();
        var tbPath = WriteOpenCloseBySideWorkbook();

        try
        {
            await host.DispatchAsync("project.create", CreatePayload);
            await host.DispatchAsync("import.tb.fromFile", JsonSerializer.Serialize(new { filePath = tbPath }));

            var commit = await host.DispatchAsync(
                "mapping.commit.tb",
                """
                {
                  "mapping": {
                    "accountNumber": "會計科目編號", "accountName": "會計科目名稱",
                    "openingDebitBalance": "期初借", "openingCreditBalance": "期初貸",
                    "closingDebitBalance": "期末借", "closingCreditBalance": "期末貸"
                  },
                  "changeMode": "openCloseBySide"
                }
                """);

            Assert.Equal(2, commit.GetProperty("projectedRowCount").GetInt32());
            Assert.Equal("openCloseBySide", commit.GetProperty("changeMode").GetString());

            Assert.Equal(5_000_000L, await ChangeScaledAsync(host, "1101"));  // 借方科目 +500
            Assert.Equal(5_000_000L, await ChangeScaledAsync(host, "2101"));  // 貸方科目 +500
        }
        finally
        {
            TestWorkbookBuilder.Delete(tbPath);
        }
    }

    /// <summary>
    /// 確認寬表和直接給變動的結果相同：同一科目用 DirectChange（直接提供 +500 變動）與 OpenClose
    /// （期初 1000、期末 1500），應算出相同的 tb.change_amount_scaled。兩者各自建立獨立的案件。
    /// </summary>
    [Fact]
    public async Task OpenClose_IsEquivalentToDirectChange_ForSameNetMovement()
    {
        using var directHost = new HandlerTestHost();
        using var openCloseHost = new HandlerTestHost();

        var directPath = TestWorkbookBuilder.WriteWorkbook(ws =>
        {
            string[] headers = ["會計科目編號", "會計科目名稱", "本期變動"];
            for (var i = 0; i < headers.Length; i++) { ws.Cell(1, i + 1).Value = headers[i]; }
            ws.Cell(2, 1).Value = "1101";
            ws.Cell(2, 2).Value = "現金";
            ws.Cell(2, 3).Value = 500; // 直接給本期變動
        });
        var openClosePath = WriteOpenCloseWorkbook();

        try
        {
            await directHost.DispatchAsync("project.create", CreatePayload);
            await directHost.DispatchAsync("import.tb.fromFile", JsonSerializer.Serialize(new { filePath = directPath }));
            await directHost.DispatchAsync(
                "mapping.commit.tb",
                """
                { "mapping": { "accountNumber": "會計科目編號", "accountName": "會計科目名稱", "changeAmount": "本期變動" },
                  "changeMode": "direct" }
                """);

            await openCloseHost.DispatchAsync("project.create", CreatePayload);
            await openCloseHost.DispatchAsync("import.tb.fromFile", JsonSerializer.Serialize(new { filePath = openClosePath }));
            await openCloseHost.DispatchAsync(
                "mapping.commit.tb",
                """
                { "mapping": { "accountNumber": "會計科目編號", "accountName": "會計科目名稱",
                  "openingBalance": "期初餘額", "closingBalance": "期末餘額" },
                  "changeMode": "openClose" }
                """);

            var directValue = await ChangeScaledAsync(directHost, "1101");
            var openCloseValue = await ChangeScaledAsync(openCloseHost, "1101");

            Assert.Equal(directValue, openCloseValue);
            Assert.Equal(5_000_000L, openCloseValue); // 兩種寫法都是 +500 × 10000
        }
        finally
        {
            TestWorkbookBuilder.Delete(directPath);
            TestWorkbookBuilder.Delete(openClosePath);
        }
    }
}
