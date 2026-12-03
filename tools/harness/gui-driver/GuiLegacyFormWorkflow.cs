using System.Diagnostics;
using System.Text.Json;

namespace Jet.GuiDriver;

// Selectors follow the verified frontend contracts.

internal static partial class GuiScenarios
{
    // 裁定 2026-10-08-06 重新設計自訂篩選條件：這個情境保留原名稱，改成操作新的依審計目的條件（當時叫「常用查核條件」，2026-11-03 起是
    // 欄位條件分頁欄位「加入」選單裡的常用查法）。2024 篩選表的範例 1、2、3、5 由這裡直接放進草稿，
    // 用畫面上的入口逐條組出這四個範例，由前端測試（frontend-journey-filter-build 的
    // 「the four combinations from the 2024 form are composed from the field tab and the group buttons」）核對。
    // 原本另有 legacy-form-catalog 逐一加入每項常用查核條件；裁定 2026-10-15-01 改由前端測試
    // （frontend-journey-filter-build 的「every common check is added by its own button…」）涵蓋後刪除。
    // 名稱、條件與預期筆數都逐字寫在這裡，不從畫面推導。
    private static async Task ExecuteLegacyFormWorkflowAsync(CdpSession cdp, OwnedGuiRun ownedRun,
        Process process, GuiRunOutcome outcome, CancellationToken ct)
    {
        Task Click(string selector) => ClickRecoveryControlAsync(cdp, process, selector, outcome, ct);
        async Task Check(string expression)
        {
            using var pending = CancellationTokenSource.CreateLinkedTokenSource(ct);
            pending.CancelAfter(TimeSpan.FromSeconds(20));
            await WaitForProbeAsync(cdp, process,
                "(()=>{var state=window.JetStore.getState(),draft=state.filter.draft,saved=state.filter.savedScenarios,preview=state.filter.preview;return {idle:!state.busy,ok:!!(" + expression + "),step:state.currentStepIndex,conditions:draft.groups.flatMap(g=>g.conditions),saved:saved.length,previewCount:preview?.count,errors:Array.from(document.querySelectorAll('[data-rule-error]')).map(e=>e.textContent)};})()",
                value => value, value => ReadBoolean(value, "idle") && ReadBoolean(value, "ok"), "legacy_form_workflow_failed", pending.Token,
                value => outcome.LastFilterProbe = value.Clone());
        }
        async Task Fill(string selector, string value) { await Click(selector); outcome.RecordAction(); await cdp.TypeTextAsync(value, ct); }
        // 改寫數字輸入框：照審計員的操作，按到最後再逐字刪掉原本的值，然後輸入新值，和 GuiSideMonthWorkflow 的寫法相同。
        async Task ReplaceNumber(string selector, string value)
        {
            await Click(selector);
            var length = (await cdp.EvaluateAsync("document.querySelector(" + JsonSerializer.Serialize(selector) + ").value.length", ct)).GetInt32();
            if (length is < 1 or > 2) throw new GuiCheckException("legacy_form_zero_run_length_invalid");
            await PressKeyAsync(cdp, "End", outcome, ct);
            for (var index = 0; index < length; index++) await PressKeyAsync(cdp, "Backspace", outcome, ct);
            outcome.RecordAction(); await cdp.TypeTextAsync(value, ct);
        }
        ResizeFilterWindow(1180, 900);
        await WaitForFixtureEventAsync(ownedRun, process, "seed-export-ready-project", "seed.completed", ct);
        await Click("[data-action=picker-open][data-project-id=agent-gui-export-ready]");
        await Click("[data-bind=step-nav] [data-step-index='4']");
        // 第一個範例預覽後切到欄位條件分頁，確認換分頁只改畫面。
        // 原本切到自訂篩選條件並展開「金額」分類；2026-11-03 起常用查法掛在各自的欄位，收在欄位「加入」打開的選單裡（裁定 2026-11-03-37），沒有分類可展開。Gui 在提交前才實跑，
        // 同一個改動的前端測試第一次失敗是在 FrontendMapping。
        // 階段名稱原本是 custom_examples_and_trailing_zeros，2026-11-03 拿掉舊分頁識別 custom（裁定 2026-11-03-21）。
        outcome.RecordStage("examples_and_trailing_zeros");
        await Check("!!document.querySelector('.scenario-builder')");
        // 合成案件只有一個文字型攸關資料元素欄位，來源欄是「GUI部門」，範例 2 的部門條件用它。
        // 欄位身分從固定的夾具來源找，不看按鈕文字。
        var department = await cdp.EvaluateAsync("(()=>{var fields=window.JetStore.getState().mapping.gl.committed.options.rdeFields.filter(f=>f.valueType==='text');return fields.length===1 && fields[0].sourceColumn==='GUI部門'?fields[0].fieldId:null;})()", ct);
        if (department.ValueKind != JsonValueKind.String) throw new GuiCheckException("legacy_department_field_missing");
        // 下面幾個函式寫出條件的 JavaScript 物件。target 是指定欄位的那一段，例如 field:'description'，
        // 攸關資料元素欄位改用 fieldId；values 是已經加上引號的值。Side 是借方或貸方那一側的整張傳票條件。
        const string manual = "{type:'manualAuto',isManual:'true'}";
        static string Value(string target, string operation, string values, string valueType) =>
            "{type:'fieldValue'," + target + ",operator:'" + operation + "',values:[" + values + "],includeBlank:false,__valueType:'" + valueType + "'}";
        static string Date(string operation, string values = "") => Value("field:'glDate'", operation, values, "date");
        static string Text(string target, string operation, string values) => Value(target, operation, values, "text");
        static string Side(string side, string accounts) =>
            "{type:'voucher',quantifier:'any',conditions:[{type:'drCrOnly',drCr:'" + side + "'}," + Text("field:'accountNumber'", "in", accounts) + "]}";
        // Independent fixed answers from DemoDataFactory's synthetic population and the GUI department column:
        // weekend manual reversal descriptions: none; manual department entries: 679 baseline vouchers, one department-matching
        // debit each; the specified account codes: none; holiday seeds are automatic while manual baseline rows are ordinary
        // working days: none; fifteen two-line million-multiple vouchers end in six zeros: 30 rows.
        (string Name, string Rationale, string Conditions, int Count)[] examples =
        [
            ("週末人工分錄的特定摘要", "檢視週末以人工方式入帳、且摘要含特定字詞的分錄，是否為非例行的調整。",
                manual + "," + Date("isWeekend") + "," + Text("field:'description'", "contains", "'迴轉'"), 0),
            ("人工分錄的特定部門", "特定部門的人工分錄，用來檢查高風險單位是否有非例行的入帳。",
                manual + "," + Text("fieldId:" + JsonSerializer.Serialize(department.GetString()), "contains", "'總經理室'"), 679),
            ("指定借貸科目組合的大額分錄", "指定借方與貸方科目組合中的大額分錄，用來檢查不尋常的科目對應。",
                "{type:'group',conditions:[" + Side("debit", "'1111','1113','1114','1115','1116','2223'") + "," + Side("credit", "'5550','5551','6501'") + "]}," +
                "{type:'fieldValue',field:'amount',operator:'greaterThanOrEqual',value:'300000',values:[],includeBlank:false,amountBasis:'absolute',__valueType:'amount'}", 0),
            ("財報準備期間的人工假日分錄", "檢視財報準備日起核准、在假日以人工入帳的分錄，是否為期末的不當調整；每月 1 到 3 日的分錄不列入。",
                "{type:'prescreen',prescreenKey:'prepPeriodApproval'}," + manual + "," + Date("isHoliday") + "," +
                "{type:'group',conditions:[" + Date("isNotMakeupDay") + "," + Date("dayOfMonthNotIn", "'1','2','3'") + "]}", 0)
        ];
        for (var i = 0; i < examples.Length; i++)
        {
            var (name, rationale, conditions, count) = examples[i];
            // 名稱與動機事先寫好，當成審計員自己填的；條件全部放在第一組。
            // 原本在畫面上套用範例，每個範例按一次、第一次另外打開範例清單，共 5 次操作；改成直接換上草稿後不算操作，
            // lanes.json 跟著從 48 改成 43。Gui 在提交前才實跑。
            await UseDraftAsync(cdp, "{name:" + JsonSerializer.Serialize(name) + ",rationale:" + JsonSerializer.Serialize(rationale) +
                ",__nameDirty:true,__rationaleDirty:true,groups:[{join:'AND',matchScope:'row',__active:true,conditions:[" + conditions + "]}]}", ct);
            await Check("document.querySelector('[data-bind=scenario-name]').value===" + JsonSerializer.Serialize(name));
            await Click("[data-action=preview-scenario]");
            await Check("!!preview && preview.count===" + count);
            if (i == 0)
            {
                // 切到欄位條件分頁只改畫面，不清除草稿或預覽。
                await Click("[data-condition-source=field]");
                await Check("!!preview && draft.groups[0].conditions.length===3 && document.querySelector('[data-condition-source=field]').getAttribute('aria-selected')==='true'");
                await CaptureScreenshotAsync(cdp, outcome, ct);
            }
            await Click("[data-action=save-scenario]");
            await Check("saved.length===" + (i + 1));
            await Click("[data-filter-pane-select=filter]");
            await Check("draft.groups.every(g=>g.conditions.length===0) && !preview");
        }
        // 尾數連續多個 0 改成一條條件（裁定 2026-11-03-07），原本是「整數尾數符合 000000 且金額絕對值大於或等於 1」的子條件組；
        // 選到的分錄相同，筆數照舊是 30。
        // 加入時預設的個數照 IDEA 版由 GL 借方平均算出，跟著已確認的 GL 配對（裁定 2026-11-05-25、2026-11-05-26），這個合成案件不是 6。
        // 這個案件和 C# 的示範案件同樣用 DemoDataFactory 的母體，借方平均是 5 位數，所以預設是 4 個 0；
        // PrescreenRunHandlerTests.DemoTrailingZeroDigits 逐列獨立算出同一個數。先核對預設是 4，再照審計員的操作改成 6，核對原本的 30 筆；
        // 操作多 4 次，lanes.json 跟著改（第一次失敗時預設是 4，一直等不到 6 而逾時）。
        // 2026-11-06 提交前複審指出，原本寫成和前端存的個數比較，等於拿被測程式算出的值當預期，所以改成寫死 4。
        await AddFieldConditionAsync(cdp, "shortcut:trailingZeros", Click, ct);
        await Check("draft.groups.flatMap(g=>g.conditions).length===1 && draft.groups[0].conditions[0].type==='fieldValue' && draft.groups[0].conditions[0].operator==='endsWithZeros' && draft.groups[0].conditions[0].value==='4'");
        await ReplaceNumber(".rule-row[data-ri='0'] [data-value-key=value]", "6");
        await Check("draft.groups[0].conditions[0].value==='6'");
        await Click("[data-action=preview-scenario]");
        await Check("!!preview && preview.count===30");
        await Click("[data-action=save-scenario]");
        await Check("saved.length===5");
        outcome.RecordStage("legacy_form_cancel_and_export");
        await Click("[data-filter-pane-select=saved]");
        // 已存情境的「操作」改成共用選單（延後事項清理計畫的同功能前端元件），按鈕從 details 的 summary 改成 .jet-menu__toggle（第一次失敗留在當時的驗證紀錄）。
        await Click(".saved-scenario .jet-menu__toggle");
        await Click("[data-action=edit-scenario][data-index='0']");
        await Fill(".rule-row[data-ri='2'] [data-value-key=values]", "GUI-RETRY");
        await Click("[data-action=preview-scenario]"); await Check("!!preview && preview.count===0");
        await Click("[data-action=cancel-edit-scenario]");
        await Check("saved.length===5 && saved[0].groups[0].conditions[2].values[0]==='迴轉'");
        await Click("[data-bind=step-nav] [data-step-index='3']"); await Click("[data-bind=step-nav] [data-step-index='4']");
        await Click("[data-filter-pane-select=saved]"); await Click("[data-action=export-criteria-report]");
        await Check("window.JetUi.stepGate(state,5).ok && !window.JetUi.filterScenarioMissing(state)");
        await Click("[data-bind=step-nav] [data-step-index='5']"); await Click("[data-action=export-working-paper]");
        await Check("!!window.JetUi.findCurrentReport(state,'workingPaper',{validationResultId:state.results.validate.resultRef.resultId,scenarioRevision:state.filterResultRef.revision,scenarioPositions:[1,2,3,4,5]})");
        await Click("[data-action=app-back-picker]"); await Click("[data-action=picker-open][data-project-id=agent-gui-export-ready]");
        await Click("[data-bind=step-nav] [data-step-index='4']"); await Click("[data-filter-pane-select=saved]");
        await Check("saved.length===5 && saved[2].groups[0].conditions[0].conditions[1].quantifier==='any' && saved[3].groups[0].conditions[3].conditions[1].values.join(',')==='1,2,3' && saved[4].groups[0].conditions[0].type==='fieldValue' && saved[4].groups[0].conditions[0].operator==='endsWithZeros'");
        await Click("[data-action=toggle-scenario][data-index='2']");
        // 2026-10-14 借貸方向改用「借貸別」條件後，「借方且科目」放進同一個子條件組，讀回時本來就有「同一分錄（（僅借方 且 …））」
        // （前後端共用的 src/JET/tests/JET.Tests/Fixtures/filter-readback-sentences.json 的 explicit-direction-and-account-child-group）。
        // 原本「不含同一分錄」要防的是最外層變成同一分錄，所以改成核對開頭是同張傳票，兩個整張傳票條件各自讀回借方與貸方
        // （第一次失敗留在當時的驗證紀錄）。
        await Check("(()=>{var text=document.querySelector('[data-bind=scenario-body-2] .scenario-readback').textContent;return text.startsWith('篩選條件：同張傳票') && text.includes('整張傳票至少一筆符合：同一分錄（（僅借方') && text.includes('整張傳票至少一筆符合：同一分錄（（僅貸方');})()");
        await CaptureScreenshotAsync(cdp, outcome, ct);
        outcome.Assertions.LegacyFormWorkflowVerified = true;
        await Click("[data-action=app-exit]"); outcome.Assertions.ExitRequested = true;
    }
}
