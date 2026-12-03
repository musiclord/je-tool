using System.Text.Json;
using JET.Infrastructure;
using JET.Tests.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 重新匯入試算表只換掉試算表的資料。總帳已經配好的攸關資料元素，欄位設定與每一筆分錄的值都要原樣留著。
/// </summary>
public sealed class TbReimportKeepsGlRdeTests
{
    [Fact]
    public async Task ReimportingTheTrialBalance_KeepsGlRdeFieldsAndValues()
    {
        using var host = new HandlerTestHost();
        InlineGlWorkbookBuilder? gl = null;
        var projectId = await InlineWorkbookProject.SetupAsync(host, builder =>
        {
            gl = builder;
            builder
                .WithColumns("傳票號碼", "傳票項次", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標", "合成備註")
                .AddRow("R1", "1", "2025-03-03", "1101", "現金", "合成", 100, 1, "備註甲")
                .AddRow("R1", "2", "2025-03-03", "4101", "銷貨收入", "合成", 100, 0, "備註乙");
        }, configureTb: tb => tb.AddRow("1101", "現金", 100).AddRow("4101", "銷貨收入", -100));

        // 重新確認總帳配對，把「合成備註」配成文字型的攸關資料元素。
        await host.DispatchAsync("mapping.commit.gl", JsonSerializer.Serialize(new
        {
            mapping = gl!.BuildFlagModeMapping(),
            amountMode = "flag",
            manualAutoPolicy = new
            {
                manualValues = new[] { "true", "1" },
                automaticValues = new[] { "false", "0" },
                blankValueKind = "reject"
            },
            rdeFields = new object[] { new { sourceColumn = "合成備註", label = "合成備註", valueType = "text" } }
        }));

        string[] expectedFields = ["合成備註|合成備註|text"];
        string[] expectedValues = ["R1|1|備註甲", "R1|2|備註乙"];
        Assert.Equal(expectedFields, await ReadAsync(host, projectId, FieldsSql));
        Assert.Equal(expectedValues, await ReadAsync(host, projectId, ValuesSql));

        // 重新匯入一份內容不同的試算表。
        var replacement = new InlineTbWorkbookBuilder()
            .AddRow("1101", "現金", 250)
            .AddRow("4101", "銷貨收入", -250);
        var path = replacement.WriteWorkbook();
        try
        {
            await host.DispatchAsync("import.tb.fromFile", JsonSerializer.Serialize(new { filePath = path, fileName = "inline-tb-2.xlsx" }));
        }
        finally
        {
            TestWorkbookBuilder.Delete(path);
        }

        Assert.Equal(expectedFields, await ReadAsync(host, projectId, FieldsSql));
        Assert.Equal(expectedValues, await ReadAsync(host, projectId, ValuesSql));
    }

    private const string FieldsSql =
        "SELECT source_column || '|' || label || '|' || value_type FROM gl_rde_field ORDER BY ordinal;";

    private const string ValuesSql =
        "SELECT e.voucher_number || '|' || e.line_item || '|' || r.text_value FROM gl_rde_value r " +
        "JOIN gl e ON e.entry_id = r.entry_id ORDER BY e.voucher_number, e.line_item;";

    private static async Task<string[]> ReadAsync(HandlerTestHost host, string projectId, string sql)
    {
        var values = new List<string>();
        await using var connection = new SqliteProjectDatabase(new JetProjectFolder(host.ProjectsRoot)).CreateConnection(projectId);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            values.Add(reader.GetString(0));
        }

        return values.ToArray();
    }
}
