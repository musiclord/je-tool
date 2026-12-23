'use strict';
require('./support/resource-guard.cjs');
// 第五步預覽、儲存與已儲存情境的情境測試。涵蓋的使用者操作分成下面幾段。
//
// 預覽與儲存新情境：
//   - 點「空白摘要」卡，不填名稱與動機，預覽後儲存。
//   - 拿掉這張卡，改用欄位條件。
//   - 預覽回來前又改了條件。
//   - 後端回覆帶 details 的錯誤。
// 已儲存情境：
//   - 展開已儲存情境與高風險條件彙總，包括成功、失敗後重試、讀取被取消或被另一項作業擋下，以及換案件後回應才回來。
//   - 其他作業進行中時展開與儲存。
//   - 沒有可用版本時看彙總、報告與命中明細。
//   - 編輯一個情境，改名後儲存。
//   - 儲存、改名或移除情境後，到第六步看先前匯出的底稿標成先前的版本。
//   - 儲存後讀不到結果狀態時，查看提示與版本紀錄，再重新開啟案件。改名後只缺報告清單時仍可匯出。
//   - 移除一個情境，包括取消、換案件與再確認。
//   - 按「重新檢查並儲存情境」，以及產生條件篩選報告。
//   - 後端只讓篩選命中失效，情境仍然保留。
// 開啟舊案件後查看規則更新提示並選擇納入底稿的情境。有待修正清單時，看第五、六步並一個一個修改。
// 新增條件不提供已停用的型別：新增條件的每個入口都找不到已停用的型別。讀回的部分在 frontend-journey-readback.test.cjs。
// 錯誤與提示畫在使用者現在看得到的畫面上：夾具與做法寫在檔案最後一部分的開頭，涵蓋的操作如下。
//   - 步驟上方還留著上一次的失敗提示時，再按儲存、預覽或確認移除。
//   - 後端退回某一條條件後，繼續加條件、改條件、打名稱。
//   - 在「已儲存情境」分頁選「儲存並編輯」，但目前的條件還不能儲存。
// 已儲存情境另外還有兩段。
//   - 傳票清單換頁或展開分錄還沒讀回來，那份結果就被換掉，起因包括換案件、已儲存的情境清單換了、條件改了與情境重讀。
//   - 在「尚未儲存」對話框選了不儲存，換情境的那一步中途出錯後，再按一次「編輯」。
//
// 除了最後一部分用整個 JET 畫面的三個測試，每個測試都透過共用夾具 usageJourneyFixture 執行正式的 state.js、ui-core.js 與第一到第六步的步驟腳本，
// 在假 DOM 上畫出第五步或第六步，再用點擊、選單與輸入操作。合成資料只用來控制邊界情形，後端回應都是寫死的合成值。
// 儲存、另存、移除與重新檢查只送 filter.scenario.save、filter.scenario.remove、filter.scenario.recheck，
// 一次只帶正在處理的那一個情境。
//
// 斷言時，用字已定案的文字逐字比對，其他文字只比對意思。
// 預期值都寫死，不由被測程式算出。送出的 payload 精確比對，而且不能帶 `__` 開頭的鍵。
// 第五步的就地檢查、讀回與已儲存情境畫面的句子逐字比對。
const test = require('node:test');
const assert = require('node:assert/strict');
const F = require('./support/frontend-fixtures.cjs');
const { unchecked } = require('./support/action-contract.cjs');
const { plain, settle } = F;

const REF = { revision: 'r1', populationScope: 'auditPeriod' };
const VALIDATED = { resultRef: { resultId: 'v1' }, completenessTest: { eligibility: { isEligible: true } } };

// 合成的已儲存情境。savedBlankDescription 是共用夾具裡空白摘要卡存成的情境（有第 2 版 editorOrigins）。
// 本檔用卡片代號點卡片。第五步條件總覽的「欄位條件」分頁，程式裡的識別是 field。
// 常用查法掛在各欄位底下，非營業日之分錄那張卡則直接加入一條條件。
const authored = name => ({ name, rationale: '合成自擬動機', groups: [{ join: 'AND', matchScope: 'row',
  conditions: [{ type: 'fieldValue', join: 'AND', field: 'description', operator: 'contains', values: ['合成'] }] }] });
const savedBlankNamed = name => ({ ...F.savedBlankDescription(), name });
// noCardScenario 是對應不回卡片的已儲存情境。它用第 2 版編輯來源，卡片記成 null，名稱與動機是使用者手寫的，條件則是空白摘要的預篩選條件。
const noCardScenario = name => ({ name, rationale: '合成舊版動機', source: null, groups: [{ join: 'AND', matchScope: 'row',
  conditions: [{ type: 'prescreen', join: 'AND', prescreenKey: 'blankDescription' }] }],
  editorOrigins: { version: 2, nameIsAutomatic: false, rationaleIsAutomatic: false, groups: [{ cards: [null] }] } });

// savedFixture 是本檔的夾具。共用的 usageJourneyFixture 載入第一到第六步的正式腳本並訂閱重繪，JetApi 會記下每個請求。
// 這裡另外把 JetFocus 改成立即聚焦，因為已儲存情境的移除流程要檢查焦點。也補上 getComputedStyle，
// 並依選項換掉夾具預設的已儲存情境、版本、驗證結果與待修正清單。這個夾具只給本檔用，所以留在這裡。
function savedFixture(options = {}) {
  const { saved = [], resultRef = saved.length ? REF : null, check = null, stale = null, reports = [], rdeFields = null,
    validated = true, step = 'filter', pane = null } = options;
  const f = F.usageJourneyFixture(step, { redraw: true });
  const { window, store, dom } = f;
  window.getComputedStyle = () => ({ gridTemplateColumns: 'none' });
  window.JetFocus = {
    defer(target) { const node = target(); if (node && node.focus) node.focus(); },
    deferFirst(selectors) { for (const selector of selectors) { const node = dom.document.querySelector(selector); if (node) { node.focus(); return; } } }
  };
  store.setResult('validate', validated ? VALIDATED : null);
  store.setAccountMappingState({ hasAnyCategory: true, hasRevenue: true, hasCounterpart: true });
  if (rdeFields) {
    store.setMappingCommitted('gl', { mapping: { voucherNumber: 'Doc', glDate: 'Date', accountNumber: 'Code', description: 'Memo', amount: 'Amount' },
      mode: 'signed', options: { rdeFields } });
  }
  store.setSavedScenarios(saved);
  store.setFilterResultRef(resultRef);
  store.setFilterScenarioCheck(check);
  if (stale) store.setStaleState(stale);
  store.setReports(reports);
  store.setFilterDraft(null);
  if (pane) f.click('[data-filter-pane-select="' + pane + '"]');
  const $$ = selector => dom.content.querySelectorAll(selector);
  // press 不檢查按鈕是否停用就觸發 click，用來確認「硬按」停用的按鈕也不會送出請求。
  function press(selector) { const node = f.$(selector); assert.ok(node, 'missing ' + selector); node.fire('click'); }
  function type(selector, value) { const node = f.$(selector); assert.ok(node, 'missing ' + selector); node.value = value; node.fire('input'); }
  const sent = action => f.requests.filter(request => request.action === action);
  const scenarioWrites = () => f.requests.filter(request => /^filterScenario|^filterCommit$/.test(request.action));
  const messages = () => plain(store.getState().messages.map(message => ({ text: message.text, level: message.level })));
  const notice = () => { const node = f.$('[data-bind="scenario-notice"]'); return node && !node.hidden ? node.textContent : ''; };
  const draft = () => store.getState().filter.draft;
  const text = () => dom.content.textContent;
  return { ...f, $$, press, type, sent, scenarioWrites, messages, notice, draft, text };
}

// 沒有條件時主要按鈕是「下一步」，加入條件後才換成「儲存情境」，畫面上隨時只有一顆主要按鈕。
test('an empty filter highlights the next step and a condition moves the highlight to saving', async () => {
  const f = savedFixture();
  const save = '[data-action="save-scenario"]';
  function checkSave(secondary) {
    const button = f.$(save);
    assert.ok(button && !button.closest('[hidden]'));
    assert.equal(button.disabled, false);
    assert.equal(button.classList.contains('btn--ghost'), secondary);
    const next = f.$('[data-action="step-next"]');
    assert.equal(next.disabled, false);
    assert.equal(next.classList.contains('btn--ghost'), !secondary);
  }
  checkSave(true);
  f.click(save); await settle();
  assert.match(f.notice(), /至少一條篩選條件/);
  f.type('[data-bind="scenario-name"]', '合成情境');
  f.click('[data-action="add-set"]');
  checkSave(true);
  f.click('[data-common-card="blankDescription"]');
  checkSave(false);
  f.click('[data-filter-pane-select="saved"]');
  f.click('[data-filter-pane-select="filter"]');
  checkSave(false);
  f.click('[data-action="remove-rule"]');
  checkSave(true);
  for (const kind of ['group', 'voucher']) {
    f.click('[data-add-compound="' + kind + '"]');
    checkSave(true);
    f.$('[data-child-kind]').value = 'type:drCrOnly';
    f.click('[data-child-add]');
    checkSave(false);
    f.click('[data-action="remove-rule"]');
    checkSave(true);
    f.click('[data-compound-remove]');
  }
  assert.equal(f.scenarioWrites().length, 0);
});

test('after validation an empty scenario list explains the report requirement without blocking the working paper', () => {
  const f = savedFixture({ pane: 'saved' });
  const report = f.$('[data-action="export-criteria-report"]');
  assert.equal(report.disabled, true);
  const reason = report.closest('.report-output').querySelector('.report-list__empty').textContent;
  assert.match(reason, /儲存.*情境/);
  assert.doesNotMatch(reason, /驗證/);
  assert.equal(f.$('[data-action="step-next"]').disabled, false);
});

test('switching between the filter editor and saved scenarios changes the primary action without saving', () => {
  const f = savedFixture({ saved: [savedBlankNamed('甲')] });
  const next = () => f.$('[data-action="step-next"]');
  f.click('[data-common-card="blankDescription"]');
  for (const pane of ['filter', 'saved', 'filter']) {
    f.click('[data-filter-pane-select="' + pane + '"]');
    assert.equal(next().classList.contains('btn--ghost'), pane === 'filter');
    assert.equal(next().disabled, false);
  }
  assert.equal(f.scenarioWrites().length, 0);
});

// 送出的 payload 不能帶任何 `__` 開頭的鍵。這些是畫面專用的標記，不屬於前後端契約，預覽、查詢與儲存都不送。
function assertNoScreenKeys(payload, label) {
  assert.ok(!JSON.stringify(payload).includes('"__'), label + ' carries no screen-only key');
}

// saveResponse 是後端成功儲存一個情境的合成回應。清單照後端的形狀整批帶回，position 是這個情境的位置，從 1 起算。
function saveResponse(scenarios, position, extra = {}) {
  return { ok: true, position, savedCount: scenarios.length, scenarios, resultRef: { revision: 'r2', populationScope: 'auditPeriod' },
    filterScenarioCheck: { status: 'current', recalculatedCount: scenarios.length, problems: [] },
    staleState: { validation: false, prescreen: false, filter: false }, ...extra };
}

// 一次按下就存好，名稱與動機常駐，成功後開始下一份空白草稿。
test('metadata stays visible and one save action completes a new scenario', async () => {
  const f = savedFixture();
  f.click('[data-common-card="blankDescription"]');
  const name = f.$('[data-bind="scenario-name"]');
  assert.ok(name && !name.closest('[hidden]'), 'name is visible without opening another form');
  assert.equal(f.$('[data-action="open-save"]'), null);
  assert.equal(f.$('[data-action="close-save"]'), null);
  assert.equal(f.$('[data-action="save-scenario"]').textContent, '儲存情境');
  f.click('[data-action="save-scenario"]'); await settle();
  assert.equal(f.scenarioWrites().length, 1);
});

for (const operation of ['new', 'edit', 'copy']) test('successful ' + operation + ' clears only the saved draft and returns focus to the builder', async () => {
  const initial = operation === 'new' ? [] : [savedBlankNamed('原情境')];
  const f = savedFixture({ saved: initial });
  if (operation === 'new') f.click('[data-common-card="blankDescription"]');
  else f.click('[data-action="edit-scenario"][data-index="0"]');
  f.type('[data-bind="scenario-name"]', '新情境');
  f.store.setFilterPreview({ count: 0, voucherCount: 0, summaryRowCount: 0, previewRows: [], populationScope: 'auditPeriod' });
  f.click(operation === 'copy' ? '[data-action="save-scenario-copy"]' : '[data-action="save-scenario"]');
  await settle();
  const savedName = operation === 'copy' ? '新情境（副本）' : '新情境';
  const saved = operation === 'copy' ? initial.concat(savedBlankNamed(savedName)) : [savedBlankNamed(savedName)];
  f.request('filterScenarioSave').resolve(saveResponse(saved, saved.length));
  await settle(); await settle();
  assert.equal(f.draft().__editingIndex, undefined);
  assert.equal(f.draft().groups.flatMap(group => group.conditions).length, 0);
  assert.equal(f.draft().name, '');
  assert.equal(f.draft().rationale, '');
  assert.equal(f.store.getState().filter.preview, null);
  assert.equal(f.$('[data-action="new-scenario"]'), null);
  assert.equal(f.$('[data-bind="save-feedback"]').getAttribute('role'), 'status');
  assert.equal(f.$('[data-bind="save-feedback"]').textContent, '已儲存「' + savedName + '」');
  assert.ok(f.dom.document.activeElement === f.$('[data-builder-title]'));
  assert.deepEqual(plain(f.store.getState().filter.savedScenarios.map(item => item.name)), saved.map(item => item.name));
});

// 條件總覽的「尚不可用」在同一次開啟案件的期間會記住開合狀態，條件列的「查找說明」則跟著草稿收起。
// 這裡先拿掉科目配對，需要科目配對的卡片停用，「尚不可用」才會畫出來。
// 儲存、取消編輯與移除編輯中的情境時，「尚不可用」維持開著，查找說明收起。
// 查找說明的鍵以 rule-help- 開頭，這裡直接放一個合成的鍵代表。
test('the unavailable list stays open for the whole case opening while condition help folds with each draft', async () => {
  const f = savedFixture({ saved: [savedBlankNamed('甲'), savedBlankNamed('乙')] });
  f.store.setAccountMappingState(null);
  const view = () => f.window.JetUi.FilterStep.viewState;
  const unavailable = () => f.$('details.filter-unavailable');
  assert.equal(unavailable().hasAttribute('open'), false, 'the list starts folded');
  unavailable().open = true; unavailable().fire('toggle');

  view().disclosures['rule-help-synthetic'] = true;
  f.click('[data-common-card="blankDescription"]');
  f.type('[data-bind="scenario-name"]', '新情境');
  f.store.setFilterPreview({ count: 0, voucherCount: 0, summaryRowCount: 0, previewRows: [], populationScope: 'auditPeriod' });
  f.click('[data-action="save-scenario"]'); await settle();
  f.request('filterScenarioSave').resolve(saveResponse([savedBlankNamed('甲'), savedBlankNamed('乙'), savedBlankNamed('新情境')], 3));
  await settle(); await settle();
  assert.equal(f.draft().groups.flatMap(group => group.conditions).length, 0, 'the saved draft is cleared');
  assert.equal(unavailable().hasAttribute('open'), true, 'saving keeps the list open');
  assert.deepEqual(plain(view().disclosures), { 'unavailable-common': true }, 'saving folds the help of the saved draft');

  view().disclosures['rule-help-synthetic'] = true;
  f.click('[data-action="edit-scenario"][data-index="0"]');
  f.click('[data-action="cancel-edit-scenario"]');
  assert.equal(unavailable().hasAttribute('open'), true, 'cancelling an edit keeps the list open');
  assert.deepEqual(plain(view().disclosures), { 'unavailable-common': true }, 'cancelling an edit folds the help');

  view().disclosures['rule-help-synthetic'] = true;
  f.click('[data-action="edit-scenario"][data-index="0"]');
  f.click('[data-action="remove-scenario"][data-index="0"]');
  f.click('[data-action="confirm-remove-scenario"][data-index="0"]'); await settle();
  f.request('filterScenarioRemove').resolve({ ok: true, position: null, savedCount: 2, scenarios: [savedBlankNamed('乙'), savedBlankNamed('新情境')],
    resultRef: { revision: 'r3', populationScope: 'auditPeriod' }, filterScenarioCheck: { status: 'current', recalculatedCount: 2, problems: [] },
    staleState: { validation: false, prescreen: false, filter: false } });
  await settle(); await settle();
  assert.equal(f.draft().__editingIndex, undefined, 'removing the edited scenario clears the draft');
  assert.equal(unavailable().hasAttribute('open'), true, 'removing the edited scenario keeps the list open');
  assert.deepEqual(plain(view().disclosures), { 'unavailable-common': true }, 'removing the edited scenario folds the help');
});

// 上游修改清掉已儲存情境後，第五步不顯示剛才「已儲存」的提示。
test('the saved notice disappears when an upstream change clears the saved scenarios', async () => {
  const f = savedFixture();
  f.click('[data-common-card="blankDescription"]');
  f.type('[data-bind="scenario-name"]', '新情境');
  f.store.setFilterPreview({ count: 0, voucherCount: 0, summaryRowCount: 0, previewRows: [], populationScope: 'auditPeriod' });
  f.click('[data-action="save-scenario"]'); await settle();
  f.request('filterScenarioSave').resolve(saveResponse([savedBlankNamed('新情境')], 1));
  await settle(); await settle();
  assert.equal(f.$('[data-bind="save-feedback"]').textContent, '已儲存「新情境」');
  f.store.applyMutationEffects({ invalidatedResults: { validation: false, prescreen: true, filter: true, filterScenarios: true } });
  await settle();
  assert.equal(f.store.getState().filter.savedScenarios.length, 0);
  const feedback = f.$('[data-bind="save-feedback"]');
  assert.ok(!feedback || feedback.hidden, 'no saved notice once the scenarios are gone: ' + (feedback && feedback.textContent));
});

// 後端存檔時只保留每種條件用得到的欄位，前端送出的格式不變。
// 人工分錄條件以 newFilterCondition 為底，送出時帶著季末前天數、科目配對方式等用不到的欄位，回應裡的條件只剩人工或自動。
// 儲存途中使用者加了一條條件又移除，內容和送出時相同，提示仍要寫「已儲存」。
test('a save answered with only the fields each condition uses still counts an unchanged draft as saved', async () => {
  const f = savedFixture();
  // 人工分錄條件從欄位條件分頁類別組的「人工/自動分錄」欄位加入。
  f.click('[data-condition-source="field"]');
  f.click('[data-add-field="manualAuto"]');
  f.type('[data-bind="scenario-name"]', '合成人工分錄');
  f.type('[data-bind="scenario-rationale"]', '合成動機');
  f.store.setFilterPreview({ count: 0, voucherCount: 0, summaryRowCount: 0, previewRows: [], populationScope: 'auditPeriod' });
  f.click('[data-action="save-scenario"]'); await settle();
  const sent = plain(f.request('filterScenarioSave').payload.scenario);
  // 先確認送出的人工分錄條件確實帶著用不到的欄位，這裡檢查季末前天數 windowDays。
  assert.equal(sent.groups[0].conditions[0].type, 'manualAuto');
  assert.ok(Object.hasOwn(sent.groups[0].conditions[0], 'windowDays'));
  f.click('[data-add-field="voucherNumber"]');
  assert.equal(f.draft().groups[0].conditions.length, 2);
  f.click('.rule-row[data-ri="1"] [data-action="remove-rule"]');
  assert.equal(f.draft().groups[0].conditions.length, 1);
  const stored = { source: null, name: '合成人工分錄', rationale: '合成動機',
    groups: [{ join: sent.groups[0].join, matchScope: sent.groups[0].matchScope, conditions: [{ join: 'AND', type: 'manualAuto', isManual: 'true' }] }],
    populationScope: 'auditPeriod', savedUtc: '2026-01-01T00:00:00Z' };
  if (sent.editorOrigins) stored.editorOrigins = sent.editorOrigins;
  f.request('filterScenarioSave').resolve(saveResponse([stored], 1));
  await settle(); await settle();
  assert.equal(f.draft().__editingIndex, 0, 'the draft changed during the request, so it stays open on the saved scenario');
  assert.equal(f.$('[data-bind="save-feedback"]').textContent, '已儲存「合成人工分錄」');
});

// 全站按鈕列的規則是取消緊鄰主要按鈕左邊，所以編輯時依序是另存為新情境、取消編輯、儲存變更。
test('editing places save a new scenario, cancel and save changes at the bottom', () => {
  const f = savedFixture({ saved: [authored('原情境')] });
  f.click('[data-action="edit-scenario"][data-index="0"]');
  assert.equal(f.$('[data-bind="editing-scenario-name"]').textContent, '編輯情境：原情境');
  const actions = f.$('.filter-primary-actions');
  assert.deepEqual(actions.querySelectorAll('button').map(button => button.textContent), ['查看符合的傳票', '另存為新情境', '取消編輯', '儲存變更']);
  assert.equal(f.$('.filter-builder-heading').querySelectorAll('button').length, 0);
  // 右邊三個按鈕是一組。寬度不夠時整組換到下一行，不會只有「儲存變更」掉下去。
  const save = f.$('[data-action="save-scenario"]').parentElement;
  assert.deepEqual(save.querySelectorAll('button').map(button => button.textContent), ['另存為新情境', '取消編輯', '儲存變更']);
});

// ================================================================================================
// 第一部分　預覽與儲存新情境
// ================================================================================================

// 以前存下的情境名稱寫 X 天。開啟編輯再換去編輯別的情境，不會被當成有修改而跳出詢問，清單上的名稱也不變。
// 真的儲存那個情境時，名稱仍是自動帶入的才換成天數，使用者自己取的名稱照樣保留。
test('a scenario saved with X in its automatic name is not changed by opening it and takes the days only when it is saved', async () => {
  const OLD = '在該季度前 X 天借記收入的會計分錄';
  const quarterEnd = (name, nameIsAutomatic) => ({ name, rationale: '合成動機', source: 'common',
    groups: [{ join: 'AND', matchScope: 'row', conditions: [{ join: 'AND', type: 'revenueDebitNearQuarterEnd', windowDays: '5' }] }],
    editorOrigins: { version: 2, nameIsAutomatic, rationaleIsAutomatic: false, groups: [{ cards: ['revenueDebitNearQuarterEnd'] }] } });
  const f = savedFixture({ saved: [quarterEnd(OLD, true), quarterEnd(OLD + '，自取', false)] });
  f.dom.document.body = f.dom.element('body');
  const pending = () => f.dom.document.body.querySelector('[data-bind="filter-pending-modal"]');
  f.click('[data-action="edit-scenario"][data-index="0"]');
  f.click('[data-action="edit-scenario"][data-index="1"]');
  assert.equal(pending(), null, 'opening an old scenario is not an unsaved change');
  assert.equal(f.draft().name, OLD + '，自取');
  assert.deepEqual(f.$$('.saved-scenario__name').map(node => node.textContent), ['1. ' + OLD, '2. ' + OLD + '，自取']);
  f.click('[data-action="save-scenario"]'); await settle();
  assert.equal(f.request('filterScenarioSave').payload.scenario.name, OLD + '，自取');
  f.request('filterScenarioSave').reject(new Error('合成儲存失敗。')); await settle(); await settle();
  f.click('[data-action="edit-scenario"][data-index="0"]');
  f.click('[data-action="save-scenario"]'); await settle();
  assert.equal(f.request('filterScenarioSave').payload.scenario.name, '在該季度前 5 天借記收入的會計分錄');
});

// 草稿有常用篩選條件的卡片才帶 source。
// 名稱與動機留白時，JET 會依條件自動補上建議文字（refreshAutomaticMetadata），所以使用者清空欄位後按儲存，送出的是建議名稱。
// 不論有沒有卡片，名稱與動機都能留白，由後端依條件補上。兩欄都沒有標示，留白照樣送出。條件缺值時仍會擋下，提示裡不列名稱與動機。
// 建議文字也是空白的草稿無法用畫面操作做出來，所以這一段直接把草稿的名稱與動機設成手寫的空白（__nameDirty），確認照樣送出。
test('name and rationale may be left blank with or without a common card; only a condition missing its value stops the save', async () => {
  const f = savedFixture();
  f.click('[data-common-card="blankDescription"]');

  const labels = () => f.$$('[data-save-panel] .form__label');
  // 名稱與動機都不標選填或必填。
  for (const label of labels()) {
    assert.doesNotMatch(label.textContent, /可選填/);
    assert.ok(label.querySelector('.form__req') === null, 'no required mark on name or rationale');
  }
  // 使用者清空兩欄後按儲存，照樣會送出，名稱與動機是空白摘要卡的建議文字。
  f.type('[data-bind="scenario-name"]', '');
  f.type('[data-bind="scenario-rationale"]', '');
  f.click('[data-action="save-scenario"]'); await settle();
  assert.equal(f.scenarioWrites().length, 1);
  // 空白摘要卡用欄位條件，只送欄位空白判斷。
  assert.deepEqual(plain(f.request('filterScenarioSave').payload), {
    populationScope: 'auditPeriod', position: null,
    scenario: { name: '空白摘要', rationale: '空白摘要',
      groups: [{ join: 'OR', matchScope: 'row', conditions: [{ join: 'AND', type: 'fieldValue', field: 'description', operator: 'isBlank', includeBlank: false }] }],
      editorOrigins: { version: 2, nameIsAutomatic: true, rationaleIsAutomatic: true, groups: [{ cards: ['blankDescription'] }] },
      source: 'common' } });
  assertNoScreenKeys(f.request('filterScenarioSave').payload, 'the common card save');
  f.request('filterScenarioSave').reject(new Error('合成儲存失敗。')); await settle(); await settle();

  // 名稱與動機手寫成空白的情形畫面做不出來，只在建議文字也空白時發生。這時有卡片仍會送出，名稱與動機是空字串，由後端依條件補上文字。
  f.store.patchFilterDraftMeta({ name: '', rationale: '', __nameDirty: true, __rationaleDirty: true });
  f.click('[data-action="save-scenario"]'); await settle();
  assert.equal(f.scenarioWrites().length, 2);
  assert.equal(f.request('filterScenarioSave').payload.scenario.name, '');
  assert.equal(f.request('filterScenarioSave').payload.scenario.rationale, '');
  assert.equal(f.request('filterScenarioSave').payload.scenario.source, 'common');
  f.request('filterScenarioSave').reject(new Error('合成儲存失敗。')); await settle(); await settle();

  // 拿掉最後一張卡改用欄位條件後，兩欄仍然沒有標示，送出的草稿也不再帶 source。
  f.click('[data-common-card="blankDescription"]');
  f.click('[data-condition-source="field"]');
  f.click('[data-add-field="description"]');

  for (const label of labels()) {
    assert.doesNotMatch(label.textContent, /可選填/);
    assert.ok(label.querySelector('.form__req') === null, 'still no required mark without a common card');
  }
  // 欄位條件還沒填值時按儲存不會送出，提示會說出是哪一條、缺什麼。
  f.click('[data-action="save-scenario"]'); await settle();
  assert.equal(f.scenarioWrites().length, 2, 'nothing is sent while a condition still lacks its value');
  // 位置字首與「尚需補齊：」逐字比對。
  // 「包含」是一行一個值的清單，沒填值時顯示「請填 1 到 100 個值」。名稱與動機沒有列出。
  assert.equal(f.notice(), '尚需補齊：第 1 組第 1 條「傳票摘要」請填 1 到 100 個值');
  // 填好值之後把名稱與動機手寫成空白，照樣送出空字串，由後端依條件補上。兩欄都不標成錯誤，欄位旁也沒有提示。
  f.type('[data-value-key="values"]', '合成');
  f.store.patchFilterDraftMeta({ name: '', rationale: '', __nameDirty: true, __rationaleDirty: true });
  f.click('[data-action="save-scenario"]'); await settle();
  assert.equal(f.scenarioWrites().length, 3, 'a blank name and rationale are sent for the backend to fill in');
  assert.equal(f.request('filterScenarioSave').payload.scenario.name, '');
  assert.equal(f.request('filterScenarioSave').payload.scenario.rationale, '');
  assert.equal(f.notice(), '');
  const nameInput = f.$('[data-bind="scenario-name"]'), rationaleInput = f.$('[data-bind="scenario-rationale"]');
  assert.notEqual(nameInput.getAttribute('aria-invalid'), 'true');
  assert.notEqual(rationaleInput.getAttribute('aria-invalid'), 'true');
  const fieldNote = input => { const note = input.parentNode === null ? null : input.parentNode.querySelector('.field-error'); return note === null ? null : note.textContent; };
  assert.equal(fieldNote(nameInput), null);
  assert.equal(fieldNote(rationaleInput), null);
  f.request('filterScenarioSave').reject(new Error('合成儲存失敗。')); await settle(); await settle();
  // 手寫名稱與動機後按儲存送出，而且沒有 source。
  f.type('[data-bind="scenario-rationale"]', '合成動機');
  f.type('[data-bind="scenario-name"]', '合成情境');
  f.click('[data-action="save-scenario"]'); await settle();
  assert.equal(f.scenarioWrites().length, 4);
  const authoredSave = f.request('filterScenarioSave').payload;
  assert.equal(authoredSave.scenario.name, '合成情境');
  assert.equal(authoredSave.scenario.rationale, '合成動機');
  assert.equal(Object.hasOwn(authoredSave.scenario, 'source'), false, 'a self-authored draft has no source key');
  assertNoScreenKeys(authoredSave, 'the self-authored save');
});

// 每個預覽與儲存請求都帶查核期間，以及和草稿脫鉤的條件副本，不帶畫面專用的鍵。
// 同一張傳票的比對用整張傳票條件表達，這裡加一條獨立的整張傳票條件，確認它照樣送出。
// 含卡片的草稿帶 source，值是 'common'。
test('preview and save send the audit period and detached explicit voucher conditions', async () => {
  const f = savedFixture();
  f.click('[data-common-card="blankDescription"]');
  f.click('[data-condition-source="field"]');
  f.click('[data-add-compound="voucher"]');
  f.change('[data-child-kind]', 'field:description');
  f.click('[data-child-add]');
  f.type('[data-value-key="values"]', 'Alpha\nBeta');
  assert.equal(f.draft().groups[0].matchScope, 'row');
  const draftValues = f.draft().groups[0].conditions[1].conditions[0].values;
  assert.deepEqual(plain(draftValues), ['Alpha', 'Beta']);

  f.click('[data-action="preview-scenario"]'); await settle();
  const preview = f.request('filterPreview');
  
  // 預覽回來後再存。
  preview.resolve({ scenario: { count: 2, voucherCount: 1, summaryRowCount: 2, populationScope: 'auditPeriod' } }); await settle();
  f.request('queryFilterVoucherPage').resolve({ queryRevision: 'q1', rows: [], nextCursor: null }); await settle(); await settle();
  f.click('[data-action="save-scenario"]'); await settle();
  const save = f.request('filterScenarioSave');
  for (const [label, payload] of [['preview', preview.payload], ['save', save.payload]]) {
    assert.equal(payload.populationScope, 'auditPeriod', label);
    const group = payload.scenario.groups[0];
    assert.equal(group.matchScope, 'row', label + ' uses ordinary groups');
    // 空白摘要卡用欄位條件。
    assert.deepEqual(plain(group.conditions.map(rule => rule.type)), ['fieldValue', 'voucher'], label);
    assert.equal(group.conditions[1].quantifier, 'any');
    assert.deepEqual(plain(group.conditions[1].conditions[0].values), ['Alpha', 'Beta'], label);
    assert.ok(group.conditions[1].conditions[0].values !== draftValues, label + ' sends a copy, not the draft array');
    // 來源代碼是 common。
    assert.equal(payload.scenario.source, 'common', label + ' a draft with a common card is sent with the common source');
    assertNoScreenKeys(payload, label);
  }
  assert.deepEqual(Object.keys(preview.payload).sort(), ['populationScope', 'scenario']);
  assert.deepEqual(Object.keys(save.payload).sort(), ['populationScope', 'position', 'scenario']);
  assert.equal(save.payload.position, null, 'a new scenario has no position');
  // 整理送出內容時不會改到草稿，標記仍留在草稿上。
  assert.equal(f.draft().groups[0].conditions[0].__commonCard, 'blankDescription');
});

// 預覽走 Ui.run，同一時間只會有一個草稿預覽在途。draftResponseGuard.issue 傳入的判斷式會比對草稿版本、案件與資料版本。
// 這則測試確認判斷式有比對草稿版本。
test('a late preview never replaces "conditions changed", and a preview for another population or case is ignored', async () => {
  const f = savedFixture();
  f.click('[data-common-card="blankDescription"]');
  f.click('[data-action="preview-scenario"]'); await settle();
  f.request('filterPreview').resolve({ scenario: { count: 2, voucherCount: 1, summaryRowCount: 2, populationScope: 'auditPeriod' } }); await settle();
  f.request('queryFilterVoucherPage').resolve({ queryRevision: 'q1', rows: [], nextCursor: null }); await settle(); await settle();
  const pane = () => f.$('[data-bind="preview-pane-body"]').textContent;
  // 預覽分開顯示傳票數量與分錄筆數。
  assert.match(pane(), /1符合條件的傳票數量2符合條件的分錄筆數/);

  // 再按一次預覽，回應回來之前改了條件。畫面會說條件已變更，晚到的舊數字不採用，也不再讀傳票清單。
  f.click('[data-action="preview-scenario"]'); await settle();
  const late = f.request('filterPreview');
  f.click('[data-common-card="specificTrailingDigits"]');
  assert.match(pane(), /條件已變更/);
  late.resolve({ scenario: { count: 9, voucherCount: 9, summaryRowCount: 9, populationScope: 'auditPeriod' } }); await settle(); await settle();
  assert.equal(f.sent('queryFilterVoucherPage').length, 1, 'no voucher list is read for a late preview');
  assert.match(pane(), /條件已變更/);
  // 照統計列的寫法比對，數字緊接著標籤。
  assert.doesNotMatch(pane(), /9符合條件的傳票數量|9符合條件的分錄筆數/);
  assert.ok(f.store.getState().filter.preview === null, 'the late preview is not stored');

  // 回應的範圍和請求不同時，不採用這份回應。
  f.click('[data-action="preview-scenario"]'); await settle();
  f.request('filterPreview').resolve({ scenario: { count: 7, voucherCount: 7, summaryRowCount: 7, populationScope: 'allProjected' } }); await settle();
  f.request('queryFilterVoucherPage').resolve({ queryRevision: 'q2', rows: [], nextCursor: null }); await settle(); await settle();
  assert.ok(f.store.getState().filter.preview === null, 'a preview for another population is not stored');
  assert.doesNotMatch(pane(), /7符合條件的傳票數量|7符合條件的分錄筆數/);

  // 預覽在途時換開另一個案件，回應不採用，也不再讀傳票清單。
  f.click('[data-action="preview-scenario"]'); await settle();
  const before = f.sent('queryFilterVoucherPage').length;
  f.store.setProject({ projectId: 'another-synthetic-case' });
  f.request('filterPreview').resolve({ scenario: { count: 5, voucherCount: 5, summaryRowCount: 5, populationScope: 'auditPeriod' } }); await settle(); await settle();
  assert.equal(f.sent('queryFilterVoucherPage').length, before);
  assert.ok(f.store.getState().filter.preview === null);
});

// 錯誤細節 details 帶 group、rule、message，以及 scenarioPosition、scenarioName。
// jet-api.js 把 details 帶到 Error 上這件事，由 frontend-journey-transport.test.cjs 核對。
test('a rejected save marks only the current draft and names another scenario that caused it', async () => {
  const f = savedFixture({ saved: [savedBlankNamed('情境甲'), savedBlankNamed('情境乙'), savedBlankNamed('情境丙')], pane: 'saved' });
  f.click('[data-action="edit-scenario"][data-index="0"]');
  
  const invalid = (message, position, name) => Object.assign(new Error('第 1 組第 1 條：' + message), { code: 'invalid_scenario',
    details: [{ group: 1, rule: 1, message, scenarioPosition: position, scenarioName: name }] });
  // 錯誤屬於別的情境時，不標在目前草稿上，儲存鈕上方會寫出是哪一個情境。
  f.click('[data-action="save-scenario"]'); await settle();
  f.request('filterScenarioSave').reject(invalid('合成原因', 2, '情境乙')); await settle(); await settle();
  assert.equal(f.$$('.rule-row--invalid').length, 0);
  // 儲存失敗時顯示情境位置、名稱與後端傳回的原因。
  assert.equal(f.notice(), '儲存失敗：情境 2「情境乙」：第 1 組第 1 條：合成原因');
  // 錯誤屬於正在儲存的這一個時，標在條件列上，說明寫在那一列下面，儲存鈕上方不另外寫。
  f.click('[data-action="save-scenario"]'); await settle();
  f.request('filterScenarioSave').reject(invalid('合成原因', 1, '情境甲')); await settle(); await settle();
  const row = f.$('.rule-row[data-gi="0"][data-ri="0"]');
  assert.ok(row.classList.contains('rule-row--invalid'));
  assert.equal(row.querySelector('[data-rule-error]').textContent, '合成原因');
  assert.equal(f.notice(), '');
  // 錯誤回來之前已經改了條件時，錯誤不標在新的條件上，也不寫在儲存鈕上方。
  f.click('[data-action="save-scenario"]'); await settle();
  const pending = f.request('filterScenarioSave');
  f.click('[data-common-card="specificTrailingDigits"]');
  pending.reject(invalid('另一個原因', 1, '情境甲')); await settle(); await settle();
  assert.equal(f.$$('.rule-row--invalid').length, 0);
  assert.equal(f.notice(), '');
  assert.ok(!f.text().includes('另一個原因'));
});

// 使用者在這裡主要是設定篩選情境，查看符合條件的傳票是次要的事，所以儲存是主要按鈕，「查看符合的傳票」是次要按鈕。
// vm 沒有版面，只能看 class。
test('saving is the primary action and looking at matching vouchers stays available as the secondary one', async () => {
  const f = savedFixture();
  f.click('[data-common-card="blankDescription"]');
  const classes = selector => f.$(selector).className.split(/\s+/);
  assert.equal(f.$('[data-save-panel]').hidden, false);
  assert.equal(f.$('.filter-primary-actions').hidden, false);
  assert.ok(classes('[data-action="preview-scenario"]').includes('btn--ghost'), 'preview is a secondary button');
  
  assert.ok(classes('[data-action="save-scenario"]').includes('btn'));
  assert.ok(!classes('[data-action="save-scenario"]').includes('btn--ghost'), 'the save button in the panel is primary');
  // 次要按鈕仍然可以用，按下後照樣送出預覽。
  
  f.click('[data-action="preview-scenario"]'); await settle();
  assert.equal(f.sent('filterPreview').length, 1);
});

// ================================================================================================
// 第二部分　已儲存情境的展開、高風險條件彙總、編輯、移除、重新檢查、報告與上游失效
// ================================================================================================

// 每次回應都是新物件，因為正式程式會把傳票清單與畫面狀態掛在回應物件上。
const scenarioPreview = () => ({ scenario: { count: 3, voucherCount: 2, summaryRowCount: 3, populationScope: 'auditPeriod' } });
const voucherPage = (voucherNumber, queryRevision = 'q1') => ({ queryRevision, nextCursor: null,
  rows: [{ voucherNumber, glDate: '2025-01-01', hitRowCount: 1, totalRowCount: 2, voucherTotal: 10 }] });
// 儲存情境時已經算好結果。有可用版本時，展開已儲存情境只讀一次傳票頁，
// 第一頁另外帶回符合的傳票數與分錄筆數，不必先即時預覽。沒有可用版本時才即時預覽。
const savedFirstPage = (voucherNumber, counts = { voucherCount: 2, summaryRowCount: 3 }) => ({ ...voucherPage(voucherNumber),
  ...counts, countsWholeVoucherRows: false });
const HIGH_RISK_SUMMARY = { scenarios: [{ position: 1, name: '甲', voucherHitCount: 2, rowHitCount: 3, summaryRowCount: 3 }, { position: 2, name: '乙', voucherHitCount: 0, rowHitCount: 0, summaryRowCount: 0 }] };

// 已儲存情境與高風險條件彙總讀取失敗時，會就地說明失敗並可以重試，訊息面板也只記一則。
test('a saved scenario and the high-risk summary fail in place and can be retried; the failure also reaches the message panel once', async () => {
  const f = savedFixture({ saved: [savedBlankNamed('甲'), savedBlankNamed('乙')], pane: 'saved' });
  const body = () => f.$('[data-bind="scenario-preview-0"]');
  f.click('[data-action="toggle-scenario"][data-index="0"]'); await settle();
  // 有可用版本時只讀存好的結果，所以送出的是傳票頁請求，沒有即時預覽。
  assert.equal(f.sent('filterPreview').length, 0);
  assert.equal(f.sent('queryFilterVoucherPage').length, 1);
  assert.match(body().textContent, /載入中/);
  const before = f.messages().length;
  f.request('queryFilterVoucherPage').reject(new Error('合成讀取失敗')); await settle(); await settle();
  assert.match(body().textContent, /載入失敗/);
  assert.match(body().textContent, /合成讀取失敗/);
  const added = f.messages().slice(0, f.messages().length - before);
  assert.equal(added.length, 1, 'the current failure is reported once in the message panel');
  assert.equal(added[0].level, 'error');
  assert.match(added[0].text, /合成讀取失敗/);
  const retry = body().querySelector('[data-scenario-retry]');
  assert.ok(retry !== null, 'a retry button is offered in place');
  retry.fire('click'); await settle();
  assert.equal(f.sent('queryFilterVoucherPage').length, 2, 'retrying asks again');
  // 有可用版本時，傳票清單用已儲存情境的位置與版本讀取，請求裡沒有條件內容。
  assert.deepEqual(plain(f.request('queryFilterVoucherPage').payload),
    { scenarioPosition: 1, scenarioRevision: 'r1', populationScope: 'auditPeriod', pageSize: 200 });
  f.request('queryFilterVoucherPage').resolve(savedFirstPage('JV-1')); await settle(); await settle();
  // 分開顯示傳票數量與分錄筆數，兩個數字由傳票頁第一頁帶回。
  assert.match(body().textContent, /2符合條件的傳票數量3符合條件的分錄筆數/);
  assert.match(body().textContent, /JV-1/);
  assert.equal(f.sent('filterPreview').length, 0, 'a saved result is not computed again');

  // 高風險條件彙總讀取失敗時就地說明，收合後再展開會重新讀取。
  f.click('[data-action="toggle-high-risk-summary"]'); await settle();
  assert.equal(f.sent('queryHighRiskSummaryScenarios').length, 1);
  f.request('queryHighRiskSummaryScenarios').reject(new Error('合成彙總失敗')); await settle(); await settle();
  assert.match(f.$('[data-bind="high-risk-summary-scenarios"]').textContent, /載入失敗/);
  f.click('[data-action="toggle-high-risk-summary"]');
  f.click('[data-action="toggle-high-risk-summary"]'); await settle();
  assert.equal(f.sent('queryHighRiskSummaryScenarios').length, 2, 'collapsing and expanding retries the high-risk summary');
  // 再失敗一次時，失敗說明旁有「重新載入」按鈕，按下就會重讀，不必收合再展開。按鈕上的字和其他讀取失敗的地方相同，所以逐字比對。
  f.request('queryHighRiskSummaryScenarios').reject(new Error('合成彙總失敗')); await settle(); await settle();
  const summaryRetry = f.$('[data-bind="high-risk-summary-scenarios"] [data-high-risk-summary-retry]');
  assert.ok(summaryRetry !== null, 'the failure offers a reload button');
  assert.equal(summaryRetry.textContent, '重新載入');
  assert.doesNotMatch(f.$('[data-bind="high-risk-summary-scenarios"]').textContent, /收合後再展開/);
  summaryRetry.fire('click'); await settle();
  assert.equal(f.sent('queryHighRiskSummaryScenarios').length, 3, 'the reload button reads the summary again');
  f.request('queryHighRiskSummaryScenarios').resolve(HIGH_RISK_SUMMARY); await settle(); await settle();
  assert.match(f.$('[data-bind="high-risk-summary-scenarios"]').textContent, /甲/);
});

// 已儲存情境與高風險條件彙總的讀取被使用者取消，或被另一項作業擋下時，都不算讀取失敗。
// 原位置寫出「讀取已取消」或「另一項作業還在進行，請等它完成後再試。」並附上「重新載入」，不寫「載入失敗」，也不用警示。
// 訊息面板照整個畫面的作業一樣只記一則：取消記成一般說明，被擋下記成需要注意，都不記成錯誤。
// 畫面上的兩句是現有的共用句子，所以逐字比對。取消那一則的耗時每次不同，只比對開頭與結尾。
const READ_INTERRUPTIONS = [
  { name: 'cancelled', code: 'operation_cancelled', shown: '讀取已取消', level: 'info',
    logged: label => new RegExp('^' + label + '已取消（耗時.*）。$') },
  { name: 'blocked by another operation', code: 'operation_in_progress', shown: '另一項作業還在進行，請等它完成後再試。', level: 'warn',
    logged: () => /^另一項作業還在進行，請等它完成後再試。$/ }
];
const interruptionError = interruption => Object.assign(new Error('合成後端說明'), { code: interruption.code });

for (const interruption of READ_INTERRUPTIONS) test('a saved scenario read that is ' + interruption.name + ' is not a failure and offers a reload in place', async () => {
  const f = savedFixture({ saved: [savedBlankNamed('甲'), savedBlankNamed('乙')], pane: 'saved' });
  const body = () => f.$('[data-bind="scenario-preview-0"]');
  f.click('[data-action="toggle-scenario"][data-index="0"]'); await settle();
  const before = f.messages().length;
  f.request('queryFilterVoucherPage').reject(interruptionError(interruption)); await settle(); await settle();
  assert.doesNotMatch(body().textContent, /載入失敗/);
  assert.ok(body().textContent.includes(interruption.shown), 'the shared sentence is shown in place');
  assert.ok(body().querySelector('[role="alert"]') === null, 'not shown as a warning');
  const added = f.messages().slice(0, f.messages().length - before);
  assert.equal(added.length, 1, 'the message panel records it once');
  assert.equal(added[0].level, interruption.level);
  assert.match(added[0].text, interruption.logged('預覽已儲存情境'));
  const retry = body().querySelector('[data-scenario-retry]');
  assert.ok(retry !== null, 'a reload button is offered in place');
  assert.equal(retry.textContent, '重新載入');
  retry.fire('click'); await settle();
  assert.equal(f.sent('queryFilterVoucherPage').length, 2, 'reloading asks again');
  f.request('queryFilterVoucherPage').resolve(savedFirstPage('JV-1')); await settle(); await settle();
  assert.match(body().textContent, /JV-1/);
  assert.ok(!body().textContent.includes(interruption.shown), 'the sentence goes away after a successful read');
});

for (const interruption of READ_INTERRUPTIONS) test('a high-risk summary read that is ' + interruption.name + ' does not show the failure sentence and offers a reload', async () => {
  const f = savedFixture({ saved: [savedBlankNamed('甲'), savedBlankNamed('乙')], pane: 'saved' });
  const box = () => f.$('[data-bind="high-risk-summary-scenarios"]');
  f.click('[data-action="toggle-high-risk-summary"]'); await settle();
  const before = f.messages().length;
  f.request('queryHighRiskSummaryScenarios').reject(interruptionError(interruption)); await settle(); await settle();
  assert.doesNotMatch(box().textContent, /高風險條件彙總載入失敗/);
  assert.ok(box().querySelector('[data-load-failure]') === null, 'no failure notice');
  assert.ok(box().querySelector('[role="alert"]') === null, 'not shown as a warning');
  assert.ok(box().textContent.includes(interruption.shown), 'the shared sentence is shown in place');
  const added = f.messages().slice(0, f.messages().length - before);
  assert.equal(added.length, 1, 'the message panel records it once');
  assert.equal(added[0].level, interruption.level);
  assert.match(added[0].text, interruption.logged('載入高風險條件彙總'));
  const retry = box().querySelector('[data-high-risk-summary-retry]');
  assert.ok(retry !== null, 'a reload button is offered in place');
  assert.equal(retry.textContent, '重新載入');
  retry.fire('click'); await settle();
  assert.equal(f.sent('queryHighRiskSummaryScenarios').length, 2, 'reloading asks again');
  f.request('queryHighRiskSummaryScenarios').resolve(HIGH_RISK_SUMMARY); await settle(); await settle();
  assert.match(box().textContent, /甲/);
});

// 資料庫條件式是傳票清單第一頁帶回的文字，在已儲存情境展開處與編輯中的預覽都看得到，預設收合，可以複製。
// 文字由後端提供，這裡用含 < 與 & 的合成值，確認照原樣顯示。這一塊和傳票清單一樣用 onclick 綁定，所以測試直接呼叫 onclick。
// 「資料庫條件式」「複製」「已複製」「複製失敗」是畫面上的字，逐字比對。
const CONDITION_SQL = "FROM gl g\nWHERE g.is_excluded = 0\n  AND (UPPER(TRIM([摘要])) IN ('合成 <值> & 其他'))\n\n-- gl：GL 的分錄，一筆一列。方括號裡是 GL 檔的欄名。";
function withClipboard(f, accept = true) {
  const writes = [];
  f.window.navigator = { clipboard: { writeText(value) {
    if (!accept) return Promise.reject(new Error('synthetic clipboard denied'));
    writes.push(value); return Promise.resolve();
  } } };
  // 剪貼簿拒絕後，正式程式會改用 execCommand('copy')。這裡讓它也失敗，才看得到「複製失敗」。
  f.dom.document.execCommand = () => false;
  return writes;
}

test('the database condition is shown collapsed under a saved scenario and in the draft preview, and can be copied', async () => {
  const f = savedFixture({ saved: [savedBlankNamed('甲')], pane: 'saved' });
  const writes = withClipboard(f);
  const body = () => f.$('[data-bind="scenario-preview-0"]');
  const toggle = () => body().querySelector('[data-condition-sql-toggle]');
  const panel = () => body().querySelector('[data-condition-sql-panel]');
  f.click('[data-action="toggle-scenario"][data-index="0"]'); await settle();
  f.request('queryFilterVoucherPage').resolve({ ...savedFirstPage('JV-1'), conditionSql: CONDITION_SQL }); await settle(); await settle();

  // 預設收合時只有一顆「資料庫條件式」按鈕，條件式的文字已經在頁面裡，只是藏起來。
  assert.equal(toggle().textContent, '資料庫條件式');
  assert.equal(toggle().getAttribute('aria-expanded'), 'false');
  assert.equal(panel().hidden, true);
  assert.equal(toggle().getAttribute('aria-controls'), panel().getAttribute('id'));

  // 展開後，文字和後端回的一字不差。
  toggle().onclick(); await settle();
  assert.equal(toggle().getAttribute('aria-expanded'), 'true');
  assert.equal(panel().hidden, false);
  assert.equal(panel().querySelector('.condition-sql__text').textContent, CONDITION_SQL);

  // 按下複製後，寫進剪貼簿的是同一段文字，按鈕短暫改寫成「已複製」。
  const copy = () => panel().querySelector('[data-condition-sql-copy]');
  assert.equal(copy().textContent, '複製');
  copy().onclick(); await settle(); await settle();
  assert.deepEqual(writes, [CONDITION_SQL]);
  assert.equal(copy().textContent, '已複製');

  // 再點一次就收合。讀取分錄或換頁重畫傳票清單時，開合狀態不變。
  toggle().onclick(); await settle();
  assert.equal(panel().hidden, true);
  assert.equal(toggle().getAttribute('aria-expanded'), 'false');

  // 後端沒有帶條件式時不畫這一塊。
  const g = savedFixture({ saved: [savedBlankNamed('甲')], pane: 'saved' });
  g.click('[data-action="toggle-scenario"][data-index="0"]'); await settle();
  g.request('queryFilterVoucherPage').resolve(savedFirstPage('JV-1')); await settle(); await settle();
  assert.equal(g.$('[data-bind="scenario-preview-0"]').querySelector('[data-condition-sql]'), null);

  // 編輯中的預覽也有同一塊，剪貼簿不能用時按鈕寫「複製失敗」。
  const d = savedFixture();
  withClipboard(d, false);
  d.click('[data-common-card="blankDescription"]');
  d.click('[data-action="preview-scenario"]'); await settle();
  d.request('filterPreview').resolve({ scenario: { count: 2, voucherCount: 1, summaryRowCount: 2, populationScope: 'auditPeriod' } }); await settle();
  d.request('queryFilterVoucherPage').resolve({ ...voucherPage('JV-D'), conditionSql: CONDITION_SQL }); await settle(); await settle();
  const pane = () => d.$('[data-bind="preview-pane-body"]');
  assert.equal(pane().querySelector('[data-condition-sql-toggle]').textContent, '資料庫條件式');
  pane().querySelector('[data-condition-sql-toggle]').onclick(); await settle();
  assert.equal(pane().querySelector('.condition-sql__text').textContent, CONDITION_SQL);
  pane().querySelector('[data-condition-sql-copy]').onclick(); await settle(); await settle();
  assert.equal(pane().querySelector('[data-condition-sql-copy]').textContent, '複製失敗');
});

test('answers that arrive after the case, the saved list or the version changed are dropped without any message', async () => {
  const f = savedFixture({ saved: [savedBlankNamed('甲'), savedBlankNamed('乙')], pane: 'saved' });
  // 展開第一個情境與高風險條件彙總，兩個請求都在途時換開另一個案件。
  // 有可用版本的情境展開時只送傳票頁，所以本則在途的請求看的是傳票頁。
  f.click('[data-action="toggle-scenario"][data-index="0"]'); await settle();
  f.click('[data-action="toggle-high-risk-summary"]'); await settle();
  const oldPreview = f.request('queryFilterVoucherPage'), oldHighRiskSummary = f.request('queryHighRiskSummaryScenarios');
  const before = f.messages().length;
  f.store.setProject({ projectId: 'another-synthetic-case' });
  oldPreview.reject(new Error('舊案件的讀取失敗')); await settle(); await settle();
  oldHighRiskSummary.resolve({ scenarios: [{ position: 1, name: '舊案件的彙總', voucherHitCount: 9, rowHitCount: 9, summaryRowCount: 9 }] }); await settle(); await settle();
  assert.equal(f.messages().length, before, 'a failure from the previous case leaves no message');
  assert.ok(!f.text().includes('舊案件的讀取失敗'));
  // 在新案件裡展開時會重新讀取，不沿用舊案件晚到的結果。
  f.click('[data-filter-pane-select="saved"]');
  f.click('[data-action="toggle-high-risk-summary"]'); await settle();
  assert.equal(f.sent('queryHighRiskSummaryScenarios').length, 2, 'the new case asks for its own high-risk summary');
  assert.ok(!f.text().includes('舊案件的彙總'));
  f.request('queryHighRiskSummaryScenarios').resolve(HIGH_RISK_SUMMARY); await settle(); await settle();
  f.click('[data-action="toggle-scenario"][data-index="0"]'); await settle();
  assert.equal(f.sent('queryFilterVoucherPage').length, 2, 'the new case asks for its own scenario result');

  // 回應回來前已儲存的情境清單被換掉，例如另一個情境剛存好。晚到的第一頁不顯示，畫面上也不出現舊數字。
  const pendingForOldList = f.request('queryFilterVoucherPage');
  f.store.setSavedScenarios([savedBlankNamed('甲'), savedBlankNamed('乙'), savedBlankNamed('丙')]);
  pendingForOldList.resolve(savedFirstPage('OLD-LIST-1', { voucherCount: 8, summaryRowCount: 8 })); await settle(); await settle();
  // 同上，照統計列的寫法比對。
  assert.doesNotMatch(f.text(), /8符合條件的傳票數量|8符合條件的分錄筆數/);
  assert.ok(!f.text().includes('OLD-LIST-1'));

  // 回應回來前已儲存情境的版本換了，同樣不採用，改用新版本重新讀取。
  f.click('[data-action="toggle-scenario"][data-index="0"]'); await settle();
  const pendingForOldVersion = f.request('queryFilterVoucherPage');
  assert.equal(pendingForOldVersion.payload.scenarioRevision, 'r1');
  f.store.setFilterResultRef({ revision: 'r2', populationScope: 'auditPeriod' }); await settle();
  pendingForOldVersion.resolve(savedFirstPage('OLD-VERSION-1', { voucherCount: 6, summaryRowCount: 6 })); await settle(); await settle();
  assert.doesNotMatch(f.text(), /6符合條件的傳票數量|6符合條件的分錄筆數/);
  assert.ok(!f.text().includes('OLD-VERSION-1'));
  assert.equal(f.request('queryFilterVoucherPage').payload.scenarioRevision, 'r2', 'the open scenario is read again with the new version');

  // 同一個情境收起再展開時又送了一次請求。先回來的新結果會留著，晚到的舊結果不會蓋掉它。
  const g = savedFixture({ saved: [savedBlankNamed('甲')], pane: 'saved' });
  g.click('[data-action="toggle-scenario"][data-index="0"]'); await settle();
  const first = g.request('queryFilterVoucherPage');
  g.click('[data-action="toggle-scenario"][data-index="0"]');
  g.click('[data-action="toggle-scenario"][data-index="0"]'); await settle();
  assert.equal(g.sent('queryFilterVoucherPage').length, 2);
  g.request('queryFilterVoucherPage').resolve(savedFirstPage('NEW-1', { voucherCount: 4, summaryRowCount: 4 })); await settle(); await settle();
  first.resolve(savedFirstPage('OLD-1', { voucherCount: 1, summaryRowCount: 1 })); await settle(); await settle();
  // 分開顯示傳票數量與分錄筆數。
  assert.match(g.$('[data-bind="scenario-preview-0"]').textContent, /4符合條件的傳票數量4符合條件的分錄筆數/);
  assert.match(g.$('[data-bind="scenario-preview-0"]').textContent, /NEW-1/);
  assert.ok(!g.text().includes('OLD-1'), 'the superseded answer does not replace the newer one');

  // 高風險條件彙總在途時換開另一個案件，之後舊的彙總讀取失敗。這時不留訊息，新案件的畫面也不寫失敗。
  const h = savedFixture({ saved: [savedBlankNamed('甲')], pane: 'saved' });
  h.click('[data-action="toggle-high-risk-summary"]'); await settle();
  const staleHighRiskSummary = h.request('queryHighRiskSummaryScenarios');
  const quiet = h.messages().length;
  h.store.setProject({ projectId: 'another-synthetic-case' });
  staleHighRiskSummary.reject(new Error('舊案件的彙總失敗')); await settle(); await settle();
  assert.equal(h.messages().length, quiet, 'a high-risk summary failure from the previous case leaves no message');
  assert.ok(!h.text().includes('舊案件的彙總失敗'));

  // 還沒有可用版本時，讀取仍分成兩段。命中數已經回來、傳票清單還在途時已儲存的情境清單被換掉，晚到的傳票清單就不顯示，
  // 也不留作快取，再展開時重新讀取。有可用版本時只有一段，同樣的情況由上面「已儲存的情境清單被換掉」那一段涵蓋。
  const k = savedFixture({ saved: [savedBlankNamed('甲')], resultRef: null, pane: 'saved' });
  k.click('[data-action="toggle-scenario"][data-index="0"]'); await settle();
  k.request('filterPreview').resolve(scenarioPreview()); await settle();
  const lateVouchers = k.request('queryFilterVoucherPage');
  k.store.setSavedScenarios([savedBlankNamed('甲')]);
  lateVouchers.resolve(voucherPage('LATE-1')); await settle(); await settle();
  assert.ok(!k.text().includes('LATE-1'), 'the late voucher list is not shown');
  k.click('[data-action="toggle-scenario"][data-index="0"]'); await settle();
  assert.equal(k.sent('filterPreview').length, 2, 'the replaced list is read again instead of reusing the late answer');
  assert.ok(!k.text().includes('LATE-1'));
});

// 傳票清單換頁或展開分錄的讀取還沒回來，畫面上那份結果就被換掉了，起因可能是換了案件、已儲存的情境清單換了、條件改了，或還沒有可用版本的情境重讀了一次。
// 晚到的回應說的是已經不在畫面上的清單，所以失敗不留訊息，成功也不顯示。仍在畫面上的清單則照常顯示失敗與「重新載入」。
test('a voucher page or entry read that comes back after its list was replaced is dropped without a message', async () => {
  const lateFailure = async (f, pending, label) => {
    const before = f.messages().length;
    pending.reject(new Error('舊清單的讀取失敗')); await settle(); await settle();
    assert.deepEqual(f.messages().slice(0, f.messages().length - before), [], label);
    assert.ok(!f.text().includes('舊清單的讀取失敗'), label);
  };
  const openSaved = async f => {
    f.click('[data-action="toggle-scenario"][data-index="0"]'); await settle();
    f.request('queryFilterVoucherPage').resolve({ ...savedFirstPage('JV-1'), nextCursor: 'after-first' }); await settle(); await settle();
    return f.$('[data-bind="scenario-preview-0"] .filter-voucher-host');
  };

  // 展開分錄的讀取在途時換開另一個案件。
  const a = savedFixture({ saved: [savedBlankNamed('甲')], pane: 'saved' });
  (await openSaved(a)).querySelector('[data-voucher-row="0"]').onclick();
  const entries = a.request('queryFilterVoucherRowsPage');
  a.store.setProject({ projectId: 'another-synthetic-case' });
  await lateFailure(a, entries, 'an entry read from the previous case');

  // 換頁的讀取在途時已儲存的情境清單被換掉。
  const b = savedFixture({ saved: [savedBlankNamed('甲')], pane: 'saved' });
  (await openSaved(b)).querySelector('[data-voucher-next]').onclick();
  const nextPage = b.request('queryFilterVoucherPage');
  assert.equal(nextPage.payload.cursor, 'after-first');
  b.store.setSavedScenarios([savedBlankNamed('甲'), savedBlankNamed('乙')]);
  await lateFailure(b, nextPage, 'a page read for the replaced saved list');

  // 編輯中的預覽換頁，讀取還在途時又加了一條條件，這份預覽就作廢了。
  const c = savedFixture();
  c.click('[data-common-card="blankDescription"]');
  c.click('[data-action="preview-scenario"]'); await settle();
  c.request('filterPreview').resolve(scenarioPreview()); await settle();
  c.request('queryFilterVoucherPage').resolve({ ...voucherPage('JV-D'), nextCursor: 'after-draft' }); await settle(); await settle();
  c.$('[data-bind="preview-pane-body"] .filter-voucher-host').querySelector('[data-voucher-next]').onclick();
  const draftPage = c.request('queryFilterVoucherPage');
  assert.equal(draftPage.payload.cursor, 'after-draft');
  c.click('[data-common-card="specificTrailingDigits"]');
  assert.equal(c.store.getState().filter.preview, null, 'adding a condition discards the preview');
  await lateFailure(c, draftPage, 'a page read for the discarded draft preview');

  // 還沒有可用版本的情境每次重畫都會重讀一次，這裡是舊的那一份展開分錄的讀取晚到。
  const d = savedFixture({ saved: [savedBlankNamed('甲')], resultRef: null, pane: 'saved' });
  d.click('[data-action="toggle-scenario"][data-index="0"]'); await settle();
  d.request('filterPreview').resolve(scenarioPreview()); await settle();
  d.request('queryFilterVoucherPage').resolve(voucherPage('JV-LIVE')); await settle(); await settle();
  d.$('[data-bind="scenario-preview-0"] .filter-voucher-host').querySelector('[data-voucher-row="0"]').onclick();
  const liveEntries = d.request('queryFilterVoucherRowsPage');
  d.store.touch(); await settle();
  assert.equal(d.sent('filterPreview').length, 2, 'the redraw reads the scenario again');
  await lateFailure(d, liveEntries, 'an entry read for the result the redraw replaced');

  // 晚到的是成功的回應時同樣不採用，不顯示那一頁，也不會為了已經不在畫面上的清單要求移動焦點。
  const g = savedFixture({ saved: [savedBlankNamed('甲')], pane: 'saved' });
  (await openSaved(g)).querySelector('[data-voucher-next]').onclick();
  const latePage = g.request('queryFilterVoucherPage');
  g.store.setSavedScenarios([savedBlankNamed('甲'), savedBlankNamed('乙')]);
  let focusRequests = 0;
  g.window.JetFocus.defer = () => { focusRequests++; };
  latePage.resolve(voucherPage('LATE-PAGE-1')); await settle(); await settle();
  assert.equal(focusRequests, 0, 'a late page asks for no focus move');
  assert.ok(!g.text().includes('LATE-PAGE-1'), 'the late page is not shown');

  // 作為對照，清單還在畫面上時，失敗照常寫在清單上並留一則訊息。
  const e = savedFixture({ saved: [savedBlankNamed('甲')], pane: 'saved' });
  const host = await openSaved(e);
  host.querySelector('[data-voucher-next]').onclick();
  const shown = e.messages().length;
  e.request('queryFilterVoucherPage').reject(new Error('合成換頁失敗')); await settle(); await settle();
  assert.equal(e.messages().length, shown + 1, 'a failure of the list on screen is still reported');
  assert.match(e.$('[data-bind="scenario-preview-0"] .filter-voucher-host').textContent, /合成換頁失敗/);
  assert.ok(e.$('[data-bind="scenario-preview-0"] [data-voucher-retry]') !== null);
});

test('while another operation runs, saved results still load and pressing save explains that work is still running', async () => {
  const f = savedFixture({ saved: [savedBlankNamed('甲')], pane: 'saved' });
  f.store.setBusy(true, '執行資料驗證');
  f.click('[data-action="toggle-high-risk-summary"]'); await settle();
  assert.equal(f.sent('queryHighRiskSummaryScenarios').length, 1, 'the high-risk summary loads while another operation runs');
  f.click('[data-action="toggle-scenario"][data-index="0"]'); await settle();
  // 有可用版本時展開只讀存好的結果。
  assert.equal(f.sent('queryFilterVoucherPage').length, 1, 'a saved scenario result loads while another operation runs');
  assert.equal(f.store.getState().busy, true);
  assert.equal(f.store.getState().busyLabel, '執行資料驗證', 'reading saved results does not take over the busy area');

  f.click('[data-action="edit-scenario"][data-index="0"]');
  
  const before = f.messages().length;
  f.click('[data-action="save-scenario"]'); await settle();
  assert.equal(f.scenarioWrites().length, 0, 'nothing is saved while another operation runs');
  const added = f.messages().slice(0, f.messages().length - before);
  assert.equal(added.length, 1, 'pressing save is answered instead of doing nothing');
  // 作業尚未結束時，訊息包含作業名稱與稍後重試的提示。
  assert.equal(added[0].text, '「執行資料驗證」還在進行，請等它完成後再試。');
  assert.equal(f.store.getState().busyLabel, '執行資料驗證');
});

// 「重新檢查並儲存情境」這個按鈕名稱逐字比對。
test('without a usable version the high-risk summary and the criteria report stay locked and say why', async () => {
  const f = savedFixture({ saved: [savedBlankNamed('甲')], resultRef: null, pane: 'saved',
    check: { status: 'needsEdit', recalculatedCount: 0, problems: [{ position: 1, name: '甲', messages: ['合成原因'] }] } });
  const resave = f.$('[data-action="resave-scenarios"]');
  assert.ok(resave !== null);
  assert.equal(resave.textContent, '重新檢查並儲存情境');
  assert.ok(f.$('[data-action="toggle-high-risk-summary"]') === null, 'the high-risk summary cannot be opened');
  // 報告區與高風險條件彙總各用一句話說明尚無可用版本，這兩句都逐字比對。
  const highRiskSummaryCard = f.$$('.rule-card').find(card => { const title = card.querySelector('.rule-card__title'); return title && title.textContent === '高風險條件彙總'; });
  assert.equal(highRiskSummaryCard.querySelector('.empty-state').textContent, '已儲存的篩選情境尚未套用目前規則，彙總暫不顯示');
  const report = f.$('[data-action="export-criteria-report"]');
  assert.equal(report.disabled, true);
  assert.equal(report.closest('.report-output').querySelector('.report-list__empty').textContent, '已儲存的篩選情境尚未套用目前規則，無法產生報告');
  // 硬按停用的報告鈕不會送出，也不留訊息。
  const before = f.messages().length;
  f.press('[data-action="export-criteria-report"]'); await settle();
  assert.equal(f.sent('exportCriteriaSelectionReport').length, 0);
  assert.equal(f.messages().length, before);

  // 展開情境仍可看前幾筆。沒有版本時改用條件內容即時讀取，請求裡沒有已存位置。
  f.click('[data-action="toggle-scenario"][data-index="0"]'); await settle();
  // 空白摘要卡用欄位空白條件。
  // 共用夾具用第 2 版編輯來源與 common 來源。
  const wire = { name: '甲', rationale: '空白摘要', groups: [{ join: 'AND', matchScope: 'row', conditions: [{ type: 'fieldValue', join: 'AND', field: 'description', operator: 'isBlank', includeBlank: false }] }],
    editorOrigins: { version: 2, nameIsAutomatic: true, rationaleIsAutomatic: true, groups: [{ cards: ['blankDescription'] }] }, source: 'common' };
  assert.deepEqual(plain(f.request('filterPreview').payload), { populationScope: 'auditPeriod', scenario: wire });
  f.request('filterPreview').resolve({ scenario: { count: 3, voucherCount: 2, summaryRowCount: 3, populationScope: 'auditPeriod',
    previewRows: [{ voucherNumber: 'JV-P', glDate: '2025-01-01', accountNumber: '1001', amount: 5 }] } }); await settle();
  assert.deepEqual(plain(f.request('queryFilterVoucherPage').payload), { scenario: wire, populationScope: 'auditPeriod', pageSize: 200 });
  // 正式後端一律回傳傳票清單。沒有版本時，照條件內容讀出的傳票清單直接列出。
  f.request('queryFilterVoucherPage').resolve(voucherPage('JV-P')); await settle(); await settle();
  const body = f.$('[data-bind="scenario-preview-0"]');
  assert.match(body.textContent, /JV-P/);
  assert.ok(body.querySelector('.filter-voucher-host table') !== null, 'the voucher list is shown');

  // 整個第五、六步都沒有範圍選擇器，也不出現下面這些使用者不需要看到的用語。
  const retired = ['以查核期間重新保存', '較早的版本', '版本參照', '測試母體區', '有界預覽', '尚無 CriteriaSelectionReport', '凍結為 CriteriaSelectionReport', '匯出時會依目前資料重新計算'];
  for (const step of ['filter', 'export']) {
    f.draw(step);
    assert.equal(f.$$('[data-population-scope]').length, 0, step + ' has no population scope selector');
    for (const word of retired) assert.ok(!f.text().includes(word), step + ' does not say ' + word);
  }
});

// 來源由草稿的卡片標記推導。已儲存情境在自己被預覽或編輯儲存時會保留來源，自擬情境則不帶來源。
// 儲存時只送正在編輯的那一個情境。
// 這裡的「舊版情境」是對應不回卡片的第 2 版情境。預覽時它照原樣送回，編輯時對應不回任何卡片，名稱與動機和一般情境一樣沒有必填標示。
// 重新儲存時送出的仍是第 2 版，而且不帶來源。重存後它就是一般情境，加過的卡片也標得回來。
test('previewing or editing one saved scenario keeps its common source, an old-version one maps back to no card, a self-authored one has none, and only that scenario is sent', async () => {
  const f = savedFixture({ saved: [authored('自擬'), savedBlankNamed('空白摘要情境'), noCardScenario('舊版情境')], pane: 'saved' });
  const prescreenBlank = [{ join: 'AND', matchScope: 'row', conditions: [{ type: 'prescreen', join: 'AND', prescreenKey: 'blankDescription' }] }];
  // 空白摘要卡使用欄位空白條件，舊情境的條件則照原文保留。
  const fieldBlank = [{ join: 'AND', matchScope: 'row', conditions: [{ type: 'fieldValue', join: 'AND', field: 'description', operator: 'isBlank', includeBlank: false }] }];
  const blankOrigins = { version: 2, nameIsAutomatic: true, rationaleIsAutomatic: true, groups: [{ cards: ['blankDescription'] }] };
  const authoredOrigins = { version: 2, nameIsAutomatic: false, rationaleIsAutomatic: false, groups: [{ cards: [null] }] };
  // 有可用版本時，展開只讀存好的結果，請求只帶位置與版本，沒有條件內容。
  // 條件內容只在還沒有可用版本時隨即時預覽送出，所以三種情境的送出形狀改在沒有可用版本的夾具核對。
  const unversioned = savedFixture({ saved: [authored('自擬'), savedBlankNamed('空白摘要情境'), noCardScenario('舊版情境')], resultRef: null, pane: 'saved' });
  for (const index of [0, 1, 2]) unversioned.click('[data-action="toggle-scenario"][data-index="' + index + '"]');
  await settle();
  // 展開預覽時，三種情境照各自的來源送出。對應不回卡片的情境照存下的第 2 版編輯來源送回，沒有來源代碼。
  assert.deepEqual(plain(unversioned.sent('filterPreview').map(request => request.payload)), [
    { populationScope: 'auditPeriod', scenario: { name: '自擬', rationale: '合成自擬動機', groups: [{ join: 'AND', matchScope: 'row',
      conditions: [{ type: 'fieldValue', join: 'AND', operator: 'contains', includeBlank: false, field: 'description', values: ['合成'] }] }] } },
    { populationScope: 'auditPeriod', scenario: { name: '空白摘要情境', rationale: '空白摘要', groups: fieldBlank, editorOrigins: blankOrigins, source: 'common' } },
    { populationScope: 'auditPeriod', scenario: { name: '舊版情境', rationale: '合成舊版動機', groups: prescreenBlank, editorOrigins: authoredOrigins } }]);
  for (const index of [0, 1, 2]) f.click('[data-action="toggle-scenario"][data-index="' + index + '"]');
  await settle();
  assert.equal(f.sent('filterPreview').length, 0);
  assert.deepEqual(plain(f.sent('queryFilterVoucherPage').map(request => request.payload)), [1, 2, 3].map(scenarioPosition =>
    ({ scenarioPosition, scenarioRevision: 'r1', populationScope: 'auditPeriod', pageSize: 200 })));

  // 編輯對應不回卡片的情境時，沒有卡片被標成已選，名稱與動機和一般情境一樣不標選填或必填。改名儲存時送第 2 版、不帶來源，而且只送這一個情境。
  f.click('[data-action="edit-scenario"][data-index="2"]');
  assert.deepEqual(f.$$('[data-common-card][aria-pressed="true"]').length, 0, 'no card is marked as chosen');
  for (const label of f.$$('[data-save-panel] .form__label')) {
    assert.doesNotMatch(label.textContent, /可選填/);
    // 名稱與動機不是必填，沒有必填星號。
    assert.ok(label.querySelector('.form__req') === null, 'an old-version scenario has no required mark like any other');
  }
  f.type('[data-bind="scenario-name"]', '舊版情境（改名）');
  f.click('[data-action="save-scenario"]'); await settle();
  assert.equal(f.scenarioWrites().length, 1);
  assert.deepEqual(plain(f.request('filterScenarioSave').payload), { populationScope: 'auditPeriod', position: 3, expectedName: '舊版情境',
    scenario: { name: '舊版情境（改名）', rationale: '合成舊版動機', groups: prescreenBlank, editorOrigins: authoredOrigins } });
  assertNoScreenKeys(f.request('filterScenarioSave').payload, 'the old-version scenario saved again');
  const renamed = { name: '舊版情境（改名）', rationale: '合成舊版動機', source: null, groups: prescreenBlank, editorOrigins: authoredOrigins };
  f.request('filterScenarioSave').resolve(saveResponse([authored('自擬'), savedBlankNamed('空白摘要情境'), renamed], 3)); await settle(); await settle();
  // 儲存完成後顯示情境數，Ui.run 在句尾接上耗時。
  // 耗時寫成幾秒，不到 0.1 秒時寫「耗時不到 0.1 秒」，本檔各完成句都照這兩種寫法比對。
  assert.match(f.messages()[0].text, /^已儲存篩選情境（3 \/ 10），耗時(?: \d+(?:\.\d)? 秒|不到 0\.1 秒)。$/);
  // 編輯自擬情境時，送出的內容沒有 source。
  f.click('[data-filter-pane-select="saved"]');
  f.click('[data-action="edit-scenario"][data-index="0"]');

  f.click('[data-action="save-scenario"]'); await settle();
  assert.deepEqual(plain(f.request('filterScenarioSave').payload), { populationScope: 'auditPeriod', position: 1, expectedName: '自擬',
    scenario: { name: '自擬', rationale: '合成自擬動機', groups: [{ join: 'AND', matchScope: 'row',
      conditions: [{ type: 'fieldValue', join: 'AND', operator: 'contains', includeBlank: false, field: 'description', values: ['合成'] }] }],
    editorOrigins: authoredOrigins } });
  assertNoScreenKeys(f.request('filterScenarioSave').payload, 'the self-authored edit');

  // 改成和另一個已儲存情境同名時不會送出，並會說明原因。「另存為新情境」不受同名限制，名稱會加上「（副本）」。
  f.request('filterScenarioSave').reject(new Error('合成儲存失敗。')); await settle(); await settle();
  f.type('[data-bind="scenario-name"]', '空白摘要情境');
  f.click('[data-action="save-scenario"]'); await settle();
  assert.equal(f.scenarioWrites().length, 2, 'a duplicate name is not sent');
  assert.match(f.notice(), /同名/);
  f.click('[data-action="save-scenario-copy"]'); await settle();
  assert.equal(f.scenarioWrites().length, 3);
  const copy = f.request('filterScenarioSave').payload;
  assert.equal(copy.position, null);
  assert.equal(Object.hasOwn(copy, 'expectedName'), false);
  assert.equal(copy.scenario.name, '空白摘要情境（副本）');
  assert.equal(Object.hasOwn(copy.scenario, 'source'), false);

  // 編輯標得回卡片的空白摘要情境，拿掉那張卡改用欄位條件後，已存的 common 來源不再沿用，儲存時沒有 source。
  const g = savedFixture({ saved: [authored('自擬'), savedBlankNamed('空白摘要情境')], pane: 'saved' });
  g.click('[data-action="edit-scenario"][data-index="1"]');
  assert.equal(g.$('[data-common-card="blankDescription"]').getAttribute('aria-pressed'), 'true', 'the card maps back from the saved origin');
  g.click('[data-common-card="blankDescription"]');
  g.click('[data-condition-source="field"]');
  g.click('[data-add-field="description"]');
  g.type('[data-value-key="values"]', '合成');

  for (const label of g.$$('[data-save-panel] .form__label')) assert.doesNotMatch(label.textContent, /可選填/);
  g.type('[data-bind="scenario-name"]', '空白摘要情境改成自擬');
  g.type('[data-bind="scenario-rationale"]', '合成改寫動機');
  g.click('[data-action="save-scenario"]'); await settle();
  assert.equal(g.scenarioWrites().length, 1);
  const rewritten = g.request('filterScenarioSave').payload;
  assert.equal(rewritten.position, 2);
  assert.equal(Object.hasOwn(rewritten.scenario, 'source'), false, 'a restored common scenario without its card is no longer sent with the common source');
  assertNoScreenKeys(rewritten, 'the rewritten scenario');

  // 對應不回卡片的情境加上一張卡存過一次時，送出的是第 2 版，那張卡帶 common 來源。之後再編輯，卡片標得回來。
  // 把卡拿掉後，它就是一般情境，送出時不帶來源。
  const h = savedFixture({ saved: [noCardScenario('舊版情境'), noCardScenario('另一個舊版情境')], pane: 'saved' });
  h.click('[data-action="edit-scenario"][data-index="0"]');
  h.click('[data-common-card="specificTrailingDigits"]');

  h.click('[data-action="save-scenario"]'); await settle();
  const withCard = h.request('filterScenarioSave').payload.scenario;
  assert.equal(withCard.source, 'common');
  assert.deepEqual(plain(withCard.editorOrigins), { version: 2, nameIsAutomatic: false, rationaleIsAutomatic: false,
    groups: [{ cards: [null, 'specificTrailingDigits'] }] }, 'no old-version origin is recorded any more');
  h.request('filterScenarioSave').resolve(saveResponse([plain(withCard), noCardScenario('另一個舊版情境')], 1)); await settle(); await settle();
  h.click('[data-filter-pane-select="saved"]');
  h.click('[data-action="edit-scenario"][data-index="0"]');
  assert.equal(h.$('[data-common-card="specificTrailingDigits"]').getAttribute('aria-pressed'), 'true', 'the added card maps back');
  // 名稱與動機沒有選填標示。
  for (const label of h.$$('[data-save-panel] .form__label')) assert.doesNotMatch(label.textContent, /可選填/);
  h.click('[data-common-card="specificTrailingDigits"]');

  for (const label of h.$$('[data-save-panel] .form__label')) assert.doesNotMatch(label.textContent, /可選填/);
  h.click('[data-action="save-scenario"]'); await settle();
  const withoutCard = h.request('filterScenarioSave').payload;
  assert.equal(h.scenarioWrites().length, 2);
  assert.deepEqual(plain(withoutCard.scenario.groups), [{ join: 'AND', matchScope: 'row', conditions: [{ type: 'prescreen', join: 'AND', prescreenKey: 'blankDescription' }] }]);
  assert.equal(Object.hasOwn(withoutCard.scenario, 'source'), false, 'without a card the scenario is an ordinary one');
  assert.deepEqual(plain(withoutCard.scenario.editorOrigins), authoredOrigins);
  assertNoScreenKeys(withoutCard, 'the scenario without its card saved again');
});

// 「非營業日之分錄」會直接加入一條條件。已儲存情境裡也可能存成只包一條條件的子條件組，這種情境照樣能讀，也認得出是這張卡。
// 使用者編輯這種情境時，卡片標成已選，條件照原樣留著。重新儲存時條件照原樣送回，編輯來源記這張卡，
// 來源代碼是 common。另一次編輯時再按一次卡片，拿掉的就是那個子條件組。
test('a scenario saved with the earlier one-condition bracket of the non-business-day card is still that card when edited and saved again', async () => {
  const bracket = [{ join: 'AND', matchScope: 'row', conditions: [{ type: 'group', join: 'AND', conditions: [
    { type: 'fieldValue', join: 'AND', field: 'glDate', operator: 'isNonBusinessDay', includeBlank: false }] }] }];
  const saved = () => ({ name: '非營業日之分錄', rationale: '非營業日之分錄', source: 'common', groups: bracket,
    editorOrigins: { version: 2, nameIsAutomatic: true, rationaleIsAutomatic: true, groups: [{ cards: ['nonBusinessDay'] }] } });
  const f = savedFixture({ saved: [saved()], pane: 'saved' });
  f.click('[data-action="edit-scenario"][data-index="0"]');
  assert.equal(f.$('[data-common-card="nonBusinessDay"]').getAttribute('aria-pressed'), 'true', 'the saved bracket maps back to the card');
  assert.deepEqual(plain(f.draft().groups[0].conditions.map(rule => rule.type)), ['group'], 'the saved bracket stays as it was');
  f.type('[data-bind="scenario-name"]', '非營業日之分錄（改名）');
  f.click('[data-action="save-scenario"]'); await settle();
  const sent = plain(f.request('filterScenarioSave').payload.scenario);
  assert.equal(sent.name, '非營業日之分錄（改名）');
  assert.deepEqual(sent.groups, bracket);
  assert.deepEqual(sent.editorOrigins.groups, [{ cards: ['nonBusinessDay'] }]);
  assert.equal(sent.source, 'common');
  assertNoScreenKeys(f.request('filterScenarioSave').payload, 'the earlier bracket saved again');

  const g = savedFixture({ saved: [saved()], pane: 'saved' });
  g.click('[data-action="edit-scenario"][data-index="0"]');
  g.click('[data-common-card="nonBusinessDay"]');
  assert.deepEqual(plain(g.draft().groups.flatMap(group => group.conditions)), [], 'pressing the card again removes the saved bracket');
  assert.equal(g.$('[data-common-card="nonBusinessDay"]').getAttribute('aria-pressed'), 'false');
});

// 移除的確認問題出現在要移除的情境那一列，說明移除的影響。移除時只送那一個情境。
test('removing a saved scenario asks in its own row, cancel returns focus, a new list or case clears the question, and only confirming sends it', async () => {
  const f = savedFixture({ saved: [savedBlankNamed('甲'), savedBlankNamed('乙'), savedBlankNamed('丙')], pane: 'saved' });
  const active = () => f.dom.document.activeElement;
  const confirmArea = () => f.$('.saved-scenario__confirm');
  f.click('[data-action="remove-scenario"][data-index="1"]');
  const area = confirmArea();
  assert.ok(area !== null, 'the question appears in place');
  assert.equal(area.closest('.saved-scenario').querySelector('.saved-scenario__name').textContent, '2. 乙', 'the question sits in the row of the scenario being removed');
  const warning = area.querySelector('.form-notice');
  assert.ok(warning.classList.contains('form-notice--warning'), 'the impact is an amber reminder');
  // 黃色提示說明如果正在編輯這個情境，條件也會清空。
  assert.equal(warning.textContent, '這個情境編輯中的條件也會清空');
  assert.match(warning.textContent, /編輯/, 'it says what happens to the conditions being edited');
  assert.equal(f.$('[data-action="remove-scenario"][data-index="1"]').hidden, true);
  assert.ok(active() === f.$('[data-action="cancel-remove-scenario"][data-index="1"]'), 'focus moves to cancel');
  assert.equal(f.scenarioWrites().length, 0, 'pressing remove alone sends nothing');

  // 按取消後問題收起，焦點回到同一列的情境標題。
  f.click('[data-action="cancel-remove-scenario"][data-index="1"]');
  assert.ok(confirmArea() === null);
  assert.ok(active() === f.$('[data-action="toggle-scenario"][data-index="1"]'), 'focus returns to the same row');

  // 已儲存的情境清單被換掉時，例如另一個動作剛存好，問題也會收起。
  f.click('[data-action="remove-scenario"][data-index="1"]');
  f.store.setSavedScenarios([savedBlankNamed('甲'), savedBlankNamed('乙'), savedBlankNamed('丙')]);
  assert.ok(confirmArea() === null, 'a replaced list clears the question');
  // 換開另一個案件時，問題也會收起。
  f.click('[data-action="remove-scenario"][data-index="1"]');
  f.store.setProject({ projectId: 'another-synthetic-case' });
  f.click('[data-filter-pane-select="saved"]');
  assert.ok(confirmArea() === null, 'another case clears the question');
  assert.equal(f.scenarioWrites().length, 0);

  // 確認後才送出，只帶那一個情境的位置與畫面上的名稱。
  f.click('[data-action="remove-scenario"][data-index="1"]');
  f.click('[data-action="confirm-remove-scenario"][data-index="1"]'); await settle();
  assert.equal(f.scenarioWrites().length, 1);
  assert.deepEqual(plain(f.request('filterScenarioRemove').payload), { populationScope: 'auditPeriod', position: 2, expectedName: '乙' });
  f.request('filterScenarioRemove').resolve({ ok: true, position: null, savedCount: 2, scenarios: [savedBlankNamed('甲'), savedBlankNamed('丙')],
    resultRef: { revision: 'r2', populationScope: 'auditPeriod' }, filterScenarioCheck: { status: 'current', recalculatedCount: 2, problems: [] },
    staleState: { validation: false, prescreen: false, filter: false } });
  await settle(); await settle();
  assert.deepEqual(f.store.getState().filter.savedScenarios.map(scenario => scenario.name), ['甲', '丙']);
  assert.deepEqual(f.messages()[0], { text: '已移除情境（剩餘 2 / 10）。', level: 'info' });
  assert.ok(active() === f.$('[data-action="toggle-scenario"][data-index="1"]'), 'focus moves to the row that took its place');
  assert.equal(f.$('[data-action="toggle-scenario"][data-index="1"]').closest('.saved-scenario').querySelector('.saved-scenario__name').textContent, '2. 丙');
});

// renameResponse 是後端改好一個情境的名稱與動機後的合成回應。命中沒有重算，所以重新計算的情境數是 0，版本識別換新。
function renameResponse(scenarios, position) {
  return saveResponse(scenarios, position, { filterScenarioCheck: { status: 'current', recalculatedCount: 0, problems: [] } });
}

// 改名稱與動機在那一列就地完成，只送出那一個情境，也不重算命中。其他已展開的情境維持展開，內容原樣留著，不會重新讀取。
test('renaming a saved scenario happens in its own row, sends only its name and rationale, and keeps opened rows open', async () => {
  const saved = [savedBlankNamed('甲'), savedBlankNamed('乙')];
  const f = savedFixture({ saved, pane: 'saved' });
  const active = () => f.dom.document.activeElement;
  const form = () => f.$('.saved-scenario__rename');
  f.click('[data-action="toggle-scenario"][data-index="0"]'); await settle();
  f.request('queryFilterVoucherPage').resolve({ ...savedFirstPage('JV-1'), nextCursor: 'after-first' }); await settle(); await settle();
  const pagesBefore = f.sent('queryFilterVoucherPage').length;

  f.click('[data-action="rename-scenario"][data-index="1"]');
  assert.ok(form() !== null, 'the name and rationale fields appear in place');
  assert.equal(form().closest('.saved-scenario').querySelector('.saved-scenario__name').textContent, '2. 乙', 'the fields sit in the row being renamed');
  assert.equal(f.$('[data-bind="rename-name-1"]').value, '乙', 'the current name is filled in');
  assert.equal(f.$('[data-bind="rename-rationale-1"]').value, saved[1].rationale, 'the current rationale is filled in');
  assert.ok(active() === f.$('[data-bind="rename-name-1"]'), 'focus moves to the name field');
  assert.equal(f.$('[data-action="rename-scenario"][data-index="1"]').hidden, true, 'the menu item hides while its fields are open');
  assert.equal(f.store.getState().filter.draft.groups.length, 0, 'the work area keeps its own draft');
  assert.equal(f.scenarioWrites().length, 0, 'opening the fields sends nothing');

  // 重畫後，打到一半的內容還在。
  f.type('[data-bind="rename-name-1"]', '乙改名');
  f.type('[data-bind="rename-rationale-1"]', '合成改過的動機');
  f.store.touch();
  assert.equal(f.$('[data-bind="rename-name-1"]').value, '乙改名');
  assert.equal(f.$('[data-bind="rename-rationale-1"]').value, '合成改過的動機');

  f.click('[data-action="confirm-rename-scenario"][data-index="1"]'); await settle();
  assert.deepEqual(f.scenarioWrites().map(request => request.action), ['filterScenarioRename'], 'only the rename is sent');
  assert.deepEqual(plain(f.request('filterScenarioRename').payload),
    { populationScope: 'auditPeriod', position: 2, expectedName: '乙', name: '乙改名', rationale: '合成改過的動機' });
  assertNoScreenKeys(f.request('filterScenarioRename').payload, 'rename');
  const renamed = [saved[0], { ...savedBlankNamed('乙改名'), rationale: '合成改過的動機' }];
  f.request('filterScenarioRename').resolve(renameResponse(renamed, 2)); await settle(); await settle();

  assert.ok(form() === null, 'the fields close after saving');
  assert.deepEqual(f.store.getState().filter.savedScenarios.map(scenario => scenario.name), ['甲', '乙改名']);
  assert.equal(f.$('[data-action="toggle-scenario"][data-index="1"]').closest('.saved-scenario').querySelector('.saved-scenario__name').textContent, '2. 乙改名');
  assert.equal(f.store.getState().filterResultRef.revision, 'r2', 'the new version is kept');
  assert.match(f.messages()[0].text, /^已儲存情境名稱與篩選動機，耗時(?: \d+(?:\.\d)? 秒|不到 0\.1 秒)。$/);
  assert.equal(f.messages()[0].level, 'info');
  assert.ok(active() === f.$('[data-action="toggle-scenario"][data-index="1"]'), 'focus returns to the renamed row');
  // 第一列沒有改名，維持展開，已經讀到的傳票原樣留著，不重新讀取、預覽或計算。
  assert.equal(f.$('[data-action="toggle-scenario"][data-index="0"]').getAttribute('aria-expanded'), 'true', 'an opened row stays open');
  assert.equal(f.sent('queryFilterVoucherPage').length, pagesBefore, 'a row that was not renamed is not read again');
  assert.equal(f.sent('filterPreview').length, 0, 'nothing is recalculated');
  const host = () => f.$('[data-bind="scenario-preview-0"] .filter-voucher-host');
  assert.ok(host().textContent.includes('JV-1'), 'the vouchers already read stay on screen');
  // 這一列之後換頁照樣可以用：請求帶它自己讀到的版本與游標，回應會畫出來。
  host().querySelector('[data-voucher-next]').onclick();
  const next = f.request('queryFilterVoucherPage');
  assert.equal(next.payload.cursor, 'after-first');
  assert.equal(next.payload.scenarioPosition, 1);
  assert.equal(next.payload.scenarioRevision, 'r1', 'its own version did not change');
  next.resolve(voucherPage('JV-2')); await settle(); await settle();
  assert.ok(host().textContent.includes('JV-2'), 'the next page of an untouched row is still accepted');
});

// 改名的那一列自己展開著時，它的版本換了，所以只有這一列依新版本讀回存好的結果。
test('renaming an opened row reads only that row again with its new version', async () => {
  const saved = [savedBlankNamed('甲'), savedBlankNamed('乙')];
  const f = savedFixture({ saved, pane: 'saved' });
  f.click('[data-action="toggle-scenario"][data-index="0"]'); await settle();
  f.request('queryFilterVoucherPage').resolve(savedFirstPage('JV-1')); await settle(); await settle();
  f.click('[data-action="toggle-scenario"][data-index="1"]'); await settle();
  f.request('queryFilterVoucherPage').resolve(savedFirstPage('JV-9')); await settle(); await settle();
  const pagesBefore = f.sent('queryFilterVoucherPage').length;

  f.click('[data-action="rename-scenario"][data-index="1"]');
  f.type('[data-bind="rename-name-1"]', '乙改名');
  f.click('[data-action="confirm-rename-scenario"][data-index="1"]'); await settle();
  f.request('filterScenarioRename').resolve(renameResponse([saved[0], savedBlankNamed('乙改名')], 2)); await settle(); await settle();

  assert.equal(f.sent('queryFilterVoucherPage').length, pagesBefore + 1, 'only the renamed row is read again');
  assert.deepEqual(plain(f.request('queryFilterVoucherPage').payload),
    { scenarioPosition: 2, scenarioRevision: 'r2', populationScope: 'auditPeriod', pageSize: f.window.JetUi.TABLE_PAGE_SIZE });
  assert.ok(f.$('[data-bind="scenario-preview-0"] .filter-voucher-host').textContent.includes('JV-1'), 'the other row keeps what it had');
  assert.equal(f.sent('filterPreview').length, 0, 'nothing is recalculated');
});

// 名稱與動機都沒有改就按儲存時，直接收起欄位，不送出請求，也不寫「已儲存」。
test('saving the rename fields without changing anything closes them and sends nothing', async () => {
  const saved = [savedBlankNamed('甲'), savedBlankNamed('乙')];
  const f = savedFixture({ saved, pane: 'saved' });
  const before = f.messages().length;
  f.click('[data-action="rename-scenario"][data-index="1"]');
  f.click('[data-action="confirm-rename-scenario"][data-index="1"]'); await settle();
  assert.ok(f.$('.saved-scenario__rename') === null, 'the fields close');
  assert.equal(f.scenarioWrites().length, 0, 'nothing is sent');
  assert.equal(f.messages().length, before, 'no saved message');
  assert.ok(f.store.getState().filter.savedScenarios === saved, 'the list is the same one');
  // 只在前後多打了空白也算沒有改。
  f.click('[data-action="rename-scenario"][data-index="1"]');
  f.type('[data-bind="rename-name-1"]', '  乙  ');
  f.click('[data-action="confirm-rename-scenario"][data-index="1"]'); await settle();
  assert.equal(f.scenarioWrites().length, 0, 'surrounding spaces are not a change');
});

// 第六步取消勾選的情境，在第五步只改另一個情境的名稱之後仍然不勾選。改名只換版本識別，情境還是原來那幾個。
test('renaming a scenario keeps the scenarios ticked for the working paper in step six', async () => {
  const saved = [savedBlankNamed('甲'), savedBlankNamed('乙'), savedBlankNamed('丙')];
  const f = savedFixture({ saved, pane: 'saved' });
  const ticked = () => f.$$('[data-scenario-position]').map(node => [node.getAttribute('data-scenario-position'), node.checked]);
  f.store.setStepIndex(5); f.draw('export');
  assert.deepEqual(ticked(), [['1', true], ['2', true], ['3', true]]);
  f.change('[data-scenario-position="3"]', false); f.store.touch();
  assert.deepEqual(ticked(), [['1', true], ['2', true], ['3', false]]);

  f.store.setStepIndex(4); f.draw('filter');
  f.click('[data-action="rename-scenario"][data-index="0"]');
  f.type('[data-bind="rename-name-0"]', '甲改名');
  f.click('[data-action="confirm-rename-scenario"][data-index="0"]'); await settle();
  f.request('filterScenarioRename').resolve(renameResponse([savedBlankNamed('甲改名'), saved[1], saved[2]], 1)); await settle(); await settle();

  f.store.setStepIndex(5); f.draw('export');
  assert.deepEqual(ticked(), [['1', true], ['2', true], ['3', false]], 'the unticked scenario stays unticked after a rename');
  // 儲存或移除情境會換掉情境內容，勾選照舊回到全部。
  f.store.setSavedScenarios([savedBlankNamed('甲改名'), saved[1], saved[2]]);
  f.store.setFilterResultRef({ revision: 'r3', populationScope: 'auditPeriod' });
  assert.deepEqual(ticked(), [['1', true], ['2', true], ['3', true]], 'a new set of scenarios starts with all ticked');
});

// 第五步儲存、改名或移除情境後，回應帶回的報告清單已經標好先前的版本，第六步的版本紀錄馬上寫出來，不必再匯出或重開案件。
test('a working paper exported before is marked as an earlier version in step six right after a scenario is saved, renamed or removed in step five', async () => {
  for (const operation of ['save', 'rename', 'remove']) {
    const saved = [savedBlankNamed('甲'), savedBlankNamed('乙')];
    const paper = { reportId: 'paper-r1', kind: 'workingPaper', fileName: 'paper-r1.xlsx', fileState: 'asPublished', stale: false,
      generatedUtc: '2026-01-01T00:00:00Z', sourceRef: { validationResultId: 'v1', scenarioRevision: 'r1', scenarioPositions: [1, 2] } };
    const f = savedFixture({ saved, pane: 'saved', reports: [paper] });
    const history = () => { f.store.setStepIndex(5); return f.draw('export').textContent; };
    assert.ok(history().includes('paper-r1.xlsx'), operation + ': the version history lists the working paper');
    assert.equal(history().includes('先前資料或條件的版本'), false, operation + ': it is the current version before the change');

    f.store.setStepIndex(4); f.draw('filter');
    const reports = [{ ...paper, stale: true }];
    if (operation === 'save') {
      f.click('[data-filter-pane-select="filter"]');
      f.click('[data-common-card="blankDescription"]');
      f.click('[data-action="save-scenario"]'); await settle();
      f.request('filterScenarioSave').resolve(saveResponse([...saved, savedBlankNamed('新情境')], 3, { reports })); await settle(); await settle();
    } else if (operation === 'rename') {
      f.click('[data-action="rename-scenario"][data-index="0"]');
      f.type('[data-bind="rename-name-0"]', '甲改名');
      f.click('[data-action="confirm-rename-scenario"][data-index="0"]'); await settle();
      f.request('filterScenarioRename').resolve({ ...renameResponse([savedBlankNamed('甲改名'), saved[1]], 1), reports }); await settle(); await settle();
    } else {
      f.click('[data-action="remove-scenario"][data-index="1"]');
      f.click('[data-action="confirm-remove-scenario"][data-index="1"]'); await settle();
      f.request('filterScenarioRemove').resolve({ ok: true, position: null, savedCount: 1, scenarios: [saved[0]],
        resultRef: { revision: 'r2', populationScope: 'auditPeriod' }, filterScenarioCheck: { status: 'current', recalculatedCount: 1, problems: [] },
        staleState: { validation: false, prescreen: false, filter: false }, reports });
      await settle(); await settle();
    }

    assert.ok(history().includes('先前資料或條件的版本'), operation + ': step six marks the earlier working paper right away');
    assert.equal(f.requests.some(request => /^export|^projectLoad$/.test(request.action)), false, operation + ': nothing was exported or reopened');
  }
});

test('saving a scenario with unreadable result state asks to reopen the case and keeps exports locked until a version is available', async () => {
  const f = savedFixture();
  const ui = f.window.JetUi;
  const saved = [savedBlankNamed('空白摘要')];
  const warning = '變更已儲存，但畫面上的結果狀態與報告清單沒有更新，重新開啟案件就會更新。';
  f.click('[data-common-card="blankDescription"]');
  f.click('[data-action="save-scenario"]'); await settle();
  f.request('filterScenarioSave').resolve(saveResponse(saved, 1, {
    resultRef: null, staleState: null, reports: null, reportWarning: warning
  }));
  await settle(); await settle();
  assert.equal(f.state.filter.savedScenarios[0].name, '空白摘要');
  assert.equal(f.state.filterResultRef, null);
  assert.ok(f.messages().some(message => message.level === 'warn' && message.text === warning));
  assert.equal(ui.stepGate(f.state, 5).ok, false);
  assert.match(ui.stepGate(f.state, 5).missing.join(''), /重新開啟案件/);
  assert.match(ui.stepCompletionMissing(f.state, 4).join(''), /重新開啟案件/);
  f.click('[data-filter-pane-select="saved"]');
  assert.match(f.$('.saved-scenario-check').textContent, /篩選情境已儲存，請重新開啟案件以讀取結果/);
  assert.doesNotMatch(f.text(), /套用目前規則|重新檢查並儲存情境/);
  assert.equal(f.$('[data-action="resave-scenarios"]'), null);
  assert.equal(f.$('[data-action="toggle-high-risk-summary"]'), null);
  assert.match(f.text(), /彙總暫不顯示/);
  assert.equal(f.$('[data-action="export-criteria-report"]').disabled, true);
  assert.match(f.$('.report-list__empty').textContent, /無法產生報告/);
  f.press('[data-action="export-criteria-report"]');

  // 同一種讀取失敗，已有底稿時仍能查看版本紀錄。
  f.store.setReports([{ reportId: 'old', kind: 'workingPaper', fileName: 'old.xlsx', fileState: 'asPublished',
    stale: true, generatedUtc: '2026-01-01T00:00:00Z' }]);
  assert.equal(ui.stepGate(f.state, 5).ok, true);
  f.draw('export');
  assert.match(f.text(), /old\.xlsx/);
  assert.match(f.text(), /篩選情境已儲存，請重新開啟案件以讀取結果/);
  assert.doesNotMatch(f.text(), /套用目前規則|重新檢查並儲存情境/);
  assert.equal(f.$('[data-action="export-working-paper"]').disabled, true);
  f.press('[data-action="export-working-paper"]'); await settle();
  assert.deepEqual(f.requests.map(request => request.action), ['filterScenarioSave']);

  await openCase(f, { filterScenarios: saved, filterResultRef: REF,
    filterScenarioCheck: { status: 'current', recalculatedCount: 0, problems: [] } });
  f.draw('filter');
  assert.doesNotMatch(f.text(), /重新開啟案件/);
  f.click('[data-filter-pane-select="saved"]');
  assert.equal(f.$('[data-action="export-criteria-report"]').disabled, false);
  assert.ok(f.$('[data-action="toggle-high-risk-summary"]'));
  f.draw('export');
  assert.equal(f.$('[data-action="export-working-paper"]').disabled, false);
});

test('renaming a scenario with only the report catalog unavailable keeps the new version usable', async () => {
  const f = savedFixture({ saved: [savedBlankNamed('甲')], pane: 'saved' });
  const warning = '變更已儲存，但報告清單沒有更新，重新開啟案件就會更新。';
  f.click('[data-action="rename-scenario"][data-index="0"]');
  f.type('[data-bind="rename-name-0"]', '乙');
  f.click('[data-action="confirm-rename-scenario"][data-index="0"]'); await settle();
  f.request('filterScenarioRename').resolve({ ...renameResponse([savedBlankNamed('乙')], 1), reports: null, reportWarning: warning });
  await settle(); await settle();
  assert.ok(f.messages().some(message => message.level === 'warn' && message.text === warning));
  assert.doesNotMatch(f.text(), /重新開啟案件|重新檢查並儲存情境/);
  assert.equal(f.$('[data-action="export-criteria-report"]').disabled, false);
  assert.equal(f.window.JetUi.stepGate(f.state, 5).ok, true);
  f.draw('export');
  assert.equal(f.$('[data-action="export-working-paper"]').disabled, false);
  f.change('[data-bind="include-prescreen-report"]', false);
  f.click('[data-action="export-working-paper"]'); await settle();
  assert.equal(f.request('exportWorkingPaperStream').payload.scenarioRevision, 'r2');
});

// 取消、Esc 與換掉的清單都會收起欄位。同一時間只開一個就地的問題，失敗時欄位留著並寫出原因。
test('the rename fields close on cancel, Esc or a new list, swap with the removal question, and stay open with the reason when saving fails', async () => {
  const f = savedFixture({ saved: [savedBlankNamed('甲'), savedBlankNamed('乙')], pane: 'saved' });
  const active = () => f.dom.document.activeElement;
  const form = () => f.$('.saved-scenario__rename');
  f.click('[data-action="rename-scenario"][data-index="0"]');
  f.click('[data-action="cancel-rename-scenario"][data-index="0"]');
  assert.ok(form() === null);
  assert.ok(active() === f.$('[data-action="toggle-scenario"][data-index="0"]'), 'cancel returns focus to the row');

  f.click('[data-action="rename-scenario"][data-index="0"]');
  f.$('[data-bind="rename-name-0"]').dispatch('keydown', { key: 'Escape' });
  assert.ok(form() === null, 'Esc closes the fields');
  assert.ok(active() === f.$('[data-action="toggle-scenario"][data-index="0"]'));

  // 開移除的問題會收起改名欄位，反過來也一樣。
  f.click('[data-action="rename-scenario"][data-index="0"]');
  f.click('[data-action="remove-scenario"][data-index="1"]');
  assert.ok(form() === null, 'asking to remove closes the rename fields');
  assert.ok(f.$('.saved-scenario__confirm') !== null);
  f.click('[data-action="rename-scenario"][data-index="0"]');
  assert.ok(f.$('.saved-scenario__confirm') === null, 'renaming closes the removal question');

  f.store.setSavedScenarios([savedBlankNamed('甲'), savedBlankNamed('乙')]);
  assert.ok(form() === null, 'a replaced list closes the fields');
  assert.equal(f.scenarioWrites().length, 0);

  // 名稱重複時，欄位留著，原因寫在欄位下方，焦點回到名稱。
  f.click('[data-action="rename-scenario"][data-index="0"]');
  f.type('[data-bind="rename-name-0"]', '乙');
  f.click('[data-action="confirm-rename-scenario"][data-index="0"]'); await settle();
  const duplicate = new Error('情境名稱重複：「乙」。'); duplicate.code = 'invalid_scenario';
  f.request('filterScenarioRename').reject(duplicate); await settle(); await settle();
  assert.ok(form() !== null, 'the fields stay open');
  assert.equal(f.$('[data-bind="rename-name-0"]').value, '乙', 'the typed name stays');
  assert.equal(f.$('[data-bind="rename-notice-0"]').textContent, '儲存失敗：情境名稱重複：「乙」。');
  assert.ok(active() === f.$('[data-bind="rename-name-0"]'), 'focus returns to the name field');
  assert.equal(f.messages().filter(message => message.level === 'error').length, 1, 'the message panel records the failure once');
  assert.deepEqual(f.store.getState().filter.savedScenarios.map(scenario => scenario.name), ['甲', '乙'], 'the list is unchanged');
});

// 正在編輯的就是改名的情境時，草稿裡沒有改過的名稱與動機跟著換新，之後按「儲存變更」不會把舊名稱寫回去。草稿裡已經改過的就保留。
test('renaming the scenario being edited carries the new name and rationale into the draft unless the draft already changed them', async () => {
  const saved = [noCardScenario('甲'), noCardScenario('乙')];
  const f = savedFixture({ saved, pane: 'saved' });
  f.click('[data-action="edit-scenario"][data-index="1"]');
  f.click('[data-filter-pane-select="saved"]');
  f.click('[data-action="rename-scenario"][data-index="1"]');
  f.type('[data-bind="rename-name-1"]', '乙改名');
  f.type('[data-bind="rename-rationale-1"]', '合成改過的動機');
  f.click('[data-action="confirm-rename-scenario"][data-index="1"]'); await settle();
  const first = { ...noCardScenario('乙改名'), rationale: '合成改過的動機' };
  f.request('filterScenarioRename').resolve(renameResponse([saved[0], first], 2)); await settle(); await settle();
  assert.equal(f.draft().name, '乙改名');
  assert.equal(f.draft().rationale, '合成改過的動機');
  assert.equal(f.draft().__editingIndex, 1);
  assert.ok(f.draft().__editingSavedRef === f.store.getState().filter.savedScenarios, 'the draft stays linked to the new list');
  assert.equal(f.window.JetUi.FilterStep.hasUnsavedScenarioChanges(), false, 'the draft does not count as changed');
  f.click('[data-filter-pane-select="filter"]');
  assert.equal(f.$('[data-bind="editing-scenario-name"]').textContent, '編輯情境：乙改名');

  // 草稿裡已經改過名稱時，名稱保留草稿的，沒改過的動機跟著換新。
  f.type('[data-bind="scenario-name"]', '草稿裡的新名稱');
  f.click('[data-filter-pane-select="saved"]');
  f.click('[data-action="rename-scenario"][data-index="1"]');
  f.type('[data-bind="rename-rationale-1"]', '再改一次的動機');
  f.click('[data-action="confirm-rename-scenario"][data-index="1"]'); await settle();
  assert.deepEqual(plain(f.request('filterScenarioRename').payload),
    { populationScope: 'auditPeriod', position: 2, expectedName: '乙改名', name: '乙改名', rationale: '再改一次的動機' });
  const second = { ...noCardScenario('乙改名'), rationale: '再改一次的動機' };
  f.request('filterScenarioRename').resolve(renameResponse([saved[0], second], 2)); await settle(); await settle();
  assert.equal(f.draft().name, '草稿裡的新名稱', 'a name changed in the draft is kept');
  assert.equal(f.draft().rationale, '再改一次的動機', 'an untouched rationale follows the rename');
  assert.equal(f.window.JetUi.FilterStep.hasUnsavedScenarioChanges(), true, 'the changed name still counts as unsaved');
  // 草稿改回存好的名稱後，就不算有尚未儲存的修改。
  f.click('[data-filter-pane-select="filter"]');
  f.type('[data-bind="scenario-name"]', '乙改名');
  assert.equal(f.window.JetUi.FilterStep.hasUnsavedScenarioChanges(), false, 'typing the saved name back counts as unchanged');
});

// 正在編輯的情境名稱是自動產生的，條件改過之後草稿裡的自動名稱已經和存好的不同。這時就地改的名稱仍要帶進草稿，
// 之後按「儲存變更」送出的是剛改的名稱，不是自動名稱。
test('a rename is kept when the scenario being edited has an automatic name and its conditions changed', async () => {
  const saved = [savedBlankNamed('甲'), F.savedBlankDescription()];
  const f = savedFixture({ saved, pane: 'saved' });
  f.click('[data-action="edit-scenario"][data-index="1"]');
  f.click('[data-common-card="specificTrailingDigits"]');
  const automatic = f.draft().name;
  assert.notEqual(automatic, '空白摘要', 'the automatic name followed the new condition');
  f.click('[data-filter-pane-select="saved"]');
  f.click('[data-action="rename-scenario"][data-index="1"]');
  f.type('[data-bind="rename-name-1"]', '手打的名稱');
  f.type('[data-bind="rename-rationale-1"]', '手打的動機');
  f.click('[data-action="confirm-rename-scenario"][data-index="1"]'); await settle();
  const renamed = { ...F.savedBlankDescription('手打的名稱'), rationale: '手打的動機',
    editorOrigins: { version: 2, nameIsAutomatic: false, rationaleIsAutomatic: false, groups: [{ cards: ['blankDescription'] }] } };
  f.request('filterScenarioRename').resolve(renameResponse([saved[0], renamed], 2)); await settle(); await settle();
  assert.equal(f.draft().name, '手打的名稱', 'the draft takes the renamed name');
  assert.equal(f.draft().rationale, '手打的動機', 'the draft takes the renamed rationale');
  assert.equal(f.window.JetUi.FilterStep.hasUnsavedScenarioChanges(), true, 'the changed conditions still count as unsaved');
  // 再改條件，名稱與動機也不會被自動文字蓋回去。
  f.click('[data-filter-pane-select="filter"]');
  f.click('[data-common-card="blankDescription"]');
  assert.equal(f.draft().name, '手打的名稱');
  assert.equal(f.draft().rationale, '手打的動機');
});

// 重新檢查會更新能更新的情境，列出仍需修改的情境，不會整批失敗。
test('rechecking updates what it can, lists what still needs editing and never fails as a whole', async () => {
  const problems = [{ position: 1, name: '甲', messages: ['合成原因一'] }, { position: 2, name: '乙', messages: ['合成原因二'] }];
  const saved = [savedBlankNamed('甲'), savedBlankNamed('乙'), savedBlankNamed('丙')];
  const f = savedFixture({ saved, resultRef: null, check: { status: 'needsEdit', recalculatedCount: 0, problems } });
  const list = () => f.$('.filter-scenario-problems');
  assert.equal(list().querySelectorAll('li').length, 2);
  // 連線失敗時，訊息說明是這個按鈕的動作失敗，清單不變。
  f.click('[data-action="resave-scenarios"]'); await settle();
  assert.deepEqual(plain(f.request('filterScenarioRecheck').payload), { populationScope: 'auditPeriod' }, 'no scenario list is sent');
  f.request('filterScenarioRecheck').reject(new Error('合成連線失敗')); await settle(); await settle();
  assert.equal(f.messages()[0].level, 'error');
  assert.match(f.messages()[0].text, /重新檢查並儲存情境/);
  assert.match(f.messages()[0].text, /失敗/);
  assert.equal(list().querySelectorAll('li').length, 2);

  // 只有一個仍需修改時，其他情境會更新，清單只剩那一個，訊息的等級是一般說明。
  f.click('[data-action="resave-scenarios"]'); await settle();
  assert.equal(f.sent('filterScenarioRecheck').length, 2);
  f.request('filterScenarioRecheck').resolve({ ok: true, position: null, savedCount: 3, scenarios: saved, resultRef: null,
    filterScenarioCheck: { status: 'needsEdit', recalculatedCount: 2, problems: [problems[1]] }, staleState: { validation: false, prescreen: false, filter: true } });
  await settle(); await settle();
  // 重新檢查後顯示已更新與仍需修改的數量，Ui.run 在句尾接上耗時。
  // 等級是一般。
  assert.equal(f.messages()[0].level, 'info');
  assert.match(f.messages()[0].text, /^已重新檢查情境：2 個已更新，1 個仍需修改，耗時(?: \d+(?:\.\d)? 秒|不到 0\.1 秒)。$/);
  assert.deepEqual(list().querySelectorAll('li').map(item => item.textContent), ['情境 2「乙」：合成原因二']);
  assert.ok(f.$('[data-action="resave-scenarios"]') !== null, 'the button stays while a scenario still needs editing');
  assert.equal(f.sent('filterCommit').length, 0);

  // 全部可以套用時，清單與按鈕都收起，結果解除鎖定。
  f.click('[data-action="resave-scenarios"]'); await settle();
  f.request('filterScenarioRecheck').resolve({ ok: true, position: null, savedCount: 3, scenarios: saved, resultRef: { revision: 'r3', populationScope: 'auditPeriod' },
    filterScenarioCheck: { status: 'current', recalculatedCount: 3, problems: [] }, staleState: { validation: false, prescreen: false, filter: false } });
  await settle(); await settle();
  assert.match(f.messages()[0].text, /^已重新檢查 3 個情境，全部已更新，耗時(?: \d+(?:\.\d)? 秒|不到 0\.1 秒)。$/);
  assert.ok(list() === null);
  assert.ok(f.$('[data-action="resave-scenarios"]') === null);
  assert.equal(f.window.JetUi.stepGate(f.store.getState(), 5).ok, true);
});

// 前面步驟的資料改過之後，已儲存的情境全部清掉，下面也沒有報告。這時按鈕寫「產生」，不寫「重新產生」。
test('after the saved scenarios are cleared the criteria report button no longer says 重新產生', () => {
  const report = { reportId: 'criteria-r0', kind: 'criteriaSelectionReport', fileName: 'criteria-r0.xlsx', fileState: 'asPublished', stale: true,
    generatedUtc: '2026-01-01T00:00:00Z', sourceRef: { validationResultId: 'v1', scenarioRevision: 'r0', scenarioPositions: [1] } };
  const f = savedFixture({ saved: [savedBlankNamed('甲')], pane: 'saved', reports: [report] });
  const label = () => f.$('[data-action="export-criteria-report"]').textContent;
  assert.equal(label(), '重新產生條件篩選報告');
  f.store.setSavedScenarios([]); f.store.setFilterResultRef(null); f.store.setStaleState({ filter: true }); f.store.touch();
  assert.equal(label(), '產生條件篩選報告');
  assert.equal(f.$('[data-action="export-criteria-report"]').disabled, true);
});

const criteriaReport = (revision, stale = false) => ({ reportId: 'criteria-' + revision, kind: 'criteriaSelectionReport', fileName: 'criteria-' + revision + '.xlsx',
  fileState: 'asPublished', stale, generatedUtc: '2026-01-01T00:00:00Z', sourceRef: { validationResultId: 'v1', scenarioRevision: revision, scenarioPositions: [1] } });

// 產生條件篩選報告時送出的資料綁定目前的驗證結果與情境版本。
// 產生報告的按鈕名稱只比對意思：有歷史報告或上游已變更時，表示是重新產生。
test('the criteria report is bound to the current validation and scenario version, and says regenerate when one exists or upstream changed', async () => {
  const f = savedFixture({ saved: [savedBlankNamed('甲')], pane: 'saved' });
  const button = () => f.$('[data-action="export-criteria-report"]');
  assert.doesNotMatch(button().textContent, /重新/, 'the first report is not called a regeneration');
  f.click('[data-action="export-criteria-report"]'); await settle();
  assert.deepEqual(plain(f.request('exportCriteriaSelectionReport').payload), { validationResultId: 'v1', revision: 'r1' });
  f.request('exportCriteriaSelectionReport').resolve({ publishedReport: criteriaReport('r1') }); await settle(); await settle();
  assert.match(f.messages()[0].text, /^已在案件資料夾產生條件篩選報告，耗時(?: \d+(?:\.\d)? 秒|不到 0\.1 秒)。$/);
  assert.match(button().textContent, /重新/, 'after a report exists the button regenerates it');

  for (const [label, options] of [['an older report in history', { reports: [criteriaReport('r0')] }],
    ['upstream data changed', { stale: { validation: false, prescreen: false, filter: true } }]]) {
    const g = savedFixture({ saved: [savedBlankNamed('甲')], pane: 'saved', ...options });
    assert.match(g.$('[data-action="export-criteria-report"]').textContent, /重新/, label);
  }
});

// 失效範圍與過期旗標只照後端的回應。
// 試算表修改時後端清掉全部情境，由 frontend-workflow.test.cjs 的「a trial-balance change clears the saved filter scenarios and draft」核對。
test('when the backend invalidates only filter hits, expanded scenarios stay open, read their hits again and the high-risk summary asks again', async () => {
  const f = savedFixture({ saved: [savedBlankNamed('甲'), savedBlankNamed('乙')], pane: 'saved' });
  f.click('[data-action="toggle-scenario"][data-index="0"]'); await settle();
  // 有可用版本時展開只讀一次傳票頁。
  f.request('queryFilterVoucherPage').resolve(savedFirstPage('OLD-1')); await settle(); await settle();
  f.click('[data-action="toggle-high-risk-summary"]'); await settle();
  f.request('queryHighRiskSummaryScenarios').resolve(HIGH_RISK_SUMMARY); await settle(); await settle();
  assert.match(f.$('[data-bind="scenario-preview-0"]').textContent, /OLD-1/);
  const validate = f.store.getState().results.validate;

  f.store.applyMutationEffects({ invalidatedResults: { filter: true }, staleState: { validation: false, prescreen: false, filter: true },
    reports: [criteriaReport('r1', true)] });
  await settle();
  const toggle = f.$('[data-action="toggle-scenario"][data-index="0"]');
  assert.equal(f.$('[data-bind="scenario-body-0"]').hidden, false, 'the expanded scenario stays open');
  // 同功能的元件只留一套，展開按鈕的字固定，是否開著由 aria-expanded 與箭頭表示。
  // 情境的整列標題就是開關，字是情境名稱。
  assert.equal(toggle.textContent, '1. 甲');
  assert.equal(toggle.getAttribute('aria-expanded'), 'true');
  assert.equal(f.sent('queryFilterVoucherPage').length, 2, 'its hits are read again');
  assert.equal(f.sent('filterPreview').length, 0);
  assert.doesNotMatch(f.$('[data-bind="scenario-preview-0"]').textContent, /OLD-1/, 'the outdated rows are gone');
  assert.equal(f.$('[data-bind="high-risk-summary-body"]').hidden, false, 'the high-risk summary stays open');
  assert.equal(f.sent('queryHighRiskSummaryScenarios').length, 2, 'the high-risk summary is asked again');
  // 過期旗標與報告清單照後端的回應更新，沒有被宣告失效的驗證結果則保留。
  assert.deepEqual(plain(f.store.getState().staleState), { validation: false, prescreen: false, filter: true });
  assert.deepEqual(plain(f.store.getState().reports), [criteriaReport('r1', true)]);
  assert.ok(f.store.getState().results.validate === validate, 'validation results that were not invalidated stay');
  // 後端沒有回傳報告清單時，清單不變。
  f.store.applyMutationEffects({ invalidatedResults: { filter: true }, staleState: { validation: false, prescreen: false, filter: true }, reports: null });
  assert.deepEqual(plain(f.store.getState().reports), [criteriaReport('r1', true)]);
});

// 命中明細的欄位取自後端的欄位資訊，抽樣明細的部分在 frontend-journey-step4.test.cjs。
// 攸關資料元素欄的值只從 customValues 取，同名的頂層鍵 999 是干擾值。
const RDE_COLUMN = { key: 'rde.amount1', label: '合成金額欄', valueType: 'amount', isCustom: true };
test('hit details show the backend RDE amount column with values from customValues', async () => {
  // 照使用者實際的操作，先展開已儲存情境，再點傳票那一列展開分錄。
  // 傳票與分錄在同一張表，傳票是分組列，點整列就在下方列出分錄，分錄共用傳票表的欄位。
  // 表頭取自傳票頁，傳票頁與分錄頁的欄位資訊來自後端同一份欄位設定。
  // 有可用版本時展開只讀一次傳票頁。
  const columns = [{ key: 'voucherNumber', label: '傳票號碼', valueType: 'text', isCustom: false }, RDE_COLUMN];
  const f = savedFixture({ saved: [savedBlankNamed('甲')], pane: 'saved' });
  f.click('[data-action="toggle-scenario"][data-index="0"]'); await settle();
  f.request('queryFilterVoucherPage').resolve({ ...savedFirstPage('JV-1'), columns }); await settle(); await settle();
  const host = f.$('[data-bind="scenario-preview-0"] .filter-voucher-host');
  host.querySelector('[data-voucher-row="0"]').onclick(); await settle();
  assert.deepEqual(plain(f.request('queryFilterVoucherRowsPage').payload), { scenarioPosition: 1, scenarioRevision: 'r1', populationScope: 'auditPeriod',
    voucherNumber: 'JV-1', cursor: null, pageSize: 200, queryRevision: 'q1' });
  f.request('queryFilterVoucherRowsPage').resolve(unchecked('列的頂層刻意放一個和攸關資料元素同名的干擾值；正式後端不會送這個鍵', { queryRevision: 'q1', nextCursor: null,
    columns, rows: [{ lineItem: '1', isHit: true, amount: -10, 'rde.amount1': 999, customValues: { 'rde.amount1': 1234.5 } }] }));
  await settle(); await settle();
  const table = host.querySelector('table.voucher-table');
  assert.ok(table.querySelectorAll('thead th').map(th => th.textContent).includes('合成金額欄'));
  const cells = table.querySelectorAll('tr.voucher-table__entry td').map(td => td.textContent);
  assert.ok(cells.includes('1,234.50'), 'the RDE amount comes from customValues');
  assert.ok(!cells.includes('999'));
});

// ================================================================================================
// 第三部分　開啟案件時有待修正的舊情境
// ================================================================================================

// openCase 用正式的 JetUi.openProject 送 projectLoad，回應後讀訊息紀錄 logRecent，兩個請求都由測試回應。
async function openCase(f, load) {
  const opening = f.window.JetUi.openProject('合成案件');
  assert.deepEqual(plain(f.request('projectLoad').payload), { projectId: '合成案件' });
  f.request('projectLoad').resolve({ ...F.LOADED_RULE_DEFAULTS, project: { projectId: '合成案件', currentStep: 4 }, validationResult: VALIDATED, reports: [], ...load });
  await settle();
  f.request('logRecent').resolve({ messages: [] });
  await opening; await settle();
}

// 開啟案件時整批情境已改用新規則，但結果要等查看或匯出時才重算。
test('opening a case reports the rule upgrade once and allows exporting selected scenarios while results await recalculation', async () => {
  const f = savedFixture();
  await openCase(f, { filterScenarios: [savedBlankNamed('甲'), savedBlankNamed('乙')], filterResultRef: { revision: 'r9', populationScope: 'auditPeriod' },
    staleState: { validation: false, prescreen: false, filter: true },
    filterScenarioCheck: { status: 'recalculated', recalculatedCount: 2, problems: [] } });
  const upgrade = f.messages().filter(message => /規則/.test(message.text));
  assert.deepEqual(upgrade.map(message => message.level), ['warn']);
  assert.match(upgrade[0].text, /^2 個篩選情境已改用新規則，/);
  assert.match(upgrade[0].text, /重新產生.*條件篩選報告.*底稿/);
  assert.doesNotMatch(upgrade[0].text, /已重算|已重新計算/);
  assert.equal(f.state.staleState.filter, true);
  f.draw('filter');
  f.click('[data-filter-pane-select="saved"]');
  assert.equal(f.$('[data-action="export-criteria-report"]').disabled, false);
  assert.equal(f.window.JetUi.stepGate(f.state, 5).ok, true);
  f.draw('export');
  f.change('[data-bind="include-prescreen-report"]', false);
  f.change('[data-scenario-position="2"]', false);
  f.click('[data-action="export-working-paper"]'); await settle();
  assert.deepEqual(plain(f.request('exportWorkingPaperStream').payload),
    { validationResultId: 'v1', scenarioRevision: 'r9', scenarioPositions: [1] });
  // 情境已經符合目前規則時，就不記這一句。
  const current = savedFixture();
  await openCase(current, { filterScenarios: [savedBlankNamed('甲')], filterResultRef: { revision: 'r9', populationScope: 'auditPeriod' },
    filterScenarioCheck: { status: 'current', recalculatedCount: 0, problems: [] } });
  assert.equal(current.messages().filter(message => /規則/.test(message.text)).length, 0);
});

// 逐字比對清單最後的下一步 N1、「條件內容無法讀取」與「尚未選擇比較方式」。
// 原因句由後端產生，這裡確認畫面照樣逐筆列出、不改字，清單最後的下一步只寫一次。
// 提示避免專業術語，不能太長，下一步也不逐筆重複。
// 甲用到已不存在的 GL 欄位 voucherDate，條件標題與讀回不印出程式代號，寫法和其他認不得的欄位相同。
const N1 = '請到「進階條件篩選」修改後儲存，或移除不需要的情境。';
const DESCRIPTION_RULE = { type: 'fieldValue', join: 'AND', field: 'description', operator: 'contains', values: ['合成'] };
const retiredFieldScenario = name => ({ name, rationale: '合成舊情境動機', groups: [{ join: 'AND', matchScope: 'row', conditions: [
  { type: 'fieldValue', join: 'AND', field: 'voucherDate', operator: 'isNonBusinessDay' }, DESCRIPTION_RULE] }] });
test('scenarios to fix are listed one by one on steps five and six, and fixing them one at a time unlocks the export', async () => {
  const f = savedFixture();
  const saved = [retiredFieldScenario('甲'), savedBlankNamed('乙'), savedBlankNamed('丙')];
  await openCase(f, { filterScenarios: saved, filterResultRef: null, staleState: { validation: false, prescreen: false, filter: true },
    filterScenarioCheck: { status: 'needsEdit', recalculatedCount: 0, problems: [
      { position: 1, name: '甲', messages: ['此條件使用的欄位已不存在'] },
      { position: 2, name: '乙', messages: ['條件內容無法讀取'] },
      { position: 3, name: '丙', messages: ['尚未選擇比較方式'] }] } });
  const items = () => f.$('.filter-scenario-problems').querySelectorAll('li').map(item => item.textContent);
  const count = (text, sentence) => text.split(sentence).length - 1;
  const expected = ['情境 1「甲」：此條件使用的欄位已不存在', '情境 2「乙」：條件內容無法讀取', '情境 3「丙」：尚未選擇比較方式'];
  for (const step of ['filter', 'export']) {
    f.draw(step);
    assert.match(f.$('.filter-scenario-problems').textContent, /無法套用目前規則/, step);
    assert.deepEqual(items(), expected, step + ' lists each scenario with its position, name and reason');
    assert.equal(count(f.text(), N1), 1, step + ' gives the next step once');
    assert.equal(f.$('.filter-scenario-problems').querySelector('p').textContent, N1, step + ' puts the next step after the list');
  }
  // 第六步不能匯出，並說明原因。
  assert.equal(f.$('[data-action="export-working-paper"]').disabled, true);
  assert.match(f.window.JetUi.stepGate(f.store.getState(), 5).missing.join(''), /無法套用目前規則/);

  // 一個一個修改，先開甲。已儲存的情境清單與編輯畫面都不出現程式代號 voucherDate。
  f.draw('filter');
  f.click('[data-filter-pane-select="saved"]');
  f.click('[data-action="toggle-scenario"][data-index="0"]');
  assert.match(f.$('[data-bind="scenario-body-0"]').textContent, /已不存在的欄位 在非營業日/);
  f.click('[data-action="edit-scenario"][data-index="0"]');
  const retiredRow = f.$('.rule-row[data-gi="0"][data-ri="0"]');
  assert.equal(retiredRow.querySelector('.filter-rule-heading strong').textContent, '欄位已不存在');
  // 條件卡片說明此欄位目前未配對。
  assert.ok(retiredRow.textContent.includes('此欄位未配對，請回「欄位配對」補上，或移除這條條件。'));
  // 讀回裡「已不存在的欄位」那一段逐字比對，後面傳票摘要那一條只確認有接上。
  const readback = f.$('.filter-readback .scenario-readback').textContent;
  assert.ok(readback.startsWith('篩選條件：已不存在的欄位 在非營業日；空白不列入 且 '), readback);
  assert.match(readback, /傳票摘要/);
  assert.ok(!f.text().includes('voucherDate'), 'no program code is shown for the removed field');
  // 照原樣按儲存時，畫面先擋下，並說明那一條要重新選擇欄位。位置字首、提示框原因與「尚需補齊：」都逐字比對。
  
  f.click('[data-action="save-scenario"]'); await settle();
  assert.equal(f.scenarioWrites().length, 0, 'a scenario that still uses the removed field is not sent');
  assert.equal(f.notice(), '尚需補齊：第 1 組第 1 條：重新選擇欄位，或回到「欄位配對」確認配對');
  // 刪掉這一條後儲存，只送甲，送出的條件只剩傳票摘要那一條。
  retiredRow.querySelector('[data-action="remove-rule"]').fire('click');
  
  f.click('[data-action="save-scenario"]'); await settle();
  assert.equal(f.scenarioWrites().length, 1);
  assert.deepEqual(plain(f.request('filterScenarioSave').payload).position, 1);
  const fixedFirst = f.request('filterScenarioSave').payload.scenario;
  assert.deepEqual(plain(fixedFirst.groups), [{ join: 'AND', matchScope: 'row',
    conditions: [{ type: 'fieldValue', join: 'AND', operator: 'contains', includeBlank: false, field: 'description', values: ['合成'] }] }]);
  f.request('filterScenarioSave').resolve(saveResponse([fixedFirst, saved[1], saved[2]], 1, { resultRef: null, staleState: { validation: false, prescreen: false, filter: true },
    filterScenarioCheck: { status: 'needsEdit', recalculatedCount: 0, problems: [{ position: 2, name: '乙', messages: ['條件內容無法讀取'] },
      { position: 3, name: '丙', messages: ['尚未選擇比較方式'] }] } }));
  await settle(); await settle();
  assert.deepEqual(items(), expected.slice(1), 'the fixed scenario leaves the list');
  // 讀不出來的乙只能移除。
  f.click('[data-filter-pane-select="saved"]');
  f.click('[data-action="remove-scenario"][data-index="1"]');
  f.click('[data-action="confirm-remove-scenario"][data-index="1"]'); await settle();
  assert.deepEqual(plain(f.request('filterScenarioRemove').payload), { populationScope: 'auditPeriod', position: 2, expectedName: '乙' });
  const remaining = [fixedFirst, saved[2]];
  f.request('filterScenarioRemove').resolve({ ok: true, position: null, savedCount: 2, scenarios: remaining, resultRef: null,
    filterScenarioCheck: { status: 'needsEdit', recalculatedCount: 0, problems: [{ position: 2, name: '丙', messages: ['尚未選擇比較方式'] }] },
    staleState: { validation: false, prescreen: false, filter: true } });
  await settle(); await settle();
  assert.deepEqual(items(), ['情境 2「丙」：尚未選擇比較方式']);
  f.draw('export');
  assert.equal(f.$('[data-action="export-working-paper"]').disabled, true, 'step six stays locked while one scenario still needs editing');
  // 最後改好丙之後清單消失，第六步可以匯出。
  f.draw('filter');
  f.click('[data-filter-pane-select="saved"]');
  f.click('[data-action="edit-scenario"][data-index="1"]');
  
  f.click('[data-action="save-scenario"]'); await settle();
  assert.deepEqual(plain(f.request('filterScenarioSave').payload).position, 2);
  f.request('filterScenarioSave').resolve(saveResponse([fixedFirst, f.request('filterScenarioSave').payload.scenario], 2, { resultRef: { revision: 'r10', populationScope: 'auditPeriod' } }));
  await settle(); await settle();
  assert.ok(f.$('.filter-scenario-problems') === null);
  assert.equal(f.window.JetUi.stepGate(f.store.getState(), 5).ok, true);
  f.draw('export');
  assert.ok(f.$('.filter-scenario-problems') === null);
  assert.equal(f.$('[data-action="export-working-paper"]').disabled, false, 'step six can export once every scenario is fixed');
});

// 資料不一致，或後端只知道要重新檢查而沒有逐筆清單時，第五、六步各寫一次同一句，請使用者按「重新檢查並儲存情境」。
test('without a per-scenario list both steps say once that rechecking will list what to edit', async () => {
  const f = savedFixture();
  await openCase(f, { filterScenarios: [savedBlankNamed('甲')], filterResultRef: null,
    filterScenarioCheck: { status: 'inconsistent', recalculatedCount: 0, problems: [] } });
  const N2 = '已儲存的篩選情境無法套用目前規則，請到「進階條件篩選」按「重新檢查並儲存情境」。';
  for (const step of ['filter', 'export']) {
    f.draw(step);
    assert.ok(f.$('.filter-scenario-problems') === null, step);
    assert.equal(f.text().split(N2).length - 1, 1, step + ' explains once');
  }
  f.draw('filter');
  assert.equal(f.$('[data-action="resave-scenarios"]').textContent, '重新檢查並儲存情境');
});

// ================================================================================================
// 第四部分　新增條件不提供已停用的型別
// ================================================================================================

// 合成的攸關資料元素欄位：日期、金額、文字三種型別，加上一個後端不認得型別的欄位。
const RDE_FIELDS = [
  { fieldId: 'rde.date', label: '合成日期欄', valueType: 'date', sourceColumn: 'SynDate' },
  { fieldId: 'rde.amt', label: '合成金額欄', valueType: 'amount', sourceColumn: 'SynAmount' },
  { fieldId: 'rde.txt', label: '合成文字欄', valueType: 'text', sourceColumn: 'SynText' },
  { fieldId: 'rde.flag', label: '合成未知型別欄', valueType: 'boolean', sourceColumn: 'SynFlag' }];
// 新增條件的入口不提供已停用的型別。舊情境裡的這些型別讀回後是已停用的條件，只能刪除。
// 即使案件已確認攸關資料元素欄位、科目配對完整，也有授權清單，舊的可用條件都成立，仍然不能出現這些型別。
// 特定人員、特定摘要、空白摘要與特定尾數四張卡用欄位條件。兩種舊式筆數條件也停用，列在同一份清單。
const LEGACY_TYPES = ['text', 'textSet', 'dateRange', 'numRange', 'typed', 'customKeywords', 'customTrailingZeros', 'trailingDigits',
  'customPreparerEntryCount', 'customAccountEntryCount'];
const CURRENT_TYPES = ['fieldValue', 'drCrOnly', 'manualAuto', 'accountSide', 'specialAccountCategoryPair', 'accountPair', 'group', 'voucher',
  'prescreen', 'entityFrequency',
  'revenueDebitNearQuarterEnd', 'revenueWithoutNormalCounterpart', 'manualRevenueEntry', 'preparerEqualsApprover'];
function ruleTypes(draft) {
  const found = [];
  (function walk(rules) { for (const rule of rules || []) { found.push(rule.type); walk(rule.conditions); } })(draft.groups.flatMap(group => group.conditions));
  return found;
}
const assertCurrentTypes = (types, label) => {
  assert.ok(types.length > 0, label + ' adds conditions');
  for (const type of types) assert.ok(CURRENT_TYPES.includes(type) && !LEGACY_TYPES.includes(type), label + ' adds the current type ' + type);
};
test('no entry for adding a condition offers an old-style condition type', () => {
  const f = savedFixture({ rdeFields: RDE_FIELDS });
  f.store.setAuthorizedPreparerState({ rowCount: 2 });
  // 每一段都從空白草稿開始，空白草稿被換掉時不會詢問是否儲存。
  const reset = () => f.store.setFilterDraft(null);
  // 常用篩選條件的卡片，每張卡帶入的型別寫死，來源身分另外保留。卡片用代號識別。
  // 非營業日之分錄直接加入一條欄位條件，沒有包一層只有一條的子條件組。
  const expectedCards = { revenueDebitNearQuarterEnd: ['revenueDebitNearQuarterEnd'], fixedAssetDebitExpenseCredit: ['specialAccountCategoryPair'],
    revenueWithoutNormalCounterpart: ['revenueWithoutNormalCounterpart'], manualRevenueEntry: ['manualRevenueEntry'], specificPreparer: ['fieldValue'],
    specificKeywords: ['fieldValue'], blankDescription: ['fieldValue'], specificTrailingDigits: ['fieldValue'], nonBusinessDay: ['fieldValue'],
    preparerEqualsApprover: ['preparerEqualsApprover'] };
  const cards = {};
  for (const key of Object.keys(expectedCards)) {
    f.click('[data-common-card="' + key + '"]');
    cards[key] = ruleTypes(f.draft());
    reset();
  }
  assert.deepEqual(cards, expectedCards);

  // 欄位條件分頁的欄位按鈕，包含三種型別的攸關資料元素欄位。類別組的借貸別、人工/自動分錄與科目分類各帶入一條既有型別的條件，
  // 其他欄位則帶入欄位條件。
  f.click('[data-condition-source="field"]');
  const fieldKeys = f.$$('[data-add-field]').map(button => button.getAttribute('data-add-field'));
  for (const id of ['rde.date', 'rde.amt', 'rde.txt']) assert.ok(fieldKeys.includes(id), id + ' has a field button');
  const choiceTypes = { drCr: ['drCrOnly'], manualAuto: ['manualAuto'], accountCategory: ['accountSide'] };
  for (const key of Object.keys(choiceTypes)) assert.ok(fieldKeys.includes(key), key + ' has a field button');
  for (const key of fieldKeys) { f.click('[data-add-field="' + key + '"]'); assert.deepEqual(ruleTypes(f.draft()), choiceTypes[key] || ['fieldValue'], key); reset(); }

  // 逐一按下欄位底下可用的常用查法。
  const checkKeys = f.$$('[data-add-shortcut]').filter(node => !node.disabled).map(node => node.getAttribute('data-add-shortcut'));
  assert.ok(checkKeys.length > 10, 'the field shortcuts are listed');
  for (const key of checkKeys) {
    f.click('[data-add-shortcut="' + key + '"]');
    assertCurrentTypes(ruleTypes(f.draft()), 'common check ' + key);
    reset();
  }

  // 預篩選分頁直接列出每一條預篩選規則，這裡逐一按下其中可用的條件。
  f.click('[data-condition-source="prescreen"]');
  for (const key of f.$$('[data-add-prescreen]').filter(node => !node.disabled).map(node => node.getAttribute('data-add-prescreen'))) {
    f.click('[data-add-prescreen="' + key + '"]');
    assertCurrentTypes(ruleTypes(f.draft()), 'prescreen condition ' + key);
    reset();
  }

  // 樣態下拉的每個選項。
  // 從預篩選分頁加入一條條件，檢查它的樣態選單。
  f.click('[data-add-prescreen="suspiciousKeywords"]');
  const patternValues = f.$('[data-pattern-subject]').querySelectorAll('option').map(option => option.getAttribute('value'));
  assert.ok(patternValues.length > 5);
  for (const value of patternValues) assert.ok(!LEGACY_TYPES.includes(value), 'the pattern menu offers no ' + value);
  reset();

  // 條件組合，以及組合裡「加入子條件」的每個選項。
  f.click('[data-add-compound="group"]');
  const childKinds = f.$('[data-child-kind]').querySelectorAll('option').map(option => option.getAttribute('value'));
  for (const legacy of LEGACY_TYPES) assert.ok(!childKinds.includes('type:' + legacy), 'the child condition menu offers no ' + legacy);
  for (const value of childKinds) {
    const select = f.$('[data-child-kind]'); select.value = value;
    f.$('[data-child-add]').fire('click');
  }
  f.click('[data-add-compound="voucher"]');
  assertCurrentTypes(ruleTypes(f.draft()), 'condition brackets');
  reset();
});

// 同功能的元件只留一套，已儲存情境的「操作」和資料預覽的「其他資料」用同一個共用選單，也就是 ui-core.js 的 bindMenus。
// 這裡照使用者的操作走一遍：用滑鼠與鍵盤打開、一次只開一個、按 Esc、Tab 或點其他地方關閉，按下動作後選單關閉，焦點移到該去的地方。
test('each saved scenario\'s actions menu opens from its button or the keyboard, only one at a time, and closes on Esc, Tab, an outside click or a chosen action', () => {
  const f = savedFixture({ saved: [savedBlankNamed('甲'), savedBlankNamed('乙')], pane: 'saved' });
  const active = () => f.dom.document.activeElement;
  const toggle = index => f.$$('.saved-scenario .jet-menu__toggle')[index];
  const menu = index => f.$('#saved-actions-' + index);
  const items = index => menu(index).querySelectorAll('[role="menuitem"]');
  // 按鈕的標記指向自己那一列的選單，選單是 role="menu"，四個動作只能用方向鍵到達。
  assert.equal(toggle(0).getAttribute('aria-haspopup'), 'menu');
  assert.equal(toggle(0).getAttribute('aria-controls'), 'saved-actions-0');
  assert.equal(toggle(0).getAttribute('aria-expanded'), 'false');
  assert.equal(toggle(0).textContent, '操作');
  assert.equal(menu(0).getAttribute('role'), 'menu');
  assert.equal(menu(0).hidden, true);
  assert.deepEqual(items(0).map(item => item.textContent), ['編輯', '改名稱與動機', '複製', '移除']);
  for (const item of items(0)) assert.equal(item.getAttribute('tabindex'), '-1');

  // 鍵盤操作：方向鍵下打開並停在第一項，上下循環，Home、End 到頭尾，Esc 關閉並回到按鈕。方向鍵上打開時停在最後一項，Tab 會關閉選單。
  toggle(0).focus();
  assert.equal(toggle(0).dispatch('keydown', { key: 'ArrowDown' }).defaultPrevented, true);
  assert.equal(toggle(0).getAttribute('aria-expanded'), 'true'); assert.equal(menu(0).hidden, false);
  assert.ok(active() === items(0)[0], 'ArrowDown opens the menu on the first action');
  active().dispatch('keydown', { key: 'ArrowUp' }); assert.ok(active() === items(0)[3], 'ArrowUp wraps to the last action');
  active().dispatch('keydown', { key: 'ArrowDown' }); assert.ok(active() === items(0)[0], 'ArrowDown wraps to the first action');
  active().dispatch('keydown', { key: 'End' }); assert.ok(active() === items(0)[3]);
  active().dispatch('keydown', { key: 'Home' }); assert.ok(active() === items(0)[0]);
  active().dispatch('keydown', { key: 'Escape' });
  assert.equal(toggle(0).getAttribute('aria-expanded'), 'false'); assert.equal(menu(0).hidden, true);
  assert.ok(active() === toggle(0), 'Esc returns focus to the button');
  toggle(0).dispatch('keydown', { key: 'ArrowUp' });
  assert.ok(active() === items(0)[3], 'ArrowUp opens the menu on the last action');
  active().dispatch('keydown', { key: 'Tab' });
  assert.equal(menu(0).hidden, true, 'Tab closes the menu');

  // 滑鼠操作：再按一次同一個按鈕會關閉，打開另一列的選單時前一個會關閉，點畫面其他地方也會關閉。
  toggle(0).dispatch('click'); assert.equal(menu(0).hidden, false);
  toggle(0).dispatch('click'); assert.equal(menu(0).hidden, true, 'the same button closes it again');
  toggle(0).dispatch('click');
  toggle(1).dispatch('click');
  assert.equal(menu(0).hidden, true, 'opening another row closes the first menu');
  assert.equal(toggle(0).getAttribute('aria-expanded'), 'false');
  assert.equal(menu(1).hidden, false);
  // 情境名稱在整列標題的開關裡，點它會展開情境，所以「畫面其他地方」點的是區塊標題。
  f.$('[data-bind="saved-scenarios-title"]').dispatch('click');
  assert.equal(menu(1).hidden, true, 'a click elsewhere closes the menu');

  // 按下「移除」後選單關閉，確認問題在同一列出現，焦點在「取消」，選單裡的「移除」先藏起來。
  toggle(1).dispatch('click');
  items(1)[3].focus(); items(1)[3].dispatch('click');
  assert.ok(f.$('.saved-scenario__confirm') !== null, 'the removal question appears');
  assert.equal(toggle(1).getAttribute('aria-expanded'), 'false', 'choosing an action closes the menu');
  assert.equal(menu(1).hidden, true);
  assert.ok(active() === f.$('[data-action="cancel-remove-scenario"][data-index="1"]'), 'focus moves to cancel, not back to the menu');
  assert.equal(f.$('#saved-actions-1 [data-action="remove-scenario"]').hidden, true);
  assert.equal(f.scenarioWrites().length, 0, 'opening and closing the menu sends nothing');
});

// 靠近捲動區底邊的那一列，「操作」選單往下長，最後一項會被底邊切掉，所以下方放不下時改往上展開。
// 假 DOM 沒有版面，這裡用實際畫面量到的位置給固定值：捲動區從 0 到 778，上方 111 被標題列蓋住，最後一列的按鈕在 676 到 704，選單高 100。
test('an actions menu without room below opens upward, and a row with room below still opens downward', () => {
  const f = savedFixture({ saved: [savedBlankNamed('甲'), savedBlankNamed('乙')], pane: 'saved' });
  const toggle = index => f.$$('.saved-scenario .jet-menu__toggle')[index];
  const opensUp = index => toggle(index).closest('.jet-menu').classList.contains('jet-menu--up');
  const scroller = f.dom.content;
  f.window.innerHeight = 900;
  f.window.getComputedStyle = node => node === scroller
    ? { gridTemplateColumns: 'none', overflowY: 'auto', scrollPaddingTop: '111px', scrollPaddingBottom: 'auto' }
    : { gridTemplateColumns: 'none', overflowY: 'visible' };
  scroller.getBoundingClientRect = () => ({ top: 0, bottom: 778 });
  scroller.clientTop = 0;
  scroller.clientHeight = 778;
  function rowAt(index, top) {
    toggle(index).getBoundingClientRect = () => ({ top, bottom: top + 28 });
    const list = f.$('#saved-actions-' + index);
    list.getBoundingClientRect = () => ({ top: top + 32, bottom: top + 132 });
    list.offsetHeight = 100;
  }
  rowAt(0, 200);
  rowAt(1, 676);

  toggle(1).dispatch('click');
  assert.equal(f.$('#saved-actions-1').hidden, false);
  assert.equal(opensUp(1), true, 'the row near the bottom edge opens upward');
  toggle(1).dispatch('click');
  assert.equal(opensUp(1), true, 'closing keeps the direction, so the menu shrinks back toward the button');
  toggle(0).dispatch('click');
  assert.equal(opensUp(0), false, 'a row with room below opens downward');

  // 捲動後再打開會重新量，同一列移到上方時改回往下展開。
  rowAt(1, 300);
  toggle(1).dispatch('click');
  assert.equal(opensUp(1), false, 'reopening measures the space again');
  // 上方只剩標題列蓋住的那一段時，往上也放不下，維持往下。
  toggle(1).dispatch('click');
  rowAt(1, 120);
  scroller.clientHeight = 200;
  toggle(1).dispatch('click');
  assert.equal(opensUp(1), false, 'the strip under the title bar does not count as room above');
});

// 按下選單裡的動作後跳出「尚未儲存」對話框，選「留在這裡」時，焦點回到那一列的「操作」，不落在已經收起的選單項目上。
test('staying in the unsaved-changes dialog opened from a scenario\'s actions menu returns focus to that row\'s actions button', () => {
  const f = savedFixture({ saved: [savedBlankNamed('甲'), savedBlankNamed('乙')], pane: 'saved' });
  f.dom.document.body = f.dom.element('body');
  const active = () => f.dom.document.activeElement;
  const toggle = index => f.$$('.saved-scenario .jet-menu__toggle')[index];
  f.click('[data-common-card="revenueDebitNearQuarterEnd"]');
  const draft = JSON.stringify(f.draft());
  toggle(1).dispatch('click');
  const edit = f.$('#saved-actions-1 [data-action="edit-scenario"]');
  edit.focus(); edit.dispatch('click');
  const dialog = f.dom.document.body.querySelector('[data-bind="filter-pending-modal"]');
  assert.ok(dialog, 'the unsaved-changes dialog opens');
  assert.equal(toggle(1).getAttribute('aria-expanded'), 'false', 'the menu closes behind the dialog');
  dialog.fire('click', { target: dialog.querySelector('.modal__actions [data-pending-choice="stay"]') });
  assert.equal(f.dom.document.body.querySelector('[data-bind="filter-pending-modal"]'), null);
  assert.ok(active() === toggle(1), 'focus returns to the actions button of the same row');
  assert.equal(JSON.stringify(f.draft()), draft, 'staying keeps the conditions');
});

// 在「尚未儲存」對話框選了「不儲存，直接編輯」，換情境的那一步卻中途出錯（這裡讓寫入草稿的那一次丟出例外）。
// 使用者再按一次「編輯」時，對話框照樣跳出來，不會因為被當成上一個對話框還開著而沒有反應。這一次也順利換到要編輯的情境。
test('when the step after the unsaved-changes dialog breaks, pressing edit again still opens the dialog', () => {
  const f = savedFixture({ saved: [savedBlankNamed('甲'), savedBlankNamed('乙')], pane: 'saved' });
  f.dom.document.body = f.dom.element('body');
  const dialog = () => f.dom.document.body.querySelector('[data-bind="filter-pending-modal"]');
  const choose = choice => dialog().fire('click', { target: dialog().querySelector('.modal__actions [data-pending-choice="' + choice + '"]') });
  f.click('[data-common-card="revenueDebitNearQuarterEnd"]');
  const draft = JSON.stringify(f.draft());
  f.click('[data-action="edit-scenario"][data-index="1"]');
  assert.ok(dialog() !== null, 'the unsaved-changes dialog opens');
  const setFilterDraft = f.store.setFilterDraft;
  f.store.setFilterDraft = () => { f.store.setFilterDraft = setFilterDraft; throw new Error('合成：換情境時出錯'); };
  assert.throws(() => choose('continue'), /合成：換情境時出錯/);
  assert.ok(dialog() === null, 'the dialog closed when the choice was made');
  assert.equal(JSON.stringify(f.draft()), draft, 'the conditions are still the unsaved ones');

  f.click('[data-action="edit-scenario"][data-index="1"]');
  assert.ok(dialog() !== null, 'the dialog opens again instead of the press doing nothing');
  choose('continue');
  assert.ok(dialog() === null);
  assert.equal(f.draft().__editingIndex, 1, 'this time the other scenario is opened for editing');
});

// 同功能的元件只留一套，第五步的兩組頁籤和其他頁籤一樣，方向鍵左右、Home、End 直接換頁，
// 只有選中的頁籤留在 Tab 鍵順序裡。
test('step five work and condition-source tabs switch with arrow keys, Home and End, and keep only the selected tab in the Tab order', () => {
  const f = savedFixture({ saved: [savedBlankNamed('甲')] });
  const active = () => f.dom.document.activeElement;
  const work = key => f.$('[data-filter-pane-select="' + key + '"]');
  const source = key => f.$('[data-condition-source="' + key + '"]');
  assert.equal(work('filter').closest('[role="tablist"]').getAttribute('aria-label'), '篩選工作區');
  // 第一個條件來源分頁的鍵是 common。
  assert.equal(source('common').closest('[role="tablist"]').getAttribute('aria-label'), '條件來源');
  function expectWork(key, label) {
    for (const other of ['filter', 'saved']) {
      assert.equal(work(other).getAttribute('aria-selected'), other === key ? 'true' : 'false', label + ': aria-selected ' + other);
      assert.equal(work(other).getAttribute('tabindex'), other === key ? '0' : '-1', label + ': tabindex ' + other);
      assert.equal(f.$('[data-filter-pane="' + other + '"]').hidden, other !== key, label + ': pane ' + other);
    }
    assert.equal(work(key).getAttribute('aria-controls'), 'filter-pane-' + key);
    assert.ok(active() === work(key), label + ': focus follows the selection');
  }
  work('filter').focus();
  for (const [key, expected] of [['ArrowRight', 'saved'], ['ArrowRight', 'filter'], ['End', 'saved'], ['Home', 'filter'], ['ArrowLeft', 'saved']]) {
    assert.equal(active().dispatch('keydown', { key }).defaultPrevented, true, key + ' is handled');
    expectWork(expected, key);
  }
  work('filter').dispatch('click');
  source('common').focus();
  source('common').dispatch('keydown', { key: 'ArrowRight' });
  assert.ok(active() === source('prescreen'));
  assert.equal(source('prescreen').getAttribute('aria-selected'), 'true');
  assert.equal(f.$('[data-condition-pane="prescreen"]').hidden, false);
  assert.equal(f.$('[data-condition-pane="common"]').hidden, true);
  active().dispatch('keydown', { key: 'End' });
  // 第三個分頁的識別是 field。
  assert.ok(active() === source('field'));
  assert.equal(f.$('[data-condition-pane="field"]').hidden, false);
});

// 同功能的元件只留一套，展開按鈕的字固定，開關狀態寫在 aria-expanded，aria-controls 指向它打開的內容。
// 情境的整列標題也是開關，字是情境名稱，再點一次就收起。
test('the scenario title row and 查看彙總 keep their labels and report what they open through aria-expanded and aria-controls', async () => {
  const f = savedFixture({ saved: [savedBlankNamed('甲')], pane: 'saved' });
  const result = () => f.$('[data-action="toggle-scenario"][data-index="0"]');
  const highRiskSummary = () => f.$('[data-action="toggle-high-risk-summary"]');
  assert.equal(result().textContent, '1. 甲');
  assert.ok(result().classList.contains('saved-scenario__toggle'));
  assert.equal(result().getAttribute('aria-controls'), 'scenario-body-0');
  assert.ok(f.$('#scenario-body-0') === f.$('[data-bind="scenario-body-0"]'), 'the id names the scenario body');
  assert.equal(result().getAttribute('aria-expanded'), 'false');
  f.click('[data-action="toggle-scenario"][data-index="0"]'); await settle();
  assert.equal(result().getAttribute('aria-expanded'), 'true');
  assert.equal(result().textContent, '1. 甲');
  assert.equal(f.$('#scenario-body-0').hidden, false);
  f.click('[data-action="toggle-scenario"][data-index="0"]'); await settle();
  assert.equal(result().getAttribute('aria-expanded'), 'false', 'the same title closes it again');
  assert.equal(f.$('#scenario-body-0').hidden, true);
  // 高風險條件彙總的開關寫「查看彙總」。
  // 就地展開的檢視是淡底小標籤，箭頭在字前面，樣式是 jet-view--expand。
  assert.equal(highRiskSummary().textContent, '查看彙總');
  assert.ok(highRiskSummary().classList.contains('jet-view--expand'));
  assert.equal(highRiskSummary().getAttribute('aria-controls'), 'filter-high-risk-summary-body');
  assert.ok(f.$('#filter-high-risk-summary-body') === f.$('[data-bind="high-risk-summary-body"]'), 'the id names the high-risk summary body');
  f.click('[data-action="toggle-high-risk-summary"]'); await settle();
  assert.equal(highRiskSummary().getAttribute('aria-expanded'), 'true');
  assert.equal(highRiskSummary().textContent, '查看彙總');
  f.click('[data-action="toggle-high-risk-summary"]');
  assert.equal(highRiskSummary().getAttribute('aria-expanded'), 'false');
  assert.equal(f.$('#filter-high-risk-summary-body').hidden, true);
});


// TB 匯入回應帶後端失效清單時，第五步和 GL 匯入一樣清掉已儲存情境、草稿、預覽與命中快取，因為改動 TB 視同改動 GL。
// 這裡呼叫正式匯入步驟用來套用回應的 applyResponse，沒有直接操作 store。
test('a trial-balance import response that invalidates filter results clears the saved scenarios and the hit cache like a GL import', async () => {
  const f = savedFixture({ saved: [savedBlankNamed('甲'), savedBlankNamed('乙')], pane: 'saved' });
  const vm = require('node:vm'), fs = require('node:fs'), path = require('node:path');
  vm.runInContext(fs.readFileSync(path.join(F.root, 'steps/import-step.js'), 'utf8')
    .replace("  Ui.registerStep('import', render);", '  window.exposedImport = { applyResponse };'), f.context, { filename: 'steps/import-step.js' });
  f.click('[data-action="toggle-scenario"][data-index="0"]'); await settle();
  // 有可用版本時展開只讀一次傳票頁。
  f.request('queryFilterVoucherPage').resolve(savedFirstPage('OLD-1')); await settle(); await settle();
  assert.match(f.$('[data-bind="scenario-preview-0"]').textContent, /OLD-1/);
  const before = f.store.getState();
  const generation = before.filterResultGeneration;
  assert.equal(before.filter.savedScenarios.length, 2);

  // 後端照 AuditDependencyPolicy 的 TbImport 規則，對 TB 匯入回覆這份失效清單：驗證、預篩選、篩選命中與情境定義都失效，科目配對也清掉。
  f.window.exposedImport.applyResponse('tb', { batchId: 'tb-synthetic', rowCount: 3, columns: ['科目代號', '科目名稱', '本期變動'],
    sources: [{ fileName: 'synthetic-tb.xlsx' }],
    invalidatedResults: { validation: true, prescreen: true, filter: true, filterScenarios: true, accountMapping: true },
    staleState: { validation: false, prescreen: false, filter: false }, reports: [] });
  await settle();

  const after = f.store.getState();
  assert.equal(after.importState.tb.rowCount, 3, 'the TB import result is recorded');
  assert.equal(after.mapping.tb.committed, null, 'the TB mapping is no longer committed');
  assert.deepEqual(plain(after.filter.savedScenarios), [], 'saved scenarios are cleared like a GL import');
  assert.equal(after.filter.draft.name, '');
  assert.equal(after.filter.draft.rationale, '');
  assert.deepEqual(plain(after.filter.draft.groups), []);
  assert.equal(after.filter.preview, null);
  assert.equal(after.filterResultRef, null);
  assert.equal(after.filterResultGeneration, generation + 1, 'the hit cache generation moves on');
  assert.equal(after.results.validate, null);
  assert.equal(after.results.prescreen, null);
  assert.equal(after.importState.accountMapping, null);
  assert.equal(f.$('[data-action="toggle-scenario"][data-index="0"]'), null, 'no saved scenario is drawn on step 5');
  assert.doesNotMatch(f.dom.content.textContent, /OLD-1/, 'the outdated hit rows are gone');
});

// 有卡片時，自動產生的動機只列出前五張卡的評估說明，只寫卡片名稱或「自訂：」加條件的那幾行不列出。
// 改寫過的動機照樣整段列出。下面兩則確認只寫卡片名稱的「空白摘要」不會列出。
const generatedRationale = () => ({ ...authored('自訂自動'), rationale: '檢視符合以下條件的分錄：摘要包含 合成。' });

test('saved scenarios hide the rationale generated from custom conditions and the card-name lines, and keep handwritten rationales', () => {
  const f = savedFixture({ saved: [authored('自擬'), generatedRationale(), F.savedBlankDescription('卡片')], pane: 'saved' });
  assert.deepEqual(f.$$('.saved-scenario__rationale').map(node => node.textContent), ['合成自擬動機']);
});

test('step six shows handwritten rationales and lists the conditions instead of a generated rationale or a card name', () => {
  const f = savedFixture({ saved: [authored('自擬'), generatedRationale(), F.savedBlankDescription('卡片')], step: 'export' });
  f.store.setStepIndex(5);
  // 預篩選報告那一列也用同一種選項外觀，只取帶情境位置的選項。
  const meta = f.$$('.scenario-export-option').filter(option => option.querySelector('[data-scenario-position]'))
    .map(option => option.querySelector('.scenario-export-option__meta').textContent);
  assert.equal(meta.length, 3);
  assert.equal(meta[0], '合成自擬動機');
  assert.doesNotMatch(meta[1], /檢視符合以下條件的分錄/);
  assert.match(meta[1], /合成/);
  assert.notEqual(meta[2], '空白摘要');
  assert.match(meta[2], /摘要/, 'the conditions are listed instead of the card name');
});

// 有卡片時列出動機的三種情形，卡片的評估說明照 ui-core.js 的 FILTER_COMMON_CONDITIONS 逐字寫下。
// 三種情形分別是只用特定人員與空白摘要兩張卡、特定人員加一條自訂條件，以及使用者改寫過的動機。
const PREPARER_EVALUATION = '執行長、財務長及高階主管通常不預期會經手會計分錄編製或過帳。且因高階主管所處的位置常有能力能直接或間接操縱會計記錄來進行財務報表舞弊。誘因或壓力愈大，則愈有可能合理化其舞弊行為。';
const preparerRule = { type: 'fieldValue', join: 'AND', field: 'createdBy', operator: 'in', values: ['合成主管'], includeBlank: false };
const blankRule = { type: 'fieldValue', join: 'AND', field: 'description', operator: 'isBlank', includeBlank: false };
const creditRule = { type: 'drCrOnly', join: 'AND', drCr: 'credit' };
function cardScenario(name, rationale, rules, cards, rationaleIsAutomatic = true) {
  return { name, rationale, source: 'common', groups: [{ join: 'AND', matchScope: 'row', conditions: rules }],
    editorOrigins: { version: 2, nameIsAutomatic: true, rationaleIsAutomatic, groups: [{ cards }] } };
}
const RATIONALE_CASES = () => [
  cardScenario('只有卡片', PREPARER_EVALUATION + '\n空白摘要', [preparerRule, blankRule], ['specificPreparer', 'blankDescription']),
  cardScenario('卡片加自訂', PREPARER_EVALUATION + '\n自訂：僅貸方', [preparerRule, creditRule], ['specificPreparer', null]),
  cardScenario('改寫過', '合成改寫的動機\n自訂：僅貸方', [preparerRule, creditRule], ['specificPreparer', null], false)
];

test('with cards the saved list shows only the evaluation notes, and a rewritten rationale stays whole', () => {
  const f = savedFixture({ saved: RATIONALE_CASES(), pane: 'saved' });
  assert.deepEqual(f.$$('.saved-scenario__rationale').map(node => node.textContent),
    [PREPARER_EVALUATION, PREPARER_EVALUATION, '合成改寫的動機\n自訂：僅貸方']);
});

test('with cards the step-six options show only the evaluation notes, and a rewritten rationale stays whole', () => {
  const f = savedFixture({ saved: RATIONALE_CASES(), step: 'export' });
  f.store.setStepIndex(5);
  const meta = f.$$('.scenario-export-option').filter(option => option.querySelector('[data-scenario-position]'))
    .map(option => option.querySelector('.scenario-export-option__meta').textContent);
  assert.deepEqual(meta, [PREPARER_EVALUATION, PREPARER_EVALUATION, '合成改寫的動機\n自訂：僅貸方']);
});

// ================================================================================================
// 第五部分　補充：後端回報的錯誤與儲存鈕上方的提示，畫在使用者現在看得到的畫面上
// ================================================================================================
//
// 這一段涵蓋的使用者操作：
//   - 上一次作業失敗、步驟上方還留著失敗提示時，再按儲存、預覽或確認移除，之後繼續加條件、改條件、打名稱。
//   - 在「已儲存情境」分頁編輯另一個情境時選「儲存並編輯」，但目前的條件還沒補齊，或後端退回其中一條。
// 前三個測試用整個 JET 畫面，也就是共用夾具 bootFullApp。中央面板由正式的 app.js 重畫，步驟上方的失敗提示出現與拿掉時，
// 目前步驟的內容會整塊換掉，所以看得出錯誤是不是標在換上來的那一塊。其餘測試用本檔的 savedFixture。

const FULL_APP_CASE = { projectId: '合成情境案', databaseProvider: 'sqlite' };

// 從案件清單開啟案件，佈置到可以操作第五步：GL、TB 已匯入並確認配對，驗證可以繼續，科目分類齊全。
async function fullAppAtStepFive(saved = []) {
  const f = await F.bootFullApp([FULL_APP_CASE]);
  f.click('[data-action="picker-open"]');
  f.reply('project.load', { ...F.LOADED_RULE_DEFAULTS, project: { ...FULL_APP_CASE, periodStart: '2025-01-01', periodEnd: '2025-12-31', currentStep: 1 } }); await F.flush();
  f.reply('log.recent', { messages: [] }); await F.flush();
  for (const kind of ['gl', 'tb']) {
    f.store.setImportResult(kind, { batchId: kind + '-source', columns: ['Account'], rowCount: 2 });
    f.store.setMappingCommitted(kind, { mode: kind === 'gl' ? 'signed' : 'direct', mapping: {} });
  }
  f.store.setResult('validate', { resultRef: { resultId: 'v1', generatedUtc: '2026-01-01T00:00:00Z' },
    completenessTest: { eligibility: { isEligible: true, reason: null, warning: null } } });
  f.store.setAccountMappingState({ hasAnyCategory: true, hasRevenue: true, hasCounterpart: true });
  f.store.setSavedScenarios(saved);
  f.store.setFilterResultRef(saved.length ? REF : null);
  f.store.setStepIndex(4); await F.flush();
  return f;
}
// shownStep 取目前步驟畫在畫面上的那一塊。步驟內容可能整塊換掉，所以每次都重新找，不沿用舊的節點。
function shownStep(f) { const node = f.$('.stepflow-item--current .stepflow-item__body'); assert.ok(node !== null, 'the current step is shown'); return node; }
const stepFailure = f => f.$('.stepflow-item__failure');
// 讓一項合成作業失敗，目前步驟的標題下方就會出現步驟失敗提示。
async function leaveStepFailure(f) {
  const done = f.ui.run('合成作業', () => f.api.systemPing({}));
  f.fail(f.sent('system.ping').at(-1), { code: 'synthetic', message: '合成作業原因。' }); await done; await F.flush();
  assert.ok(stepFailure(f) !== null, 'a step failure notice is showing');
}
// ruleErrors 回傳某一列條件上的錯誤說明，沒有標紅時回傳 null。
function ruleErrors(f, index) {
  const row = shownStep(f).querySelector('.rule-row[data-gi="0"][data-ri="' + index + '"]');
  assert.ok(row !== null, 'condition ' + index + ' is shown');
  return row.classList.contains('rule-row--invalid') ? row.querySelectorAll('[data-rule-error]:not([data-motion-folding])').map(node => node.textContent) : null;
}
const invalidCondition = message => ({ code: 'invalid_scenario', message: '第 1 組第 1 條：' + message,
  details: [{ group: 1, rule: 1, message, scenarioPosition: 1, scenarioName: '' }] });
const LIMIT_SENTENCE = '最多可儲存 10 個篩選情境，請先移除不需要的情境。';
const LIST_CHANGED_SENTENCE = '未儲存：情境清單已變更，請重新選擇要編輯的情境。';
const MISSING_VALUE_SENTENCE = '尚需補齊：第 1 組第 1 條「傳票摘要」請填 1 到 100 個值';

for (const action of ['save', 'preview']) test('a condition the backend rejects on ' + action + ' is marked on the screen shown now, stays through redraws and clears when that condition is edited', async () => {
  const f = await fullAppAtStepFive();
  f.click('[data-common-card="specificTrailingDigits"]'); await F.flush();
  await leaveStepFailure(f);
  f.click('[data-action="' + action + '-scenario"]');
  const sent = f.request(action === 'save' ? 'filter.scenario.save' : 'filter.preview');
  assert.ok(stepFailure(f) === null, 'sending again takes the earlier step notice away, which redraws the step');
  f.fail(sent, invalidCondition('合成原因')); await F.flush();
  assert.deepEqual(ruleErrors(f, 0), ['合成原因'], 'the condition on screen is marked with the reason');
  assert.equal(f.state().operationFailure, null, 'the reason is on the condition, so there is no step notice');

  // 再送出一次時，紅框會先收起。這次被取消不算失敗，畫面回到送出前的樣子，紅框與原因照樣放回來。
  f.click('[data-action="' + action + '-scenario"]');
  assert.equal(ruleErrors(f, 0), null, 'sending again takes the mark away');
  f.fail(f.request(action === 'save' ? 'filter.scenario.save' : 'filter.preview'), { code: 'operation_cancelled', message: '合成：已取消' }); await F.flush();
  assert.deepEqual(ruleErrors(f, 0), ['合成原因'], 'a cancelled send leaves the screen as it was before it was sent');

  // 別的原因造成重畫時，紅框與原因還在。
  f.store.touch(); await F.flush();
  assert.deepEqual(ruleErrors(f, 0), ['合成原因'], 'still marked after a redraw');
  // 加入另一條條件會重畫整步，還沒修的那一條照樣標著，新加的那一條不標。
  f.click('[data-common-card="blankDescription"]'); await F.flush();
  assert.deepEqual(ruleErrors(f, 0), ['合成原因'], 'adding another condition keeps the mark on the one not fixed yet');
  assert.equal(ruleErrors(f, 1), null, 'the new condition is not marked');
  // 改了被標的那一條的值之後，紅框與原因收起，之後重畫也不會回來。
  const value = shownStep(f).querySelector('.rule-row[data-gi="0"][data-ri="0"] [data-value-key="value"]');
  assert.ok(value !== null, 'the marked condition has a value box');
  value.value = '999'; value.dispatch('input'); await F.flush();
  assert.equal(ruleErrors(f, 0), null, 'editing the marked condition takes the mark away');
  f.store.touch(); await F.flush();
  assert.equal(ruleErrors(f, 0), null, 'and a redraw does not bring it back');
});

test('a save failure with no condition to point at is written above the save button on the screen shown now and is not also a step notice', async () => {
  const f = await fullAppAtStepFive();
  const notice = () => { const node = shownStep(f).querySelector('[data-bind="scenario-notice"]'); return node.hidden ? '' : node.textContent; };
  f.click('[data-common-card="blankDescription"]'); await F.flush();
  await leaveStepFailure(f);
  f.click('[data-action="save-scenario"]');
  const save = f.request('filter.scenario.save');
  assert.ok(stepFailure(f) === null, 'the earlier step notice is gone');
  f.fail(save, { code: 'synthetic', message: '合成儲存失敗。' }); await F.flush();
  assert.equal(notice(), '儲存失敗：合成儲存失敗。');
  assert.equal(f.state().operationFailure, null, 'the reason is above the save button, so there is no step notice');
  f.store.touch(); await F.flush();
  assert.equal(notice(), '儲存失敗：合成儲存失敗。', 'still there after a redraw');
  // 再送出一次時，上一次的原因會先收起。這次被取消不算失敗，畫面回到送出前的樣子，上一次的原因照樣放回來。
  f.click('[data-action="save-scenario"]');
  assert.equal(notice(), '', 'sending again takes the earlier reason away');
  f.fail(f.request('filter.scenario.save'), { code: 'operation_cancelled', message: '合成：已取消' }); await F.flush();
  assert.equal(notice(), '儲存失敗：合成儲存失敗。', 'a cancelled save leaves the screen as it was before it was sent');
  assert.equal(f.state().operationFailure, null);
});

test('a failed removal puts the focus back on the confirm button that is on screen', async () => {
  const f = await fullAppAtStepFive([savedBlankNamed('甲'), savedBlankNamed('乙')]);
  f.click('[data-filter-pane-select="saved"]'); await F.flush();
  f.click('[data-action="remove-scenario"][data-index="1"]'); await F.flush(); f.timers.run();
  await leaveStepFailure(f); f.timers.run();
  f.click('[data-action="confirm-remove-scenario"][data-index="1"]');
  f.fail(f.request('filter.scenario.remove'), { code: 'synthetic', message: '合成移除失敗。' }); await F.flush();
  f.timers.run();
  const confirm = shownStep(f).querySelector('[data-action="confirm-remove-scenario"][data-index="1"]');
  assert.ok(confirm !== null, 'the confirmation is still open');
  assert.ok(f.dom.document.activeElement === confirm, 'the focus is on the confirm button the auditor can see');
});

// 儲存鈕上方的提示框一次寫一種提示：尚需補齊、清單已變更、已存滿、儲存失敗。各自的情況還在時，打名稱或重畫都不會收起。
test('the reminder above the save button stays while its own reason holds and goes when that reason is gone', async () => {
  // 尚需補齊的情形：欄位條件還沒填值。打名稱或重畫時提示都還在，值補上才收起。
  let f = savedFixture();
  f.click('[data-condition-source="field"]');
  f.click('[data-add-field="description"]');
  f.click('[data-action="save-scenario"]'); await settle();
  assert.equal(f.notice(), MISSING_VALUE_SENTENCE);
  f.type('[data-bind="scenario-name"]', '合成名稱');
  assert.equal(f.notice(), MISSING_VALUE_SENTENCE, 'typing a name does not hide what is still missing');
  f.store.touch();
  assert.equal(f.notice(), MISSING_VALUE_SENTENCE, 'a redraw does not hide what is still missing');
  f.type('[data-value-key="values"]', '合成');
  assert.equal(f.notice(), '', 'filling the value takes the reminder away');
  assert.equal(f.scenarioWrites().length, 0);

  // 已存滿 10 個的情形：打動機或重畫時提示都還在，清單有空位就收起。
  const ten = Array.from({ length: 10 }, (_, i) => savedBlankNamed('合成情境' + (i + 1)));
  f = savedFixture({ saved: ten });
  f.click('[data-common-card="specificTrailingDigits"]');
  f.click('[data-action="save-scenario"]'); await settle();
  assert.equal(f.notice(), LIMIT_SENTENCE);
  assert.match(f.$('[data-bind="scenario-notice"]').className, /form-notice--warning/);
  f.type('[data-bind="scenario-rationale"]', '合成動機');
  assert.equal(f.notice(), LIMIT_SENTENCE, 'typing does not hide the limit reminder');
  f.store.touch();
  assert.equal(f.notice(), LIMIT_SENTENCE, 'a redraw does not hide the limit reminder');
  f.store.setSavedScenarios(ten.slice(0, 9));
  assert.equal(f.notice(), '', 'the reminder goes once the list has room');
  assert.equal(f.scenarioWrites().length, 0);
  // 換成另一份草稿時，提示說的是上一份草稿，所以跟著收起。
  f = savedFixture({ saved: ten });
  f.click('[data-action="edit-scenario"][data-index="0"]');
  f.click('[data-action="save-scenario-copy"]'); await settle();
  assert.equal(f.notice(), LIMIT_SENTENCE);
  f.click('[data-action="cancel-edit-scenario"]');
  assert.equal(f.notice(), '', 'the reminder was about the draft that was replaced');
  assert.equal(f.scenarioWrites().length, 0);

  // 清單已變更的情形：編輯中的情境所在的清單被換掉。打名稱或重畫時提示都還在。
  f = savedFixture({ saved: [savedBlankNamed('甲'), savedBlankNamed('乙')] });
  f.click('[data-action="edit-scenario"][data-index="0"]');
  f.store.setSavedScenarios([savedBlankNamed('甲'), savedBlankNamed('乙')]);
  f.click('[data-action="save-scenario"]'); await settle();
  assert.equal(f.notice(), LIST_CHANGED_SENTENCE);
  assert.match(f.$('[data-bind="scenario-notice"]').className, /form-notice--warning/);
  f.type('[data-bind="scenario-name"]', '甲（修改）');
  assert.equal(f.notice(), LIST_CHANGED_SENTENCE, 'typing does not hide the changed-list reminder');
  f.store.touch();
  assert.equal(f.notice(), LIST_CHANGED_SENTENCE, 'a redraw does not hide the changed-list reminder');
  assert.equal(f.scenarioWrites().length, 0);

  // 儲存失敗的情形：原因說的是送出的那一份草稿，草稿一改就收起。這個提示用紅色，不用提醒用的琥珀色。
  f = savedFixture();
  f.click('[data-common-card="specificTrailingDigits"]');
  f.click('[data-action="save-scenario"]'); await settle();
  f.request('filterScenarioSave').reject(new Error('合成儲存失敗。')); await settle(); await settle();
  assert.equal(f.notice(), '儲存失敗：合成儲存失敗。');
  assert.doesNotMatch(f.$('[data-bind="scenario-notice"]').className, /form-notice--warning/);
  f.store.touch();
  assert.equal(f.notice(), '儲存失敗：合成儲存失敗。', 'a redraw does not hide the failure');
  f.type('[data-bind="scenario-rationale"]', '合成動機（修改）');
  assert.equal(f.notice(), '', 'the failure was about the draft as sent');
});

// 在「已儲存情境」分頁選「儲存並編輯」時，儲存鈕在另一個分頁，所以原因也要寫在這個分頁。
test('save and edit from the saved-scenarios tab says on that tab why the save did not go through', async () => {
  const f = savedFixture({ saved: [savedBlankNamed('甲'), savedBlankNamed('乙')], pane: 'saved' });
  f.dom.document.body = f.dom.element('body');
  f.store.setView('workflow'); f.store.setStepIndex(4);
  const here = () => { const node = f.$('[data-bind="scenario-notice-saved-pane"]'); return node && !node.hidden ? node.textContent : ''; };
  const chooseSave = () => { const dialog = f.dom.document.body.querySelector('[data-bind="filter-pending-modal"]'); assert.ok(dialog !== null, 'the unsaved-changes dialog opens');
    dialog.fire('click', { target: dialog.querySelector('.modal__actions [data-pending-choice="save"]') }); };
  // 目前的條件還沒填值。
  f.click('[data-condition-source="field"]');
  f.click('[data-add-field="description"]');
  assert.equal(here(), '', 'nothing is written before a save is tried');
  f.click('[data-action="edit-scenario"][data-index="1"]'); chooseSave(); await settle(); await settle();
  assert.equal(f.scenarioWrites().length, 0, 'the save is not sent');
  assert.equal(f.$('[data-filter-pane="saved"]').hidden, false, 'the auditor is still on the saved-scenarios tab');
  assert.equal(here(), MISSING_VALUE_SENTENCE, 'the tab on screen says what is missing');
  assert.equal(f.notice(), MISSING_VALUE_SENTENCE, 'the same sentence waits above the save button');
  assert.equal(f.draft().__editingIndex, undefined, 'the other scenario is not opened');
  f.store.touch();
  assert.equal(here(), MISSING_VALUE_SENTENCE, 'still there after a redraw');

  // 補好值再選一次，後端退回這一條。條件列在另一個分頁，所以這個分頁改用步驟上方的失敗提示，條件列也照樣標著。
  f.type('[data-value-key="values"]', '合成');
  assert.equal(here(), '', 'the reminder goes once the value is filled');
  f.click('[data-action="edit-scenario"][data-index="1"]'); chooseSave(); await settle();
  f.request('filterScenarioSave').reject(Object.assign(new Error('第 1 組第 1 條：合成原因'), { code: 'invalid_scenario',
    details: [{ group: 1, rule: 1, message: '合成原因', scenarioPosition: 3, scenarioName: '' }] })); await settle(); await settle();
  const failure = f.store.getState().operationFailure;
  assert.ok(failure !== null, 'the failure is shown above the step because the condition is on the other tab');
  assert.match(failure.message, /^.*儲存.*失敗：第 1 組第 1 條：合成原因。$/);
  assert.equal(failure.level, 'error');
  assert.equal(f.draft().__editingIndex, undefined, 'the other scenario is not opened');
  f.click('[data-filter-pane-select="filter"]');
  const row = f.$('.rule-row[data-gi="0"][data-ri="0"]');
  assert.ok(row.classList.contains('rule-row--invalid'), 'the condition is marked where it is drawn');
  assert.equal(row.querySelector('[data-rule-error]').textContent, '合成原因');

  // 已存滿時也一樣，這次沒有送出，原因寫在這個分頁，用琥珀色顯示。
  const g = savedFixture({ saved: Array.from({ length: 10 }, (_, i) => savedBlankNamed('合成情境' + (i + 1))), pane: 'saved' });
  g.dom.document.body = g.dom.element('body');
  g.click('[data-common-card="specificTrailingDigits"]');
  g.click('[data-action="edit-scenario"][data-index="0"]');
  const dialog = g.dom.document.body.querySelector('[data-bind="filter-pending-modal"]');
  assert.ok(dialog !== null, 'the unsaved-changes dialog opens');
  dialog.fire('click', { target: dialog.querySelector('.modal__actions [data-pending-choice="save"]') }); await settle(); await settle();
  const there = g.$('[data-bind="scenario-notice-saved-pane"]');
  assert.equal(g.scenarioWrites().length, 0);
  assert.ok(there !== null, 'the saved-scenarios tab has a place for the reminder');
  assert.equal(there.hidden ? '' : there.textContent, LIMIT_SENTENCE);
  assert.match(there.className, /form-notice--warning/);
});
