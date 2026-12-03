using System.Text.Json;
using JET.Domain;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 篩選與 INF 動態結果欄位在回應裡的契約。資料全部來自測試自己產生的合成活頁簿。
/// 預期值直接取自確認配對時存下的攸關資料元素順序、輸入列與固定的回應型別，不靠重新執行篩選 SQL 算出。
/// </summary>
public sealed class DynamicResultPageContractTests
{
    private static readonly (string Key, string Label, string ValueType)[] FilterFixedColumns =
    [
        ("voucherNumber", "傳票號碼_JE", "text"),
        ("lineItem", "傳票文件項次_JE_S", "text"),
        ("glDate", "總帳日期_JE", "date"),
        ("accountNumber", "會計科目編號_JE", "text"),
        ("accountName", "會計科目名稱_JE", "text"),
        ("amount", "傳票金額_JE", "amount"),
        ("drCr", "借貸別", "text"),
        ("description", "傳票摘要_JE", "text")
    ];

    private static readonly (string Key, string Label, string ValueType)[] InfFixedColumns =
    [
        ("voucherNumber", "傳票號碼_JE", "text"),
        ("accountNumber", "會計科目編號_JE", "text"),
        ("accountName", "會計科目名稱_JE", "text"),
        ("debit", "借方金額", "amount"),
        ("credit", "貸方金額", "amount"),
        ("glDate", "總帳日期_JE", "date"),
        ("approvalDate", "傳票核准日_JE", "date"),
        ("createdBy", "傳票建立人員_JE", "text"),
        ("approvedBy", "傳票核准人員_JE", "text"),
        ("description", "傳票摘要_JE", "text")
    ];

    [Fact]
    public async Task FilterAndInfPages_RenderExactCustomKeysNativeValuesAndCommittedOrdinal()
    {
        using var host = new HandlerTestHost();
        var setup = await SetupRdeProjectAsync(host);

        // AST 刻意把 date 放在 text 前面，輸出仍要照確認配對時存下的順序（amount, text, date）取出 text 與 date。
        await host.DispatchAsync("filter.commit", JsonSerializer.Serialize(new
        {
            scenarios = new[]
            {
                new
                {
                    name = "typed dynamic columns",
                    rationale = "synthetic contract",
                    groups = new[]
                    {
                        new
                        {
                            join = "AND",
                            conditions = new object[]
                            {
                                new
                                {
                                    join = "AND", type = "fieldValue", fieldId = setup.DateFieldId,
                                    @operator = "isNotBlank"
                                },
                                new
                                {
                                    join = "OR", type = "fieldValue", fieldId = setup.TextFieldId,
                                    @operator = "isBlank"
                                }
                            }
                        }
                    }
                }
            }
        }));

        var filter = await host.DispatchAsync(
            "query.filterHitsPage",
            JsonSerializer.Serialize(new { scenarioPosition = 1, pageSize = 10 }));
        AssertColumns(
            filter.GetProperty("columns"),
            FilterFixedColumns,
            [
                (setup.TextFieldId, "自訂文字_JE", "text"),
                (setup.DateFieldId, "自訂日期_JE", "date")
            ]);

        var filterRows = filter.GetProperty("rows").EnumerateArray().ToArray();
        Assert.Equal(2, filterRows.Length);
        AssertCustomKeys(filterRows[0], setup.TextFieldId, setup.DateFieldId);
        Assert.Equal("alpha", filterRows[0].GetProperty("customValues").GetProperty(setup.TextFieldId).GetString());
        Assert.Equal("2025-04-02", filterRows[0].GetProperty("customValues").GetProperty(setup.DateFieldId).GetString());
        AssertCustomKeys(filterRows[1], setup.TextFieldId, setup.DateFieldId);
        Assert.Equal(JsonValueKind.Null, filterRows[1].GetProperty("customValues").GetProperty(setup.TextFieldId).ValueKind);
        Assert.Equal(JsonValueKind.Null, filterRows[1].GetProperty("customValues").GetProperty(setup.DateFieldId).ValueKind);

        var inf = await host.DispatchAsync("query.infSamplePage", JsonSerializer.Serialize(new { pageSize = 10 }));
        AssertColumns(
            inf.GetProperty("columns"),
            InfFixedColumns,
            [
                (setup.MoneyFieldId, "自訂金額_JE", "amount"),
                (setup.TextFieldId, "自訂文字_JE", "text"),
                (setup.DateFieldId, "自訂日期_JE", "date")
            ]);

        var infRows = inf.GetProperty("rows").EnumerateArray().ToArray();
        Assert.Equal(2, infRows.Length);
        AssertCustomKeys(infRows[0], setup.MoneyFieldId, setup.TextFieldId, setup.DateFieldId);
        Assert.Equal(12.34m, infRows[0].GetProperty("customValues").GetProperty(setup.MoneyFieldId).GetDecimal());
        Assert.Equal(JsonValueKind.String, infRows[0].GetProperty("customValues").GetProperty(setup.TextFieldId).ValueKind);
        Assert.Equal(JsonValueKind.String, infRows[0].GetProperty("customValues").GetProperty(setup.DateFieldId).ValueKind);
        AssertCustomKeys(infRows[1], setup.MoneyFieldId, setup.TextFieldId, setup.DateFieldId);
        Assert.All(
            infRows[1].GetProperty("customValues").EnumerateObject(),
            property => Assert.Equal(JsonValueKind.Null, property.Value.ValueKind));
    }

    [Fact]
    public async Task InfPage_LatestValidationResultIsStale_FailsBeforePairingOldResultWithCurrentSql()
    {
        using var host = new HandlerTestHost();
        var setup = await SetupRdeProjectAsync(host);
        var database = new SqliteProjectDatabase(new JetProjectFolder(host.ProjectsRoot));
        await new LocalResultStore(database).SaveAsync(
            setup.ProjectId,
            new ResultRecord(
                "stale-validation-run",
                ResultKind.Validation,
                DateTimeOffset.UtcNow.AddMinutes(1),
                """{"resultRef":{"logicVersion":"validation-stale"}}"""),
            CancellationToken.None);

        var exception = await Assert.ThrowsAsync<JetActionException>(() =>
            host.DispatchAsync("query.infSamplePage", JsonSerializer.Serialize(new { pageSize = 10 })));

        Assert.Equal(JetErrorCodes.StaleResult, exception.Code);
    }

    // 驗證結果過期時，INF 抽樣明細和篩選、報告用同一句話請使用者重新執行驗證。
    [Fact]
    public async Task InfPage_LatestValidationResultIsStale_UsesTheSharedValidationStaleSentence()
    {
        using var host = new HandlerTestHost();
        var setup = await SetupRdeProjectAsync(host);
        var database = new SqliteProjectDatabase(new JetProjectFolder(host.ProjectsRoot));
        await new LocalResultStore(database).SaveAsync(
            setup.ProjectId,
            new ResultRecord(
                "stale-validation-run",
                ResultKind.Validation,
                DateTimeOffset.UtcNow.AddMinutes(1),
                """{"resultRef":{"logicVersion":"validation-stale"}}"""),
            CancellationToken.None);

        var exception = await Assert.ThrowsAsync<JetActionException>(() =>
            host.DispatchAsync("query.infSamplePage", JsonSerializer.Serialize(new { pageSize = 10 })));

        Assert.Equal(JetErrorCodes.StaleResult, exception.Code);
        Assert.Equal(ResultMessages.ValidationStale, exception.Message);
    }

    private static async Task<RdeProjectSetup> SetupRdeProjectAsync(HandlerTestHost host)
    {
        InlineGlWorkbookBuilder? builder = null;
        var projectId = await InlineWorkbookProject.SetupAsync(
            host,
            configured =>
            {
                builder = configured
                    .WithColumns(
                        "傳票號碼", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "借方旗標",
                        "自訂文字", "自訂日期", "自訂金額")
                    .AddRow(
                        "DYN-001", "2025-04-01", "1100", "Synthetic debit", "row one", 100m, "1",
                        "alpha", "2025-04-02", 12.34m)
                    .AddRow(
                        "DYN-002", "2025-04-03", "2100", "Synthetic credit", "row two", 100m, "0",
                        null, null, null);
            },
            validateForDownstream: true);

        var committed = await host.DispatchAsync("mapping.commit.gl", JsonSerializer.Serialize(new
        {
            mapping = builder!.BuildFlagModeMapping(),
            amountMode = "flag",
            manualAutoPolicy = new
            {
                manualValues = new[] { "true", "1" },
                automaticValues = new[] { "false", "0" }
            },
            // 這裡存下的欄位順序刻意和字母順序、型別順序都不同。
            rdeFields = new object[]
            {
                new { sourceColumn = "自訂金額", label = "自訂金額", valueType = "amount" },
                new { sourceColumn = "自訂文字", label = "自訂文字", valueType = "text" },
                new { sourceColumn = "自訂日期", label = "自訂日期", valueType = "date" }
            }
        }));
        var fields = committed.GetProperty("rdeFields").EnumerateArray().ToDictionary(
            field => field.GetProperty("sourceColumn").GetString()!,
            field => field.GetProperty("fieldId").GetString()!,
            StringComparer.Ordinal);

        var validation = await host.DispatchAsync("validate.run");
        Assert.True(
            validation.GetProperty("completenessTest").GetProperty("eligibility").GetProperty("isEligible").GetBoolean());

        return new RdeProjectSetup(
            projectId,
            fields["自訂金額"],
            fields["自訂文字"],
            fields["自訂日期"]);
    }

    private static void AssertColumns(
        JsonElement actual,
        IReadOnlyList<(string Key, string Label, string ValueType)> fixedColumns,
        IReadOnlyList<(string Key, string Label, string ValueType)> customColumns)
    {
        var expected = fixedColumns
            .Select(column => (column.Key, column.Label, column.ValueType, IsCustom: false))
            .Concat(customColumns.Select(column => (column.Key, column.Label, column.ValueType, IsCustom: true)))
            .ToArray();
        var columns = actual.EnumerateArray().ToArray();
        Assert.Equal(expected.Length, columns.Length);
        for (var index = 0; index < expected.Length; index++)
        {
            // 欄位定義帶 sortable，固定欄可以排序，攸關資料元素欄位不能排序。
            JsonShape.HasExactKeys(columns[index], "key", "label", "valueType", "isCustom", "sortable");
            Assert.Equal(expected[index].Key, columns[index].GetProperty("key").GetString());
            Assert.Equal(expected[index].Label, columns[index].GetProperty("label").GetString());
            Assert.Equal(expected[index].ValueType, columns[index].GetProperty("valueType").GetString());
            Assert.Equal(expected[index].IsCustom, columns[index].GetProperty("isCustom").GetBoolean());
            Assert.Equal(!expected[index].IsCustom, columns[index].GetProperty("sortable").GetBoolean());
        }
    }

    private static void AssertCustomKeys(JsonElement row, params string[] expected)
    {
        var actual = row.GetProperty("customValues").EnumerateObject()
            .Select(property => property.Name)
            .OrderBy(static key => key, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(expected.OrderBy(static key => key, StringComparer.Ordinal).ToArray(), actual);
    }

    private sealed record RdeProjectSetup(
        string ProjectId,
        string MoneyFieldId,
        string TextFieldId,
        string DateFieldId);
}
