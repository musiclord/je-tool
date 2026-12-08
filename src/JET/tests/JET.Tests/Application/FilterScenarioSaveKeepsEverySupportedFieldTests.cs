using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using JET.Domain;
using JET.Infrastructure;
using JET.Tests.Architecture;
using Xunit;
using static JET.Tests.Application.TaiwanSmeScenarioSupport;

namespace JET.Tests.Application;

/// <summary>
/// 儲存篩選情境時，每一種條件類型現在支援的每一個屬性都要原樣留在案件資料庫裡，儲存後的命中筆數也要等於儲存前預覽的筆數。
/// 解析條件的程式多讀一個屬性、卻沒有讓儲存保留它時，預覽照畫面送來的完整條件計算，之後重算卻照少了屬性的條件計算，兩次結果會不同。
/// 這裡把解析程式讀的屬性逐項列出來，每一項都放進情境實際儲存一次再讀回。
/// 合成案件有五張借貸平衡的傳票共十筆分錄，預期的命中筆數依下面各情境旁的說明手算。
/// </summary>
public sealed class FilterScenarioSaveKeepsEverySupportedFieldTests
{
    // 自訂分類「合成費用」的分類編號與攸關資料元素「合成備註」的欄位編號要等案件建好才知道，情境裡先用這兩個記號代替。
    private const string ExpenseCategoryMark = "@expense@";
    private const string RemarkFieldMark = "@remark@";

    /// <summary>
    /// 每一種條件類型除了 type 與 join 以外，能用在合格情境裡的屬性。這份清單是對照解析條件的程式與條件的檢查規則逐項寫下來的。
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string[]> SupportedFields = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["group"] = ["conditions"],
        ["voucher"] = ["conditions", "quantifier"],
        ["prescreen"] = ["prescreenKey"],
        ["drCrOnly"] = ["drCr"],
        ["manualAuto"] = ["isManual"],
        ["accountPair"] = ["pairMode", "debitCategoryIds", "creditCategoryIds", "categorySelection"],
        ["specialAccountCategoryPair"] = ["pairMode", "debitCategoryIds", "creditCategoryIds", "categorySelection"],
        ["entityFrequency"] = ["field", "countUnit", "countOperator", "countFrom", "countTo"],
        ["revenueDebitNearQuarterEnd"] = ["windowDays"],
        ["revenueWithoutNormalCounterpart"] = [],
        ["manualRevenueEntry"] = [],
        ["preparerEqualsApprover"] = [],
        ["fieldValue"] = ["field", "fieldId", "operator", "value", "from", "to", "values", "amountBasis", "includeBlank"],
        ["accountSide"] = ["categoryMode", "categoryIds", "categorySelection"]
    };

    /// <summary>
    /// 條件型別的每一個公開屬性對到情境 JSON 的哪一個屬性名稱。值是 null 的三個不是從 JSON 直接讀來的：
    /// Keywords 解析時固定是空的，UnknownJoin 只在 join 寫了認不得的值時才有內容，IsVoucherCondition 是由其他屬性算出來的。
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string?> SpecPropertyToJsonName = new Dictionary<string, string?>(StringComparer.Ordinal)
    {
        ["Join"] = "join",
        ["Type"] = "type",
        ["PrescreenKey"] = "prescreenKey",
        ["Field"] = "field",
        ["Keywords"] = null,
        ["DrCr"] = "drCr",
        ["IsManual"] = "isManual",
        ["PairMode"] = "pairMode",
        ["WindowDays"] = "windowDays",
        ["UnknownJoin"] = null,
        ["CountUnit"] = "countUnit",
        ["CountOperator"] = "countOperator",
        ["CountFrom"] = "countFrom",
        ["CountTo"] = "countTo",
        ["DebitCategoryIds"] = "debitCategoryIds",
        ["CreditCategoryIds"] = "creditCategoryIds",
        ["FieldId"] = "fieldId",
        ["TypedOperator"] = "operator",
        ["TypedValue"] = "value",
        ["TypedFrom"] = "from",
        ["TypedTo"] = "to",
        ["TypedValues"] = "values",
        ["AmountBasis"] = "amountBasis",
        ["IncludeBlank"] = "includeBlank",
        ["CategoryMode"] = "categoryMode",
        ["CategoryIds"] = "categoryIds",
        ["CategorySelection"] = "categorySelection",
        ["Conditions"] = "conditions",
        ["Quantifier"] = "quantifier",
        ["Side"] = "side",
        ["IsVoucherCondition"] = null
    };

    // 解析程式會讀 side，條件的檢查規則卻不接受任何條件帶它，所以它不在支援的屬性裡，也不放進情境。
    private const string ReadButNeverAccepted = "side";

    private sealed record ScenarioCase(string Name, long ExpectedHits, string Json);

    private static string OneRuleScenario(string name, string rule) =>
        "{\"name\":\"" + name + "\",\"rationale\":\"合成屬性保留檢查\",\"groups\":[{\"join\":\"AND\",\"matchScope\":\"row\",\"conditions\":[" + rule + "]}]}";

    /// <summary>
    /// 合成案件的十筆分錄如下，每張傳票第 1 列是借方、第 2 列是貸方：
    /// V1（3 月 5 日，人工，甲編製、乙核准）借現金 1,000、貸銷貨收入 1,000，摘要都是「合成收款」，備註都是「甲案」。
    /// V2（3 月 30 日，自動，乙編製、乙核准）借應收帳款 2,000，摘要「合成賒銷」、備註「乙案」。貸銷貨收入 2,000，摘要與備註都空白。
    /// V3（6 月 28 日，人工，甲編製、丙核准）借銷貨收入 300、貸應收帳款 300，摘要都是「合成折讓」，備註都是「乙案」。
    /// V4（7 月 10 日，自動，丙編製、丙核准）借租金支出 500、貸現金 500，摘要都是「合成租金」，備註空白。
    /// V5（8 月 12 日，自動，丙編製、丙核准）借修繕費 700、貸現金 700，摘要都是「合成修繕」，備註空白。
    /// 科目分類：現金屬於內建的現金，應收帳款屬於內建的應收款項，銷貨收入屬於內建的收入，
    /// 修繕費屬於自訂的「合成費用」，租金支出屬於「合成費用」下層的「合成租金」。
    /// </summary>
    private static readonly ScenarioCase[] Cases =
    [
        // 摘要空白的只有 V2 第 2 列。
        new("預篩選空白摘要", 1, OneRuleScenario("預篩選空白摘要",
            """{"join":"AND","type":"prescreen","prescreenKey":"blankDescription"}""")),
        // 每張傳票的第 2 列是貸方，共 5 筆。
        new("只看貸方", 5, OneRuleScenario("只看貸方",
            """{"join":"AND","type":"drCrOnly","drCr":"credit"}""")),
        // 人工傳票是 V1 與 V3，各 2 筆。
        new("人工傳票", 4, OneRuleScenario("人工傳票",
            """{"join":"AND","type":"manualAuto","isManual":"true"}""")),
        // 借方是「合成費用」本身、貸方是現金的傳票只有 V5，列出它的兩筆。V4 的借方是下層的「合成租金」，只比分類本身時不算。
        new("借費用貸現金", 2, OneRuleScenario("借費用貸現金",
            """{"join":"AND","type":"accountPair","pairMode":"exact","categorySelection":"node","debitCategoryIds":["@expense@"],"creditCategoryIds":["builtin.cash"]}""")),
        // 借方有收入、貸方沒有現金的傳票只有 V3，列出借方的收入與同一張傳票的貸方，共 2 筆。
        new("借收入而貸方沒有現金", 2, OneRuleScenario("借收入而貸方沒有現金",
            """{"join":"AND","type":"specialAccountCategoryPair","pairMode":"drNotCr","categorySelection":"subtree","debitCategoryIds":["builtin.revenue"],"creditCategoryIds":["builtin.cash"]}""")),
        // 甲編製 V1、V3 兩張，丙編製 V4、V5 兩張，只有乙剛好編製一張。乙的分錄是 V2 的 2 筆。
        new("只編製一張傳票的人員", 2, OneRuleScenario("只編製一張傳票的人員",
            """{"join":"AND","type":"entityFrequency","field":"createdBy","countUnit":"vouchers","countOperator":"between","countFrom":"1","countTo":"1"}""")),
        // 季底前 5 天是 3 月 27 日到 31 日、6 月 26 日到 30 日等。借記收入而且落在這幾天的只有 V3 第 1 列。V2 在 3 月 30 日，但收入在貸方。
        new("季底前借記收入", 1, OneRuleScenario("季底前借記收入",
            """{"join":"AND","type":"revenueDebitNearQuarterEnd","windowDays":"5"}""")),
        // 收入貸方有 V1 與 V2。V2 的借方是應收帳款，V1 的借方只有現金，所以只有 V1 第 2 列。
        new("收入沒有一般對方科目", 1, OneRuleScenario("收入沒有一般對方科目",
            """{"join":"AND","type":"revenueWithoutNormalCounterpart"}""")),
        // 人工傳票裡的收入分錄是 V1 第 2 列與 V3 第 1 列。
        new("收入的人工分錄", 2, OneRuleScenario("收入的人工分錄",
            """{"join":"AND","type":"manualRevenueEntry"}""")),
        // 編製與核准同一人的是 V2（乙）、V4（丙）、V5（丙），各 2 筆。
        new("編製與核准同一人", 6, OneRuleScenario("編製與核准同一人",
            """{"join":"AND","type":"preparerEqualsApprover"}""")),
        // 摘要不含「收款」也不含「賒銷」的是 V3、V4、V5 共 6 筆，空白也列入時再加 V2 第 2 列。
        new("摘要不含收款與賒銷", 7, OneRuleScenario("摘要不含收款與賒銷",
            """{"join":"AND","type":"fieldValue","field":"description","operator":"notContains","values":["收款","賒銷"],"includeBlank":true}""")),
        // 金額絕對值在 500 到 1,000 之間的是 V1（1,000）、V4（500）、V5（700），各 2 筆。
        new("金額介於五百到一千", 6, OneRuleScenario("金額介於五百到一千",
            """{"join":"AND","type":"fieldValue","field":"amount","operator":"between","from":"500","to":"1000","amountBasis":"absolute"}""")),
        // 備註是「乙案」的是 V2 第 1 列與 V3 的 2 筆。
        new("備註是乙案", 3, OneRuleScenario("備註是乙案",
            """{"join":"AND","type":"fieldValue","fieldId":"@remark@","operator":"equals","value":"乙案"}""")),
        // 只比分類本身時，屬於「合成費用」的只有修繕費（V5 第 1 列），其餘 9 筆都不屬於。
        new("科目不是合成費用本身", 9, OneRuleScenario("科目不是合成費用本身",
            """{"join":"AND","type":"accountSide","categoryMode":"isNot","categorySelection":"node","categoryIds":["@expense@"]}""")),
        // 借方 5 筆，加上人工傳票 V1、V3 的貸方 2 筆。
        new("借方或人工傳票", 7, OneRuleScenario("借方或人工傳票",
            """{"join":"AND","type":"group","conditions":[{"join":"AND","type":"drCrOnly","drCr":"debit"},{"join":"OR","type":"manualAuto","isManual":"true"}]}""")),
        // 每一列摘要都含「合成」的傳票是 V1、V3、V4、V5，共 8 筆。V2 有一列摘要空白，所以不算。
        new("整張傳票摘要都含合成", 8, OneRuleScenario("整張傳票摘要都含合成",
            """{"join":"AND","type":"voucher","quantifier":"all","conditions":[{"join":"AND","type":"fieldValue","field":"description","operator":"contains","values":["合成"]}]}""")),
        // 兩組用「或」相連：貸方 5 筆，加上金額 300 的 V3 第 1 列。V3 第 2 列已經算在貸方裡。這個情境另外帶情境層與條件組層的屬性。
        new("貸方或金額三百", 6,
            """
            {"name":"貸方或金額三百","rationale":"合成屬性保留檢查","source":"common",
             "groups":[
               {"join":"AND","matchScope":"row","conditions":[{"join":"AND","type":"drCrOnly","drCr":"credit"}]},
               {"join":"OR","matchScope":"row","conditions":[{"join":"AND","type":"fieldValue","field":"amount","operator":"equals","value":"300","amountBasis":"absolute"}]}],
             "editorOrigins":{"version":2,"groups":[{"cards":[null]},{"cards":[null]}],"nameIsAutomatic":false,"rationaleIsAutomatic":false}}
            """)
    ];

    [Fact]
    public void SupportedFields_ComparedWithConditionParser_ListEveryParsedField()
    {
        // 條件型別多了一個屬性時，這裡先失敗，提醒把它對到 JSON 的屬性名稱。
        var specProperties = typeof(FilterConditionSpec)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => property.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(SpecPropertyToJsonName.Keys.Order(StringComparer.Ordinal).ToArray(), specProperties);

        // 解析程式從一條條件讀的屬性名稱，直接從原始碼裡找出來。
        var parser = ProductSources.Product("Application", "Support", "FilterScenarioPayloadParser.cs");
        var readByParser = Regex.Matches(parser, @"(?:\(\s*rule\s*,\s*|\(\s*element\s*,\s*|\brule\.TryGetProperty\(\s*)""(?<name>[A-Za-z]+)""")
            .Select(match => match.Groups["name"].Value)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        string[] expected = [.. SupportedFields.Values.SelectMany(fields => fields).Append("type").Append("join").Append(ReadButNeverAccepted)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        Assert.True(expected.SequenceEqual(readByParser),
            "解析條件的程式讀的屬性和這個測試列的不一樣。多讀了新屬性時，請把它加進 SupportedFields 對應的條件類型，並在 Cases 裡用到它。"
            + $" 測試列的：{string.Join(",", expected)}。解析程式讀的：{string.Join(",", readByParser)}。");
        Assert.Equal(expected, SpecPropertyToJsonName.Values.OfType<string>().Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void Cases_ComparedWithSupportedFields_UseEveryConditionTypeAndField()
    {
        var used = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var item in Cases)
        {
            foreach (var rule in Rules(JsonNode.Parse(item.Json)!))
            {
                var type = rule["type"]!.GetValue<string>();
                var fields = used.TryGetValue(type, out var known) ? known : used[type] = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in rule)
                {
                    if (property.Key is not ("type" or "join"))
                    {
                        fields.Add(property.Key);
                    }
                }
            }
        }

        Assert.Equal(SupportedFields.Keys.Order(StringComparer.Ordinal).ToArray(), used.Keys.Order(StringComparer.Ordinal).ToArray());
        foreach (var (type, fields) in SupportedFields)
        {
            Assert.Equal(fields.Order(StringComparer.Ordinal).ToArray(), used[type].Order(StringComparer.Ordinal).ToArray());
        }
    }

    [Fact]
    public async Task SavedScenariosKeepEverySupportedField_AndHitAsManyEntriesAsThePreview()
    {
        using var host = new HandlerTestHost();
        var (projectId, expenseCategoryId, remarkFieldId) = await SetupAsync(host);
        var problems = new List<string>();

        foreach (var item in Cases)
        {
            var sent = Fill(item, expenseCategoryId, remarkFieldId);

            var preview = await host.DispatchAsync("filter.preview", new JsonObject
            {
                ["populationScope"] = "auditPeriod",
                ["scenario"] = sent.DeepClone()
            }.ToJsonString());
            var previewHits = preview.GetProperty("scenario").GetProperty("count").GetInt64();
            if (previewHits != item.ExpectedHits)
            {
                problems.Add($"「{item.Name}」儲存前預覽命中 {previewHits} 筆，手算應為 {item.ExpectedHits} 筆。");
            }

            await host.DispatchAsync("filter.scenario.save", new JsonObject
            {
                ["populationScope"] = "auditPeriod",
                ["position"] = null,
                ["scenario"] = sent.DeepClone()
            }.ToJsonString());

            // 每次只留一個情境在案件裡，所以位置一定是 1。
            await CompareWithStoredAsync(host, projectId, item, sent, position: 1, problems);

            await host.DispatchAsync("filter.scenario.remove", new JsonObject
            {
                ["populationScope"] = "auditPeriod",
                ["position"] = 1,
                ["expectedName"] = item.Name
            }.ToJsonString());
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    /// <summary>
    /// 一次儲存整批情境走的是另一條寫入路徑，同樣要把每一個屬性留下來。一個案件最多存十個情境，所以分兩批儲存，第二批會換掉第一批。
    /// </summary>
    [Fact]
    public async Task ScenariosSavedAsOneBatchKeepEverySupportedField_AndHitAsManyEntriesAsHandCounted()
    {
        using var host = new HandlerTestHost();
        var (projectId, expenseCategoryId, remarkFieldId) = await SetupAsync(host);
        var problems = new List<string>();

        foreach (var batch in Cases.Chunk(10))
        {
            var sent = batch.Select(item => Fill(item, expenseCategoryId, remarkFieldId)).ToArray();
            await host.DispatchAsync("filter.commit", new JsonObject
            {
                ["scenarios"] = new JsonArray(sent.Select(scenario => (JsonNode)scenario.DeepClone()).ToArray())
            }.ToJsonString());

            var savedCount = await ScalarAsync<long>(host, projectId, "SELECT COUNT(*) FROM filter_scenario;");
            if (savedCount != batch.Length)
            {
                problems.Add($"這一批送出 {batch.Length} 個情境，資料庫裡有 {savedCount} 個。");
            }

            for (var index = 0; index < batch.Length; index++)
            {
                await CompareWithStoredAsync(host, projectId, batch[index], sent[index], position: index + 1, problems);
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    private static JsonObject Fill(ScenarioCase item, string expenseCategoryId, string remarkFieldId) =>
        JsonNode.Parse(item.Json
            .Replace(ExpenseCategoryMark, expenseCategoryId, StringComparison.Ordinal)
            .Replace(RemarkFieldMark, remarkFieldId, StringComparison.Ordinal))!.AsObject();

    /// <summary>讀回指定位置的情境，核對送出的每一個屬性都還在而且值相同，再核對存下來的命中筆數等於手算的筆數。</summary>
    private static async Task CompareWithStoredAsync(
        HandlerTestHost host, string projectId, ScenarioCase item, JsonObject sent, int position, List<string> problems)
    {
        var stored = JsonNode.Parse(await ScalarAsync<string>(host, projectId,
            $"SELECT definition_json FROM filter_scenario WHERE position = {position};"))!.AsObject();
        foreach (var (name, value) in sent)
        {
            if (!JsonNode.DeepEquals(value, stored[name]))
            {
                problems.Add($"「{item.Name}」送出的 {name} 是 {value?.ToJsonString() ?? "null"}，存進資料庫的是 {stored[name]?.ToJsonString() ?? "沒有這個屬性"}。");
            }
        }

        var savedHits = await ScalarAsync<long>(host, projectId,
            "SELECT COUNT(*) FROM filter_hit h JOIN filter_scenario s ON s.scenario_id = h.scenario_id "
            + $"WHERE s.position = {position};");
        if (savedHits != item.ExpectedHits)
        {
            problems.Add($"「{item.Name}」儲存後命中 {savedHits} 筆，手算應為 {item.ExpectedHits} 筆。");
        }
    }

    private static IEnumerable<JsonObject> Rules(JsonNode scenario) =>
        scenario["groups"]!.AsArray().SelectMany(group => group!["conditions"]!.AsArray()).SelectMany(rule => RuleAndChildren(rule!.AsObject()));

    private static IEnumerable<JsonObject> RuleAndChildren(JsonObject rule)
    {
        yield return rule;
        if (rule["conditions"] is JsonArray children)
        {
            foreach (var child in children.SelectMany(child => RuleAndChildren(child!.AsObject())))
            {
                yield return child;
            }
        }
    }

    private static async Task<(string ProjectId, string ExpenseCategoryId, string RemarkFieldId)> SetupAsync(HandlerTestHost host)
    {
        InlineGlWorkbookBuilder? gl = null;
        var projectId = await InlineWorkbookProject.SetupAsync(host, builder =>
        {
            gl = builder;
            builder
                .WithColumns("傳票號碼", "傳票項次", "傳票日期", "科目代號", "科目名稱", "摘要", "建立人員", "核准人員", "人工傳票", "金額", "借方旗標", "合成備註")
                .AddRow("V1", "1", "2025-03-05", "1101", "現金", "合成收款", "甲", "乙", 1, 1000, 1, "甲案")
                .AddRow("V1", "2", "2025-03-05", "4101", "銷貨收入", "合成收款", "甲", "乙", 1, 1000, 0, "甲案")
                .AddRow("V2", "1", "2025-03-30", "1170", "應收帳款", "合成賒銷", "乙", "乙", 0, 2000, 1, "乙案")
                .AddRow("V2", "2", "2025-03-30", "4101", "銷貨收入", null, "乙", "乙", 0, 2000, 0, null)
                .AddRow("V3", "1", "2025-06-28", "4101", "銷貨收入", "合成折讓", "甲", "丙", 1, 300, 1, "乙案")
                .AddRow("V3", "2", "2025-06-28", "1170", "應收帳款", "合成折讓", "甲", "丙", 1, 300, 0, "乙案")
                .AddRow("V4", "1", "2025-07-10", "6112", "租金支出", "合成租金", "丙", "丙", 0, 500, 1, null)
                .AddRow("V4", "2", "2025-07-10", "1101", "現金", "合成租金", "丙", "丙", 0, 500, 0, null)
                .AddRow("V5", "1", "2025-08-12", "6125", "修繕費", "合成修繕", "丙", "丙", 0, 700, 1, null)
                .AddRow("V5", "2", "2025-08-12", "1101", "現金", "合成修繕", "丙", "丙", 0, 700, 0, null);
        });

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

        // 自訂分類「合成費用」底下有一層「合成租金」，兩者的分類用途相同，只有「僅分類本身」分得出來。
        var categories = new JsonArray(AccountCategoryBuiltIns.All
            .Select(category => (JsonNode)Category(category.CategoryId, category.Label, category.Ordinal, category.SemanticRole, null))
            .ToArray())
        {
            Category("draft-1", "合成費用", 5, "operating_expense", null),
            Category("draft-2", "合成租金", 6, "operating_expense", "draft-1")
        };
        var snapshot = await host.DispatchAsync("accountCategory.save",
            new JsonObject { ["revision"] = 1, ["categories"] = categories }.ToJsonString());
        var expenseCategoryId = snapshot.GetProperty("categories").EnumerateArray()
            .Single(category => category.GetProperty("label").GetString() == "合成費用")
            .GetProperty("categoryId").GetString()!;

        await ImportAccountMappingAsync(host,
            ("1101", "現金", "Cash"),
            ("1170", "應收帳款", "Receivables"),
            ("4101", "銷貨收入", "Revenue"),
            ("6112", "租金支出", "合成租金"),
            ("6125", "修繕費", "合成費用"));
        await host.DispatchAsync("validate.run");

        var remarkFieldId = await ScalarAsync<string>(host, projectId,
            "SELECT field_id FROM gl_rde_field WHERE source_column = '合成備註';");
        return (projectId, expenseCategoryId, remarkFieldId);
    }

    private static JsonObject Category(string id, string label, int ordinal, string role, string? parentId) => new()
    {
        ["categoryId"] = id,
        ["label"] = label,
        ["ordinal"] = ordinal,
        ["semanticRole"] = role,
        ["parentCategoryId"] = parentId
    };

    private static async Task<T> ScalarAsync<T>(HandlerTestHost host, string projectId, string sql)
    {
        await using var connection = new SqliteProjectDatabase(new JetProjectFolder(host.ProjectsRoot)).CreateConnection(projectId);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync();
        return (T)Convert.ChangeType(value!, typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }
}
