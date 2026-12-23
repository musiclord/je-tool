using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using JET.Application;
using JET.Domain;
using JET.Infrastructure;
using JET.Tests.Infrastructure;
using Xunit;

namespace JET.Tests.Application;

/// <summary>
/// 照使用者操作的順序，用正式的 dispatcher 走一遍合成案件，記下每個 action 收到的資料與回應的形狀。
/// 送出的資料照前端畫面實際組出來的格式寫，各 action 旁註明前端的出處。前端測試再用記下的形狀核對自己送出的資料，
/// 兩邊對不上就失敗，所以這裡的格式寫錯時會被前端測試抓到。
/// 合成資料刻意放進幾種有問題的列，匯出後也回頭修改上游資料，讓差異清單、警告與條件失效這些畫面會遇到的回應都有紀錄。
/// </summary>
internal static class ActionShapeJourney
{
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    /// <summary>列出以資料當鍵的物件路徑。路徑格式是「action request|response」，後面接 .欄位，[] 表示陣列元素。</summary>
    internal static readonly IReadOnlySet<string> MapPaths = new HashSet<string>(StringComparer.Ordinal)
    {
        // 攸關資料元素的值以後端產生的欄位識別（rde.…）為鍵。
        "query.filterHitsPage response.rows[].customValues",
        "query.filterVoucherRowsPage response.rows[].customValues",
        "query.infSamplePage response.rows[].customValues",
    };

    /// <summary>
    /// 列出會改資料、寫入後由 WorkflowResultStateSupport.AfterMutationAsync 讀回結果狀態與報告清單的 action。
    /// accountCategory.save 也走同一段程式，但這個流程走得到它讀不回報告清單的情形，所以在 <see cref="UnreachedKinds"/> 分開宣告。
    /// </summary>
    private static readonly string[] MutationActions =
    [
        "project.update",
        "import.gl.fromFile",
        "import.tb.fromFile",
        "import.accountMapping.fromFile",
        "import.authorizedPreparer.fromFile",
        "import.authorizedPreparer.clear",
        "import.holiday.fromFile",
        "import.makeupDay.fromFile",
        "calendar.setNonWorkingDays",
        "mapping.commit.gl",
        "mapping.commit.tb",
        "accountMapping.save",
    ];

    /// <summary>
    /// 列出正式後端會回傳、但這個流程沒辦法穩定走到的型別。每一項都寫明哪段程式會產生它、為什麼走不到，產生契約時再加進對應的路徑。
    /// 如果流程之後走到了，這項宣告會被判定為多餘而失敗，這時要從這裡拿掉。前端測試如果要刻意假造正式後端根本不會回傳的資料，
    /// 請改用 action-contract.cjs 的 unchecked，不要列在這裡。
    /// </summary>
    internal static readonly IReadOnlyList<(string Path, string Kind)> UnreachedKinds =
    [
        // 情境寫入完成後才讀取結果狀態與報告清單，合成流程沒辦法穩定在這個時間點讓資料庫讀取失敗。
        // 讀取失敗時，FilterScenarioBatchWriter 保留成功的結果並回傳既有提醒，staleState 與 reports 為 null。
        // 報告清單另外在讀取失敗或超過 3 秒時回 null 與提醒，這段流程把清單更新期限固定成不會到期（見 RecordAsync），所以也走不到。
        ("filter.scenario.save response.staleState", "null"),
        ("filter.scenario.save response.reports", "null"),
        ("filter.scenario.save response.reportWarning", "string"),
        ("filter.scenario.remove response.staleState", "null"),
        ("filter.scenario.remove response.reports", "null"),
        ("filter.scenario.remove response.reportWarning", "string"),
        ("filter.scenario.recheck response.staleState", "null"),
        ("filter.scenario.recheck response.reports", "null"),
        ("filter.scenario.recheck response.reportWarning", "string"),
        ("filter.scenario.rename response.staleState", "null"),
        ("filter.scenario.rename response.reports", "null"),
        ("filter.scenario.rename response.reportWarning", "string"),
        // ReportExportSupport.ReadReportCatalogAfterPublicationAsync 在檔案發布之後讀報告清單，失敗或超過 3 秒時回 null 與警告。
        // 發布與讀清單之間沒有可以介入的時間點，這段流程也把清單更新期限固定成不會到期（見 RecordAsync），所以走不到。
        ("export.validationReports response.reports", "null"),
        ("export.validationReports response.reportWarning", "string"),
        ("export.prescreenReport response.reports", "null"),
        ("export.prescreenReport response.reportWarning", "string"),
        ("export.criteriaSelectionReport response.reports", "null"),
        ("export.criteriaSelectionReport response.reportWarning", "string"),
        ("export.workingPaperStream response.reports", "null"),
        ("export.workingPaperStream response.reportWarning", "string"),
        // ImportAccountMappingFromFileHandler 只在匯入完成後計算兩種差異數失敗時回 null，這時匯入本身已經完成。這種失敗無法穩定重現。
        ("import.accountMapping.fromFile response.mappingOnlyCount", "null"),
        ("import.accountMapping.fromFile response.unmappedCount", "null"),
        // 後端存好變更後才讀結果狀態與報告清單。讀不回來時仍回報成功，讀不到的項目回 null，另外附上一句提醒。
        // 這幾個 action 的這三個欄位都由同一段程式產生。這個流程只在 accountCategory.save 讓報告清單檔被占用，其他 action 走不到這種情形。
        // 結果狀態讀取失敗的情形沒辦法穩定重現，所以 accountCategory.save 也要宣告 staleState。
        ("accountCategory.save response.staleState", "null"),
        .. MutationActions.SelectMany(action => new[]
        {
            ($"{action} response.staleState", "null"),
            ($"{action} response.reports", "null"),
            ($"{action} response.reportWarning", "string"),
        }),
    ];

    private const string Scope = "auditPeriod";

    internal static async Task<ActionShapeRecorder> RecordAsync()
    {
        // 報告清單更新有 3 秒期限，這是給畫面的時間上限，和資料形狀無關。這段流程固定等到清單更新完成，
        // 記到的形狀才不會隨機器快慢改變。
        // 這個設定只影響這個非同步流程，同時執行的其他測試仍用系統時間。報告清單檔被其他程式占用的情況照常走得到，見 accountCategory.save。
        ReportExportSupport.CatalogRefreshClock.Value = NeverExpiringClock.Instance;
        var recorder = new ActionShapeRecorder(MapPaths);
        var shell = new JourneyHostShell();
        var temporaryFiles = new List<string>();
        using var host = new HandlerTestHost(hostShell: shell);
        try
        {
            await WalkAsync();
        }
        finally
        {
            foreach (var path in temporaryFiles)
            {
                TestWorkbookBuilder.Delete(path);
            }
        }

        foreach (var (path, kind) in UnreachedKinds)
        {
            recorder.Declare(path, kind);
        }

        return recorder;

        async Task<JsonElement> Send(string action, object? payload = null)
        {
            var json = JsonSerializer.Serialize(payload ?? new { }, Wire);
            var response = await host.DispatchAsync(action, json);
            using var request = JsonDocument.Parse(json);
            recorder.Record(action, request.RootElement, response);
            return response;
        }

        // 送出後端會擋下的資料時只記錄請求，讓畫面在這種情形送出的欄位也留下紀錄（例如舊情境的條件用到已拿掉的攸關金額欄，沒改掉就儲存）。
        async Task SendRejected(string action, JsonObject payload, string expectedCode)
        {
            var json = payload.ToJsonString();
            try
            {
                await host.DispatchAsync(action, json);
            }
            catch (JetActionException error) when (error.Code == expectedCode)
            {
                using var request = JsonDocument.Parse(json);
                recorder.RecordRejectedRequest(action, request.RootElement);
                return;
            }

            throw new InvalidOperationException($"{action} 應該以 {expectedCode} 擋下，卻成功了。");
        }

        // 報告已產生後，寫入操作紀錄失敗時，正式回應會在 warnings 裡附上提醒。
        // 同一個案件稍後還要重開，所以只讓這次匯出的操作紀錄寫入失敗，保留資料表與原有紀錄。
        async Task<JsonElement> ExportWithOperationLogWarningAsync(string projectId, string action, object payload)
        {
            await ReportRevisionStateTests.ExecuteAsync(host, projectId, "sqlite", $"""
                CREATE TRIGGER synthetic_report_log_failure AFTER INSERT ON operation_log
                WHEN NEW.operation = '{ProjectOperations.ReportPublish}'
                BEGIN
                    SELECT RAISE(ABORT, 'synthetic report log failure');
                END;
                """);
            try
            {
                return await Send(action, payload);
            }
            finally
            {
                await ReportRevisionStateTests.ExecuteAsync(host, projectId, "sqlite", "DROP TRIGGER synthetic_report_log_failure;");
            }
        }

        async Task<JsonElement> Demo(string action)
        {
            var response = await DemoProjectPipeline.DispatchDemoFixtureAsync(action);
            using var request = JsonDocument.Parse("{}");
            recorder.Record(action, request.RootElement, response);
            return response;
        }

        string Track(string path)
        {
            temporaryFiles.Add(path);
            return path;
        }

        async Task WalkAsync()
        {
            // 開啟 JET：app.js 依序送出連線檢查與目前使用者，ui-core.js 讀本機案件清單。
            await Send("system.ping");
            await Send("system.whoAmI");
            await Send("project.listLocal");

            // 第一步建立案件：create-step.js 的建立案件的表單。期末財報準備日先填和查核期間不相符的年份，後端會回警告。
            // 之後修改案件資料時先清空、再填錯一次，最後改回示範值。
            var demo = await Demo("project.loadDemo");
            var project = demo.GetProperty("project");
            var clientName = project.GetProperty("clientName").GetString();
            var projectCode = project.GetProperty("projectCode").GetString();
            var prepStartDate = project.GetProperty("prepStartDate").GetString();
            const string mismatchedPrepStartDate = "2020-01-01";
            // create-step.js 允許先不填期末財報準備日（送 null），之後在案件資料補上。這裡先建一個這樣的案件。
            var undatedProject = await Send("project.create", new
            {
                projectName = "合成未填準備日",
                projectCode,
                clientName,
                periodStart = project.GetProperty("periodStart").GetString(),
                periodEnd = project.GetProperty("periodEnd").GetString(),
                prepStartDate = (string?)null,
            });
            var created = await Send("project.create", new
            {
                projectName = "合成形狀紀錄",
                projectCode,
                clientName,
                periodStart = project.GetProperty("periodStart").GetString(),
                periodEnd = project.GetProperty("periodEnd").GetString(),
                prepStartDate = mismatchedPrepStartDate,
            });
            var projectId = created.GetProperty("projectId").GetString()!;
            // 每個新案件的抽樣種子是隨機的，而合成總帳有總帳日期空白的列，抽到和沒抽到這些列時，抽樣明細的形狀不同。
            // 這裡把種子固定下來，每次產生的契約才會相同。
            await FixSampleSeedAsync(projectId);
            // ui-core.js 開啟案件只送案件識別 projectId，之後回案件清單時重讀本機案件。
            await Send("project.load", new { projectId });
            // 使用者在 JET 以外改了設定檔的建案者：重新開啟案件時照案件資料庫改回，回應列出改回的項目。
            await EditSettingsFileAsync(projectId, document => document["operatorId"] = "合成的另一位建案者");
            await Send("project.load", new { projectId });
            await Send("project.listLocal");
            foreach (var value in new[] { null, mismatchedPrepStartDate, prepStartDate })
            {
                await Send("project.update", new { clientName, projectCode, prepStartDate = value });
            }

            await Send("project.saveProgress", new { currentStep = 1 });

            // 第二步匯入：import-step.js 先選檔、讀工作表、預覽十列，再整批匯入。GL 用示範檔加工的合成檔（見 SyntheticGl）。
            var glExport = await Demo("demo.exportGlFile");
            var tbExport = await Demo("demo.exportTbFile");
            var glPath = Track(SyntheticGl(glExport.GetProperty("filePath").GetString()!));
            var unreadableApprovalGlPath = Track(SyntheticGl(glExport.GetProperty("filePath").GetString()!, unreadableApprovalDate: true));
            var tbPath = tbExport.GetProperty("filePath").GetString()!;
            shell.NextFiles = [];
            await Send("host.selectFiles", new { title = "選擇 GL 來源檔（可多選）", extensions = SourceExtensions });
            shell.NextFiles = [glPath];
            await Send("host.selectFiles", new { title = "選擇 GL 來源檔（可多選）", extensions = SourceExtensions });
            await ImportAsync("import.gl.fromFile", glPath, "合成總帳.xlsx");
            // 先用文字檔版本的總帳，在待匯入清單指定編碼與分隔符整批取代，之後再換回 Excel 版。
            var glCsvPath = Track(WorkbookCsv(glPath, [], _ => []));
            await Send("import.gl.fromFile", new
            {
                mode = "replace",
                sources = new[] { new { filePath = glCsvPath, fileName = "合成總帳.csv", encoding = "utf-8", delimiter = "," } },
            });
            // 來源檔前面有標題列時，使用者在待匯入清單指定「欄名在第幾列」，預覽與匯入都帶這個值（Access 不適用）。
            var glTitledCsvPath = Track(Path.Combine(Path.GetTempPath(), $"jet-shape-titled-{Guid.NewGuid():N}.csv"));
            File.WriteAllText(
                glTitledCsvPath,
                "合成總帳標題\n" + File.ReadAllText(glCsvPath, new UTF8Encoding(false)),
                new UTF8Encoding(false));
            await Send("import.previewFile", new { filePath = glTitledCsvPath, limit = 10, encoding = "utf-8", delimiter = ",", headerRow = 2 });
            await Send("import.gl.fromFile", new
            {
                mode = "replace",
                sources = new[]
                {
                    new { filePath = glTitledCsvPath, fileName = "合成總帳（有標題列）.csv", encoding = "utf-8", delimiter = ",", headerRow = 2 },
                },
            });
            // 重開案件時來源清單也帶欄名在第幾列。
            await Send("project.load", new { projectId });
            await ImportAsync("import.gl.fromFile", glPath, "合成總帳.xlsx");
            await ImportAsync("import.tb.fromFile", tbPath, tbExport.GetProperty("fileName").GetString()!);

            // 文字檔：使用者在待匯入清單指定編碼與分隔符（import-step.js）。同一份文字檔再加入一次時後端提醒可能重複匯入，
            // 之後再用整批取代換回來。
            var tbMapping = JsonSerializer.Deserialize<Dictionary<string, string>>(
                demo.GetProperty("tb").GetProperty("mapping").GetRawText())!;
            var tbCsvPath = Track(TrialBalanceCsv(tbPath, tbMapping[TbMappingKeys.DebitAmount], tbMapping[TbMappingKeys.CreditAmount]));
            // 使用者誤選一份報表格式的文字檔（整份只有一欄）：檢查與預覽都附上提醒，使用者最後沒有匯入它。
            var reportLayoutPath = Track(Path.Combine(Path.GetTempPath(), $"jet-shape-report-{Guid.NewGuid():N}.txt"));
            File.WriteAllText(reportLayoutPath, "合成報表\n第一行\n第二行\n", new UTF8Encoding(false));
            await Send("import.inspectFile", new { filePath = reportLayoutPath });
            await Send("import.previewFile", new { filePath = reportLayoutPath, limit = 10, encoding = "utf-8" });
            await Send("import.inspectFile", new { filePath = tbCsvPath });
            await Send("import.previewFile", new { filePath = tbCsvPath, limit = 10, encoding = "utf-8", delimiter = "," });
            var csvSource = new { filePath = tbCsvPath, fileName = "合成試算表.csv", encoding = "utf-8", delimiter = "," };
            foreach (var mode in new[] { "replace", "append", "replace" })
            {
                await Send("import.tb.fromFile", new { mode, sources = new[] { csvSource } });
            }

            // 右側資料預覽與第三步的原始資料預覽：data-preview.js、mapping-step.js。
            foreach (var dataset in new[] { "pbcGl", "pbcTb" })
            {
                // 欄位配對每頁最多讀 200 筆，offset 是實際送出的頁起點。
                await Send("query.dataPreview", new { dataset, limit = 200, offset = 0 });
                // 換到下一頁：總筆數與統計只在第一頁計算，續頁回 null。
                await Send("query.dataPreview", new { dataset, limit = 1, offset = 1 });
            }

            // 第三步欄位配對：mapping-step.js 的值清單與確認配對。
            var loaded = await Send("project.load", new { projectId });
            var profileColumn = loaded.GetProperty("importState").GetProperty("gl").GetProperty("columns")[0].GetString();
            var profile = await Send("mapping.valueProfile", new
            {
                dataset = "gl", sourceColumn = profileColumn, limit = 50, comparisonValues = Array.Empty<string>(),
                checkSourceValues = false,
            });
            // 來源欄勾了往下填補時，mapping-step.js 另帶 fillDown，列數照填補後計數。
            await Send("mapping.valueProfile", new
            {
                dataset = "gl", sourceColumn = profileColumn, limit = 50, comparisonValues = new[] { "1", "0" },
                checkSourceValues = true, fillDown = true,
            });
            await Send("mapping.valueProfile", new
            {
                dataset = "gl", sourceColumn = profileColumn, comparisonOnly = true,
                // mapping-step.js 只濾掉空字串，所以使用者輸入只有空白的代碼時照樣會送出，後端回的比對鍵是 null。
                comparisonValues = profile.GetProperty("values").EnumerateArray()
                    .Select(value => value.GetProperty("value").GetString()).Append("新代碼").Append(" ").ToArray(),
            });
            var glMapping = JsonSerializer.Deserialize<Dictionary<string, string>>(
                demo.GetProperty("gl").GetProperty("mapping").GetRawText())!;
            // 合成總帳多一個核准人員欄（見 SyntheticGl），配對後抽樣明細與高風險條件彙總才有核准人員。
            var syntheticGlMapping = new Dictionary<string, string>(glMapping, StringComparer.Ordinal)
            {
                [GlMappingKeys.ApprovedBy] = "合成核准人員",
            };
            var amountMode = demo.GetProperty("gl").GetProperty("amountMode").GetString()!;
            // 新的攸關資料元素欄位不帶 fieldId，由後端配置識別，之後再確認配對時沿用後端給的識別。
            var newRdeFields = new JsonArray
            {
                new JsonObject { ["sourceColumn"] = "合成部門", ["label"] = "合成部門", ["valueType"] = "text" },
                new JsonObject { ["sourceColumn"] = "合成金額欄", ["label"] = "合成金額欄", ["valueType"] = "amount" },
            };
            // 傳票摘要先配到整欄空白的欄，後端回警告，之後再改回「摘要」欄確認一次。
            var misMapped = new Dictionary<string, string>(syntheticGlMapping, StringComparer.Ordinal)
            {
                [GlMappingKeys.Description] = "合成空白欄",
            };
            var firstGlCommit = await Send("mapping.commit.gl", GlCommit(misMapped, amountMode, newRdeFields));
            var rdeFields = CommittedRdeFields(firstGlCommit);
            // 來源有一欄到期日，裡面有讀不成日期的值，也有年份不尋常的日期。使用者把它配成日期型別的攸關資料元素，
            // 回應帶日期提醒。看過之後不留這個欄位，照原本的攸關資料元素繼續。
            var withDueDate = (JsonArray)rdeFields.DeepClone();
            withDueDate.Add(new JsonObject { ["sourceColumn"] = "合成到期日", ["label"] = "合成到期日", ["valueType"] = "date" });
            await Send("mapping.commit.gl", GlCommit(syntheticGlMapping, amountMode, withDueDate));
            // 先試借方、貸方金額分開的配對，不配傳票項次，另配分錄來源與過帳狀態（只認列已過帳，空白也算），
            // 人工/自動分錄只指定自動代碼、其餘算人工，空白不分類。重開案件看一次，再改回單一金額欄的配對。
            // mapping-step.js 有配過帳狀態時一併送 postingStatusPolicy，沒有配傳票核准日時 approvalDateMode 送 unmapped。
            var dualMapping = new[]
            {
                GlMappingKeys.VoucherNumber, GlMappingKeys.GlDate, GlMappingKeys.AccountNumber, GlMappingKeys.AccountName, GlMappingKeys.Description,
            }.ToDictionary(key => key, key => glMapping[key], StringComparer.Ordinal);
            dualMapping[GlMappingKeys.DebitAmount] = "合成借方金額";
            dualMapping[GlMappingKeys.CreditAmount] = "合成貸方金額";
            dualMapping[GlMappingKeys.SourceModule] = "合成分錄來源";
            dualMapping[GlMappingKeys.PostingStatus] = "合成過帳狀態";
            var dualCommit = GlCommit(dualMapping, GlAmountModeNames.Dual, rdeFields, approvalDateMode: "unmapped");
            dualCommit["postingStatusPolicy"] = new JsonObject
            {
                ["acceptedValues"] = new JsonArray("已過帳"), ["includeBlank"] = true,
            };
            dualCommit["manualAutoPolicy"] = new JsonObject
            {
                ["manualValues"] = new JsonArray(), ["automaticValues"] = new JsonArray("0"),
                ["unlistedValueKind"] = ManualAutoValueKindNames.Manual, ["blankValueKind"] = ManualAutoValueKindNames.Unclassified,
            };
            await Send("mapping.commit.gl", dualCommit);
            await Send("project.load", new { projectId });
            // 勾選傳票號碼與總帳日期往下填補空白，回應會帶回勾選的欄位與填了幾格。
            var glCommit = await Send(
                "mapping.commit.gl",
                GlCommit(syntheticGlMapping, amountMode, rdeFields, fillDownFields: new JsonArray(GlMappingKeys.VoucherNumber, GlMappingKeys.GlDate)));
            var moneyFieldId = glCommit.GetProperty("rdeFields").EnumerateArray()
                .Single(field => field.GetProperty("valueType").GetString() == "amount")
                .GetProperty("fieldId").GetString()!;
            // 試算表同樣先把科目名稱配到整欄空白的欄，後端回警告，再改回正確的欄。
            var changeMode = demo.GetProperty("tb").GetProperty("changeMode").GetString()!;
            await Send("mapping.commit.tb", TbCommit(new Dictionary<string, string>(tbMapping, StringComparer.Ordinal)
            {
                [TbMappingKeys.AccountName] = "合成空白欄",
            }, changeMode));
            // 變動金額另有三種給法：直接給年度變動、給期初與期末餘額、給期初與期末的借貸方（見 TrialBalanceCsv）。
            // 使用者依來源檔的欄位選一種，這裡三種都確認一次，最後改回示範資料的借方、貸方金額。
            foreach (var (mode, columns) in new (string, Dictionary<string, string>)[]
            {
                (TbChangeModeNames.Direct, new() { [TbMappingKeys.ChangeAmount] = "合成年度變動" }),
                (TbChangeModeNames.OpenClose, new()
                {
                    [TbMappingKeys.OpeningBalance] = "合成期初餘額", [TbMappingKeys.ClosingBalance] = "合成期末餘額",
                }),
                (TbChangeModeNames.OpenCloseBySide, new()
                {
                    [TbMappingKeys.OpeningDebitBalance] = "合成期初借方", [TbMappingKeys.OpeningCreditBalance] = "合成期初貸方",
                    [TbMappingKeys.ClosingDebitBalance] = "合成期末借方", [TbMappingKeys.ClosingCreditBalance] = "合成期末貸方",
                }),
            })
            {
                var modeMapping = new Dictionary<string, string>(columns, StringComparer.Ordinal)
                {
                    [TbMappingKeys.AccountNumber] = tbMapping[TbMappingKeys.AccountNumber], [TbMappingKeys.AccountName] = tbMapping[TbMappingKeys.AccountName],
                };
                await Send("mapping.commit.tb", TbCommit(modeMapping, mode));
            }

            await Send("mapping.commit.tb", TbCommit(tbMapping, changeMode));
            foreach (var dataset in new[] { "gl", "tb", "glExcluded", "calendar", "schemaOverview" })
            {
                await Send("query.dataPreview", new { dataset });
            }

            // GL(未納入測試) 只看一種未納入原因，換頁時沿用同一種（日期不符分成四種原因）。
            await Send("query.dataPreview", new { dataset = "glExcluded", limit = 200, offset = 0, exclusionReason = "afterPeriod" });
            await Send("query.dataPreview", new { dataset = "glExcluded", limit = 1, offset = 1, exclusionReason = "afterPeriod" });

            // 還沒上傳假日檔、匯入授權編製人員清單與科目配對，就先跑一次驗證與預篩選。
            // 需要這些資料的規則無法執行，回應帶後端寫的原因，畫面只顯示這一句（validate-step.js）。
            await Send("validate.run");
            await Send("prescreen.run");

            // 第二步的行事曆與授權編製人員：import-step.js。行事曆範本第一列是標題，欄名在第二列（同 MutationInvalidationStateTests）。
            var holidayFile = Track(TestWorkbookBuilder.WriteWorkbook(sheet =>
            {
                sheet.Cell(1, 1).Value = "Synthetic calendar";
                sheet.Cell(2, 1).Value = "Date_of_Holiday";
                sheet.Cell(2, 2).Value = "Holiday_Name";
                sheet.Cell(2, 3).Value = "IS_Holiday";
                sheet.Cell(3, 1).Value = "2025-01-01";
                sheet.Cell(3, 2).Value = "合成假日";
                sheet.Cell(3, 3).Value = "Y";
            }));
            var makeupFile = Track(TestWorkbookBuilder.WriteWorkbook(sheet =>
            {
                sheet.Cell(1, 1).Value = "Synthetic calendar";
                sheet.Cell(2, 1).Value = "Date_of_MakeUpday";
                sheet.Cell(3, 1).Value = "2025-02-08";
            }));
            const string holidayTitle = "選擇假日檔（Date_of_Holiday、Holiday_Name、IS_Holiday）";
            shell.NextFile = null;
            await Send("host.selectFile", new { title = holidayTitle, extensions = new[] { ".xlsx" } });
            shell.NextFile = holidayFile;
            var holiday = await Send("host.selectFile", new { title = holidayTitle, extensions = new[] { ".xlsx" } });
            await Send("import.holiday.fromFile", new
            {
                filePath = holiday.GetProperty("filePath").GetString(), fileName = holiday.GetProperty("fileName").GetString(),
            });
            await Send("import.makeupDay.fromFile", new { filePath = makeupFile, fileName = Path.GetFileName(makeupFile) });
            await Send("calendar.setNonWorkingDays", new { days = new[] { 0, 6 } });

            var preparerFile = await Demo("demo.exportAuthorizedPreparerFile");
            var preparerPath = preparerFile.GetProperty("filePath").GetString()!;
            var preparerSheets = await Send("import.inspectFile", new { filePath = preparerPath });
            var preparerSheet = FirstSheet(preparerSheets);
            await Send("import.previewFile", new { filePath = preparerPath, sheetName = preparerSheet });
            var preparer = new
            {
                filePath = preparerPath, fileName = preparerFile.GetProperty("fileName").GetString(), sheetName = preparerSheet,
                sourceColumn = "姓名",
            };
            await Send("import.authorizedPreparer.fromFile", preparer);
            await Send("import.authorizedPreparer.clear");
            await Send("import.authorizedPreparer.fromFile", preparer);
            foreach (var dataset in new[] { "authorizedPreparer", "calendar" })
            {
                await Send("query.dataPreview", new { dataset });
            }

            // 在同一段流程裡，改用前面那份沒有傳票核准日與傳票建立人員的借貸分欄配對，再跑一次驗證與預篩選。
            // 用到這兩欄的規則無法執行。週末與假日卡照常有總帳日期那一側的結果，核准日那一側只帶「只檢查了總帳日期」的說明。看完再改回原本的配對。
            await Send("mapping.commit.gl", dualCommit);
            await Send("validate.run");
            await Send("prescreen.run");
            await Send("mapping.commit.gl", GlCommit(syntheticGlMapping, amountMode, rdeFields));

            // 第四步科目配對與驗證：validate-step.js、account-mapping-editor.js。科目配對檔匯入前，科目清單的分類都是空的。
            await Send("query.accountMappingPage", new { cursor = (string?)null, pageSize = 100, search = "" });
            var accountExport = await Demo("demo.exportAccountMappingFile");
            var accountPath = Track(SyntheticAccountMapping(accountExport.GetProperty("filePath").GetString()!));
            // 先匯入一份欄名不是標準名稱的科目配對檔，後端會依欄位順序對應並提醒，之後再改用正確的檔案匯入。
            var renamedAccountPath = Track(SyntheticAccountMapping(accountExport.GetProperty("filePath").GetString()!, renameHeaders: true));
            await Send("import.accountMapping.fromFile", new { filePath = renamedAccountPath, fileName = "合成科目配對（欄名不同）.xlsx" });
            // 再改用文字檔匯入，其中一個科目名稱用引號包住、內含換行，匯入照常完成並附上提醒。
            var accountCsvPath = Track(AccountMappingCsvWithLineBreak(accountPath));
            await Send("import.accountMapping.fromFile", new { filePath = accountCsvPath, fileName = "合成科目配對.csv" });
            await Send("import.accountMapping.fromFile", new { filePath = accountPath, fileName = "合成科目配對.xlsx" });
            await Send("query.dataPreview", new { dataset = "accountMapping" });
            var accounts = await Send("query.accountMappingPage", new { cursor = (string?)null, pageSize = 1, search = "" });
            await Send("query.accountMappingPage", new
            {
                cursor = accounts.GetProperty("nextCursor").GetString(), pageSize = 1, search = "",
            });
            await Send("query.accountMappingPage", new { cursor = (string?)null, pageSize = 100, search = "1" });
            // 第五步科目編號清單的選取樹（filter-values.js）：依分類讀，也可以不分類搜尋。
            await Send("query.accountMappingPage", new
            {
                categoryId = "builtin.cash", search = "", pageSize = 200, cursor = (string?)null,
            });
            await Send("query.accountMappingPage", new
            {
                categoryId = (string?)null, search = "1", pageSize = 200, cursor = (string?)null,
            });
            var firstAccountNumber = accounts.GetProperty("rows")[0].GetProperty("accountNumber").GetString();
            await Send("accountMapping.save", new { changes = new[] { new { accountNumber = firstAccountNumber, categoryId = "builtin.cash" } } });

            var categoryState = (await Send("project.load", new { projectId })).GetProperty("accountCategory");
            var categorySnapshot = CategoryPayload(categoryState);
            // validate-step.js 新增的分類帶 draft-N 暫時識別，放到上層底下時沿用上層的 semanticRole。
            var cashRole = categoryState.GetProperty("categories").EnumerateArray()
                .Single(category => category.GetProperty("categoryId").GetString() == "builtin.cash")
                .GetProperty("semanticRole").GetString();
            var categories = categorySnapshot["categories"]!.AsArray();
            categories.Add(new JsonObject
            {
                ["label"] = "合成下層分類",
                ["ordinal"] = categories.Count,
                ["semanticRole"] = cashRole,
                ["parentCategoryId"] = "builtin.cash",
                ["categoryId"] = "draft-1",
            });
            await Send("accountCategory.save", categorySnapshot);

            var validation = await Send("validate.run", new { sampleSize = 59 });
            var validationResultId = validation.GetProperty("resultRef").GetProperty("resultId").GetString()!;
            foreach (var kind in new[] { "unmapped", "mappingOnly" })
            {
                await CursorPagesAsync("query.accountMappingDifferencePage", new JsonObject { ["kind"] = kind });
            }

            await CursorPagesAsync("query.accountMappingBlankPage", new JsonObject());
            await PagedAsync("query.completenessDiffPage", new JsonObject(), "accountNumber", "9999");
            await PagedAsync("query.completenessDiffPage", new JsonObject { ["includeMatched"] = true }, "accountNumber", "9999");
            await PagedAsync("query.voucherBalancePage", new JsonObject(), "voucherNumber", "SHAPE");
            await PagedAsync("query.sourceQualityPage", new JsonObject(), "voucherNumber", "SHAPE");
            foreach (var category in new[] { "blankAccountNumber", "blankVoucherNumber", "blankDescription", "approvalDateNotInPeriod" })
            {
                await PagedAsync("query.blankRecordsPage", new JsonObject { ["category"] = category }, "voucherNumber", "SHAPE");
            }

            await ExportWithOperationLogWarningAsync(projectId, "export.validationReports", new { resultId = validationResultId });
            await Send("export.accountMappingTemplate", new { resultId = validationResultId, onlyIfMissing = true });
            await Send("export.accountMappingTemplate", new { resultId = validationResultId, onlyIfMissing = false });

            // 第四步預篩選：validate-step.js、export-step.js。各預篩選結果先讀一頁五十筆，展開後用共用的分頁表格。
            var prescreen = await Send("prescreen.run");
            var prescreenResultId = prescreen.GetProperty("resultRef").GetProperty("resultId").GetString()!;
            // 第四步照舊版沒有編製分錄較少的人員與使用較少的科目這兩條規則，這裡不列 rareAccount。
            foreach (var ruleKey in new[] { "blankDescription", "weekendPosting", "holidayPosting" })
            {
                await Send("query.prescreenPage", new { ruleKey, pageSize = 50 });
                await PagedAsync("query.prescreenPage", new JsonObject { ["ruleKey"] = ruleKey }, "voucherNumber", "SHAPE");
            }

            await PagedAsync("query.infSamplePage", new JsonObject(), "voucherNumber", "SHAPE");
            await ExportWithOperationLogWarningAsync(projectId, "export.prescreenReport", new { resultId = prescreenResultId });

            // 第五步進階條件篩選：filter-step.js 的預覽、命中傳票、儲存、高風險條件彙總與篩選條件報告。
            var amountDraft = Scenario("合成大額分錄", "合成：金額大於門檻。", new JsonArray
            {
                FieldValue("amount", "greaterThanOrEqual", value: "100000", amountBasis: "absolute"),
                FieldValue("description", "contains", values: ["調整"], join: "OR"),
            });
            await PreviewAsync(amountDraft);
            await VoucherPagesAsync(new JsonObject { ["populationScope"] = Scope, ["scenario"] = amountDraft.DeepClone() });
            await SaveAsync(amountDraft, null);
            var cashDraft = Scenario("合成借方現金", "合成：借方為現金的分錄。", new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "group", ["join"] = "AND", ["conditions"] = new JsonArray
                    {
                        new JsonObject { ["type"] = "drCrOnly", ["join"] = "AND", ["drCr"] = "debit" },
                        // ui-core.js newFilterCondition('accountSide') 的預設值。
                        new JsonObject
                        {
                            ["type"] = "accountSide", ["join"] = "AND", ["categoryMode"] = "is",
                            ["categoryIds"] = new JsonArray("builtin.cash"), ["categorySelection"] = "subtree",
                        },
                    },
                },
            });
            await SaveAsync(cashDraft, null);
            // 常用篩選條件的卡片：filter-step.js 在根層送 source:'common'，editorOrigins 第 2 版逐條記卡片代號，名稱與動機由系統產生。
            var commonDraft = Scenario("特定摘要(如迴轉、調整等)", "合成：特定摘要。", new JsonArray
            {
                FieldValue("description", "contains", values: ["迴轉", "調整"]),
            }, cards: ["specificKeywords"], automatic: true);
            commonDraft["source"] = "common";
            await PreviewAsync(commonDraft);
            await SaveAsync(commonDraft, null);
            // 沒有編輯來源的情境：filter-step.js 預覽時不帶編輯來源與來源代碼。
            var legacyBare = (JsonObject)commonDraft.DeepClone();
            legacyBare.Remove("source");
            legacyBare.Remove("editorOrigins");
            await Send("filter.preview", new JsonObject { ["populationScope"] = Scope, ["scenario"] = legacyBare.DeepClone() });
            // 編輯後存回原位置：存第 2 版編輯來源，卡片對應不回來所以記 null，也不帶來源代碼。
            var resaved = (JsonObject)legacyBare.DeepClone();
            resaved["editorOrigins"] = Origins(false, new string?[] { null });
            await SaveAsync(resaved, 3);
            // 整張傳票條件與攸關資料元素欄位的欄位值條件。「同一傳票」屬於整張傳票條件，
            // 條件組一律逐列比對。
            var voucherDraft = new JsonObject
            {
                ["name"] = "合成整張傳票",
                ["rationale"] = "合成：攸關金額達門檻且同一傳票有貸方，或傳票借記現金。",
                ["groups"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["join"] = "OR", ["matchScope"] = "row", ["conditions"] = new JsonArray
                        {
                            new JsonObject
                            {
                                ["join"] = "AND", ["type"] = "fieldValue", ["fieldId"] = moneyFieldId,
                                ["operator"] = "greaterThanOrEqual", ["value"] = "10", ["amountBasis"] = "absolute",
                            },
                            new JsonObject
                            {
                                ["type"] = "voucher", ["join"] = "AND", ["quantifier"] = "any", ["conditions"] = new JsonArray
                                {
                                    new JsonObject { ["type"] = "drCrOnly", ["join"] = "AND", ["drCr"] = "credit" },
                                },
                            },
                        },
                    },
                    new JsonObject
                    {
                        ["join"] = "OR", ["matchScope"] = "row", ["conditions"] = new JsonArray
                        {
                            new JsonObject
                            {
                                ["type"] = "voucher", ["join"] = "AND", ["quantifier"] = "any", ["conditions"] = new JsonArray
                                {
                                    new JsonObject { ["type"] = "drCrOnly", ["join"] = "AND", ["drCr"] = "debit" },
                                    FieldValue("accountNumber", "in", values: ["1101"]),
                                },
                            },
                        },
                    },
                },
                ["editorOrigins"] = Origins(false, [null, null], [null]),
            };
            await PreviewAsync(voucherDraft);
            await SaveAsync(voucherDraft, null);
            // 條件本身沒有 join 的情境：後端存檔時 join 有給才留，所以已儲存情境裡可能有沒有 join 的條件。
            // filter-step-saved.js 的 editScenario 重開這種情境時照原樣送回存下的條件。名稱與動機算是使用者給的。
            var noJoinDraft = Scenario("借現金、貸非現金", "借方為現金，而整張傳票沒有貸方現金的分錄。", new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "specialAccountCategoryPair", ["pairMode"] = "drNotCr", ["categorySelection"] = "subtree",
                    ["debitCategoryIds"] = new JsonArray("builtin.cash"), ["creditCategoryIds"] = new JsonArray("builtin.cash"),
                },
            });
            await PreviewAsync(noJoinDraft);
            await SaveAsync(noJoinDraft, null);
            // 預篩選結果、摘要包含任一文字（每行一個值，值裡可以有逗號）、攸關資料元素欄位的區間，以及子條件組裡的欄位值條件。
            var olderRulesDraft = Scenario("合成多種條件", "合成：預篩選、值清單與區間條件。", new JsonArray
            {
                new JsonObject { ["type"] = "prescreen", ["join"] = "AND", ["prescreenKey"] = "blankDescription" },
                new JsonObject
                {
                    ["type"] = "fieldValue", ["join"] = "OR", ["field"] = "description", ["operator"] = "contains",
                    ["values"] = new JsonArray("調整,迴轉", "合成"),
                },
                new JsonObject
                {
                    ["join"] = "OR", ["type"] = "fieldValue", ["fieldId"] = moneyFieldId, ["operator"] = "between",
                    ["from"] = "1", ["to"] = "100000", ["amountBasis"] = "absolute",
                },
                new JsonObject
                {
                    ["type"] = "group", ["join"] = "OR", ["conditions"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["join"] = "AND", ["type"] = "fieldValue", ["fieldId"] = moneyFieldId, ["operator"] = "between",
                            ["from"] = "1", ["to"] = "200", ["amountBasis"] = "signed",
                        },
                    },
                },
            });
            await PreviewAsync(olderRulesDraft);
            await SaveAsync(olderRulesDraft, null);
            // 欄位條件分頁「類別」組的「人工/自動分錄」：filter-step-sources.js conditionFromSpec 以 ui-core.js newFilterCondition('manualAuto') 為底再套上規格，
            // 其他類型的預設鍵也一起送出（frontend-journey-filter-build 的 filler 逐字斷言同一份資料）。
            var manualCheck = new JsonObject
            {
                ["join"] = "AND", ["type"] = "manualAuto", ["prescreenKey"] = "suspiciousKeywords",
                ["drCr"] = "debit", ["isManual"] = "true", ["pairMode"] = "exact",
                ["debitCategoryIds"] = new JsonArray("builtin.receivables"), ["creditCategoryIds"] = new JsonArray("builtin.revenue"),
                ["windowDays"] = "",
            };
            var commonCheckDraft = Scenario("自訂：人工分錄", "合成：人工分錄。", new JsonArray { manualCheck });
            await PreviewAsync(commonCheckDraft);
            await SaveAsync(commonCheckDraft, null);
            amountDraft["rationale"] = "合成：修改後的動機。";
            await SaveAsync(amountDraft, 1);
            // 「操作」選單只改名稱與動機：filter-step-saved.js 送位置、畫面上的名稱與改好的名稱、動機，後端不重算命中。
            await Send("filter.scenario.rename", new
            {
                populationScope = Scope, position = 5, expectedName = "借現金、貸非現金",
                name = "合成：借現金、貸非現金", rationale = "合成：改過的動機。",
            });
            await Send("project.load", new { projectId });
            // 重新檢查會產生新的結果版本，filter-step.js 之後的查詢都帶畫面上最新的 resultRef.revision。
            var rechecked = await Send("filter.scenario.recheck", new { populationScope = Scope });
            var revision = rechecked.GetProperty("resultRef").GetProperty("revision").GetString()!;
            await PagedAsync("query.filterHitsPage", new JsonObject { ["scenarioPosition"] = 1 }, "voucherNumber", "SHAPE");
            // 用到攸關資料元素的情境，命中明細會多出那個欄位。舊式條件的情境（第 6 個）搜尋 SHAPE，命中列的攸關金額有空白。
            await Send("query.filterHitsPage", new
            {
                scenarioPosition = 4, cursor = (string?)null, pageSize = 200, sort = (object?)null, search = (string?)null,
            });
            await Send("query.filterHitsPage", new
            {
                scenarioPosition = 6, cursor = (string?)null, pageSize = 200, sort = (object?)null, search = "SHAPE",
            });
            await VoucherPagesAsync(new JsonObject
            {
                ["scenarioPosition"] = 1, ["scenarioRevision"] = revision, ["populationScope"] = Scope,
            });
            await Send("query.highRiskSummaryScenarios");
            await PagedAsync("query.highRiskSummaryVoucherPage", new JsonObject(), "voucherNumber", "SHAPE");
            await PagedAsync("query.highRiskSummaryRowPage", new JsonObject(), "voucherNumber", "SHAPE");
            var criteria = await ExportWithOperationLogWarningAsync(projectId, "export.criteriaSelectionReport", new { validationResultId, revision });

            // 第六步匯出底稿：export-step.js。
            var workingPaper = await ExportWithOperationLogWarningAsync(projectId, "export.workingPaperStream", new
            {
                validationResultId, scenarioRevision = revision, scenarioPositions = new[] { 1, 2, 3, 4 },
            });
            // 第三步的「由底稿匯入欄位」：mapping-step.js 選了檔案後只送 filePath。
            // 這份底稿的配對和目前匯入的資料一致，每個欄位都帶得回來。之後案件刪除時底稿也會刪掉，先複製一份留給最後一段。
            var workingPaperPath = workingPaper.GetProperty("publishedReport").GetProperty("fullPath").GetString()!;
            await Send("mapping.restoreDraft", new { filePath = workingPaperPath });
            var workingPaperCopy = Track(Path.Combine(Path.GetTempPath(), $"jet-shape-working-paper-{Guid.NewGuid():N}.xlsx"));
            File.Copy(workingPaperPath, workingPaperCopy);
            // 第四步「用 Excel 配對」選了這份底稿：validate-step.js 先讀工作表清單，使用者選「自動化工具-科目配對資訊」後
            // 帶 sheetName 匯入。科目配對換了一份，和下面其他上游修改一樣讓已匯出的報告過期。
            await Send("import.inspectFile", new { filePath = workingPaperCopy });
            await Send("import.accountMapping.fromFile", new
            {
                filePath = workingPaperCopy, fileName = "合成_WorkingPaper.xlsx", sheetName = WorkingPaperSheetCatalog.AccountMapping,
            });

            // 匯出後回頭修改上游資料。上游修改會清除下游：
            // 已匯出的報告標成過期，已儲存情境全部清掉（AuditDependencyPolicy）。之後每個修改的回應都帶已匯出報告的狀態。
            await Send("calendar.setNonWorkingDays", new { days = new[] { 0 } });
            // 這一段的再匯入，來源檔都用 Excel 的開檔方式占住。後端照樣匯入，回應會多一則檔案正被開著的提醒，
            // 契約才錄得到 warnings 與 openElsewhereWarnings 有內容時的形狀。
            using (HoldLikeExcel(holidayFile))
            {
                await Send("import.holiday.fromFile", new { filePath = holidayFile, fileName = Path.GetFileName(holidayFile) });
            }
            using (HoldLikeExcel(makeupFile))
            {
                await Send("import.makeupDay.fromFile", new { filePath = makeupFile, fileName = Path.GetFileName(makeupFile) });
            }
            await Send("import.authorizedPreparer.clear");
            using (HoldLikeExcel(preparerPath))
            {
                await Send("import.authorizedPreparer.fromFile", preparer);
            }
            await Send("project.update", new { clientName, projectCode, prepStartDate });
            await Send("accountMapping.save", new { changes = new[] { new { accountNumber = firstAccountNumber, categoryId = "builtin.cash" } } });
            // 報告清單檔（reports.json）一時被其他程式獨占時修改分類：變更照樣儲存，回應說明報告清單沒有更新。
            var categoryAfterExport = CategoryPayload((await Send("project.load", new { projectId })).GetProperty("accountCategory"));
            // 內容和現在相同的儲存不寫入，所以加一個新分類，讓這次儲存真的寫入。
            var categoriesAfterExport = categoryAfterExport["categories"]!.AsArray();
            categoriesAfterExport.Add(new JsonObject
            {
                ["label"] = "合成匯出後分類",
                ["ordinal"] = categoriesAfterExport.Count,
                ["semanticRole"] = cashRole,
                ["parentCategoryId"] = null,
                ["categoryId"] = "draft-1",
            });
            var reportList = Path.Combine(new JetProjectFolder(host.ProjectsRoot).GetProjectDirectory(projectId), ProjectReportStore.ManifestFileName);
            using (File.Open(reportList, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                await Send("accountCategory.save", categoryAfterExport);
            }

            // 總帳再加入同一份檔案時，後端提醒可能重複匯入。之後改用示範的原始總帳整批取代，試算表也重新匯入。
            // 加入的那份總帳也正被 Excel 開著：回應同時有開著檔案與重複來源兩則提醒，只有前一則另列在 openElsewhereWarnings。
            using (HoldLikeExcel(glPath))
            {
                await ImportAsync("import.gl.fromFile", glPath, "合成總帳.xlsx", "append");
            }
            // 這時總帳有兩份來源檔。先確認一次配對：日期提醒的列號另外寫出是哪一份來源檔。
            await Send("mapping.commit.gl", GlCommit(syntheticGlMapping, amountMode, new JsonArray
            {
                new JsonObject { ["sourceColumn"] = "合成到期日", ["label"] = "合成到期日", ["valueType"] = "date" },
            }));
            await ImportAsync("import.gl.fromFile", glExport.GetProperty("filePath").GetString()!, glExport.GetProperty("fileName").GetString()!);
            // 原始總帳沒有前面那份底稿配到的核准人員欄與兩個攸關資料元素的欄：從底稿帶入時這三個列在 unmatchedFields，其餘照樣帶入。
            await Send("mapping.restoreDraft", new { filePath = workingPaperPath });
            using (HoldLikeExcel(tbCsvPath))
            {
                await Send("import.tb.fromFile", new { mode = "replace", sources = new[] { csvSource } });
            }
            // 原始總帳沒有攸關資料元素的欄，確認配對時一併拿掉。總帳重新投影會清掉科目配對，所以重新匯入科目配對檔。
            await Send("mapping.commit.gl", GlCommit(glMapping, amountMode, new JsonArray()));
            await Send("mapping.commit.tb", TbCommit(tbMapping, changeMode));
            using (HoldLikeExcel(accountPath))
            {
                await Send("import.accountMapping.fromFile", new { filePath = accountPath, fileName = "合成科目配對.xlsx" });
            }
            await Send("project.load", new { projectId });
            // 欄位配對改了，驗證結果也跟著失效，所以這裡重跑資料驗證（原始總帳沒有差異），再存情境。
            var revalidated = await Send("validate.run");
            // 情境已被上游修改清掉，這時仍能匯出底稿，第三步與第四步留空。
            // export-step.js 沒有已儲存情境時，送 null 的篩選版本與空的情境清單。
            await Send("export.workingPaperStream", new
            {
                validationResultId = revalidated.GetProperty("resultRef").GetProperty("resultId").GetString(),
                scenarioRevision = (string?)null,
                scenarioPositions = Array.Empty<int>(),
            });
            var debitDraft = Scenario("合成借方分錄", "合成：借方分錄。", new JsonArray
            {
                new JsonObject { ["type"] = "drCrOnly", ["join"] = "AND", ["drCr"] = "debit" },
            });
            var creditDraft = Scenario("合成貸方分錄", "合成：貸方分錄。", new JsonArray
            {
                new JsonObject { ["type"] = "drCrOnly", ["join"] = "AND", ["drCr"] = "credit" },
            });
            await SaveAsync(debitDraft, null);
            await SaveAsync(commonDraft, null);
            await SaveAsync(creditDraft, null);
            // 清單裡有常用篩選條件卡片的情境時改名稱與動機，回應的情境清單會帶來源代碼與卡片代號。
            await Send("filter.scenario.rename", new
            {
                populationScope = Scope, position = 2, expectedName = "特定摘要(如迴轉、調整等)",
                name = "合成：特定摘要改名", rationale = "合成：改過的特定摘要動機。",
            });
            // 原始總帳沒有核准人員欄，抽樣明細、命中明細與高風險條件彙總明細的核准人員是空的。
            foreach (var action in new[] { "query.infSamplePage", "query.highRiskSummaryRowPage" })
            {
                await Send(action, new { cursor = (string?)null, pageSize = 200, sort = (object?)null, search = (string?)null });
            }

            await Send("query.filterHitsPage", new
            {
                scenarioPosition = 1, cursor = (string?)null, pageSize = 200, sort = (object?)null, search = (string?)null,
            });

            // 較早版本的 JET 留下的案件：第三個情境改成用較早的規則版本存下、條件用到已拿掉的攸關金額欄。開啟案件、重新檢查、
            // 新增與修改其他情境時，它都列在條件失效提示裡。使用者先移除新增的情境，最後移除失效的情境。
            await RewriteAsOlderScenarioAsync(projectId, 3, moneyFieldId);
            var reopened = await Send("project.load", new { projectId });
            // 使用者打開這個舊情境，沒改掉用到已拿掉欄位的條件就按儲存，後端擋下並寫出原因。
            var olderScenario = reopened.GetProperty("filterScenarios")[2];
            // 這裡要測的是已移除的欄位，條件結構與來源標記仍要完整。結構壞掉時讀回來會是空條件，測試就會誤判通過。
            Assert.Equal(moneyFieldId, olderScenario.GetProperty("groups")[0].GetProperty("conditions")[1].GetProperty("fieldId").GetString());
            await SendRejected("filter.scenario.save", new JsonObject
            {
                ["populationScope"] = Scope, ["position"] = 3,
                ["expectedName"] = olderScenario.GetProperty("name").GetString(),
                ["scenario"] = EditedScenarioWire(olderScenario),
            }, JetErrorCodes.InvalidScenario);
            await Send("filter.scenario.recheck", new { populationScope = Scope });
            await SaveAsync(Scenario("合成貸方大額", "合成：貸方大額分錄。", new JsonArray
            {
                new JsonObject { ["type"] = "drCrOnly", ["join"] = "AND", ["drCr"] = "credit" },
                FieldValue("amount", "greaterThanOrEqual", value: "1000", amountBasis: "absolute"),
            }), null);
            debitDraft["rationale"] = "合成：修改後的借方動機。";
            await SaveAsync(debitDraft, 1);
            await Send("filter.scenario.remove", new { populationScope = Scope, position = 4, expectedName = "合成貸方大額" });
            await Send("filter.scenario.remove", new { populationScope = Scope, position = 3, expectedName = "合成貸方分錄" });
            await Send("project.load", new { projectId });

            // 各步驟共用：開啟資料夾、訊息紀錄、支援紀錄、開發工具與取消（app.js、ui-core.js、dev-panel.js）。
            await Send("host.openFolder", new { target = "projectFolder" });
            await Send("host.openFolder", new { reportId = criteria.GetProperty("publishedReport").GetProperty("reportId").GetString() });
            await Send("log.append", new { level = "info", text = "合成訊息" });
            await Send("log.recent", new { limit = 100 });
            await Send("log.recent");
            await Send("support.log.export", new { projectId });
            // dev-panel.js 從 dev.db.overview 的清單選一個資料表。
            var overview = await Send("dev.db.overview", new { });
            var tableName = overview.GetProperty("tables").EnumerateArray()
                .Where(table => table.GetProperty("rowCount").GetInt64() > 0)
                .Select(table => table.GetProperty("name").GetString()!)
                .Order(StringComparer.Ordinal)
                .First();
            await Send("dev.db.tableData", new { tableName, limit = 50, offset = 0 });
            await Send("dev.log.exportFile", new { projectId, correlationId = (string?)null });
            await Send("operation.cancel", new { requestId = "synthetic-request" });
            await Send("project.saveProgress", new { currentStep = 5 });
            await Send("project.releaseLock");
            await Send("support.log.export");

            // 回到案件清單後移除案件：app.js。案件資料夾裡還有被其他程式開著的檔案時，資料庫照樣刪除，回應提醒資料夾
            // 沒有清乾淨。使用者自己刪掉剩下的檔案後，再讀一次清單。
            await Send("project.deletePreview", new { projectId });
            var projectDirectory = new JetProjectFolder(host.ProjectsRoot).GetProjectDirectory(projectId);
            var openFile = Path.Combine(projectDirectory, "合成開啟中的檔案.txt");
            await File.WriteAllTextAsync(openFile, "合成");
            using (File.Open(openFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                await Send("project.delete", new { projectId });
            }

            Directory.Delete(projectDirectory, recursive: true);
            await Send("project.listLocal");

            // 使用者打開一開始建的另一個案件，只匯入了總帳就從前面那份底稿帶入配對，這時只帶入 GL，tb 回 null。
            var undatedProjectId = undatedProject.GetProperty("projectId").GetString();
            await Send("project.load", new { projectId = undatedProjectId });
            await ImportAsync("import.gl.fromFile", glPath, "合成總帳.xlsx");
            await Send("mapping.restoreDraft", new { filePath = workingPaperCopy });
            // 使用者改匯入另一份總帳，其中一筆傳票核准日讀不成日期。確認配對後重開案件，GL 配對會帶回這次確認的日期提醒。
            // 第四步「核准日不在期間」的明細裡，這一列的傳票核准日是空的，另帶來源那一格的原文。
            await ImportAsync("import.gl.fromFile", unreadableApprovalGlPath, "合成總帳（核准日讀不成）.xlsx");
            await Send("mapping.commit.gl", GlCommit(syntheticGlMapping, amountMode, new JsonArray()));
            await Send("project.load", new { projectId = undatedProjectId });
            await PagedAsync("query.blankRecordsPage", new JsonObject { ["category"] = "approvalDateNotInPeriod" }, "voucherNumber", "SHAPE");
            await Send("host.exitApp");
        }

        async Task ImportAsync(string action, string path, string fileName, string mode = "replace")
        {
            var inspected = await Send("import.inspectFile", new { filePath = path });
            var sheet = FirstSheet(inspected);
            await Send("import.previewFile", new { filePath = path, limit = 10, sheetName = sheet });
            await Send(action, new { mode, sources = new[] { new { filePath = path, fileName, sheetName = sheet } } });
        }

        // ui-core.js 的分頁表格：先讀第一頁，點欄位標題排序後從第一頁重讀，換到下一頁時帶上一頁的 nextCursor 與同一個排序，
        // 「依號碼查看明細」則帶搜尋文字。fixedFields 是每一頁都固定帶的欄位（例如 ruleKey）。
        async Task PagedAsync(string action, JsonObject fixedFields, string sortKey, string search)
        {
            JsonObject Page(string? cursor, int pageSize, bool sorted, string? text)
            {
                var payload = (JsonObject)fixedFields.DeepClone();
                payload["cursor"] = cursor;
                payload["pageSize"] = pageSize;
                payload["sort"] = sorted ? new JsonObject { ["key"] = sortKey, ["direction"] = "desc" } : null;
                payload["search"] = text;
                return payload;
            }

            await Send(action, Page(null, 200, false, null));
            var first = await Send(action, Page(null, 1, true, null));
            if (first.GetProperty("nextCursor").ValueKind == JsonValueKind.String)
            {
                await Send(action, Page(first.GetProperty("nextCursor").GetString(), 1, true, null));
            }

            await Send(action, Page(null, 200, false, search));
        }

        // validate-step.js 只換頁、不排序的清單：第一頁 cursor 為 null，之後帶上一頁的 nextCursor。
        async Task CursorPagesAsync(string action, JsonObject fixedFields)
        {
            var payload = (JsonObject)fixedFields.DeepClone();
            payload["cursor"] = null;
            payload["pageSize"] = 1;
            var first = await Send(action, payload);
            if (first.GetProperty("nextCursor").ValueKind == JsonValueKind.String)
            {
                var next = (JsonObject)fixedFields.DeepClone();
                next["cursor"] = first.GetProperty("nextCursor").GetString();
                next["pageSize"] = 200;
                await Send(action, next);
            }
        }

        // filter-vouchers.js 的傳票清單：換頁、點表頭排序與輸入號碼查看都帶第一頁的 queryRevision，游標和排序綁在一起。
        // 展開傳票讀分錄時也帶 queryRevision。voucherRequest 是草稿（scenario）或已儲存情境（位置與版本）。
        async Task VoucherPagesAsync(JsonObject voucherRequest)
        {
            JsonObject With(params (string Key, JsonNode? Value)[] fields)
            {
                var payload = (JsonObject)voucherRequest.DeepClone();
                foreach (var (key, value) in fields)
                {
                    payload[key] = value;
                }

                return payload;
            }

            JsonObject Sort() => new() { ["key"] = "voucherTotal", ["direction"] = "desc" };
            var first = await Send("query.filterVoucherPage", With(("pageSize", 50)));
            var queryRevision = first.GetProperty("queryRevision").GetString();
            var sorted = await Send("query.filterVoucherPage", With(
                ("cursor", null), ("pageSize", 1), ("queryRevision", queryRevision), ("sort", Sort()), ("search", null)));
            if (sorted.GetProperty("nextCursor").ValueKind == JsonValueKind.String)
            {
                await Send("query.filterVoucherPage", With(("cursor", sorted.GetProperty("nextCursor").GetString()), ("pageSize", 1),
                    ("queryRevision", queryRevision), ("sort", Sort()), ("search", null)));
            }

            await Send("query.filterVoucherPage", With(
                ("cursor", null), ("pageSize", 50), ("queryRevision", queryRevision), ("sort", null), ("search", "SHAPE")));
            if (first.GetProperty("rows").GetArrayLength() == 0)
            {
                return;
            }

            var voucherNumber = first.GetProperty("rows")[0].GetProperty("voucherNumber").GetString();
            var entries = await Send("query.filterVoucherRowsPage", With(
                ("voucherNumber", voucherNumber), ("cursor", null), ("pageSize", 1), ("queryRevision", queryRevision)));
            if (entries.GetProperty("nextCursor").ValueKind == JsonValueKind.String)
            {
                await Send("query.filterVoucherRowsPage", With(("voucherNumber", voucherNumber),
                    ("cursor", entries.GetProperty("nextCursor").GetString()), ("pageSize", 50), ("queryRevision", queryRevision)));
            }
        }

        // filter-step.js 的預覽：先算命中，再讀第一頁命中傳票，展開一張傳票讀它的分錄。
        // 使用者在傳票清單搜尋合成傳票 SHAPE-9999 並展開，搜尋不到時展開第一頁的第一張。
        async Task PreviewAsync(JsonObject scenario)
        {
            await Send("filter.preview", new JsonObject { ["populationScope"] = Scope, ["scenario"] = scenario.DeepClone() });
            var page = await Send("query.filterVoucherPage", new JsonObject
            {
                ["scenario"] = scenario.DeepClone(), ["populationScope"] = Scope, ["pageSize"] = 50,
            });
            var queryRevision = page.GetProperty("queryRevision").GetString();
            var searched = await Send("query.filterVoucherPage", new JsonObject
            {
                ["scenario"] = scenario.DeepClone(), ["populationScope"] = Scope, ["cursor"] = null, ["pageSize"] = 50,
                ["queryRevision"] = queryRevision, ["sort"] = null, ["search"] = "SHAPE",
            });
            var rows = searched.GetProperty("rows").GetArrayLength() > 0 ? searched.GetProperty("rows") : page.GetProperty("rows");
            if (rows.GetArrayLength() > 0)
            {
                await Send("query.filterVoucherRowsPage", new JsonObject
                {
                    ["scenario"] = scenario.DeepClone(), ["populationScope"] = Scope,
                    ["voucherNumber"] = rows[0].GetProperty("voucherNumber").GetString(),
                    ["cursor"] = null, ["pageSize"] = 50, ["queryRevision"] = queryRevision,
                });
            }
        }

        Task FixSampleSeedAsync(string projectId) =>
            ProtectedSettingEdits.ApplyAsync(host.ProjectsRoot, projectId, document => document with { SampleSeed = 48_271 });

        async Task EditSettingsFileAsync(string projectId, Action<JsonObject> edit)
        {
            var path = new JetProjectFolder(host.ProjectsRoot).GetProjectJsonPath(projectId);
            var document = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
            edit(document);
            await ProjectJsonEdits.WriteAllTextAsync(path, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }

        // 模擬較早版本的 JET 存下的情境（同 FilterScenarioRuleUpgradeOnLoadTests）：把資料庫裡這個位置的情境定義改成舊的
        // 規則版本，再加一條指向已不存在的攸關資料元素的條件。這是畫面送不出來的狀態，只能直接改資料庫。
        async Task RewriteAsOlderScenarioAsync(string projectId, int position, string missingFieldId)
        {
            var folder = new JetProjectFolder(host.ProjectsRoot);
            ILocalProjectDatabase database = new SqliteProjectDatabase(folder);
            await using var connection = database.CreateConnection(projectId);
            await connection.OpenAsync();
            string definitionJson;
            await using (var read = connection.CreateCommand())
            {
                read.CommandText = "SELECT definition_json FROM filter_scenario WHERE position = @position;";
                read.AddWithValue("@position", (long)position);
                definitionJson = (string)(await read.ExecuteScalarAsync())!;
            }

            var definition = JsonNode.Parse(definitionJson)!.AsObject();
            definition["logicVersion"] = "filter-2026-09-18-v15";
            definition["groups"]![0]!["conditions"]!.AsArray().Add(new JsonObject
            {
                ["join"] = "AND", ["type"] = "fieldValue", ["fieldId"] = missingFieldId, ["operator"] = "isBlank",
            });
            // 新增的條件要補上逐條的來源標記，null 表示手動條件。沒補的話情境會變成結構損壞，蓋過這裡要測的已移除欄位。
            definition["editorOrigins"]!["groups"]![0]!["cards"]!.AsArray().Add((JsonNode?)null);
            await using var write = connection.CreateCommand();
            write.CommandText = "UPDATE filter_scenario SET definition_json = @definition WHERE position = @position;";
            write.AddWithValue("@definition", definition.ToJsonString());
            write.AddWithValue("@position", (long)position);
            await write.ExecuteNonQueryAsync();
        }

        // filter-step.js 一次只存一個情境：新情境 position 為 null，修改時帶位置與原名稱。
        async Task SaveAsync(JsonObject scenario, int? position)
        {
            var payload = new JsonObject
            {
                ["populationScope"] = Scope, ["position"] = position, ["scenario"] = scenario.DeepClone(),
            };
            if (position is not null)
            {
                payload["expectedName"] = scenario["name"]!.GetValue<string>();
            }

            await Send("filter.scenario.save", payload);
        }
    }

    /// <summary>
    /// 畫面修改已儲存情境後送出的形狀（filter-step.js 的 projectWireScenario）：名稱、動機、有條件的組、編輯來源與來源標記。
    /// </summary>
    private static JsonObject EditedScenarioWire(JsonElement summary)
    {
        var wire = new JsonObject
        {
            ["name"] = summary.GetProperty("name").GetString(),
            ["rationale"] = summary.GetProperty("rationale").GetString(),
            ["groups"] = new JsonArray(summary.GetProperty("groups").EnumerateArray()
                .Where(group => group.TryGetProperty("conditions", out var rules) && rules.GetArrayLength() > 0)
                .Select(group => JsonNode.Parse(group.GetRawText()))
                .ToArray()),
        };
        if (summary.TryGetProperty("editorOrigins", out var origins) && origins.ValueKind == JsonValueKind.Object)
        {
            wire["editorOrigins"] = JsonNode.Parse(origins.GetRawText());
        }

        if (summary.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.String)
        {
            wire["source"] = source.GetString();
        }

        return wire;
    }

    private static readonly string[] SourceExtensions = [".xlsx", ".xlsm", ".xls", ".csv", ".txt", ".mdb", ".accdb"];

    /// <summary>import-step.js 預設選 import.inspectFile 回應的第一個工作表，文字檔沒有工作表時回傳 null。</summary>
    private static string? FirstSheet(JsonElement inspected) =>
        inspected.TryGetProperty("worksheets", out var sheets) && sheets.ValueKind == JsonValueKind.Array && sheets.GetArrayLength() > 0
            ? sheets[0].GetProperty("name").GetString()
            : null;

    /// <summary>mapping-step.js glCommitPayload。示範資料有配對傳票核准日，approvalDateMode 預設送 mapped。</summary>
    private static JsonObject GlCommit(IReadOnlyDictionary<string, string> mapping, string amountMode, JsonArray rdeFields,
        string approvalDateMode = "mapped", JsonArray? fillDownFields = null)
    {
        var payload = new JsonObject
        {
            ["mapping"] = new JsonObject(mapping.Select(pair => KeyValuePair.Create(pair.Key, (JsonNode?)pair.Value))),
            ["amountMode"] = amountMode,
            ["approvalDateMode"] = approvalDateMode,
            ["manualAutoPolicy"] = new JsonObject { ["manualValues"] = new JsonArray("1"), ["automaticValues"] = new JsonArray("0") },
            ["rdeFields"] = rdeFields.DeepClone(),
        };
        // mapping-step.js 只在使用者勾選了往下填補的欄位時才帶 fillDownFields 這個鍵。
        if (fillDownFields is not null)
        {
            payload["fillDownFields"] = fillDownFields.DeepClone();
        }

        return payload;
    }

    /// <summary>從確認配對的回應取出後端替攸關資料元素配置的識別，mapping-step.js 之後送出時會沿用。</summary>
    private static JsonArray CommittedRdeFields(JsonElement commit) => new(commit.GetProperty("rdeFields").EnumerateArray()
        .Select(field => (JsonNode?)new JsonObject
        {
            ["sourceColumn"] = field.GetProperty("sourceColumn").GetString(),
            ["label"] = field.GetProperty("label").GetString(),
            ["valueType"] = field.GetProperty("valueType").GetString(),
            ["fieldId"] = field.GetProperty("fieldId").GetString(),
        })
        .ToArray());

    /// <summary>mapping-step.js 確認試算表配對。</summary>
    private static object TbCommit(IReadOnlyDictionary<string, string> mapping, string changeMode) => new { mapping, changeMode };

    /// <summary>validate-step.js 儲存分類設定：照畫面順序送出每個分類，已存的分類帶原本的識別。</summary>
    private static JsonObject CategoryPayload(JsonElement categorySnapshot) => new()
    {
        ["revision"] = categorySnapshot.GetProperty("revision").GetInt64(),
        ["categories"] = new JsonArray(categorySnapshot.GetProperty("categories").EnumerateArray()
            .Select((category, index) => (JsonNode?)new JsonObject
            {
                ["label"] = category.GetProperty("label").GetString(),
                ["ordinal"] = index,
                ["semanticRole"] = JsonNode.Parse(category.GetProperty("semanticRole").GetRawText()),
                ["parentCategoryId"] = JsonNode.Parse(category.GetProperty("parentCategoryId").GetRawText()),
                ["categoryId"] = category.GetProperty("categoryId").GetString(),
            })
            .ToArray()),
    };

    /// <summary>filter-step.js 的 toWireDraft：名稱、動機、條件組與命名來源。</summary>
    private static JsonObject Scenario(string name, string rationale, JsonArray rules, string?[]? cards = null, bool automatic = false) => new()
    {
        ["name"] = name,
        ["rationale"] = rationale,
        ["groups"] = new JsonArray
        {
            new JsonObject { ["join"] = "OR", ["matchScope"] = "row", ["conditions"] = rules },
        },
        ["editorOrigins"] = Origins(automatic, cards ?? rules.Select(_ => (string?)null).ToArray()),
    };

    /// <summary>filter-step.js projectWireScenario 的 editorOrigins 第 2 版：每組一份卡片代號清單，沒有對應卡片的條件記為 null。</summary>
    private static JsonObject Origins(bool automatic, params string?[][] groups) => new()
    {
        ["version"] = 2,
        ["nameIsAutomatic"] = automatic,
        ["rationaleIsAutomatic"] = automatic,
        ["groups"] = new JsonArray(groups.Select(cards => (JsonNode?)new JsonObject
        {
            ["cards"] = new JsonArray(cards.Select(card => (JsonNode?)card).ToArray()),
        }).ToArray()),
    };

    /// <summary>filter-values.js 的 wire：欄位值條件只帶比較方式用到的那一個值。</summary>
    private static JsonObject FieldValue(string field, string @operator, string? value = null, string[]? values = null,
        string? amountBasis = null, string join = "AND")
    {
        var rule = new JsonObject
        {
            ["type"] = "fieldValue", ["join"] = join, ["operator"] = @operator, ["includeBlank"] = false, ["field"] = field,
        };
        if (value is not null) rule["value"] = value;
        if (values is not null) rule["values"] = new JsonArray(values.Select(item => (JsonNode?)item).ToArray());
        if (amountBasis is not null) rule["amountBasis"] = amountBasis;
        return rule;
    }

    /// <summary>
    /// 把示範 GL 加工成合成檔，加上核准人員欄（每四筆有一筆和建立人員相同）、兩個攸關資料元素用的欄（文字與金額，金額每五筆有一筆空白）、
    /// 一個整欄空白的欄，以及另一種配對方式用的借方金額、貸方金額、分錄來源與過帳狀態（每七筆有一筆未過帳）。
    /// 另外清空三筆的總帳日期（來源資料品質），再把另外三筆的金額加 1（借貸不平與完整性差異），最後加一張借記 9999 的傳票 SHAPE-9999。
    /// 這個科目不在試算表與科目配對檔裡（完整性差異與科目配對差異），這張傳票貸方那一列的攸關金額是空白。每種差異都超過一筆，清單才有第二頁。
    /// <paramref name="unreadableApprovalDate"/> 為 true 時，另把一筆傳票核准日改成讀不成的日期，只給最後那個另建的案件用，
    /// 前面整段流程的資料不變。
    /// </summary>
    private static string SyntheticGl(string demoPath, bool unreadableApprovalDate = false)
    {
        var path = Path.Combine(Path.GetTempPath(), $"jet-shape-gl-{Guid.NewGuid():N}.xlsx");
        using (var workbook = new XLWorkbook(demoPath))
        {
            var sheet = workbook.Worksheets.First();
            var headers = sheet.Row(1).CellsUsed().ToDictionary(cell => cell.GetString(), cell => cell.Address.ColumnNumber, StringComparer.Ordinal);
            var lastRow = sheet.LastRowUsed()!.RowNumber();
            var extra = sheet.LastColumnUsed()!.ColumnNumber() + 1;
            sheet.Cell(1, extra).Value = "合成部門";
            sheet.Cell(1, extra + 1).Value = "合成金額欄";
            sheet.Cell(1, extra + 2).Value = "合成空白欄";
            sheet.Cell(1, extra + 3).Value = "合成核准人員";
            sheet.Cell(1, extra + 4).Value = "合成借方金額";
            sheet.Cell(1, extra + 5).Value = "合成貸方金額";
            sheet.Cell(1, extra + 6).Value = "合成分錄來源";
            sheet.Cell(1, extra + 7).Value = "合成過帳狀態";
            // 到期日欄大多空白：一格是沒有這一天的日期，一格是年份不尋常的日期，一格是一般日期。
            sheet.Cell(1, extra + 8).Value = "合成到期日";
            sheet.Cell(3, extra + 8).Value = "2025-13-45";
            sheet.Cell(4, extra + 8).Value = "9999-12-31";
            sheet.Cell(5, extra + 8).Value = "2026-06-30";
            for (var row = 2; row <= lastRow; row++)
            {
                sheet.Cell(row, extra).Value = "部門" + (row % 3);
                // 每五筆有一筆的攸關金額欄空白：命中明細與傳票分錄的攸關資料元素值是 null。
                if (row % 5 != 0)
                {
                    sheet.Cell(row, extra + 1).Value = row * 10.5;
                }

                sheet.Cell(row, extra + 3).Value = row % 4 == 0 ? sheet.Cell(row, headers["建立人員"]).Value : "合成核准者" + (row % 2);
            }

            foreach (var row in new[] { 2, 8, 14 })
            {
                sheet.Cell(row, headers["總帳日期"]).Clear(XLClearOptions.Contents);
            }

            foreach (var row in new[] { 3, 9, 15 })
            {
                var amount = sheet.Cell(row, headers["金額"]);
                amount.Value = (amount.Value.IsNumber ? amount.Value.GetNumber() : double.Parse(amount.GetString(), CultureInfo.InvariantCulture)) + 1;
            }

            // 另一個案件用的版本多一筆傳票核准日是沒有這一天的日期：確認配對時這一格當成沒有核准日，
            // 重開案件時 GL 配對帶回這則日期提醒，第四步「核准日不在期間」的明細也帶這一格的來源原文。
            if (unreadableApprovalDate)
            {
                sheet.Cell(6, headers["傳票核准日"]).Value = "2025-02-30";
            }

            for (var line = 1; line <= 2; line++)
            {
                var row = lastRow + line;
                foreach (var column in headers.Values)
                {
                    sheet.Cell(row, column).Value = sheet.Cell(4, column).Value;
                }

                sheet.Cell(row, headers["傳票號碼"]).Value = "SHAPE-9999";
                sheet.Cell(row, headers["傳票項次"]).Value = line;
                sheet.Cell(row, headers["科目代號"]).Value = line == 1 ? "9999" : "1101";
                sheet.Cell(row, headers["科目名稱"]).Value = line == 1 ? "合成未配對科目" : "現金";
                sheet.Cell(row, headers["摘要"]).Value = "合成未配對科目傳票";
                sheet.Cell(row, headers["金額"]).Value = 100;
                sheet.Cell(row, headers["借方旗標"]).Value = line == 1 ? "1" : "0";
                sheet.Cell(row, extra).Value = "部門0";
                // 貸方那一列的攸關金額空白：展開這張傳票時，分錄的攸關資料元素值是 null。
                if (line == 1)
                {
                    sheet.Cell(row, extra + 1).Value = 100;
                }

                sheet.Cell(row, extra + 3).Value = "合成核准者0";
            }

            // 借方、貸方金額照最後的金額與借貸旗標拆開。
            for (var row = 2; row <= lastRow + 2; row++)
            {
                var amountCell = sheet.Cell(row, headers["金額"]);
                var value = amountCell.Value.IsNumber ? amountCell.Value.GetNumber() : double.Parse(amountCell.GetString(), CultureInfo.InvariantCulture);
                var debit = sheet.Cell(row, headers["借方旗標"]).GetString() == "1";
                sheet.Cell(row, extra + 4).Value = debit ? value : 0;
                sheet.Cell(row, extra + 5).Value = debit ? 0 : value;
                sheet.Cell(row, extra + 6).Value = row % 2 == 0 ? "總帳" : "應付";
                sheet.Cell(row, extra + 7).Value = row % 7 == 0 ? "未過帳" : "已過帳";
            }

            workbook.SaveAs(path);
        }

        return path;
    }

    /// <summary>Excel 開著檔案時的開檔方式：自己可以寫入，只准別人讀。</summary>
    private static FileStream HoldLikeExcel(string path) =>
        new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);

    /// <summary>
    /// 示範科目配對檔加工：最後一個科目的分類清空（分類空白清單），另加兩個 GL 沒有的科目（只在配對檔的差異，清單有第二頁）。
    /// renameHeaders 時把三個欄名改成認不出的名稱，後端改依欄位順序對應。
    /// </summary>
    private static string SyntheticAccountMapping(string demoPath, bool renameHeaders = false)
    {
        var path = Path.Combine(Path.GetTempPath(), $"jet-shape-accounts-{Guid.NewGuid():N}.xlsx");
        using (var workbook = new XLWorkbook(demoPath))
        {
            var sheet = workbook.Worksheets.First();
            var headers = sheet.Row(1).CellsUsed().ToDictionary(cell => cell.GetString(), cell => cell.Address.ColumnNumber, StringComparer.Ordinal);
            var lastRow = sheet.LastRowUsed()!.RowNumber();
            sheet.Cell(lastRow, headers["標準化分類"]).Clear(XLClearOptions.Contents);
            foreach (var (offset, code) in new[] { (1, "8888"), (2, "8889") })
            {
                sheet.Cell(lastRow + offset, headers["科目代號"]).Value = code;
                sheet.Cell(lastRow + offset, headers["科目名稱"]).Value = "合成僅配對科目" + code;
                sheet.Cell(lastRow + offset, headers["標準化分類"]).Value = sheet.Cell(3, headers["標準化分類"]).Value;
            }

            if (renameHeaders)
            {
                foreach (var (header, index) in new[] { "科目代號", "科目名稱", "標準化分類" }.Select((header, index) => (header, index)))
                {
                    sheet.Cell(1, headers[header]).Value = "合成欄" + (index + 1);
                }
            }

            workbook.SaveAs(path);
        }

        return path;
    }

    /// <summary>科目配對檔轉成文字檔，第一個科目的名稱用引號包住、內含換行，匯入時會附上欄位內含換行的提醒。</summary>
    private static string AccountMappingCsvWithLineBreak(string workbookPath)
    {
        var path = WorkbookCsv(workbookPath, [], _ => []);
        var lines = File.ReadAllText(path).Split('\n');
        var nameColumn = Array.IndexOf(lines[0].Split(','), "科目名稱");
        var cells = lines[1].Split(',');
        cells[nameColumn] = "\"" + cells[nameColumn] + "\n合成續行\"";
        lines[1] = string.Join(",", cells);
        File.WriteAllText(path, string.Join("\n", lines), new UTF8Encoding(false));
        return path;
    }

    /// <summary>
    /// 示範試算表轉成文字檔，最後加一個整欄空白的欄，以及另外三種變動金額方式用的欄：年度變動（借方減貸方）、
    /// 期初與期末餘額、期初與期末的借貸方。期初一律 1000，期末是期初加變動，三種方式算出的變動都和借方、貸方金額相同。
    /// </summary>
    private static string TrialBalanceCsv(string demoPath, string debitColumn, string creditColumn)
    {
        string[] headers = ["合成空白欄", "合成年度變動", "合成期初餘額", "合成期末餘額", "合成期初借方", "合成期初貸方", "合成期末借方", "合成期末貸方"];
        return WorkbookCsv(demoPath, headers, row =>
        {
            var debit = Number(row.Cell(Column(row, debitColumn)));
            var credit = Number(row.Cell(Column(row, creditColumn)));
            var change = debit - credit;
            const decimal opening = 1000m;
            return ["", Text(change), Text(opening), Text(opening + change), Text(opening), Text(0m), Text(opening + debit), Text(credit)];
        });

        static int Column(IXLRow row, string header) => row.Worksheet.Row(1).CellsUsed()
            .Single(cell => cell.GetString() == header).Address.ColumnNumber;

        static decimal Number(IXLCell cell) => cell.IsEmpty() ? 0m
            : cell.Value.IsNumber ? (decimal)cell.Value.GetNumber() : decimal.Parse(cell.GetString(), CultureInfo.InvariantCulture);

        static string Text(decimal value) => value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 把工作簿的第一個工作表轉成 UTF-8、逗號分隔的文字檔，日期寫成 yyyy-MM-dd。extraHeaders 與 extraCells 是加在每列後面的欄。
    /// </summary>
    private static string WorkbookCsv(string workbookPath, IReadOnlyList<string> extraHeaders, Func<IXLRow, IReadOnlyList<string>> extraCells)
    {
        var path = Path.Combine(Path.GetTempPath(), $"jet-shape-{Guid.NewGuid():N}.csv");
        var text = new StringBuilder();
        using (var workbook = new XLWorkbook(workbookPath))
        {
            var sheet = workbook.Worksheets.First();
            var lastColumn = sheet.LastColumnUsed()!.ColumnNumber();
            foreach (var row in sheet.RowsUsed())
            {
                var cells = Enumerable.Range(1, lastColumn).Select(column =>
                {
                    var value = row.Cell(column).Value;
                    return value.IsNumber ? value.GetNumber().ToString(CultureInfo.InvariantCulture)
                        : value.IsDateTime ? value.GetDateTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                        : row.Cell(column).GetString();
                }).Concat(row.RowNumber() == 1 ? extraHeaders : extraCells(row));
                text.Append(string.Join(",", cells.Select(Quote))).Append('\n');
            }
        }

        File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));
        return path;

        static string Quote(string cell) => cell.Contains(',', StringComparison.Ordinal) || cell.Contains('"', StringComparison.Ordinal)
            ? "\"" + cell.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : cell;
    }

    /// <summary>檔案對話框改成回傳測試事先指定的路徑，開資料夾與關閉視窗什麼都不做。</summary>
    private sealed class JourneyHostShell : IHostShell
    {
        public string? NextFile { get; set; }

        public IReadOnlyList<string> NextFiles { get; set; } = [];

        public Task<string?> PickOpenFileAsync(string title, IReadOnlyList<string> extensions, CancellationToken cancellationToken) =>
            Task.FromResult(NextFile);

        public Task<IReadOnlyList<string>> PickOpenFilesAsync(string title, IReadOnlyList<string> extensions,
            CancellationToken cancellationToken) => Task.FromResult(NextFiles);

        public void RequestExit()
        {
        }

        public Task RevealInExplorerAsync(string path, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>計時器永遠不會到期，所以報告清單更新一定會等到完成。</summary>
    private sealed class NeverExpiringClock : TimeProvider
    {
        public static readonly NeverExpiringClock Instance = new();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            new IdleTimer();

        private sealed class IdleTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
