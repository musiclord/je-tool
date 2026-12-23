'use strict';
require('./support/resource-guard.cjs');
// 第三步欄位配對的情境測試。
//
// 「第三步配對內容與確認」這一段的操作：
//   - 在簡易清單指派過帳狀態欄、讀來源值，沒選值時想確認，選值後確認。
//   - 設定人工與自動代碼，分成只指定一側的代碼與兩側都指定。
//   - 勾新的攸關資料元素欄並確認，拿到後端發的識別碼後改名再確認。
//   - 來源欄改用「傳票建立日」時可選回原類型或取消。
//   - 取消指派過帳狀態欄後再確認、在簡易清單與對照表格比較能不能確認，以及切換金額格式。
// 另外核對兩段：傳票核准日只有一個來源選擇（清掉來源欄、舊草稿互相矛盾、取消變更），
// 以及確認失敗後在文字框打字要標成「設定已修改」。
// 「第三步重繪、焦點、捲動與連續輸入」這一段的操作：
//   - 全新草稿用下拉選欄，以及表格捲到一半後選欄。
//   - 改借方代碼與攸關資料元素名稱，不離開輸入框直接按確認。
//   - 確認後按重新配對再改一次。
//   - 欄名含引號時選欄，以及重新匯入時舊的表格預覽晚到。
//
// 每個測試都經過 app.js 的 renderContent 畫出正式的第三步，用的是共用夾具 mappingRenderFixture。
// 它載入正式的 state.js、ui-core.js、steps/mapping-step.js 與 app.js，Store 每次通知都走正式的重繪判斷，
// 事件在假 DOM 上冒泡，setTimeout 收進佇列由測試執行。後端請求記在 f.requests，由測試 resolve 或 reject。
//
// 斷言時，只有用字已定案的文字逐字比對，其他文字只比對意思。預期值都寫死，不由被測程式算出。
// 送出的 payload 精確比對，而且不得帶 `__` 開頭的鍵。訊息面板的句子在本檔最後另外核對。
//
// 第三步只要寫入會改變衍生畫面，就一律重繪。借方代碼與攸關資料元素名稱是例外，輸入時就地更新衍生畫面，
// 失焦時也不重建，避免確認鈕在滑鼠按下與放開之間被換掉。重建後的焦點與捲動由 app.js 的 renderContent 統一還原。
const test = require('node:test');
const assert = require('node:assert/strict');
const { mappingRenderFixture, usageJourneyFixture, plain, settle, readWwwroot } = require('./support/frontend-fixtures.cjs');

const GL_COLUMNS = ['Doc', 'Date', 'Account', 'Name', 'Memo', 'Debit', 'Credit', 'Amount', 'Side', 'Manual', 'Posting', 'Approve', 'Dept', 'Region'];
const TB_COLUMNS = ['TbAccount', 'TbName', 'TbDebit', 'TbCredit'];
// 分別設定借貸金額格式的全部必填欄位。
const DUAL = { voucherNumber: 'Doc', glDate: 'Date', accountNumber: 'Account', accountName: 'Name', description: 'Memo', debitAmount: 'Debit', creditAmount: 'Credit' };
const classes = node => (node.className || '').split(/\s+/);
// 簡易清單每一列的配對欄位名稱。必填欄位的名稱後面有「必填」標籤，名稱不含標籤的字。
const rowLabel = row => {
  const cell = row.querySelector('.mapping-table__label');
  const tag = cell.querySelector('.mapping-table__req-tag');
  return cell.textContent.replace(tag ? tag.textContent : '', '').trim();
};
const DEFAULT_MANUAL = { manualValues: ['1'], automaticValues: ['0'] };
// 單欄金額加借貸別格式、而且借方代碼已填的完整草稿。
const SIDE_DONE = { voucherNumber: 'Doc', glDate: 'Date', accountNumber: 'Account', accountName: 'Name', description: 'Memo', amount: 'Amount', drCr: 'Side', drCrDebitCode: 'D' };

const settleAll = async (times = 4) => { for (let i = 0; i < times; i++) await settle(); };

// 對照表格的來源資料每頁 200 筆。
test('mapping grid pages 201 source rows as 200 and one while preserving every mapping choice', async () => {
  const f = journey({ ui: 'grid', columns: ['Doc'], draft: { voucherNumber: 'Doc' } });
  const first = f.last('queryDataPreview');
  assert.deepEqual(plain(first.payload), { dataset: 'pbcGl', limit: 200, offset: 0 });
  const firstRows = Array.from({ length: 200 }, (_, i) => ['MAPPING-' + (i + 1)]);
  first.resolve({ columns: ['Doc'], rows: firstRows, totalCount: 201 }); await settleAll();
  const savedDraft = f.draftNow();
  assert.equal(f.$$('.map-grid tbody tr').length, 200);
  assert.equal(f.need('[data-page-position]').textContent, '1/2');
  assert.equal(f.need('[data-source-previous]').disabled, true);
  f.press('[data-source-next]');
  assert.deepEqual(plain(f.last('queryDataPreview').payload), { dataset: 'pbcGl', limit: 200, offset: 200 });
  f.last('queryDataPreview').resolve({ columns: ['Doc'], rows: [['MAPPING-201']], totalCount: 201 }); await settleAll();
  assert.equal(f.$$('.map-grid tbody tr').length, 1);
  assert.equal(f.need('.map-grid tbody').textContent, 'MAPPING-201');
  assert.equal(f.need('[data-page-position]').textContent, '2/2');
  assert.equal(f.need('[data-source-next]').disabled, true);
  assert.deepEqual(f.draftNow(), savedDraft);
  f.press('[data-source-previous]');
  assert.deepEqual(plain(f.last('queryDataPreview').payload), { dataset: 'pbcGl', limit: 200, offset: 0 });
  f.last('queryDataPreview').resolve({ columns: ['Doc'], rows: firstRows, totalCount: 201 }); await settleAll();
  assert.equal(f.$$('.map-grid tbody tr').length, 200);
  assert.deepEqual(f.draftNow(), savedDraft);
  assert.equal(f.$('.th-sort'), null, 'mapping does not sort only the visible source rows');
});

test('mapping next-page failure preserves the successful page and retries the failed offset', async () => {
  const f = journey({ ui: 'grid', columns: ['Doc'], draft: { voucherNumber: 'Doc' } });
  f.last('queryDataPreview').resolve({ columns: ['Doc'], rows: [['KEPT-MAPPING']], totalCount: 201 }); await settleAll();
  f.press('[data-source-next]');
  assert.equal(f.need('.map-grid tbody').textContent, 'KEPT-MAPPING');
  assert.equal(f.need('[data-page-position]').textContent, '1/2');
  assert.equal(f.need('[data-source-next]').disabled, true);
  f.last('queryDataPreview').reject(new Error('synthetic next-page failure')); await settleAll();
  assert.equal(f.need('.map-grid tbody').textContent, 'KEPT-MAPPING');
  assert.equal(f.need('[data-page-position]').textContent, '1/2');
  f.press('[data-source-retry]');
  assert.deepEqual(plain(f.last('queryDataPreview').payload), { dataset: 'pbcGl', limit: 200, offset: 200 });
  f.last('queryDataPreview').resolve({ columns: ['Doc'], rows: [['RETRIED-MAPPING']], totalCount: 201 }); await settleAll();
  assert.equal(f.need('.map-grid tbody').textContent, 'RETRIED-MAPPING');
  assert.equal(f.need('[data-page-position]').textContent, '2/2');
  assert.equal(f.$('[data-source-retry]'), null);
  assert.deepEqual(f.draftNow(), { voucherNumber: 'Doc' });
});

// 本檔的夾具建立在共用的 mappingRenderFixture 上，先匯入合成的 GL（需要時加 TB），再依參數放好草稿。
// 草稿與格式只是開場的佈置，測試要驗的操作一律經畫面上的控制項觸發。
function journey({ ui = 'classic', columns = GL_COLUMNS, tb = null, mode = 'dual', draft = null, options = null, serialization } = {}) {
  const f = mappingRenderFixture(serialization ? { serialization } : {});
  f.store.setMappingUiMode(ui);
  f.store.setImportResult('gl', { batchId: 'gl-1', columns, rowCount: 3 });
  if (tb) f.store.setImportResult('tb', { batchId: 'tb-1', columns: tb, rowCount: 2 });
  if (mode !== 'dual') f.store.setMappingMode('gl', mode);
  if (draft) f.store.replaceMappingDraft('gl', draft);
  if (options) f.store.patchGlMappingOptions(options);
  f.timers.run();
  const section = (kind = 'gl') => f.body().querySelector('[data-bind="mapping-' + kind + '"]');
  const $ = (selector, kind = 'gl') => { const s = section(kind); return s ? s.querySelector(selector) : null; };
  const $$ = (selector, kind = 'gl') => { const s = section(kind); return s ? s.querySelectorAll(selector) : []; };
  const need = (selector, kind = 'gl') => { const node = $(selector, kind); assert.ok(node !== null, 'rendered: ' + selector); return node; };
  function choose(selector, value, kind = 'gl') { const node = need(selector, kind); node.focus(); node.value = value; node.dispatch('change'); return node; }
  function tick(selector, checked, kind = 'gl') { const node = need(selector, kind); node.checked = checked; node.dispatch('change'); return node; }
  function type(selector, value, kind = 'gl') { const node = need(selector, kind); node.focus(); node.value = value; node.dispatch('input'); return node; }
  function press(selector, kind = 'gl') { const node = need(selector, kind); assert.ok(node.disabled === false, 'enabled: ' + selector); node.dispatch('click'); return node; }
  const sent = action => f.requests.filter(request => request.action === action);
  const last = action => { const found = sent(action); assert.ok(found.length > 0, action + ' requested'); return found.at(-1); };
  const draftNow = () => plain(f.store.getState().mapping.gl.draft);
  const optionsNow = () => plain(f.store.getState().mapping.gl.options);
  const commitDisabled = (kind = 'gl') => need('[data-action="commit-' + kind + '"]', kind).disabled;
  const problems = (kind = 'gl') => { const node = $('[data-bind="mapping-option-problems"]', kind); return node === null ? '' : node.textContent; };
  const legendGroup = text => $$('fieldset').find(set => { const legend = set.querySelector('legend'); return legend !== null && legend.textContent === text; }) || null;
  // 列出必填欄位：簡易清單看每一列的「必填」標籤，對照表格看表格上方的名稱標籤，兩種介面只會有其中一種。
  // 每個必填欄位各一項，標出選了沒有。
  const requiredItems = (kind = 'gl') => {
    const tags = $$('.map-required__tag', kind);
    if (tags.length) {
      return tags.map(tag => ({ label: tag.textContent.replace('✓', '').replace(/，(已配對|還沒選)$/, ''), done: !classes(tag).includes('is-missing') }));
    }
    return $$('tr.mapping-table__row', kind).filter(row => classes(row).includes('is-required'))
      .map(row => ({ label: rowLabel(row), done: !classes(row).includes('is-missing') }));
  };
  return { ...f, section, $, $$, need, choose, tick, type, press, sent, last, draftNow, optionsNow, commitDisabled, problems, legendGroup, requiredItems };
}

// 記下之後每一次焦點落在哪個元素（假 DOM 的 focus() 會設定 document.activeElement）。
function focusHistory(f) {
  const seen = [];
  let current = f.dom.document.activeElement;
  Object.defineProperty(f.dom.document, 'activeElement', { configurable: true,
    get: () => current, set: value => { current = value; if (value) seen.push(value); } });
  return seen;
}

// 確認成功時後端的回應：只帶 canonical options 與筆數。
function commitReply(options = {}) {
  return { projectedRowCount: 3, approvalDateMode: 'unmapped', postingStatusPolicy: null,
    manualAutoPolicy: plain(DEFAULT_MANUAL), rdeFields: [], ...options };
}

// 送出的 payload 不得帶 __ 開頭的鍵。
function assertNoInternalKeys(payload) {
  assert.ok(!JSON.stringify(payload).includes('"__'), 'payload has no __ keys: ' + JSON.stringify(payload));
}

/* ---- 第三步配對內容與確認 ------------------------------------------------ */

for (const kind of ['posting', 'manual']) test('' + kind + ' source read failures use the shared notice and retry wording', async () => {
  const f = journey({ draft: { ...DUAL, postingStatus: 'Posting', isManual: 'Manual' } });
  f.press('[data-action="load-' + kind + '-profile"]');
  f.last('mappingValueProfile').reject(new Error('synthetic read failure'));
  await settleAll();
  const retry = f.need('[data-action="load-' + kind + '-profile"]');
  assert.equal(retry.textContent, '重新載入');
  assert.ok(retry.closest('[data-load-failure].form-notice[role="alert"]'));
  const before = f.sent('mappingValueProfile').length;
  retry.dispatch('click');
  assert.equal(f.sent('mappingValueProfile').length, before + 1);
});

// 第三步的背景讀取被使用者取消，或被另一項作業擋下時不算失敗。原位置不放警示框，也不寫原本的失敗句，
// 改成一般提示寫出共用的那一句並附上「重新載入」。畫面不會自己再讀，按下「重新載入」才再讀一次。
const READ_INTERRUPTIONS = [['operation_cancelled', '讀取已取消'], ['operation_in_progress', '另一項作業還在進行，請等它完成後再試。']];
const interruptedReply = code => ({ code, message: '合成後端說明' });

for (const kind of ['posting', 'manual']) for (const [code, sentence] of READ_INTERRUPTIONS) {
  test(kind + ' source values read that ends with ' + code + ' is not a failure and offers a reload in place', async () => {
    const f = journey({ draft: { ...DUAL, postingStatus: 'Posting', isManual: 'Manual' } });
    f.need('[data-action="load-' + kind + '-profile"]').focus();
    f.press('[data-action="load-' + kind + '-profile"]');
    f.last('mappingValueProfile').reject(interruptedReply(code));
    await settleAll();
    assert.equal(f.$('[data-load-failure]'), null, 'no failure notice');
    assert.doesNotMatch(f.section().textContent, /讀取來源值失敗|合成後端說明/);
    const notice = f.need('[data-load-interruption]');
    assert.match(notice.textContent, new RegExp(sentence));
    const retry = notice.querySelector('[data-action="load-' + kind + '-profile"]');
    assert.ok(retry !== null, 'a reload button in the notice');
    assert.equal(retry.textContent, '重新載入');
    assert.ok(f.dom.document.activeElement === retry, 'focus moves to the reload button as it does after a failure');
    const before = f.sent('mappingValueProfile').length;
    f.renderNow(); await settleAll();
    assert.equal(f.sent('mappingValueProfile').length, before, 'the values are not read again by themselves');
    retry.dispatch('click');
    assert.equal(f.sent('mappingValueProfile').length, before + 1);
  });
}

// 手動加入代碼後先比對文字，再核對完整來源。兩次讀取各自被取消或被擋下時，都照上面的做法。
// 佈置：讀出人工/自動分錄欄的來源值，切到輸入代碼，再加入一個來源值清單上沒有的自動代碼。
async function journeyWithAddedCode() {
  const f = journey({ draft: { ...DUAL, isManual: 'Manual' } });
  f.press('[data-action="load-manual-profile"]');
  f.last('mappingValueProfile').resolve({ blankCount: 0, distinctCount: 2, truncated: false, values: [{ value: '1', count: 3 }, { value: '0', count: 4 }],
    comparisonGroups: [['1'], ['0']], missingComparisonValues: [] });
  await settleAll();
  f.press('[data-action="manual-entry-codes"]');
  f.type('[data-bind="automatic-code-add"]', 'X9');
  f.press('[data-action="add-code"][data-code-group="automatic"]');
  return { ...f, block: () => f.legendGroup('人工/自動分錄代碼') };
}

for (const [code, sentence] of READ_INTERRUPTIONS) {
  test('a code comparison read that ends with ' + code + ' is not a failure and offers a reload in place', async () => {
    const f = await journeyWithAddedCode();
    const comparison = f.last('mappingValueProfile');
    assert.equal(plain(comparison.payload).comparisonOnly, true);
    comparison.reject(interruptedReply(code));
    await settleAll();
    assert.equal(f.block().querySelector('[data-load-failure]'), null, 'no failure notice');
    assert.doesNotMatch(f.block().textContent, /來源值對應讀取失敗|合成後端說明/);
    const notice = f.block().querySelector('[data-load-interruption]');
    assert.ok(notice !== null, 'an ordinary notice in place');
    assert.match(notice.textContent, new RegExp(sentence));
    const retry = notice.querySelector('[data-retry-comparison="Manual"]');
    assert.ok(retry !== null && retry.textContent === '重新載入');
    const before = f.sent('mappingValueProfile').length;
    f.renderNow(); await settleAll();
    assert.equal(f.sent('mappingValueProfile').length, before, 'the comparison is not sent again by itself');
    retry.dispatch('click');
    assert.equal(f.sent('mappingValueProfile').length, before + 1);
    assert.deepEqual(plain(f.last('mappingValueProfile').payload), plain(comparison.payload));
  });

  test('a source presence read that ends with ' + code + ' is not a failure and offers a reload in place', async () => {
    const f = await journeyWithAddedCode();
    f.last('mappingValueProfile').resolve({ comparisonGroups: [['1'], ['0'], ['X9']] });
    await settleAll();
    const presence = f.last('mappingValueProfile');
    assert.equal(plain(presence.payload).checkSourceValues, true);
    presence.reject(interruptedReply(code));
    await settleAll();
    assert.equal(f.block().querySelector('[data-load-failure]'), null, 'no failure notice');
    assert.doesNotMatch(f.block().textContent, /無法核對來源值|合成後端說明/);
    const notice = f.block().querySelector('[data-load-interruption]');
    assert.ok(notice !== null, 'an ordinary notice in place');
    assert.match(notice.textContent, new RegExp(sentence));
    const retry = notice.querySelector('[data-retry-source-check="Manual"]');
    assert.ok(retry !== null && retry.textContent === '重新載入');
    const before = f.sent('mappingValueProfile').length;
    f.renderNow(); await settleAll();
    assert.equal(f.sent('mappingValueProfile').length, before, 'the presence check is not sent again by itself');
    retry.dispatch('click');
    assert.equal(f.sent('mappingValueProfile').length, before + 1);
    assert.deepEqual(plain(f.last('mappingValueProfile').payload), plain(presence.payload));
  });
}

// 對照表格的來源預覽被取消或被擋下時，表格與分頁列都不寫「預覽載入失敗」，分頁列改成一般提示並附上「重新載入」。
for (const [code, sentence] of READ_INTERRUPTIONS) {
  test('a mapping grid preview read that ends with ' + code + ' is not a failure and reloads the same page', async () => {
    const f = journey({ ui: 'grid', columns: ['Doc'], draft: { voucherNumber: 'Doc' } });
    const first = f.last('queryDataPreview');
    first.reject(interruptedReply(code)); await settleAll();
    assert.equal(f.$('[data-load-failure]'), null, 'no failure notice');
    assert.doesNotMatch(f.section().textContent, /預覽載入失敗|合成後端說明/);
    const notice = f.need('[data-load-interruption]');
    assert.match(notice.textContent, new RegExp(sentence));
    const retry = notice.querySelector('[data-source-retry]');
    assert.ok(retry !== null && retry.textContent === '重新載入');
    const before = f.sent('queryDataPreview').length;
    f.renderNow(); await settleAll();
    assert.equal(f.sent('queryDataPreview').length, before, 'the preview is not read again by itself');
    retry.dispatch('click');
    assert.equal(f.sent('queryDataPreview').length, before + 1);
    assert.deepEqual(plain(f.last('queryDataPreview').payload), plain(first.payload));
  });
}

// 按「讀取來源值」後按鈕換成讀取中的提示。按鈕用 data-focus-successor 宣告接替者，所以焦點不會掉到頁面本身。
// 焦點先交給能拿焦點的讀取中提示，讀完交給值清單的第一個控制項，接替的控制項在內容捲軸還原之後再捲進畫面。
for (const kind of ['manual', 'posting']) test('mapping: reading ' + kind + ' source values hands focus to the loading hint, then to the first value control, and keeps the list in view', async () => {
  const f = journey({ draft: { ...DUAL, postingStatus: 'Posting', isManual: 'Manual' } });
  const button = f.need('[data-action="load-' + kind + '-profile"]');
  button.focus();
  f.press('[data-action="load-' + kind + '-profile"]');
  const hint = f.need('[data-motion-key="' + kind + '-values-state:loading"]');
  assert.equal(hint.getAttribute('tabindex'), '-1', 'the loading hint can take focus without joining the Tab order');
  assert.ok(f.dom.document.activeElement === hint, 'focus moves to the loading hint while reading');
  f.last('mappingValueProfile').resolve(kind === 'manual'
    ? { blankCount: 0, distinctCount: 2, truncated: false, values: [{ value: '1', count: 3 }, { value: '0', count: 1 }], comparisonGroups: [['1'], ['0']], missingComparisonValues: [] }
    : { blankCount: 0, distinctCount: 2, truncated: false, values: [{ value: 'P', count: 9 }, { value: 'U', count: 1 }], comparisonGroups: [['P'], ['U']], missingComparisonValues: [] });
  await settleAll();
  const list = f.need(kind === 'manual' ? '.value-assign-list' : '.value-option-list');
  const first = f.need(kind === 'manual' ? '.value-assign-list [data-manual-assign]' : '.value-option-list [data-posting-value]');
  assert.ok(list.contains(first));
  assert.ok(f.dom.document.activeElement === first, 'focus moves to the first control of the value list');
  // 假 DOM 沒有版面，只能看接替的控制項在內容捲軸還原之後被捲進畫面（block: nearest 在已經看得到時不會動）。實際位置要在 JET 的畫面上確認。
  assert.deepEqual(plain(first.scrolledIntoView), [{ block: 'nearest' }]);
});

// 讀取來源值的另外兩條接替路線：讀取失敗時焦點交給「重新載入」，讀出空清單時交給清單本身，兩者都捲進畫面。
for (const kind of ['manual', 'posting']) test('mapping: when reading ' + kind + ' source values fails or finds none, focus goes to the reload button or the empty list and stays in view', async () => {
  const failed = journey({ draft: { ...DUAL, postingStatus: 'Posting', isManual: 'Manual' } });
  failed.need('[data-action="load-' + kind + '-profile"]').focus();
  failed.press('[data-action="load-' + kind + '-profile"]');
  assert.ok(failed.dom.document.activeElement === failed.need('[data-values-loading="' + kind + '"]'), 'focus waits on the loading hint');
  failed.last('mappingValueProfile').reject(new Error('synthetic read failure'));
  await settleAll();
  const reload = failed.need('[data-load-failure] [data-action="load-' + kind + '-profile"]');
  assert.ok(failed.dom.document.activeElement === reload, 'focus moves to the reload button');
  assert.deepEqual(plain(reload.scrolledIntoView), [{ block: 'nearest' }]);

  const empty = journey({ draft: { ...DUAL, postingStatus: 'Posting', isManual: 'Manual' } });
  empty.need('[data-action="load-' + kind + '-profile"]').focus();
  empty.press('[data-action="load-' + kind + '-profile"]');
  empty.last('mappingValueProfile').resolve({ blankCount: 0, distinctCount: 0, truncated: false, values: [], comparisonGroups: [], missingComparisonValues: [] });
  await settleAll();
  const list = empty.need(kind === 'manual' ? '.value-assign-list' : '.value-option-list');
  assert.ok(empty.dom.document.activeElement === list, 'focus moves to the empty list itself');
  assert.deepEqual(plain(list.scrolledIntoView), [{ block: 'nearest' }]);
});

test('mapping: every control has a distinguishable name, the preview button reads 資料預覽 and the list names its header 配對欄位 and its fields 金額 and 借貸別', async () => {
  const f = journey({ tb: TB_COLUMNS, mode: 'side', draft: { isManual: 'Manual', postingStatus: 'Posting' } });

  // 下拉、借方代碼、逐值選項與三個「加入」按鈕都要有可分辨的名稱，名稱取自欄位目錄或來源值。
  // 名稱只比對意思。
  // 簡易清單：每一列的控制項都以那一列的配對欄位命名，名稱彼此不同。
  const rows = f.$$('tr.mapping-table__row');
  assert.ok(rows.length > 10, 'the list shows every field of the side format');
  const names = [];
  // 名稱去掉「必填」標籤的字再比對。
  for (const row of rows) {
    const label = rowLabel(row);
    const control = row.querySelector('select, input');
    assert.ok(control !== null, 'row has a control: ' + label);
    const name = control.getAttribute('aria-label');
    assert.ok(name && name.includes(label), 'the control of ' + label + ' is named after it: ' + name);
    names.push(name);
  }
  assert.equal(new Set(names).size, names.length, 'list control names are distinguishable');
  const tbNames = f.$$('select[data-mapping-key]', 'tb').map(select => select.getAttribute('aria-label'));
  assert.ok(tbNames.length > 0 && tbNames.every(Boolean), 'TB list selects are named too');

  // 表頭「配對欄位」與欄位名稱「金額」「借貸別」逐字比對。
  assert.equal(f.$('.mapping-table thead th').textContent, '配對欄位');
  const labels = rows.map(rowLabel);
  assert.ok(labels.includes('金額'), 'the single amount field is named 金額');
  assert.ok(labels.includes('借貸別'), 'the debit-credit field is named 借貸別');
  assert.ok(!labels.some(label => /分錄金額|借貸別欄位|分錄測試欄位/.test(label)), 'old names are gone');
  // 打開右側資料預覽的檢視一律只寫「資料預覽」，和面板標題用同一個詞。
  assert.equal(f.need('[data-action="preview-source-gl"]').textContent, '資料預覽');

  // 逐值選項：每個來源值的一組選項以那個值命名。
  f.press('[data-action="load-manual-profile"]');
  f.last('mappingValueProfile').resolve({ blankCount: 0, distinctCount: 2, truncated: false, values: [{ value: '1', count: 3 }, { value: 'M<1>', count: 1 }],
    comparisonGroups: [['1'], ['0'], ['M<1>']], missingComparisonValues: [] });
  await settleAll();
  const groups = f.$$('.value-assign__modes');
  assert.equal(groups.length, 2);
  assert.ok(groups[0].getAttribute('aria-label').includes('1') && groups[1].getAttribute('aria-label').includes('M<1>'), 'each value group is named after its source value');
  assert.notEqual(groups[0].getAttribute('aria-label'), groups[1].getAttribute('aria-label'));
  assert.equal(groups[0].getAttribute('role'), 'radiogroup', 'listing both sides is one choice per value');

  // 三個「加入」按鈕：畫面上都寫「加入」，報讀名稱分得出人工、自動與已過帳。
  f.press('[data-action="manual-entry-codes"]');
  f.press('[data-action="load-posting-profile"]');
  f.last('mappingValueProfile').resolve({ blankCount: 0, distinctCount: 60, truncated: true, values: [{ value: 'P', count: 9 }], comparisonGroups: [['P']] });
  await settleAll();
  const manualAdd = f.need('[data-action="add-code"][data-code-group="manual"]');
  const automaticAdd = f.need('[data-action="add-code"][data-code-group="automatic"]');
  const postingAdd = f.need('[data-action="add-posting-value"]');
  for (const button of [manualAdd, automaticAdd, postingAdd]) assert.equal(button.textContent, '加入');
  assert.match(manualAdd.getAttribute('aria-label'), /人工/);
  assert.match(automaticAdd.getAttribute('aria-label'), /自動/);
  assert.match(postingAdd.getAttribute('aria-label'), /已過帳/);
  assert.equal(new Set([manualAdd, automaticAdd, postingAdd].map(button => button.getAttribute('aria-label'))).size, 3);
  // 人工與自動代碼是可以直接改的輸入框，每一格有自己的名稱，沒有另外的刪除鈕。
  const codeNames = f.$$('[data-manual-code-edit]').map(input => input.getAttribute('aria-label'));
  assert.ok(codeNames.length >= 2 && new Set(codeNames).size === codeNames.length, 'code inputs are named one by one');
  assert.equal(f.$$('[data-remove-code]').length, 0);

  // 對照表格：每個表頭下拉以來源欄命名，說明它選的是配對欄位。
  f.store.setMappingUiMode('grid');
  const gridSelects = f.$$('select[data-map-col]');
  assert.equal(gridSelects.length, GL_COLUMNS.length, 'one select per source column');
  for (const select of gridSelects) {
    const name = select.getAttribute('aria-label');
    assert.ok(name.includes(select.getAttribute('data-map-col')) && name.includes('配對欄位'), 'grid select named after its column: ' + name);
  }
  const literal = f.need('input[data-mapping-key="drCrDebitCode"]');
  assert.match(literal.getAttribute('aria-label'), /借方代碼/);
  // 輸入框的預設文字舉例說明要填的代碼，畫面用白話寫，不出現「字面值」這個詞。
  assert.match(literal.getAttribute('placeholder'), /D/, 'the debit code box gives an example code');
  const credit = f.need('input[data-mapping-key="drCrCreditCode"]');
  assert.match(credit.getAttribute('aria-label'), /貸方代碼/);
  assert.match(credit.getAttribute('placeholder'), /C/, 'the credit code box gives an example code');
  assert.ok(!f.section().textContent.includes('字面值'), 'the grid uses plain words');
});

test('mapping: the same boundaries enclose only the inputs to a shared output in each amount mode', () => {
  const f = journey({ tb: TB_COLUMNS, draft: DUAL });
  const group = kind => f.$$('tbody.mapping-table__group tr', kind).map(rowLabel);
  const mode = (kind, value) => {
    const radio = f.need('input[name="mode-' + kind + '"][value="' + value + '"]', kind);
    radio.checked = true;
    radio.dispatch('change');
  };
  assert.deepEqual(group('gl'), ['借方金額', '貸方金額']);
  assert.deepEqual(group('tb'), ['借方金額', '貸方金額']);
  const joins = kind => f.$$('.mapping-table__join', kind);
  assert.equal(joins('gl').length, 1);
  assert.equal(joins('tb')[0].getAttribute('aria-hidden'), 'true');
  mode('gl', 'side');
  assert.deepEqual(group('gl'), ['金額', '借貸別', '借方代碼', '貸方代碼']);
  mode('tb', 'openCloseBySide');
  assert.deepEqual(group('tb'), ['期初借方', '期初貸方', '期末借方', '期末貸方']);
  assert.equal(joins('gl').length, 1);
  assert.equal(joins('tb').length, 1);
  mode('gl', 'signed');
  mode('tb', 'direct');
  assert.deepEqual(group('gl'), []);
  assert.deepEqual(group('tb'), []);
  assert.equal(joins('gl').length + joins('tb').length, 0);
});

test('mapping: source headers resize independently of the assignment row, the other ledger and the simple list', () => {
  const f = journey({ ui: 'grid', columns: ['Doc', 'Memo'], tb: ['Doc', 'Memo'], draft: { voucherNumber: 'Doc' } });
  const before = f.draftNow();
  const headers = f.$$('.map-grid__head th');
  headers.forEach(th => { th.getBoundingClientRect = () => ({ width: 180 }); });
  const handles = f.$$('.map-grid [data-column-resize]');
  assert.equal(handles.length, 2);
  assert.equal(f.$('.map-grid__assign [data-column-resize]'), null);
  assert.equal(handles[1].dispatch('pointerdown', { button: 1, pointerId: 8 }).defaultPrevented, false);
  handles[1].dispatch('pointermove', { pointerId: 8, clientX: 400 });
  assert.ok(!headers[1].style.width);
  handles[1].dispatch('keydown', { key: 'ArrowRight' });
  assert.equal(headers[1].style.width, '196px');
  assert.ok(!f.$$('.map-grid__head th', 'tb')[1].style.width);
  assert.deepEqual(f.draftNow(), before);
  handles[1].dispatch('dblclick');
  assert.ok(!headers[1].style.width);
  assert.equal(journey({ draft: DUAL }).$('.mapping-table [data-column-resize]'), null);
});

test('mapping: resizing a confirmed source keeps both the source name and the mapping hint available', () => {
  const name = '外部帳務系統的完整傳票欄名';
  const f = journey({ columns: [name, 'Memo'], ui: 'grid', draft: { voucherNumber: name } });
  f.store.setMappingCommitted('gl', { mapping: { voucherNumber: name }, mode: 'dual', projectedRowCount: 1 });
  const head = f.need('.map-grid__head th');
  const hint = head.getAttribute('title');
  assert.match(hint, /傳票號碼_JE/);
  head.getBoundingClientRect = () => ({ width: 170 });
  const handle = head.querySelector('[data-column-resize]');
  handle.dispatch('pointerdown', { button: 0, pointerId: 7, clientX: 200 });
  handle.dispatch('pointermove', { pointerId: 7, clientX: 80 });
  handle.dispatch('pointerup', { pointerId: 7 });
  assert.equal(head.style.width, '50px');
  assert.ok(head.getAttribute('title').includes(name));
  assert.ok(head.getAttribute('title').includes(hint));
  assert.equal(head.getAttribute('aria-description'), hint);
  handle.dispatch('dblclick');
  assert.equal(head.getAttribute('title'), hint);
});

test('mapping: header hints and workpaper names do not turn into help cursors', () => {
  const css = require('node:fs').readFileSync(require('node:path').join(__dirname, '../../JET/wwwroot/css/app.css'), 'utf8');
  const helpRules = css.match(/[^{}]+\{[^{}]*cursor:\s*help\b[^{}]*\}/g) || [];
  assert.deepEqual(helpRules.filter(rule => /map-grid|mapping-table/.test(rule)), []);
});

test('mapping: grouped rows have boundaries and narrow lists wrap output names without ellipses', () => {
  const css = require('node:fs').readFileSync(require('node:path').join(__dirname, '../../JET/wwwroot/css/app.css'), 'utf8');
  const rule = selector => css.split(selector + ' {')[1]?.split('}')[0] || '';
  assert.match(rule('.mapping-table__group'), /border-block:\s*1px solid/);
  assert.doesNotMatch(rule('.mapping-table__group'), /background/);
  assert.doesNotMatch(rule('.mapping-table__group .mapping-table__report'), /(?:color|font(?:-weight)?):/);
  const minWidth = rule('.mapping-table').match(/min-width:\s*(\d+)px/);
  assert.ok(!minWidth || Number(minWidth[1]) <= 316, 'at 332px the list must fit inside both 8px insets');
  assert.match(rule('.mapping-table td'), /overflow-wrap:\s*anywhere/);
  assert.doesNotMatch(rule('.mapping-table__report'), /ellipsis|nowrap|overflow:\s*hidden/);
});

// 簡易清單第三欄寫每個配對欄位的底稿欄位名稱，和右側資料預覽的欄名相同。金額的各種配對位置在報告上合成同一欄，
// 所以金額那一組只寫一次，一格跨過這一組的每一列。對照表格在欄位提示中提供同一個名稱。名稱逐字比對。
test('mapping: the list shows each field\'s report name, written once for the amount group, and the grids expose it on demand', async () => {
  const f = journey({ tb: TB_COLUMNS, draft: { voucherNumber: 'Doc', debitAmount: 'Debit', postingStatus: 'Posting' } });
  const reportCells = (kind = 'gl') => f.$$('tr.mapping-table__row', kind).map(row => {
    const cell = row.querySelector('.mapping-table__report');
    return [rowLabel(row), cell === null ? null : cell.textContent, cell === null ? null : Number(cell.getAttribute('rowspan') || 1)];
  });
  assert.deepEqual(f.$$('.mapping-table thead th').map(th => th.textContent), ['配對欄位', '來源欄位', '底稿欄位名稱']);
  assert.deepEqual(reportCells(), [
    ['傳票號碼', '傳票號碼_JE', 1], ['傳票文件項次', '傳票文件項次_JE_S', 1], ['總帳日期', '總帳日期_JE', 1],
    ['傳票核准日', '傳票核准日_JE', 1], ['會計科目編號', '會計科目編號_JE', 1], ['會計科目名稱', '會計科目名稱_JE', 1],
    ['傳票摘要', '傳票摘要_JE', 1], ['分錄來源模組', '分錄來源模組_JE', 1], ['傳票建立人員', '傳票建立人員_JE', 1],
    ['傳票核准人員', '傳票核准人員_JE', 1], ['人工/自動分錄', '人工傳票否_JE_S', 1],
    ['借方金額', '傳票金額_JE', 2], ['貸方金額', null, null],
    ['過帳狀態', '過帳碼_JE', 1]]);
  assert.deepEqual(reportCells('tb'), [
    ['會計科目編號', '會計科目編號_TB', 1], ['會計科目名稱', '會計科目名稱_TB', 1],
    ['借方金額', '試算表變動金額_TB', 2], ['貸方金額', null, null]]);

  // 換成單欄金額加借貸別：金額、借貸別與兩個代碼是同一組，報告名稱那一格跨四列。
  const radio = f.need('input[name="mode-gl"][value="side"]');
  radio.checked = true; radio.dispatch('change');
  const amountRows = reportCells().filter(([label]) => ['金額', '借貸別', '借方代碼', '貸方代碼'].includes(label));
  assert.deepEqual(amountRows, [['金額', '傳票金額_JE', 4], ['借貸別', null, null], ['借方代碼', null, null], ['貸方代碼', null, null]]);

  // 欄位提示區分直接配對與由多個來源欄算出的金額。
  f.store.replaceMappingDraft('gl', { voucherNumber: 'Doc', amount: 'Amount', drCr: 'Side' });
  f.store.setMappingUiMode('grid');
  const gridNote = column => {
    const select = f.need('select[data-map-col="' + column + '"]');
    assert.equal(select.closest('th'), null, 'the field picker is not a second column heading');
    assert.doesNotMatch(select.closest('td').textContent, /底稿欄位名稱|報告上的名稱|用來算出/);
    assert.equal(select.getAttribute('aria-description'), select.getAttribute('title'));
    return select.getAttribute('title');
  };
  assert.equal(gridNote('Doc'), '底稿欄位名稱：傳票號碼_JE');
  assert.equal(gridNote('Amount'), '用來算出：傳票金額_JE');
  assert.equal(gridNote('Side'), '用來算出：傳票金額_JE');
  assert.equal(gridNote('Memo'), null, 'a column with no JET field has no report name');

  // 確認後的唯讀對照表也一樣。
  const confirmed = journey();
  confirmed.window.JetUi.applyLoadedProject({ project: { projectId: 'report-names', currentStep: 2 },
    importState: { gl: { batchId: 'gl-n', columns: GL_COLUMNS, rowCount: 1 } },
    mapping: { gl: { mapping: DUAL, amountMode: 'dual', approvalDateMode: 'unmapped', committedUtc: '2025-12-31T00:00:00Z' } } },
  { stayOnCurrentStep: true });
  await settleAll();
  const confirmedNotes = confirmed.$$('.map-grid thead th').map(th => {
    assert.doesNotMatch(th.textContent, /底稿欄位名稱|報告上的名稱|用來算出/);
    const title = th.getAttribute('title');
    return title && title.split('\n').slice(1).join('\n');
  });
  assert.deepEqual(confirmedNotes.slice(0, 7), ['底稿欄位名稱：傳票號碼_JE', '底稿欄位名稱：總帳日期_JE', '底稿欄位名稱：會計科目編號_JE',
    '底稿欄位名稱：會計科目名稱_JE', '底稿欄位名稱：傳票摘要_JE', '用來算出：傳票金額_JE', '用來算出：傳票金額_JE']);
  assert.ok(confirmedNotes.slice(7).every(note => note === null), 'unassigned columns have no report name');
});

// 試算表直接配對年度變動金額時，報告上的欄位就是這個來源欄改了名字，所以提示寫「底稿欄位名稱」。變動金額由兩欄以上算出時，提示才寫「用來算出」。
test('mapping: a TB change amount mapped directly shows its report name, while amount columns that are combined say what they compute', async () => {
  const f = journey({ ui: 'grid', tb: TB_COLUMNS });
  const note = (column, kind) => {
    const select = f.need('select[data-map-col="' + column + '"]', kind);
    assert.equal(select.closest('th'), null);
    assert.doesNotMatch(select.closest('td').textContent, /底稿欄位名稱|報告上的名稱|用來算出/);
    return select.getAttribute('title');
  };
  f.store.setMappingMode('tb', 'direct');
  f.store.replaceMappingDraft('tb', { accountNumber: 'TbAccount', changeAmount: 'TbDebit' });
  f.timers.run();
  assert.equal(note('TbDebit', 'tb'), '底稿欄位名稱：試算表變動金額_TB');

  f.store.setMappingMode('tb', 'debitCredit');
  f.store.replaceMappingDraft('tb', { accountNumber: 'TbAccount', debitAmount: 'TbDebit', creditAmount: 'TbCredit' });
  f.timers.run();
  assert.equal(note('TbDebit', 'tb'), '用來算出：試算表變動金額_TB');
  assert.equal(note('TbCredit', 'tb'), '用來算出：試算表變動金額_TB');

  // GL 只配一欄帶號金額時，報告另外算出傳票金額_JE，來源欄照舊寫用來算出。
  f.store.setMappingMode('gl', 'signed');
  f.store.replaceMappingDraft('gl', { voucherNumber: 'Doc', amount: 'Amount' });
  f.timers.run();
  assert.equal(note('Amount', 'gl'), '用來算出：傳票金額_JE');

  // 確認後的唯讀對照表也一樣。
  const confirmed = journey({ ui: 'grid' });
  confirmed.window.JetUi.applyLoadedProject({ project: { projectId: 'tb-direct', currentStep: 2 },
    importState: { gl: { batchId: 'gl-n', columns: GL_COLUMNS, rowCount: 1 }, tb: { batchId: 'tb-n', columns: TB_COLUMNS, rowCount: 1 } },
    mapping: { tb: { mapping: { accountNumber: 'TbAccount', accountName: 'TbName', changeAmount: 'TbDebit' }, changeMode: 'direct', committedUtc: '2025-12-31T00:00:00Z' } } },
  { stayOnCurrentStep: true });
  await settleAll();
  const tbNotes = confirmed.$$('.map-grid thead th', 'tb').map(th => {
    assert.doesNotMatch(th.textContent, /底稿欄位名稱|報告上的名稱|用來算出/);
    return th.getAttribute('title');
  });
  assert.equal(tbNotes[2], '配對欄位：年度變動金額\n底稿欄位名稱：試算表變動金額_TB');
});

test('mapping: raw GL and TB have one source heading per column and a read-only list of confirmed matches', async () => {
  const f = journey({ ui: 'grid', tb: TB_COLUMNS });
  const checkHeadings = (kind, columns) => {
    const heads = f.$$('.map-grid thead th', kind);
    assert.deepEqual(heads.map(th => th.textContent), columns);
    assert.ok(heads.every(th => th.getAttribute('scope') === 'col'));
  };
  checkHeadings('gl', GL_COLUMNS);
  checkHeadings('tb', TB_COLUMNS);
  assert.deepEqual(f.$$('.map-grid__assign td select').map(select => select.getAttribute('data-map-col')), GL_COLUMNS);
  f.window.JetUi.applyLoadedProject({ project: { projectId: 'grid', currentStep: 2 },
    importState: { gl: { batchId: 'gl-n', columns: GL_COLUMNS, rowCount: 1 }, tb: { batchId: 'tb-n', columns: TB_COLUMNS, rowCount: 1 } },
    mapping: {
      gl: { mapping: DUAL, amountMode: 'dual', approvalDateMode: 'unmapped',
        rdeFields: [{ fieldId: 'rde.x', sourceColumn: 'Dept', label: '部門', valueType: 'text' }], committedUtc: '2025-12-31T00:00:00Z' },
      tb: { mapping: { accountNumber: 'TbAccount', accountName: 'TbName', changeAmount: 'TbDebit' },
        changeMode: 'direct', committedUtc: '2025-12-31T00:00:00Z' }
    } }, { stayOnCurrentStep: true });
  await settleAll();
  checkHeadings('gl', GL_COLUMNS);
  checkHeadings('tb', TB_COLUMNS);
  assert.equal(f.$$('.map-grid thead tr').length, 1);
  assert.equal(f.$$('.map-grid thead tr', 'tb').length, 1);
  assert.match(f.$$('.map-grid thead th')[12].getAttribute('title'), /攸關資料元素欄位.*部門/);
  const toggle = '[data-mapping-list]';
  const list = kind => f.need('.mapping-summary__list', kind);
  assert.equal(f.need(toggle).getAttribute('aria-expanded'), 'false');
  const sent = f.requests.length;
  f.press(toggle);
  assert.equal(f.need(toggle).getAttribute('aria-expanded'), 'true');
  assert.equal(f.need(toggle).getAttribute('aria-controls'), list('gl').getAttribute('id'));
  assert.equal(list('gl').hidden, false);
  assert.equal(f.need(toggle, 'tb').getAttribute('aria-expanded'), 'false');
  const rows = kind => list(kind).querySelectorAll('tbody tr').map(row => row.querySelectorAll('td').map(cell => cell.textContent));
  assert.deepEqual(rows('gl'), [['傳票號碼', 'Doc', '傳票號碼_JE'], ['總帳日期', 'Date', '總帳日期_JE'],
    ['會計科目編號', 'Account', '會計科目編號_JE'], ['會計科目名稱', 'Name', '會計科目名稱_JE'], ['傳票摘要', 'Memo', '傳票摘要_JE'],
    ['借方金額', 'Debit', '傳票金額_JE'], ['貸方金額', 'Credit']]);
  assert.equal(list('gl').querySelectorAll('.mapping-table__report').at(-1).getAttribute('rowspan'), '2');
  assert.doesNotMatch(list('gl').textContent, /借方減去貸方/);
  assert.match(list('gl').querySelectorAll('.mapping-table__report').at(-1).getAttribute('title'), /借方減去貸方/);
  assert.equal(list('gl').querySelectorAll('tbody.mapping-table__group tr').length, 2);
  assert.equal(list('gl').querySelectorAll('thead th')[2].textContent, '底稿欄位名稱');
  assert.equal(list('gl').querySelectorAll('select, input').length, 0);
  f.press(toggle, 'tb');
  assert.deepEqual(rows('tb')[0], ['會計科目編號', 'TbAccount', '會計科目編號_TB']);
  assert.deepEqual(rows('tb')[2], ['年度變動金額', 'TbDebit', '試算表變動金額_TB']);
  assert.doesNotMatch(list('tb').textContent, /借方減去貸方/);
  assert.equal(list('tb').querySelectorAll('tbody.mapping-table__group').length, 0);
  f.press(toggle);
  assert.equal(list('gl').hidden, true);
  assert.equal(f.requests.length, sent);
});

test('mapping: the manual and automatic block uses the same half-width slash as its field name', () => {
  // 區塊標題「人工/自動分錄代碼」和欄位名稱「人工/自動分錄」都用半形斜線，區塊標題裡不出現全形斜線。
  const f = journey();
  const label = f.$$('tr.mapping-table__row').map(row => row.querySelector('.mapping-table__label').textContent.trim())
    .find(text => text.startsWith('人工'));
  assert.equal(label, '人工/自動分錄');
  assert.ok(f.legendGroup('人工/自動分錄代碼') !== null, 'the block title matches before a source is chosen');
  f.choose('select[data-mapping-key="isManual"]', 'Manual');
  assert.ok(f.legendGroup('人工/自動分錄代碼') !== null, 'and after a source is chosen');
  assert.ok(!f.$$('legend').some(legend => legend.textContent.includes('／')), 'no full-width slash in the block titles');
});

test('mapping: reading source values asks the backend for fifty values of the chosen column and shows reading, failure and retry', async () => {
  const f = journey({ draft: DUAL });
  f.choose('select[data-mapping-key="postingStatus"]', 'Posting');
  const posting = () => f.legendGroup('過帳狀態');
  f.press('[data-action="load-posting-profile"]');
  // 值、次數、空白數與是否截斷都由後端聚合，畫面只讀前 50 種。
  assert.deepEqual(plain(f.last('mappingValueProfile').payload),
    { dataset: 'gl', sourceColumn: 'Posting', limit: 50, comparisonValues: [], checkSourceValues: false });
  assert.match(posting().textContent, /讀取/, 'the block says it is reading until the reply');
  assert.ok(posting().querySelector('[data-posting-value]') === null);

  f.last('mappingValueProfile').reject(new Error('synthetic read failure'));
  await settleAll();
  assert.match(posting().textContent, /失敗/);
  const retry = posting().querySelector('[data-action="load-posting-profile"]');
  assert.ok(retry !== null, 'a failed read can be retried');
  retry.dispatch('click');
  assert.equal(f.sent('mappingValueProfile').length, 2, 'retry sends the read again');
  assert.deepEqual(plain(f.last('mappingValueProfile').payload),
    { dataset: 'gl', sourceColumn: 'Posting', limit: 50, comparisonValues: [], checkSourceValues: false });
  f.last('mappingValueProfile').resolve({ blankCount: 1, distinctCount: 2, truncated: false, values: [{ value: 'P', count: 5 }, { value: 'U', count: 2 }],
    comparisonGroups: [['P'], ['U']] });
  await settleAll();
  assert.deepEqual(posting().querySelectorAll('[data-posting-value]').map(box => box.getAttribute('data-posting-value')), ['P', 'U']);
  assert.ok(!/讀取來源值中/.test(posting().textContent));

  // 讀人工/自動分錄的來源值時，另外核對清單上的代碼有沒有出現在完整的來源裡，範圍不限於畫面上的 50 種。
  f.choose('select[data-mapping-key="isManual"]', 'Manual');
  f.press('[data-action="load-manual-profile"]');
  assert.deepEqual(plain(f.last('mappingValueProfile').payload),
    { dataset: 'gl', sourceColumn: 'Manual', limit: 50, comparisonValues: ['1', '0'], checkSourceValues: true });
});

test('mapping: a code added by hand is compared by the backend and then checked against the whole source with the same fifty-value limit', async () => {
  const f = journey({ draft: { ...DUAL, isManual: 'Manual' } });
  f.press('[data-action="load-manual-profile"]');
  f.last('mappingValueProfile').resolve({ blankCount: 0, distinctCount: 2, truncated: false, values: [{ value: '1', count: 3 }, { value: '0', count: 4 }],
    comparisonGroups: [['1'], ['0']], missingComparisonValues: [] });
  await settleAll();
  const before = f.sent('mappingValueProfile').length;
  f.press('[data-action="manual-entry-codes"]');
  f.type('[data-bind="automatic-code-add"]', 'X9');
  f.press('[data-action="add-code"][data-code-group="automatic"]');
  // 新代碼先只比對文字是否等價，不讀來源，送出畫面上已有的值加上新代碼。
  const comparison = f.sent('mappingValueProfile').slice(before);
  assert.equal(comparison.length, 1, 'one comparison request for the new code');
  assert.deepEqual(plain(comparison[0].payload),
    { dataset: 'gl', sourceColumn: 'Manual', comparisonOnly: true, comparisonValues: ['1', '0', 'X9'] });
  // 比對回來之前，逐值選項不能選，也不先猜歸類。
  f.press('[data-action="manual-entry-values"]');
  const pendingRadios = f.$$('[data-manual-assign]');
  assert.ok(pendingRadios.length > 0 && pendingRadios.every(radio => radio.disabled && !radio.checked), 'pending values cannot be chosen');
  assert.equal(f.need('.value-assign-list').getAttribute('aria-busy'), 'true');

  comparison[0].resolve({ comparisonGroups: [['1'], ['0'], ['X9']] });
  await settleAll();
  const presence = f.sent('mappingValueProfile').slice(before + 1);
  assert.equal(presence.length, 1, 'then one full-source presence check');
  assert.deepEqual(plain(presence[0].payload),
    { dataset: 'gl', sourceColumn: 'Manual', limit: 50, comparisonValues: ['X9'], checkSourceValues: true });
  assert.match(f.legendGroup('人工/自動分錄代碼').textContent, /核對/, 'the block says the codes are being checked');
  presence[0].resolve({ blankCount: 0, distinctCount: 2, truncated: false, values: [], comparisonGroups: [['X9']], missingComparisonValues: ['X9'] });
  await settleAll();
  f.press('[data-action="manual-entry-codes"]');
  const added = f.$$('[data-manual-code-edit]').find(input => input.value === 'X9');
  assert.ok(added !== undefined && /來源裡沒有/.test(added.parentElement.textContent), 'the missing code is marked next to its input');
  assert.ok(f.commitDisabled() === false, 'a missing code is a reminder, not a block');
});

test('mapping: a mapped posting status needs an accepted value or blank before confirming, and only then is its policy sent', async () => {
  const f = journey({ draft: DUAL });
  assert.ok(f.commitDisabled() === false, 'all required fields are mapped');
  f.choose('select[data-mapping-key="postingStatus"]', 'Posting');
  assert.ok(f.commitDisabled() === true, 'a posting column without an accepted value blocks confirming');
  // 確認鈕停用時，按鈕上方會列出還要補什麼。
  // 句子只比對意思。
  assert.match(f.problems(), /補/, 'the notice says something is still needed');
  assert.match(f.problems(), /過帳/);
  f.press('[data-action="load-posting-profile"]');
  f.last('mappingValueProfile').resolve({ blankCount: 2, distinctCount: 2, truncated: false, values: [{ value: 'P', count: 5 }, { value: 'U', count: 2 }],
    comparisonGroups: [['P'], ['U']] });
  await settleAll();
  f.tick('[data-posting-value="P"]', true);
  const posting = f.need('.map-options__posting');
  assert.ok(posting.querySelector('.value-option-list'));
  assert.equal(posting.querySelector('.value-chip__remove').getAttribute('data-remove-posting-value'), 'P');
  assert.ok(posting.querySelector('[data-option-bind="includeBlank"]'));
  assert.ok(f.commitDisabled() === false);
  assert.equal(f.problems(), '');
  f.press('[data-action="commit-gl"]');
  const first = plain(f.last('mappingCommitGl').payload);
  assertNoInternalKeys(first);
  assert.deepEqual(first, { mapping: { ...DUAL, postingStatus: 'Posting' }, amountMode: 'dual', approvalDateMode: 'unmapped',
    manualAutoPolicy: DEFAULT_MANUAL, rdeFields: [], postingStatusPolicy: { acceptedValues: ['P'], includeBlank: false } });
  f.last('mappingCommitGl').reject(new Error('synthetic'));
  await settleAll();

  // 只勾「空白也視為已過帳」也算有接受的值。
  f.tick('[data-posting-value="P"]', false);
  assert.ok(f.commitDisabled() === true);
  f.tick('[data-option-bind="includeBlank"]', true);
  assert.ok(f.commitDisabled() === false);

  // 取消指派過帳狀態欄後，就不再要求接受值，送出時也不帶這個政策。
  f.choose('select[data-mapping-key="postingStatus"]', '');
  assert.ok(f.commitDisabled() === false);
  f.press('[data-action="commit-gl"]');
  const second = plain(f.last('mappingCommitGl').payload);
  assert.ok(!Object.hasOwn(second, 'postingStatusPolicy'), 'no posting policy without a posting column');
  assert.deepEqual(second, { mapping: DUAL, amountMode: 'dual', approvalDateMode: 'unmapped', manualAutoPolicy: DEFAULT_MANUAL, rdeFields: [] });
});

test('mapping: manual and automatic codes each need a value unless one side is listed alone', async () => {
  const f = journey({ draft: { ...DUAL, isManual: 'Manual' } });
  assert.ok(f.commitDisabled() === false, 'the default codes 1 and 0 are enough');
  const commit = f.need('[data-action="commit-gl"]');
  const version = f.contentVersion();
  f.type('[data-manual-code-edit="automatic:0"]', '');
  assert.ok(commit.disabled === true, 'an empty automatic side blocks confirming at once');
  assert.match(f.problems(), /人工/);
  assert.match(f.problems(), /自動/);
  assert.equal(f.contentVersion(), version, 'typing a code does not rebuild the step');
  f.choose('[data-manual-mode]', 'automatic');
  assert.ok(f.commitDisabled() === false, 'listing only manual codes needs no automatic code');
  f.press('[data-action="commit-gl"]');
  assert.deepEqual(plain(f.last('mappingCommitGl').payload).manualAutoPolicy,
    { manualValues: ['1'], automaticValues: [], unlistedValueKind: 'automatic' });
  f.last('mappingCommitGl').reject(new Error('synthetic'));
  await settleAll();
  f.choose('[data-manual-mode]', 'manual');
  assert.ok(f.commitDisabled() === true, 'listing only automatic codes needs at least one automatic code');
  f.type('[data-bind="automatic-code-add"]', 'A');
  f.press('[data-action="add-code"][data-code-group="automatic"]');
  assert.ok(f.commitDisabled() === false);
});

test('mapping: whether two codes are the same comes from the backend comparison, not from JavaScript case rules', async () => {
  // 固定的 Unicode 案例證明 JS 的大寫展開和 .NET OrdinalIgnoreCase 不等價，所以代碼是否相同由後端比對決定。
  // 人工與自動代碼重疊也由後端在確認時判定，前端不另外擋下。
  for (const [groups, expected] of [[[['m'], ['M'], ['0']], 'none'], [[['m', 'M'], ['0']], 'manual']]) {
    const f = journey({ draft: { ...DUAL, isManual: 'Manual' } });
    f.type('[data-manual-code-edit="manual:0"]', 'm');
    f.press('[data-action="load-manual-profile"]');
    assert.deepEqual(plain(f.last('mappingValueProfile').payload).comparisonValues, ['m', '0']);
    f.last('mappingValueProfile').resolve({ blankCount: 0, distinctCount: 3, truncated: false,
      values: [{ value: 'm', count: 2 }, { value: 'M', count: 1 }, { value: '0', count: 4 }], comparisonGroups: groups, missingComparisonValues: [] });
    await settleAll();
    const chosen = f.$$('[data-manual-assign="M"]').find(radio => radio.checked);
    assert.ok(chosen !== undefined, 'the M row has a choice');
    assert.equal(chosen.value, expected, 'M follows the backend groups: ' + JSON.stringify(groups));
    // 同一個代碼同時列在人工與自動時，前端不會擋下，要到後端確認時才判定。
    f.press('[data-action="manual-entry-codes"]');
    f.type('[data-manual-code-edit="automatic:0"]', 'm');
    assert.ok(f.commitDisabled() === false, 'no second overlap gate in the frontend');
    f.press('[data-action="commit-gl"]');
    assert.deepEqual(plain(f.last('mappingCommitGl').payload).manualAutoPolicy, { manualValues: ['m'], automaticValues: ['m'] }, 'raw codes are sent unchanged');
  }
});

test('mapping: one source has one setting, without a second date selector, checkbox or bulk controls', () => {
  for (const ui of ['classic', 'grid']) {
    const f = journey({ ui, columns: [...Object.values(DUAL), 'Created'], draft: DUAL });
    const area = f.legendGroup('攸關資料元素欄位');
    assert.equal(area.querySelectorAll('select').length, 1);
    assert.equal(area.querySelectorAll('input[type="checkbox"], [data-action="select-all-rde"], [data-action="clear-all-rde"]').length, 0);
    const column = 'select[data-rde-column="Created"]';
    assert.equal(f.need(column).value, '');
    f.choose(column, 'createdDate');
    assert.equal(f.need(column).value, 'date');
    assert.equal(f.need('[data-rde-label="Created"]').value, '傳票建立日');
    assert.deepEqual(f.optionsNow().rdeFields, [{ sourceColumn: 'Created', label: '傳票建立日', valueType: 'date' }]);
    f.choose(column, '');
    assert.equal(f.$('[data-rde-label="Created"]'), null);
    assert.deepEqual(f.optionsNow().rdeFields, []);
  }
});

test('mapping: a new relevant data element field is sent without an id and the id from the backend is reused after renaming', async () => {
  const f = journey({ draft: DUAL });
  // 攸關資料元素只收使用者選取的來源欄。新欄一律不帶 fieldId，既有欄沿用後端發的識別碼。
  // 確認回應的設定會覆寫草稿，下一次確認才會沿用同一個身分，第五步的條件靠這個身分指到欄位。
  // 核心欄位用掉的來源欄不列入攸關資料元素候選。
  const candidates = () => f.$$('[data-rde-column]').map(box => box.getAttribute('data-rde-column'));
  assert.ok(!candidates().includes('Doc') && !candidates().includes('Debit'), 'core columns are not offered');
  assert.ok(candidates().includes('Dept') && candidates().includes('Region'));
  f.choose('[data-rde-column="Dept"]', 'text');
  const typeSelect = f.need('[data-rde-column="Dept"]');
  assert.deepEqual(typeSelect.querySelectorAll('option').map(option => option.getAttribute('value')), ['', 'text', 'date', 'amount', 'createdDate']);
  const typeLabels = typeSelect.querySelectorAll('option').map(option => option.textContent);
  assert.ok(/不使用/.test(typeLabels[0]) && /文字/.test(typeLabels[1]) && /日期/.test(typeLabels[2]) && /金額/.test(typeLabels[3]) &&
    typeLabels[4] === '傳票建立日', 'type names: ' + typeLabels.join('、'));
  assert.match(typeSelect.querySelector('option[value="createdDate"]').closest('optgroup').getAttribute('label'), /日期.*顯示名稱/);
  f.press('[data-action="commit-gl"]');
  const first = plain(f.last('mappingCommitGl').payload);
  assert.deepEqual(first.rdeFields, [{ sourceColumn: 'Dept', label: 'Dept', valueType: 'text' }], 'a new field never carries an id from the frontend');
  f.last('mappingCommitGl').resolve(commitReply({ rdeFields: [{ fieldId: 'rde.x', sourceColumn: 'Dept', label: 'Dept', valueType: 'text' }] }));
  await settleAll();
  f.timers.run();
  assert.ok(f.$('[data-action="remap-gl"]') !== null, 'the confirmed mapping folds into its summary');

  f.press('[data-action="remap-gl"]');
  f.type('[data-rde-label="Dept"]', '部門');
  f.press('[data-action="commit-gl"]');
  const second = plain(f.last('mappingCommitGl').payload);
  assertNoInternalKeys(second);
  assert.deepEqual(second.rdeFields, [{ sourceColumn: 'Dept', label: '部門', valueType: 'text', fieldId: 'rde.x' }], 'the backend id is reused');

  // 把攸關資料元素用的來源欄改配給核心欄位時，畫面會拿掉那個攸關資料元素欄位，以免送出後端一定會拒絕的草稿。
  f.last('mappingCommitGl').reject(new Error('synthetic'));
  await settleAll();
  f.choose('select[data-mapping-key="sourceModule"]', 'Dept');
  assert.deepEqual(f.optionsNow().rdeFields, []);
  assert.ok(!candidates().includes('Dept'));
});

// 改選原來的資料類型，或再選已經是傳票建立日的欄位，會收起確認提示並保留原來的設定。
test('mapping: returning to the original type or choosing an existing creation date dismisses the prompt', () => {
  const dept = { sourceColumn: 'Dept', label: '部門', valueType: 'text' };
  const created = { sourceColumn: 'Region', label: '傳票建立日', valueType: 'date' };
  for (const [next, fields] of [['', [dept]], ['Region', [dept, created]]]) {
    const f = journey({ draft: DUAL, options: { rdeFields: fields } });
    const prompt = () => f.$('[data-action="confirm-created-date"]');
    f.choose('[data-rde-column="Dept"]', 'createdDate');
    assert.ok(prompt() !== null, 'choosing a column that is another field asks first');
    assert.ok(prompt().closest('li').querySelector('[data-rde-column="Dept"]'));
    if (next) f.choose('[data-rde-column="Region"]', 'createdDate');
    else f.choose('[data-rde-column="Dept"]', 'text');
    assert.ok(prompt() === null, 'the prompt is gone after choosing ' + (next || 'the original type'));
    assert.ok(f.$('[data-action="cancel-created-date"]') === null, 'both buttons go with it');
    assert.deepEqual(f.optionsNow().rdeFields, fields, 'the fields are left as they were');
  }
});

test('mapping: editing a display name dismisses a pending creation date without replacing the input', () => {
  for (const edited of ['Dept', 'Region']) {
    const f = journey({ draft: DUAL });
    f.choose('[data-rde-column="Dept"]', 'amount');
    f.choose('[data-rde-column="Region"]', 'text');
    f.choose('[data-rde-column="Dept"]', 'createdDate');
    const confirm = f.need('[data-action="confirm-created-date"]');
    const selector = '[data-rde-label="' + edited + '"]';
    const input = f.need(selector);
    f.type(selector, 'Updated');
    assert.ok(f.need(selector) === input && f.dom.document.activeElement === input);
    assert.ok(!f.$('[data-action="confirm-created-date"]') && !f.$('[data-action="cancel-created-date"]'), 'expired prompt is removed');
    assert.equal(f.need('[data-rde-column="Dept"]').value, 'amount');
    confirm.dispatch('click');
    assert.equal(f.optionsNow().rdeFields[0].valueType, 'amount');
    assert.equal(f.optionsNow().rdeFields.find(field => field.sourceColumn === edited).label, 'Updated');
    f.choose('[data-rde-column="Dept"]', 'createdDate');
    f.press('[data-action="confirm-created-date"]');
    assert.equal(f.optionsNow().rdeFields[0].valueType, 'date');
  }
});

test('mapping: restoring the date type on a single creation date does not announce a second column', () => {
  const f = journey({ draft: DUAL, options: { rdeFields: [{ sourceColumn: 'Dept', label: '傳票建立日', valueType: 'text' }] } });
  f.choose('[data-rde-column="Dept"]', 'createdDate');
  const row = f.need('[data-action="confirm-created-date"]').closest('li');
  assert.doesNotMatch(row.textContent, /另一個/);
});

test('mapping: a debit or credit code is a typed value, not a source column, and does not hide that column from the extra fields', () => {
  // 借方代碼與貸方代碼都不佔用同名來源欄。
  const f = journey({ mode: 'side', draft: { voucherNumber: 'Doc', glDate: 'Date', accountNumber: 'Account', accountName: 'Name', description: 'Memo', amount: 'Amount', drCr: 'Side' } });
  f.type('input[data-mapping-key="drCrDebitCode"]', 'Dept');
  f.type('input[data-mapping-key="drCrCreditCode"]', 'Region');
  assert.ok(f.$('[data-rde-column="Dept"]') !== null && f.$('[data-rde-column="Region"]') !== null, 'typed codes do not use up source columns');
  assert.match(f.need('[data-action="select-all-rde"]').textContent, /未使用.*文字/);
  assert.match(f.need('[data-action="clear-all-rde"]').textContent, /清單.*不使用/);
  f.press('[data-action="select-all-rde"]');
  const selected = f.optionsNow().rdeFields.map(field => field.sourceColumn);
  assert.ok(selected.includes('Dept') && selected.includes('Region'));
});

test('mapping: source columns named like built-in object keys are still offered as extra fields', () => {
  // 「哪些來源欄已被核心配對用掉」用沒有原型的物件記錄，所以欄名剛好是 constructor 或 toString 時也不會被誤認成已用掉。
  const f = journey({ columns: [...GL_COLUMNS, 'constructor', 'toString', '__proto__'], draft: DUAL });
  const candidates = f.$$('[data-rde-column]').map(box => box.getAttribute('data-rde-column'));
  for (const column of ['constructor', 'toString', '__proto__']) assert.ok(candidates.includes(column), column + ' is offered');
  f.choose('[data-rde-column="constructor"]', 'text');
  f.choose('select[data-mapping-key="sourceModule"]', 'Dept');
  assert.deepEqual(f.optionsNow().rdeFields.map(field => field.sourceColumn), ['constructor'], 'mapping another column keeps the field');
});

test('mapping: the list and the grid agree on the reason and on whether confirm can be pressed in three states', () => {
  const states = [
    { name: 'missing required', mode: 'dual', draft: { voucherNumber: 'Doc' } },
    { name: 'settings incomplete', mode: 'side', draft: { voucherNumber: 'Doc', glDate: 'Date', accountNumber: 'Account', accountName: 'Name', description: 'Memo', amount: 'Amount', drCr: 'Side' } },
    { name: 'complete', mode: 'side', draft: { voucherNumber: 'Doc', glDate: 'Date', accountNumber: 'Account', accountName: 'Name', description: 'Memo', amount: 'Amount', drCr: 'Side', drCrDebitCode: 'D' } }
  ];
  for (const state of states) {
    const seen = {};
    for (const ui of ['classic', 'grid']) {
      const f = journey({ ui, mode: state.mode, draft: state.draft });
      // 兩種介面各讀自己的必填標示，表格上方那一行的字兩邊相同。
      seen[ui] = { disabled: f.commitDisabled(), problems: f.problems(), required: f.requiredItems(), title: f.need('.map-required__title').textContent };
    }
    assert.deepEqual(seen.grid, seen.classic, state.name + ': both views agree');
    const view = seen.classic;
    if (state.name === 'missing required') {
      assert.ok(view.disabled === true);
      assert.deepEqual(view.required.filter(item => !item.done).map(item => item.label), ['總帳日期', '會計科目編號', '會計科目名稱', '傳票摘要', '借方金額', '貸方金額'],
        'the list names every missing required field');
      assert.match(view.title, /6/);
    } else if (state.name === 'settings incomplete') {
      assert.ok(view.disabled === true);
      assert.ok(view.required.every(item => item.done));
      assert.match(view.problems, /借方代碼|貸方代碼/, 'the reason points to the missing code');
    } else {
      assert.ok(view.disabled === false);
      assert.equal(view.problems, '');
    }
  }
});

test('mapping: switching the amount format prunes fields the new format does not use in a single redraw', () => {
  // 換金額欄位格式時，清掉不適用的欄位與換格式是同一個操作，只重繪一次。
  // 整段重繪兩次會讓選取一閃而過。
  const f = journey({ draft: { ...DUAL, isManual: 'Manual' } });
  const version = f.contentVersion();
  const radio = f.need('input[name="mode-gl"][value="signed"]');
  radio.checked = true; radio.dispatch('change');
  assert.equal(f.contentVersion(), version + 1, 'one redraw for one click');
  assert.equal(f.store.getState().mapping.gl.amountMode, 'signed');
  const draft = f.draftNow();
  assert.ok(!('debitAmount' in draft) && !('creditAmount' in draft), 'debit and credit columns are pruned');
  assert.equal(draft.isManual, 'Manual', 'fields shared by both formats stay');
  assert.deepEqual(f.requiredItems().filter(item => !item.done).map(item => item.label), ['金額']);
});

test('mapping: approval date has a single source choice; clearing the source means no approval date and old contradictions block confirming', async () => {
  // 指定來源欄就會切換模式，來源欄與模式由同一次 Store 更新一起改，所以不會互相矛盾。兩種介面共用完整的適用欄位。
  // 核准日只有一個下拉，選了來源欄就代表核准日由來源欄提供。
  // 這裡核對清掉來源欄後回到「沒有核准日」，以及舊草稿互相矛盾時擋下確認。取消變更在後面的測試核對。
  const grid = journey({ ui: 'grid', draft: DUAL });
  grid.choose('select[data-map-col="Approve"]', 'approvalDate');
  assert.equal(grid.optionsNow().approvalDateMode, 'mapped');
  grid.choose('select[data-map-col="Approve"]', '');
  assert.equal(grid.optionsNow().approvalDateMode, 'unmapped', 'clearing the source column means no approval date');
  assert.ok(grid.commitDisabled() === false);
  grid.press('[data-action="commit-gl"]');
  const payload = plain(grid.last('mappingCommitGl').payload);
  assert.equal(payload.approvalDateMode, 'unmapped');
  assert.ok(!('approvalDate' in payload.mapping));

  // 簡易清單只有一個核准日下拉，依序核對選來源欄、改選與總帳日期相同，以及重新匯入後來源欄不見。
  const list = journey({ draft: DUAL });
  // 傳票核准日那一列只有一個控制項，選項是「沒有核准日」、與總帳日期相同，以及每一個來源欄。
  // 選項文字只比對意思（GL_APPROVAL_DATE_MODES 的標籤）。
  const approvalRow = list.$$('tr.mapping-table__row').find(row => row.querySelector('.mapping-table__label').textContent.includes('傳票核准日'));
  assert.ok(approvalRow !== undefined, 'the list has an approval date row');
  assert.equal(approvalRow.querySelectorAll('select, input').length, 1, 'approval date is set through one control');
  assert.equal(list.$$('[data-mapping-key="approvalDate"]').length, 1, 'no second control writes the approval date source');
  const choiceLabels = list.need('[data-approval-choice]').querySelectorAll('option').map(option => option.textContent);
  assert.equal(choiceLabels.length, 2 + GL_COLUMNS.length);
  assert.ok(choiceLabels.slice(0, 2).some(label => /總帳日期/.test(label)), 'the dropdown offers the same date as the posting date: ' + choiceLabels.slice(0, 2).join('、'));
  assert.deepEqual(choiceLabels.slice(2), GL_COLUMNS, 'and every source column');
  list.choose('[data-approval-choice]', 'column:Approve');
  assert.deepEqual([list.optionsNow().approvalDateMode, list.draftNow().approvalDate], ['mapped', 'Approve']);
  assert.equal(list.need('[data-approval-choice]').value, 'column:Approve');
  list.choose('[data-approval-choice]', 'mode:sameAsGlDate');
  assert.deepEqual([list.optionsNow().approvalDateMode, list.draftNow().approvalDate], ['sameAsGlDate', undefined]);
  list.choose('[data-approval-choice]', 'column:Approve');
  list.store.setImportResult('gl', { batchId: 'gl-2', columns: GL_COLUMNS.filter(column => column !== 'Approve'), rowCount: 3 });
  assert.deepEqual([list.optionsNow().approvalDateMode, list.draftNow().approvalDate], ['unmapped', undefined], 'a dropped source column also means no approval date');
  assert.ok(list.commitDisabled() === false);

  // 舊草稿的核准日設定互相矛盾時，確認前就指出要改哪一項（後端仍會拒絕）。
  const contradictions = [
    { approvalDateMode: 'sameAsGlDate', mapping: { ...DUAL, approvalDate: 'Approve' } },
    { approvalDateMode: 'unmapped', mapping: { ...DUAL, approvalDate: 'Approve' } },
    { approvalDateMode: 'mapped', mapping: DUAL }
  ];
  for (const old of contradictions) {
    const f = journey();
    f.window.JetUi.applyLoadedProject({ project: { projectId: 'old-draft', currentStep: 2 },
      importState: { gl: { batchId: 'gl-old', columns: GL_COLUMNS, rowCount: 3 } },
      mapping: { gl: { mapping: old.mapping, amountMode: 'dual', approvalDateMode: old.approvalDateMode, committedUtc: '2025-12-31T00:00:00Z' } } },
    { stayOnCurrentStep: true });
    f.press('[data-action="remap-gl"]');
    assert.ok(f.commitDisabled() === true, old.approvalDateMode + ': the contradiction blocks confirming');
    assert.match(f.problems(), /核准日/, old.approvalDateMode + ': the reason names the approval date');
  }
});

// 已確認配對的來源表，只把配到金額位置的來源欄靠右，數值照原樣顯示。整欄都是數字的科目欄照樣靠左。
// 還沒確認的草稿表全部靠左。
test('mapping: the confirmed source table aligns only the columns mapped to amounts to the right and keeps the values as imported', async () => {
  const f = journey();
  f.window.JetUi.applyLoadedProject({ project: { projectId: 'aligned', currentStep: 2 },
    importState: { gl: { batchId: 'gl-n', columns: GL_COLUMNS, rowCount: 1 } },
    mapping: { gl: { mapping: DUAL, amountMode: 'dual', approvalDateMode: 'unmapped', committedUtc: '2025-12-31T00:00:00Z' } } },
  { stayOnCurrentStep: true });
  await settleAll();
  const row = ['JV-1', '2025-03-01', '6206', '郵電費', '電話費', '8640', '0', '', '', '', '', '', '管理部', '北區'];
  f.last('queryDataPreview').resolve({ columns: GL_COLUMNS, rows: [row], totalCount: 1 }); await settleAll();
  const cells = f.$$('.map-grid tbody tr')[0].querySelectorAll('td');
  assert.deepEqual(cells.map(cell => cell.classList.contains('num')),
    GL_COLUMNS.map(column => column === 'Debit' || column === 'Credit'));
  assert.equal(cells[5].textContent, '8640', 'the source value stays as imported');
  f.press('[data-action="remap-gl"]'); await settleAll();
  assert.ok(f.$$('.map-grid tbody td.num').length === 0, 'the draft table keeps every column on the left');
});

// 配對完成後一律寫「已確認配對」，不寫「完成於」。
// 科目分類在 GL 確認配對前的提示也用同一個說法。
test('mapping: the confirmed summary and the classification gate both say the mapping was confirmed', () => {
  const f = journey();
  f.window.JetUi.applyLoadedProject({ project: { projectId: 'confirmed', currentStep: 2 },
    importState: { gl: { batchId: 'gl-c', columns: GL_COLUMNS, rowCount: 3 } },
    mapping: { gl: { mapping: DUAL, amountMode: 'dual', approvalDateMode: 'unmapped', committedUtc: '2025-12-31T00:00:00Z' } } },
  { stayOnCurrentStep: true });
  const status = f.need('.mapping-summary__status').textContent;
  assert.match(status, /^已確認配對/);
  assert.doesNotMatch(status, /完成於/);
  assert.equal(f.window.JetUi.accountMappingEditor.html(f.store.getState(), false),
    '<p class="rule-card__gate">GL 尚未確認配對</p>');
});

// 重新開啟案件後，GL 與 TB 的摘要照樣寫出確認配對時的筆數。後端沒有給筆數時不寫。
test('mapping: reopening a case keeps the confirmed row counts in the GL and TB summaries', () => {
  const f = journey();
  const open = counts => f.window.JetUi.applyLoadedProject({ project: { projectId: 'reopened', currentStep: 2 },
    importState: { gl: { batchId: 'gl-r', columns: GL_COLUMNS, rowCount: 30496 }, tb: { batchId: 'tb-r', columns: ['Code', 'Name', 'Change'], rowCount: 200 } },
    mapping: { gl: { mapping: DUAL, amountMode: 'dual', approvalDateMode: 'unmapped', committedUtc: '2025-12-31T00:00:00Z', ...(counts && { projectedRowCount: 30496 }) },
      tb: { mapping: { accountNumber: 'Code', accountName: 'Name', changeAmount: 'Change' }, changeMode: 'direct', committedUtc: '2025-12-31T00:00:00Z', ...(counts && { projectedRowCount: 200 }) } } },
  { stayOnCurrentStep: true });
  const facts = kind => f.body().querySelector('[data-bind="mapping-' + kind + '"]').querySelector('.mapping-summary__facts').textContent;
  open(true);
  assert.match(facts('gl'), /共 30,496 筆/); assert.match(facts('tb'), /共 200 筆/);
  open(false);
  assert.doesNotMatch(facts('gl') + facts('tb'), /筆/);
});

// 確認配對後標題自己一行，狀態另起一行。重新配對時「下一步」改成次要按鈕，取消後恢復。
test('mapping: the confirmed state sits below its own title, and editing the mapping makes the next step secondary', () => {
  const f = usageJourneyFixture('mapping', { redraw: true });
  f.store.setImportResult('gl', { batchId: 'gl', columns: GL_COLUMNS, rowCount: 3 });
  f.store.replaceMappingDraft('gl', DUAL);
  f.store.setMappingCommitted('gl', { mapping: DUAL, mode: 'dual', projectedRowCount: 3 });
  const next = () => f.$('[data-action="step-next"]');
  const status = f.$('.mapping-summary__status');
  assert.match(status.textContent, /已確認配對/);
  assert.equal(status.parentElement.querySelector('.mapping-section__title'), null, 'the title is not on the status line');
  assert.equal(next().classList.contains('btn--ghost'), false);
  f.click('[data-action="remap-gl"]');
  assert.equal(next().classList.contains('btn--ghost'), true);
  assert.equal(next().disabled, false);
  f.click('[data-action="restore-gl"]');
  assert.equal(next().classList.contains('btn--ghost'), false);
});

test('mapping: the confirmed GL mapping keeps the available fields the backend sends when the case opens and when the mapping is confirmed', async () => {
  const f = journey();
  const onOpen = ['voucherNumber', 'lineItem', 'glDate', 'accountNumber', 'accountName', 'description', 'amount'];
  f.window.JetUi.applyLoadedProject({ project: { projectId: 'available', currentStep: 2 },
    importState: { gl: { batchId: 'gl-a', columns: GL_COLUMNS, rowCount: 3 } },
    mapping: { gl: { mapping: DUAL, amountMode: 'dual', approvalDateMode: 'unmapped', committedUtc: '2025-12-31T00:00:00Z', availableGlFields: onOpen } } },
  { stayOnCurrentStep: true });
  assert.deepEqual(plain(f.store.getState().mapping.gl.committed).availableGlFields, onOpen);
  const onConfirm = ['voucherNumber', 'lineItem', 'glDate', 'approvalDate', 'accountNumber', 'accountName', 'description', 'amount'];
  f.press('[data-action="remap-gl"]');
  f.press('[data-action="commit-gl"]');
  f.last('mappingCommitGl').resolve(commitReply({ availableGlFields: onConfirm }));
  await settleAll();
  assert.deepEqual(plain(f.store.getState().mapping.gl.committed).availableGlFields, onConfirm);
});

// GL 中每一筆都有值的欄位也由後端算好，開啟案件與確認配對的回應都帶 neverBlankGlFields。
// 畫面原樣存進已確認的配對，第五步照它收起「空白」的選項。測試裡的清單照後端在這些情況下會送的內容寫死。
test('mapping: the confirmed GL mapping keeps the never-blank fields the backend sends when the case opens and when the mapping is confirmed', async () => {
  const f = journey();
  const onOpen = ['lineItem', 'glDate', 'amount'];
  f.window.JetUi.applyLoadedProject({ project: { projectId: 'never-blank', currentStep: 2 },
    importState: { gl: { batchId: 'gl-a', columns: GL_COLUMNS, rowCount: 3 } },
    mapping: { gl: { mapping: DUAL, amountMode: 'dual', approvalDateMode: 'unmapped', committedUtc: '2025-12-31T00:00:00Z', neverBlankGlFields: onOpen } } },
  { stayOnCurrentStep: true });
  assert.deepEqual(plain(f.store.getState().mapping.gl.committed).neverBlankGlFields, onOpen);
  assert.equal(f.window.JetUi.neverBlankGlField(f.store.getState(), 'amount'), true);
  assert.equal(f.window.JetUi.neverBlankGlField(f.store.getState(), 'approvalDate'), false);
  const onConfirm = ['lineItem', 'glDate', 'approvalDate', 'amount'];
  f.press('[data-action="remap-gl"]');
  f.press('[data-action="commit-gl"]');
  f.last('mappingCommitGl').resolve(commitReply({ neverBlankGlFields: onConfirm }));
  await settleAll();
  assert.deepEqual(plain(f.store.getState().mapping.gl.committed).neverBlankGlFields, onConfirm);
  assert.equal(f.window.JetUi.neverBlankGlField(f.store.getState(), 'approvalDate'), true);
});

test('mapping: cancelling changes restores a separate copy of the confirmed settings', () => {
  const f = journey();
  f.window.JetUi.applyLoadedProject({ project: { projectId: 'restore', currentStep: 2 },
    importState: { gl: { batchId: 'gl-r', columns: GL_COLUMNS, rowCount: 3 } },
    mapping: { gl: { mapping: { ...DUAL, isManual: 'Manual' }, amountMode: 'dual', approvalDateMode: 'unmapped',
      manualAutoPolicy: { manualValues: ['1'], automaticValues: ['0'], blankValueKind: 'reject' }, committedUtc: '2025-12-31T00:00:00Z' } } },
  { stayOnCurrentStep: true });
  const confirmed = plain(f.store.getState().mapping.gl.committed.options);
  const summary = () => f.need('[data-bind="gl-committed-options"]').textContent;
  assert.match(summary(), /先補齊/);
  for (const blank of ['automatic', 'manual']) {
    f.press('[data-action="remap-gl"]');
    f.choose('[data-manual-blank]', blank);
    assert.ok(f.$('[data-bind="mapping-banner-gl"]') !== null && /修改/.test(f.need('[data-bind="mapping-banner-gl"]').textContent),
      blank + ': the edit is shown as a change to the confirmed mapping');
    f.press('[data-action="restore-gl"]');
    assert.ok(f.$('[data-action="remap-gl"]') !== null, blank + ': cancelling returns to the summary');
    assert.match(summary(), /先補齊/, blank + ': the summary still shows the confirmed blank handling');
    assert.deepEqual(plain(f.store.getState().mapping.gl.committed.options), confirmed, blank + ': the confirmed settings are untouched');
    assert.deepEqual(f.optionsNow(), confirmed);
  }
});

test('mapping: a failed confirm is shown in place, and typing afterwards marks it as changed without rebuilding', async () => {
  const f = journey({ mode: 'side', draft: { voucherNumber: 'Doc', glDate: 'Date', accountNumber: 'Account', accountName: 'Name', description: 'Memo', amount: 'Amount', drCr: 'Side', drCrDebitCode: 'D' } });
  f.press('[data-action="commit-gl"]');
  // 後端沒有附原因時的句子。
  f.last('mappingCommitGl').reject(Object.assign(new Error(''), { code: 'mapping_failed' }));
  await settleAll();
  const error = () => f.need('[data-bind="mapping-commit-error-gl"]');
  assert.ok(error().textContent.includes('配對未完成：請再試一次'));
  assert.equal(error().getAttribute('role'), 'alert');
  // 確認欄位配對這類已經有就地錯誤框的操作，不會再另外顯示步驟提示框。
  assert.ok(f.store.getState().operationFailure === null, 'no extra step notice for a mapping failure');

  f.press('[data-action="commit-gl"]');
  f.last('mappingCommitGl').reject(Object.assign(new Error('有 2 列的值無法讀取，本次配對未儲存。 第 3 列：借貸別是空白。'), {
    details: [{ sourceColumn: 'Side', reasonCode: 'dc_blank', message: '第 3 列：借貸別是空白。' }] }));
  await settleAll();
  // 修改設定後，上次的各組錯誤與「前往設定」都保留，只改標成上次確認時的問題，不會整份清掉。
  assert.ok(f.$('[data-bind="mapping-commit-error-gl"] [data-focus-mapping-field="drCr"]') !== null, 'the problem has a jump to its setting');
  assert.ok(!/已修改/.test(error().textContent));
  const commit = f.need('[data-action="commit-gl"]');
  const version = f.contentVersion();
  f.type('input[data-mapping-key="drCrDebitCode"]', 'DR');
  assert.match(error().textContent, /已修改/, 'typing marks the shown problems as from before the change');
  assert.match(error().textContent, /上次確認時的問題/);
  assert.ok(error().textContent.includes('第 3 列'), 'the last problems stay visible');
  assert.equal(f.contentVersion(), version, 'typing does not rebuild the step');
  assert.ok(f.need('[data-action="commit-gl"]') === commit, 'the confirm button is the same node');
});

/* ---- 第三步重繪、焦點、捲動與連續輸入 ------------------------------------ */

test('redraw: choosing a column redraws once, updates the required list and confirm, and keeps focus on the new select, also after remap', async () => {
  // 必填標示、「確認配對」能不能按，以及過帳等設定區都依草稿顯示，所以選欄後一定要重繪。如果只在輸入框或已確認時才重繪，
  // 全新草稿用下拉選欄時不會重繪，右側的必填檢查就會延遲，所以全新草稿與按「重新配對」之後兩輪都測。
  const f = journey();
  const order = Object.entries(DUAL);
  for (const [index, [key, column]] of order.entries()) {
    const version = f.contentVersion();
    const old = f.choose('select[data-mapping-key="' + key + '"]', column);
    assert.equal(f.contentVersion(), version + 1, key + ': a fresh draft redraws on every choice');
    const fresh = f.need('select[data-mapping-key="' + key + '"]');
    assert.ok(fresh !== old, key + ': the step was rebuilt');
    assert.ok(f.dom.document.activeElement === fresh, key + ': focus moved to the rebuilt select');
    assert.equal(fresh.value, column);
    const pending = f.requiredItems().filter(item => !item.done).length;
    assert.equal(pending, order.length - index - 1, key + ': the required list follows the draft');
    assert.ok(f.commitDisabled() === (pending > 0), key + ': confirm follows the required list');
  }
  f.press('[data-action="commit-gl"]');
  f.last('mappingCommitGl').resolve(commitReply());
  await settleAll();
  f.timers.run();
  f.press('[data-action="remap-gl"]');
  f.timers.run();
  const version = f.contentVersion();
  f.choose('select[data-mapping-key="accountName"]', '');
  assert.equal(f.contentVersion(), version + 1, 'after remap a choice still redraws');
  assert.ok(f.dom.document.activeElement === f.need('select[data-mapping-key="accountName"]'));
  assert.deepEqual(f.requiredItems().filter(item => !item.done).map(item => item.label), ['會計科目名稱']);
  assert.ok(f.commitDisabled() === true);
  assert.match(f.need('[data-bind="mapping-banner-gl"]').textContent, /修改/);

  // 對照表格的表頭下拉也一樣。
  const grid = journey({ ui: 'grid' });
  const version2 = grid.contentVersion();
  const old = grid.choose('select[data-map-col="Doc"]', 'voucherNumber');
  assert.equal(grid.contentVersion(), version2 + 1);
  const fresh = grid.need('select[data-map-col="Doc"]');
  assert.ok(fresh !== old && grid.dom.document.activeElement === fresh);
  assert.ok(grid.requiredItems().find(item => item.label === '傳票號碼').done);
});

test('redraw: the grid and list keep their scroll positions when a column is chosen', () => {
  // 捲動位置由 renderContent 依 data-preserve-scroll 統一還原。
  const grid = journey({ ui: 'grid', tb: TB_COLUMNS });
  grid.need('.map-grid-wrap').scrollLeft = 300;
  grid.need('.map-grid-wrap', 'tb').scrollLeft = 80;
  const old = grid.need('.map-grid-wrap');
  grid.choose('select[data-map-col="Doc"]', 'voucherNumber');
  assert.ok(grid.need('.map-grid-wrap') !== old, 'the grid was rebuilt');
  assert.equal(grid.need('.map-grid-wrap').scrollLeft, 300, 'GL grid keeps its horizontal position');
  assert.equal(grid.need('.map-grid-wrap', 'tb').scrollLeft, 80, 'TB grid keeps its horizontal position');

  const list = journey();
  list.need('.mapping-table-wrap').scrollTop = 120;
  const before = list.need('.mapping-table-wrap');
  list.choose('select[data-mapping-key="voucherNumber"]', 'Doc');
  assert.ok(list.need('.mapping-table-wrap') !== before);
  assert.equal(list.need('.mapping-table-wrap').scrollTop, 120, 'the list keeps its vertical position');
});

test('redraw: focus goes back only to a control that is still the only one of its kind', async () => {
  // 沒標 data-focus-key 的控制項，重繪後也會放回焦點，條件是重繪前後都只有一個控制項符合這個身分。同名的控制項有好幾個時不猜。
  // 文字選取與輸入法組字的還原由 frontend-mapping.test.cjs 的「content refresh preserves text selection…」等測試核對。
  // 組字期間換步驟的情形另見本檔的 input method 測試。
  const f = journey({ mode: 'side', draft: { voucherNumber: 'Doc', glDate: 'Date', accountNumber: 'Account', accountName: 'Name', description: 'Memo', amount: 'Amount', drCr: 'Side', drCrDebitCode: 'D' } });
  // 確認鈕沒有 data-focus-key，但畫面上只有一個，所以重繪後放回新的確認鈕。
  const commit = f.need('[data-action="commit-gl"]');
  commit.focus();
  f.store.touch();
  const fresh = f.need('[data-action="commit-gl"]');
  assert.ok(fresh !== commit && f.dom.document.activeElement === fresh, 'the only confirm button gets focus back');

  // 確認失敗且同一個來源欄有兩組問題時，會有兩個一樣的「前往設定」。焦點在其中一個時，重繪後不猜是哪一個。
  const twoProblems = () => Object.assign(new Error('有 2 列的值無法讀取。 第 3 列：A 第 4 列：B'), {
    details: [{ sourceColumn: 'Amount', reasonCode: 'invalid_amount', message: '第 3 列：A' }, { sourceColumn: 'Amount', reasonCode: 'invalid_amount', message: '第 4 列：B' }] });
  f.press('[data-action="commit-gl"]');
  f.last('mappingCommitGl').reject(twoProblems());
  await settleAll();
  const jumps = f.$$('[data-bind="mapping-commit-error-gl"] [data-focus-mapping-field]');
  assert.equal(jumps.length, 2);
  jumps[0].focus();
  f.store.touch();
  const after = f.$$('[data-bind="mapping-commit-error-gl"] [data-focus-mapping-field]');
  assert.equal(after.length, 2);
  assert.ok(!after.includes(f.dom.document.activeElement), 'two identical buttons: focus is not guessed');

  // 問題只有一組時「前往設定」是唯一的。等待下一次確認時焦點停在它上面，如果回來兩組一樣的問題，同樣不猜。
  const g = journey({ mode: 'side', draft: { voucherNumber: 'Doc', glDate: 'Date', accountNumber: 'Account', accountName: 'Name', description: 'Memo', amount: 'Amount', drCr: 'Side', drCrDebitCode: 'D' } });
  g.press('[data-action="commit-gl"]');
  g.last('mappingCommitGl').reject(Object.assign(new Error('有 1 列的值無法讀取。 第 3 列：A'), {
    details: [{ sourceColumn: 'Amount', reasonCode: 'invalid_amount', message: '第 3 列：A' }] }));
  await settleAll();
  g.press('[data-action="commit-gl"]');
  const single = g.need('[data-bind="mapping-commit-error-gl"] [data-focus-mapping-field]');
  single.focus();
  g.last('mappingCommitGl').reject(twoProblems());
  await settleAll();
  const now = g.$$('[data-bind="mapping-commit-error-gl"] [data-focus-mapping-field]');
  assert.equal(now.length, 2);
  assert.ok(!now.includes(g.dom.document.activeElement), 'a control that became one of two identical ones is not guessed');

  // 反過來的情形是焦點在兩個一樣的「前往設定」其中一個，等待時回來只剩一組問題。重繪前就分不出是哪一個，所以重繪後也不交給剩下的那一個。
  const h = journey({ mode: 'side', draft: SIDE_DONE });
  h.press('[data-action="commit-gl"]');
  h.last('mappingCommitGl').reject(twoProblems());
  await settleAll();
  h.press('[data-action="commit-gl"]');
  const pair = h.$$('[data-bind="mapping-commit-error-gl"] [data-focus-mapping-field]');
  assert.equal(pair.length, 2);
  pair[0].focus();
  h.last('mappingCommitGl').reject(Object.assign(new Error('有 1 列的值無法讀取。 第 3 列：A'), {
    details: [{ sourceColumn: 'Amount', reasonCode: 'invalid_amount', message: '第 3 列：A' }] }));
  await settleAll();
  const remaining = h.$$('[data-bind="mapping-commit-error-gl"] [data-focus-mapping-field]');
  assert.equal(remaining.length, 1);
  assert.ok(h.dom.document.activeElement !== remaining[0], 'focus on one of two identical buttons is not handed to the one left');
});

test('redraw: switching between typing codes and choosing source values keeps focus on the switch button', async () => {
  // 切換按鈕的動作與文字會跟著換，焦點仍要回到同一個按鈕（重繪後由 data-focus-key 認出它）。
  const f = journey({ draft: { ...DUAL, isManual: 'Manual' } });
  f.press('[data-action="load-manual-profile"]');
  f.last('mappingValueProfile').resolve({ blankCount: 0, distinctCount: 2, truncated: false, values: [{ value: '1', count: 3 }, { value: '0', count: 4 }],
    comparisonGroups: [['1'], ['0']], missingComparisonValues: [] });
  await settleAll();
  // 先跑完開場時排進佇列的焦點安排（步驟標題），之後的焦點變化才是切換造成的。
  f.timers.run();
  const switcher = () => f.need('.map-options__entry-tools button');
  const labels = [];
  for (let round = 0; round < 2; round++) {
    const before = switcher();
    labels.push(before.textContent);
    before.focus();
    before.dispatch('click');
    f.timers.run();
    const after = switcher();
    assert.ok(after !== before, 'round ' + round + ': the block was redrawn');
    assert.notEqual(after.textContent, before.textContent, 'round ' + round + ': the button now offers the other way');
    assert.ok(f.dom.document.activeElement === after, 'round ' + round + ': focus stays on the switch button');
  }
  assert.ok(labels.some(label => /輸入/.test(label)) && labels.some(label => /來源值/.test(label)), 'the two ways: ' + labels.join('、'));
});

test('redraw: clearing a field name blocks confirm with a reason in place, and naming it again unblocks it', () => {
  // 攸關資料元素名稱是連續輸入的例外。名稱是否空白會改變確認鈕與待補提示，所以輸入時就地更新，但不重建整步。句子只比對意思。
  const f = journey({ mode: 'side', draft: SIDE_DONE, options: { rdeFields: [{ sourceColumn: 'Dept', label: 'Dept', valueType: 'text' }] } });
  const commit = f.need('[data-action="commit-gl"]');
  const input = f.need('[data-rde-label="Dept"]');
  const version = f.contentVersion();
  assert.ok(commit.disabled === false);
  f.type('[data-rde-label="Dept"]', '  ');
  assert.ok(commit.disabled === true, 'a blank name blocks confirming at once');
  assert.match(f.problems(), /名稱/, 'the notice says a name is missing');
  assert.doesNotMatch(f.problems(), /勾選/);
  f.type('[data-rde-label="Dept"]', '部門');
  assert.ok(commit.disabled === false, 'a name unblocks confirming');
  assert.equal(f.problems(), '');
  assert.equal(f.contentVersion(), version, 'typing does not rebuild the step');
  assert.ok(f.need('[data-rde-label="Dept"]') === input && f.need('[data-action="commit-gl"]') === commit);
});

test('redraw: typing a debit code or a field name and pressing confirm without leaving the box sends exactly once', async () => {
  // 貸方代碼輸入框改值後直接用滑鼠點確認鈕，第一次就要送出，攸關資料元素名稱也一樣。
  // 兩者輸入時就地更新，失焦也不重建整步，確認鈕才不會在按下與放開之間被換掉。
  for (const target of ['literal', 'rde']) {
    const f = journey({ mode: 'side', draft: { voucherNumber: 'Doc', glDate: 'Date', accountNumber: 'Account', accountName: 'Name', description: 'Memo', amount: 'Amount', drCr: 'Side', drCrDebitCode: 'D' },
      options: { rdeFields: [{ sourceColumn: 'Dept', label: 'Dept', valueType: 'text' }] } });
    const selector = target === 'literal' ? 'input[data-mapping-key="drCrCreditCode"]' : '[data-rde-label="Dept"]';
    const commit = f.need('[data-action="commit-gl"]');
    const version = f.contentVersion();
    const input = f.need(selector);
    input.focus();
    for (const text of [' C', ' Cr', ' Cr ']) { input.value = text; input.dispatch('input'); }
    // 滑鼠按下確認鈕時，輸入框會先失焦，接著觸發 change，這段期間不能重建整步。
    for (const type of ['blur', 'focusout', 'change']) input.dispatch(type);
    f.timers.run();
    assert.equal(f.contentVersion(), version, target + ': continuous typing and leaving the box do not rebuild the step');
    assert.ok(f.need('[data-action="commit-gl"]') === commit && commit.isConnected, target + ': the confirm button is the same node on screen');
    assert.ok(f.need(selector) === input, target + ': the input is the same node');
    if (target === 'literal') assert.equal(input.value, 'Cr', 'change trims the shown value to what the draft keeps');
    commit.dispatch('click');
    await settleAll();
    assert.equal(f.sent('mappingCommitGl').length, 1, target + ': one click sends one confirm');
    const payload = plain(f.last('mappingCommitGl').payload);
    if (target === 'literal') assert.equal(payload.mapping.drCrCreditCode, 'Cr');
    else assert.deepEqual(payload.rdeFields, [{ sourceColumn: 'Dept', label: 'Cr', valueType: 'text' }]);
  }
});

test('redraw: typing a code after remap shows and hides the changed-mapping notice in place', async () => {
  const f = journey({ mode: 'side', draft: SIDE_DONE });
  f.press('[data-action="commit-gl"]');
  f.last('mappingCommitGl').resolve(commitReply());
  await settleAll();
  f.timers.run();
  f.press('[data-action="remap-gl"]');
  f.timers.run();
  assert.ok(f.$('[data-bind="mapping-banner-gl"]') === null, 'nothing has changed yet');
  const commit = f.need('[data-action="commit-gl"]');
  const input = f.need('input[data-mapping-key="drCrDebitCode"]');
  const version = f.contentVersion();
  f.type('input[data-mapping-key="drCrDebitCode"]', 'DR');
  assert.match(f.need('[data-bind="mapping-banner-gl"]').textContent, /修改/, 'the notice appears while typing');
  assert.ok(commit.disabled === false && f.need('[data-action="commit-gl"]') === commit, 'the confirm button stays the same node');
  f.type('input[data-mapping-key="drCrDebitCode"]', 'D');
  assert.ok(f.$('[data-bind="mapping-banner-gl"]') === null, 'typing the confirmed code back removes the notice');
  assert.equal(f.contentVersion(), version, 'no rebuild while typing');
  assert.ok(f.need('input[data-mapping-key="drCrDebitCode"]') === input);
});

test('redraw: while an input method is composing, background updates wait, but changing step does not', () => {
  // 組字期間的背景更新等組字結束才畫，換案件與失去焦點的情形另由 frontend-mapping.test.cjs 測試。換步驟時不等，直接畫新的一步。
  const options = { rdeFields: [{ sourceColumn: 'Dept', label: 'Dept', valueType: 'text' }] };
  const f = journey({ mode: 'side', draft: SIDE_DONE, options });
  const input = f.need('[data-rde-label="Dept"]');
  input.focus();
  input.dispatch('compositionstart');
  f.store.touch();
  assert.ok(f.need('[data-rde-label="Dept"]') === input, 'a background update does not replace the composing input');
  input.dispatch('compositionend');
  assert.ok(f.need('[data-rde-label="Dept"]') === input, 'the last input event runs before rebuilding');
  f.timers.run();
  assert.ok(f.need('[data-rde-label="Dept"]') !== input, 'the waiting update is drawn after composition ends');

  const g = journey({ mode: 'side', draft: SIDE_DONE, options });
  const composing = g.need('[data-rde-label="Dept"]');
  composing.focus();
  composing.dispatch('compositionstart');
  // 第四步的統計列會量版面，但 vm 沒有版面，所以給一個沒有欄位設定的樣式。
  g.window.getComputedStyle = () => ({ gridTemplateColumns: 'none' });
  g.store.setResult('validate', null);
  g.store.setStepIndex(g.store.STEPS.findIndex(step => step.id === 'validate'));
  assert.ok(g.section() === null, 'the next step is drawn even while composing');
});

test('redraw: moving to the next step starts at its top and does not bring back step three focus', () => {
  const f = journey({ draft: { voucherNumber: 'Doc' } });
  f.dom.content.scrollTop = 400;
  f.need('select[data-mapping-key="voucherNumber"]').focus();
  f.window.getComputedStyle = () => ({ gridTemplateColumns: 'none' });
  // 清掉第四步結果本身會重繪第三步，這次焦點與捲動照常放回。之後換步驟才是要看的重繪。
  f.store.setResult('validate', null);
  assert.equal(f.dom.content.scrollTop, 400, 'a redraw inside step three keeps the page position');
  const focused = focusHistory(f);
  f.store.setStepIndex(f.store.STEPS.findIndex(step => step.id === 'validate'));
  f.timers.run();
  assert.equal(f.dom.content.scrollTop, 0, 'a new step starts at the top');
  assert.ok(!focused.some(node => node.getAttribute('data-mapping-key') !== null), 'no step three control gets focus back');
  const active = f.dom.document.activeElement;
  assert.ok(active !== null && active.getAttribute('data-bind') === 'current-step-title', 'the new step title takes focus');
});

// 從捲動過的頁面換步驟時，中欄會滑回頂部。第一格不直接跳過去，免得元素頓一下才開始移動。
// 可以播放動態時，第一格停在原位，之後每一格朝頂部捲，一路不回頭。新步驟的標題照樣拿到焦點。
test('redraw: switching steps from a scrolled page glides back to the top instead of jumping', () => {
  const f = mappingRenderFixture({ clock: true });
  const frames = [];
  f.window.requestAnimationFrame = callback => { frames.push(callback); return frames.length; };
  f.window.cancelAnimationFrame = () => {};
  f.window.getComputedStyle = () => ({ gridTemplateColumns: 'none' });
  f.store.setResult('validate', null);
  f.dom.content.scrollTop = 400;
  f.store.setStepIndex(f.store.STEPS.findIndex(step => step.id === 'validate'));
  assert.equal(f.dom.content.scrollTop, 400, 'the first frame keeps the page where it was');
  f.timers.run();
  const active = f.dom.document.activeElement;
  assert.ok(active !== null && active.getAttribute('data-bind') === 'current-step-title', 'the new step title takes focus');
  const path = [];
  for (let i = 0; i < 60 && frames.length; i++) { f.clock.advance(16); frames.shift()(); path.push(f.dom.content.scrollTop); }
  assert.ok(path.length > 3, 'the page scrolls over several frames');
  assert.ok(path.every((value, i) => value <= (i ? path[i - 1] : 400)), 'the page only moves toward the top: ' + path.join(','));
  assert.equal(path.at(-1), 0, 'the new step ends at its top');
});

// 捲回頂部途中有兩種情況。第一種是同一步重繪，移焦點時要帶 preventScroll，標題在下方也不會瞬間捲過去。
// 第二種是內容變短，瀏覽器會把捲軸夾到新的底部，這不能當成使用者自己捲動而停在半途。兩種情況都要一路捲到頂部。
test('redraw: redrawing the same step or shortening it while gliding home keeps gliding to the top', () => {
  const f = mappingRenderFixture({ clock: true });
  const frames = [];
  f.window.requestAnimationFrame = callback => { frames.push(callback); return frames.length; };
  f.window.cancelAnimationFrame = () => {};
  f.window.getComputedStyle = () => ({ gridTemplateColumns: 'none' });
  f.store.setResult('validate', null);
  f.dom.content.scrollTop = 400;
  f.store.setStepIndex(f.store.STEPS.findIndex(step => step.id === 'validate'));
  f.timers.run();
  const path = [];
  for (let i = 0; i < 2; i++) { f.clock.advance(16); frames.shift()(); path.push(f.dom.content.scrollTop); }
  f.store.touch();
  f.timers.run();
  const title = f.dom.document.activeElement;
  assert.ok(title !== null && title.getAttribute('data-bind') === 'current-step-title', 'the title keeps focus after the redraw');
  assert.equal(title.lastFocusOptions && title.lastFocusOptions.preventScroll, true, 'focusing the title does not scroll the page by itself');
  // 內容變短時和瀏覽器一樣，捲動位置超過新的底部就夾到底部。
  const content = f.dom.content;
  let top = content.scrollTop;
  content.clientHeight = 300;
  content.scrollHeight = 300 + Math.floor(path.at(-1) / 2);
  Object.defineProperty(content, 'scrollTop', { configurable: true,
    get: () => top, set: value => { top = Math.max(0, Math.min(value, content.scrollHeight - content.clientHeight)); } });
  content.scrollTop = top;
  path.push(content.scrollTop);
  for (let i = 0; i < 60 && frames.length; i++) { f.clock.advance(16); frames.shift()(); path.push(f.dom.content.scrollTop); }
  assert.ok(path.every((value, i) => value <= (i ? path[i - 1] : 400)), 'the page only moves toward the top: ' + path.join(','));
  assert.equal(path.at(-1), 0, 'the glide still ends at the top');
});

for (const ui of ['classic', 'grid']) {
  test('mapping: a rejected RDE amount jumps to the correct type selector in ' + ui, async () => {
    const f = journey({ ui, draft: DUAL });
    f.choose('[data-rde-column="Dept"]', 'text');
    f.choose('[data-rde-column="Region"]', 'amount');
    f.press('[data-action="commit-gl"]');
    f.last('mappingCommitGl').reject(Object.assign(new Error('有 1 列的值無法讀取。'), {
      code: 'projection_failed', details: [{ sourceColumn: 'Region', message: '第 3 列的 12.abc 不是有效的金額。' }]
    }));
    await settleAll();
    const jump = f.need('[data-bind="mapping-commit-error-gl"] [data-focus-mapping-option]');
    jump.focus();
    jump.dispatch('click');
    f.timers.run();
    assert.ok(f.dom.document.activeElement === f.need('select[data-rde-column="Region"]'), 'focus returns to the rejected column');
    f.choose('[data-rde-column="Region"]', 'text');
    f.press('[data-action="commit-gl"]');
    assert.deepEqual(plain(f.last('mappingCommitGl').payload.rdeFields), [
      { sourceColumn: 'Dept', label: 'Dept', valueType: 'text' },
      { sourceColumn: 'Region', label: 'Region', valueType: 'text' }
    ]);
  });
}

test('redraw: after typing replaces the required line, a jump to a setting still moves focus to the matching select', async () => {
  // 對照表格上方的名稱標籤不能點，只有確認失敗時的「前往設定」能跳到設定。這裡用它核對切回簡易清單後的定位與防呆。
  const SIDE = { voucherNumber: 'Doc', glDate: 'Date', accountNumber: 'Account', accountName: 'Name', description: 'Memo', amount: 'Amount', drCr: 'Side' };
  const failOn = (target, column) => {
    target.press('[data-action="commit-gl"]');
    target.last('mappingCommitGl').reject(Object.assign(new Error('有 1 列的值無法讀取。 第 3 列：A'), {
      details: [{ sourceColumn: column, reasonCode: 'invalid_amount', message: '第 3 列：A' }] }));
  };
  const f = journey({ ui: 'grid', mode: 'side', draft: SIDE });
  const oldLine = f.need('.map-required');
  f.type('input[data-mapping-key="drCrDebitCode"]', 'D');
  assert.ok(f.need('.map-required') !== oldLine, 'typing replaced the required line in place');
  assert.match(f.need('.map-required__title').textContent, /皆已/, 'the line follows the draft');
  failOn(f, 'Name');
  await settleAll();
  const jump = f.need('[data-bind="mapping-commit-error-gl"] [data-focus-mapping-field="accountName"]');
  jump.dispatch('click');
  f.timers.run();
  const select = f.need('select[data-mapping-key="accountName"]');
  assert.equal(f.store.getState().mappingUiMode, 'classic', 'jumping opens the list where every field has its own select');
  assert.ok(f.dom.document.activeElement === select, 'focus lands on the matching select');

  // 按下後還沒定位就換了案件時，不把焦點放到新案件的畫面。之後的步驟標題會接手焦點，所以記下每一次焦點落在哪裡。
  const g = journey({ mode: 'side', draft: { ...SIDE, drCrDebitCode: 'D' } });
  failOn(g, 'Date');
  await settleAll();
  g.need('[data-bind="mapping-commit-error-gl"] [data-focus-mapping-field="glDate"]').dispatch('click');
  g.store.setProject({ projectId: 'another-case', periodStart: '2025-01-01', periodEnd: '2025-12-31' });
  g.store.setImportResult('gl', { batchId: 'gl-other', columns: GL_COLUMNS, rowCount: 3 });
  const focusedInG = focusHistory(g);
  g.timers.run();
  assert.ok(!focusedInG.some(node => node.getAttribute('data-mapping-key') === 'glDate'), 'focus does not move into another case');
  // 換到第四步之後也不定位。
  const h = journey({ mode: 'side', draft: { ...SIDE, drCrDebitCode: 'D' } });
  failOn(h, 'Date');
  await settleAll();
  h.need('[data-bind="mapping-commit-error-gl"] [data-focus-mapping-field="glDate"]').dispatch('click');
  // 第四步的統計列會量版面，但 vm 沒有版面，所以給一個沒有欄位設定的樣式。
  h.window.getComputedStyle = () => ({ gridTemplateColumns: 'none' });
  h.store.setResult('validate', null);
  h.store.setStepIndex(h.store.STEPS.findIndex(step => step.id === 'validate'));
  const focusedInH = focusHistory(h);
  h.timers.run();
  assert.ok(!focusedInH.some(node => node.getAttribute('data-mapping-key') === 'glDate'), 'focus is not sent back to step three');
});

test('redraw: source columns with quotes stay whole in both views and are chosen as written', () => {
  const columns = ['Doc', 'Say "hi"', "It's", 'x" data-evil="1'];
  for (const ui of ['grid', 'classic']) {
    const f = journey({ ui, columns, serialization: 'browser' });
    assert.equal(f.dom.content.querySelectorAll('[data-evil]').length, 0, ui + ': no element picks up an injected attribute');
    if (ui === 'grid') {
      assert.deepEqual(f.$$('select[data-map-col]').map(select => select.getAttribute('data-map-col')), columns);
      for (const column of columns) {
        const select = f.$$('select[data-map-col]').find(node => node.getAttribute('data-map-col') === column);
        select.focus(); select.value = 'description'; select.dispatch('change');
        assert.equal(f.draftNow().description, column, ui + ': the draft keeps the column as written');      }
    } else {
      const options = f.need('select[data-mapping-key="description"]').querySelectorAll('option').map(option => option.getAttribute('value')).filter(Boolean);
      assert.deepEqual(options, columns);
      for (const column of columns) {
        f.choose('select[data-mapping-key="description"]', column);
        assert.equal(f.draftNow().description, column, ui + ': the draft keeps ' + column);
        assert.equal(f.need('select[data-mapping-key="description"]').value, column, ui + ': the rebuilt select shows ' + column);
      }
    }
    assert.equal(f.dom.content.querySelectorAll('[data-evil]').length, 0);
  }
});

test('redraw: after a new import, the old grid preview is never shown whether it succeeds or fails', async () => {
  // 這是 FrontendHardeningContractTests.LatestResponseGuard_… 在第三步的部分，GL 與 TB 的表格預覽各自只收最新一次讀取的回應。
  // GL 與 TB 同時讀取時，一邊的讀取不會讓另一邊的回應作廢，兩個表格都顯示自己的列。
  {
    const f = journey({ ui: 'grid', tb: TB_COLUMNS });
    const glRead = f.sent('queryDataPreview').filter(request => request.payload.dataset === 'pbcGl').at(-1);
    const tbRead = f.sent('queryDataPreview').filter(request => request.payload.dataset === 'pbcTb').at(-1);
    assert.ok(glRead !== undefined && tbRead !== undefined, 'both grids read their preview');
    glRead.resolve({ columns: GL_COLUMNS, rows: [GL_COLUMNS.map(() => 'GL-ROW')], totalCount: 1 });
    tbRead.resolve({ columns: TB_COLUMNS, rows: [TB_COLUMNS.map(() => 'TB-ROW')], totalCount: 1 });
    await settleAll();
    assert.ok(f.need('.map-grid').textContent.includes('GL-ROW'), 'the GL grid shows its rows');
    assert.ok(f.need('.map-grid', 'tb').textContent.includes('TB-ROW'), 'the TB grid shows its rows');
  }
  for (const kind of ['gl', 'tb']) {
    const columns = kind === 'gl' ? GL_COLUMNS : TB_COLUMNS;
    const dataset = kind === 'gl' ? 'pbcGl' : 'pbcTb';
    const reads = f => f.sent('queryDataPreview').filter(request => request.payload.dataset === dataset);
    for (const outcome of ['resolve', 'reject']) {
      const label = kind + ' ' + outcome;
      const f = journey({ ui: 'grid', tb: TB_COLUMNS });
      const old = reads(f).at(-1);
      assert.ok(old !== undefined, label + ': the grid reads its preview');
      assert.deepEqual(plain(old.payload), { dataset, limit: 200, offset: 0 });
      f.store.setImportResult(kind, { batchId: kind + '-2', columns, rowCount: 5 });
      const fresh = reads(f).at(-1);
      assert.ok(fresh !== old, label + ': the new import is read again');
      if (outcome === 'resolve') old.resolve({ columns, rows: [columns.map(() => 'OLD-ROW')], totalCount: 1 });
      else old.reject(new Error('synthetic old failure'));
      await settleAll();
      const grid = f.need('.map-grid', kind);
      assert.ok(!grid.textContent.includes('OLD-ROW'), label + ': old rows are not shown');
      assert.ok(!/失敗/.test(grid.textContent), label + ': an old failure is not shown');
      assert.match(grid.textContent, /載入/, label + ': the grid is still waiting for the new import');
      fresh.resolve({ columns, rows: [columns.map(() => 'NEW-ROW')], totalCount: 5 });
      await settleAll();
      assert.ok(f.need('.map-grid', kind).textContent.includes('NEW-ROW'));
    }
  }

  // 表格讀取中換到簡易清單，接著重新匯入（簡易清單不讀表格預覽），之後舊的回應才到。換回表格時要重新讀，不顯示舊匯入的列。
  for (const outcome of ['resolve', 'reject']) {
    const f = journey({ ui: 'grid' });
    const old = f.last('queryDataPreview');
    f.store.setMappingUiMode('classic');
    f.store.setImportResult('gl', { batchId: 'gl-2', columns: GL_COLUMNS, rowCount: 5 });
    if (outcome === 'resolve') old.resolve({ columns: GL_COLUMNS, rows: [GL_COLUMNS.map(() => 'OLD-IMPORT')], totalCount: 1 });
    else old.reject(new Error('synthetic old failure'));
    await settleAll();
    const before = f.sent('queryDataPreview').length;
    f.store.setMappingUiMode('grid');
    assert.equal(f.sent('queryDataPreview').length, before + 1, outcome + ': the new import is read when the grid comes back');
    assert.ok(!f.need('.map-grid').textContent.includes('OLD-IMPORT'), outcome + ': rows of the old import are not shown');
    assert.ok(!/失敗/.test(f.need('.map-grid').textContent), outcome + ': a failure of the old import is not shown');
  }

  // 重新開啟同一個案件、同一批匯入時，開啟案件前發出的讀取也不算數，換到表格時會重新讀，不顯示開啟案件前的回應。
  const f = journey({ ui: 'grid' });
  const old = f.last('queryDataPreview');
  f.store.setMappingUiMode('classic');
  f.window.JetUi.applyLoadedProject({ project: { projectId: 'usage-synthetic', periodStart: '2025-01-01', periodEnd: '2025-11-30', currentStep: 2 },
    importState: { gl: { batchId: 'gl-1', columns: GL_COLUMNS, rowCount: 3 } } }, { stayOnCurrentStep: true });
  old.resolve({ columns: GL_COLUMNS, rows: [GL_COLUMNS.map(() => 'BEFORE-REOPEN')], totalCount: 1 });
  await settleAll();
  const before = f.sent('queryDataPreview').length;
  f.store.setMappingUiMode('grid');
  assert.equal(f.sent('queryDataPreview').length, before + 1, 'the reopened case reads its preview again');
  assert.ok(!f.need('.map-grid').textContent.includes('BEFORE-REOPEN'), 'a reply from before reopening is not shown');
});

// 配對區上方托盤裡有「由底稿匯入欄位」。選 JET 匯出的檔案後，把檔案記錄的配對填成草稿，使用者按確認配對才儲存。
// 沒有匯入 TB 時只帶入 GL，TB 的草稿照舊。
// 後端列出的找不到的來源欄會列在托盤請使用者重選，GL 與 TB 卡片頂端不列出。沒有帶入 TB 的原因也寫在托盤，不另外記在訊息面板。
// 假回應只用正式後端回過的欄位（tests/JET.Tests/Fixtures/action-shapes.json 的 mapping.restoreDraft）。
// 托盤白紙上的每一行：帶入的結果、沒有帶入 TB 的原因、「下列欄位請重新選擇：」與每一個要重選的欄位。
const importLines = f => f.body().querySelectorAll('[data-bind="mapping-import-result"] p, [data-bind="mapping-import-result"] li')
  .map(node => node.textContent);
const importFailure = f => f.body().querySelector('[data-bind="mapping-import-failure"]');
const pressImport = f => { f.body().querySelector('[data-action="restore-mapping-from-report"]').dispatch('click'); };

test('mapping: bringing a mapping from a report fills the GL draft, lists the source columns to choose again and leaves TB alone without a TB import', async () => {
  const f = journey({ tb: null });
  const button = f.body().querySelector('[data-action="restore-mapping-from-report"]');
  assert.ok(button !== null, 'the entry is on the mapping step once GL is imported');
  const tbBefore = plain(f.store.getState().mapping.tb.draft);
  button.dispatch('click'); await settleAll();
  assert.deepEqual(plain(f.last('hostSelectFile').payload.extensions), ['.xlsx']);
  f.last('hostSelectFile').resolve({ filePath: 'C:\\synthetic\\合成_WorkingPaper.xlsx', fileName: '合成_WorkingPaper.xlsx' }); await settleAll();
  assert.deepEqual(plain(f.last('mappingRestoreDraft').payload), { filePath: 'C:\\synthetic\\合成_WorkingPaper.xlsx' });
  const restoredGl = { voucherNumber: 'Doc', glDate: 'Date', accountNumber: 'Account', accountName: 'Name', description: 'Memo',
    amount: 'Amount', drCr: 'Side', drCrDebitCode: 'D', drCrCreditCode: 'C' };
  f.last('mappingRestoreDraft').resolve({
    formatVersion: 2,
    gl: { mapping: restoredGl, amountMode: 'side', approvalDateMode: 'unmapped', postingStatusPolicy: null,
      manualAutoPolicy: DEFAULT_MANUAL, rdeFields: [{ fieldId: 'rde.synthetic-dept', label: '合成部門', sourceColumn: 'Dept', valueType: 'text' }],
      fillDownFields: [] },
    tb: null,
    unmatchedFields: [
      { dataset: 'gl', key: 'approvedBy', label: '傳票核准人員', sourceColumn: '舊核准人員' },
      { dataset: 'gl', key: 'rde.synthetic-old', label: '合成舊欄位', sourceColumn: '舊攸關欄' }
    ]
  });
  await settleAll(); f.timers.run();
  assert.deepEqual(f.draftNow(), restoredGl);
  assert.equal(f.store.getState().mapping.gl.amountMode, 'side');
  assert.deepEqual(f.optionsNow().rdeFields.map(field => field.sourceColumn), ['Dept']);
  assert.deepEqual(plain(f.store.getState().mapping.tb.draft), tbBefore, 'TB is left as it was');
  assert.equal(f.$('[data-bind="mapping-banner-gl"]'), null, 'the GL card does not list the fields again');
  // 托盤寫帶入的檔名與欄數，要重新選擇的欄位前面標 GL。
  // GL 8 欄是七個配對的欄位加一個攸關資料元素，借方代碼與貸方代碼不算。
  assert.deepEqual(importLines(f), [
    '已由「合成_WorkingPaper.xlsx」帶入 GL 8 欄',
    '尚未匯入 TB，只帶入 GL',
    '下列欄位請重新選擇：',
    'GL 傳票核准人員（原為「舊核准人員」）',
    'GL 攸關資料元素「合成舊欄位」（原為「舊攸關欄」）'
  ]);
  const texts = messageList(f).map(message => message.text);
  assert.ok(!texts.some(text => /尚未匯入 TB/.test(text)), 'the reason is in the tray, not in the message panel: ' + texts.join(' | '));
  assert.ok(texts.some(text => new RegExp('^已由底稿匯入 GL 的欄位配對草稿，' + ELAPSED + '。$').test(text)), texts.join(' | '));
  assert.equal(f.sent('mappingCommitGl').length, 0, 'bringing a mapping in does not save it');
});

// 有匯入 TB 時兩份草稿一起換掉，TB 找不到的來源欄列在托盤，前面標 TB。按「由底稿匯入欄位」後取消選檔，就什麼都不送也不記。
// 其他有配對紀錄的 JET 報告也可以選。
test('mapping: bringing a mapping from a report with TB imported replaces both drafts and a cancelled file choice does nothing', async () => {
  const f = journey({ tb: TB_COLUMNS, mode: 'side', draft: SIDE_DONE });
  const press = () => { f.body().querySelector('[data-action="restore-mapping-from-report"]').dispatch('click'); };
  const messagesBefore = messageList(f).length;
  press(); await settleAll();
  f.last('hostSelectFile').resolve({ filePath: null, fileName: null }); await settleAll();
  assert.equal(f.sent('mappingRestoreDraft').length, 0, 'a cancelled file choice sends nothing');
  assert.equal(messageList(f).length, messagesBefore, 'and logs nothing');
  press(); await settleAll();
  f.last('hostSelectFile').resolve({ filePath: 'C:\\synthetic\\合成_ValidationReport.xlsx', fileName: '合成_ValidationReport.xlsx' }); await settleAll();
  const restoredTb = { accountNumber: 'TbAccount', debitAmount: 'TbDebit', creditAmount: 'TbCredit' };
  f.last('mappingRestoreDraft').resolve({
    formatVersion: 2,
    gl: { mapping: SIDE_DONE, amountMode: 'side', approvalDateMode: 'unmapped', postingStatusPolicy: null,
      manualAutoPolicy: DEFAULT_MANUAL, rdeFields: [], fillDownFields: [] },
    tb: { mapping: restoredTb, changeMode: 'debitCredit' },
    unmatchedFields: [{ dataset: 'tb', key: 'accountName', label: '會計科目名稱', sourceColumn: '舊科目名稱' }]
  });
  await settleAll(); f.timers.run();
  assert.deepEqual(plain(f.store.getState().mapping.tb.draft), restoredTb);
  assert.equal(f.$('[data-bind="mapping-banner-gl"]'), null, 'GL had nothing to choose again');
  assert.equal(f.$('[data-bind="mapping-banner-tb"]', 'tb'), null, 'the TB card does not list the field again');
  const lines = importLines(f);
  assert.match(lines.at(-1), /^TB .+（原為「舊科目名稱」）$/);
  assert.ok(!lines.some(text => /^GL /.test(text)), 'GL had nothing to choose again: ' + lines.join(' | '));
  // GL 與 TB 都帶入時，托盤不寫沒有帶入 TB 的原因。
  assert.ok(!lines.some(text => /尚未匯入 TB|TB 欄位配對/.test(text)), lines.join(' | '));
  const texts = messageList(f).map(message => message.text);
  assert.ok(texts.some(text => new RegExp('^已由底稿匯入 GL 與 TB 的欄位配對草稿，' + ELAPSED + '。$').test(text)), texts.join(' | '));
  assert.ok(!texts.some(text => /尚未匯入 TB/.test(text)), texts.join(' | '));
});

// 檔案匯出時 TB 還沒確認配對，檔案裡就沒有可帶入的 TB 配對（tb 是 null）。這時目前案件若有匯入 TB，
// 托盤照實說明只帶入 GL，不說成沒有匯入 TB，TB 的草稿也照舊。
// 檔案的 TB 段沒有任何配對時，後端也回 null。
test('mapping: a report exported before TB was mapped brings only GL and says so when TB is imported', async () => {
  const f = journey({ tb: TB_COLUMNS });
  const tbBefore = plain(f.store.getState().mapping.tb.draft);
  f.body().querySelector('[data-action="restore-mapping-from-report"]').dispatch('click'); await settleAll();
  f.last('hostSelectFile').resolve({ filePath: 'C:\\synthetic\\合成_PrescreenReport.xlsx', fileName: '合成_PrescreenReport.xlsx' }); await settleAll();
  f.last('mappingRestoreDraft').resolve({
    formatVersion: 2,
    gl: { mapping: SIDE_DONE, amountMode: 'side', approvalDateMode: 'unmapped', postingStatusPolicy: null,
      manualAutoPolicy: DEFAULT_MANUAL, rdeFields: [], fillDownFields: [] },
    tb: null,
    unmatchedFields: []
  });
  await settleAll();
  assert.deepEqual(plain(f.store.getState().mapping.tb.draft), tbBefore);
  const lines = importLines(f);
  assert.ok(lines.includes('這份檔案沒有可帶入的 TB 欄位配對'), lines.join(' | '));
  assert.ok(!lines.some(text => /尚未匯入 TB/.test(text)), lines.join(' | '));
  const texts = messageList(f).map(message => message.text);
  assert.ok(!texts.some(text => /尚未匯入 TB|TB 欄位配對/.test(text)), 'the reason is in the tray, not in the message panel: ' + texts.join(' | '));
});

// 上一份檔案帶入 TB 時留下要重選的 TB 欄位，這一份檔案卻沒有可帶入的 TB 配對時，TB 草稿照舊，
// 托盤只列這一份檔案的結果，上一份留下的 TB 項目拿掉。
test('mapping: a file without a TB mapping drops the TB fields the previous file asked to choose again but keeps the TB draft', async () => {
  const f = journey({ tb: TB_COLUMNS });
  pressImport(f); await settleAll();
  f.last('hostSelectFile').resolve({ filePath: 'C:\\synthetic\\合成_WorkingPaper.xlsx', fileName: '合成_WorkingPaper.xlsx' }); await settleAll();
  const restoredTb = { accountNumber: 'TbAccount', debitAmount: 'TbDebit', creditAmount: 'TbCredit' };
  f.last('mappingRestoreDraft').resolve({
    formatVersion: 2,
    gl: { mapping: SIDE_DONE, amountMode: 'side', approvalDateMode: 'unmapped', postingStatusPolicy: null,
      manualAutoPolicy: DEFAULT_MANUAL, rdeFields: [], fillDownFields: [] },
    tb: { mapping: restoredTb, changeMode: 'debitCredit' },
    unmatchedFields: [{ dataset: 'tb', key: 'accountName', label: '會計科目名稱', sourceColumn: '舊科目名稱' }]
  });
  await settleAll(); f.timers.run();
  assert.match(importLines(f).at(-1), /^TB .+（原為「舊科目名稱」）$/);

  pressImport(f); await settleAll();
  f.last('hostSelectFile').resolve({ filePath: 'C:\\synthetic\\合成_GlOnly.xlsx', fileName: '合成_GlOnly.xlsx' }); await settleAll();
  f.last('mappingRestoreDraft').resolve({
    formatVersion: 2,
    gl: { mapping: SIDE_DONE, amountMode: 'side', approvalDateMode: 'unmapped', postingStatusPolicy: null,
      manualAutoPolicy: DEFAULT_MANUAL, rdeFields: [], fillDownFields: [] },
    tb: null,
    unmatchedFields: []
  });
  await settleAll(); f.timers.run();
  assert.deepEqual(plain(f.store.getState().mapping.tb.draft), restoredTb, 'the TB draft is left as it was');
  assert.deepEqual(importLines(f), ['已由「合成_GlOnly.xlsx」帶入 GL 7 欄', '這份檔案沒有可帶入的 TB 欄位配對']);
  assert.deepEqual(plain(f.store.getState().mapping.tb.droppedFields), [], 'the previous file no longer asks for TB fields');
});

// 重新匯入 TB 時留下的重選項目不是這份檔案的結果，所以回應的 tb 是 null 時，這些項目照舊列在 TB 卡片頂端，TB 草稿與金額格式也不動。
test('mapping: a file without a TB mapping keeps the TB fields a TB re-import asked to choose again and the TB amount format', async () => {
  const f = journey({ tb: TB_COLUMNS });
  f.store.setMappingMode('tb', 'openClose');
  f.store.replaceMappingDraft('tb', { accountNumber: 'TbAccount', accountName: 'TbName', openingBalance: 'TbDebit', closingBalance: 'TbCredit' });
  f.store.setImportResult('tb', { batchId: 'tb-2', columns: ['TbAccount', 'TbDebit', 'TbCredit'], rowCount: 2 }); f.timers.run();
  const droppedBefore = plain(f.store.getState().mapping.tb.droppedFields);
  assert.deepEqual(droppedBefore, [{ key: 'accountName', column: 'TbName' }], 'the TB re-import dropped one field');
  const tbDraftBefore = plain(f.store.getState().mapping.tb.draft);
  assert.ok(f.$('[data-bind="mapping-banner-tb"]', 'tb') !== null, 'the TB card lists the field to choose again');

  pressImport(f); await settleAll();
  f.last('hostSelectFile').resolve({ filePath: 'C:\\synthetic\\合成_GlOnly.xlsx', fileName: '合成_GlOnly.xlsx' }); await settleAll();
  f.last('mappingRestoreDraft').resolve({
    formatVersion: 2,
    gl: { mapping: SIDE_DONE, amountMode: 'side', approvalDateMode: 'unmapped', postingStatusPolicy: null,
      manualAutoPolicy: DEFAULT_MANUAL, rdeFields: [], fillDownFields: [] },
    tb: null,
    unmatchedFields: []
  });
  await settleAll(); f.timers.run();
  assert.equal(f.store.getState().mapping.tb.changeMode, 'openClose', 'the TB amount format is left as it was');
  assert.deepEqual(plain(f.store.getState().mapping.tb.draft), tbDraftBefore, 'the TB draft is left as it was');
  assert.deepEqual(plain(f.store.getState().mapping.tb.droppedFields), droppedBefore, 'the TB re-import still asks for it');
  assert.match(f.$('[data-bind="mapping-banner-tb"]', 'tb').textContent, /（原為「TbName」）/);
  assert.deepEqual(importLines(f), ['已由「合成_GlOnly.xlsx」帶入 GL 7 欄', '這份檔案沒有可帶入的 TB 欄位配對']);
});

// 托盤在 GL 匯入後才出現，放在 GL 工作面之前。按鈕名稱、說明句與選檔視窗的標題逐字比對。
test('mapping: the import tray appears once GL is imported, says what it does and opens a window for a working paper or JET report', async () => {
  const f = mappingRenderFixture();
  const tray = () => f.body().querySelector('[data-bind="mapping-import"]');
  assert.equal(tray(), null, 'no tray before GL is imported');
  f.store.setImportResult('gl', { batchId: 'gl-1', columns: GL_COLUMNS, rowCount: 3 }); f.timers.run();
  assert.ok(tray() !== null, 'the tray is there once GL is imported');
  const order = f.body().querySelector('.panel--mapping').children.map(node => node.getAttribute('data-bind'));
  assert.ok(order.indexOf('mapping-import') >= 0 && order.indexOf('mapping-import') < order.indexOf('mapping-gl'), 'the tray is above the GL mapping: ' + order.join(' | '));
  const button = tray().querySelector('[data-action="restore-mapping-from-report"]');
  assert.equal(button.textContent, '由底稿匯入欄位');
  const hint = tray().querySelector('.mapping-import__hint');
  assert.match(hint.textContent, /已有|先前|既有/);
  assert.match(hint.textContent, /JET.*工作底稿.*(沿用|帶入).*欄位配對/);
  assert.ok(hint.id && button.getAttribute('aria-describedby') === hint.id);
  assert.equal(tray().querySelector('[data-bind="mapping-import-result"]'), null, 'nothing is written before a file is brought in');
  button.dispatch('click'); await settleAll();
  const opened = f.requests.filter(request => request.action === 'hostSelectFile');
  assert.equal(opened.length, 1);
  assert.deepEqual(plain(opened[0].payload), { title: '選擇工作底稿或 JET 報告', extensions: ['.xlsx'] });
  opened[0].resolve({ filePath: null, fileName: null }); await settleAll();
  assert.equal(f.requests.filter(request => request.action === 'mappingRestoreDraft').length, 0, 'a cancelled file choice sends nothing');
  assert.equal(tray().querySelector('[data-bind="mapping-import-result"]'), null, 'and writes nothing in the tray');
});

// 帶入後托盤寫檔名與 GL、TB 各帶入幾欄，下面逐項列出要重新選擇的欄位，前面標 GL 或 TB。
// 沒有原本來源欄可寫時（例如沒記借方代碼）只寫欄位名稱。GL 與 TB 卡片頂端不列出。檔名取選檔路徑的最後一段。
test('mapping: the tray names the file and how many fields came in, and lists the fields to choose again under GL or TB', async () => {
  const f = journey({ tb: TB_COLUMNS });
  pressImport(f); await settleAll();
  f.last('hostSelectFile').resolve({ filePath: 'C:\\synthetic\\上一年度\\合成_WorkingPaper.xlsx', fileName: '合成_WorkingPaper.xlsx' }); await settleAll();
  f.last('mappingRestoreDraft').resolve({
    formatVersion: 2,
    gl: { mapping: { voucherNumber: 'Doc', glDate: 'Date', accountNumber: 'Account', accountName: 'Name', description: 'Memo',
      amount: 'Amount', drCr: 'Side', drCrCreditCode: 'C' }, amountMode: 'side', approvalDateMode: 'unmapped', postingStatusPolicy: null,
      manualAutoPolicy: DEFAULT_MANUAL, fillDownFields: [], rdeFields: [
        { fieldId: 'rde.synthetic-dept', label: '合成部門', sourceColumn: 'Dept', valueType: 'text' },
        { fieldId: 'rde.synthetic-region', label: '合成地區', sourceColumn: 'Region', valueType: 'text' }] },
    tb: { mapping: { accountNumber: 'TbAccount', debitAmount: 'TbDebit', creditAmount: 'TbCredit' }, changeMode: 'debitCredit' },
    unmatchedFields: [
      { dataset: 'gl', key: 'drCrDebitCode', label: '借方代碼', sourceColumn: '' },
      { dataset: 'gl', key: 'approvedBy', label: '傳票核准人員', sourceColumn: '核准者' },
      { dataset: 'tb', key: 'accountName', label: '會計科目名稱', sourceColumn: '科目名稱' }
    ]
  });
  await settleAll(); f.timers.run();
  // GL 9 欄是七個配對的欄位加兩個攸關資料元素，貸方代碼不算。TB 是 3 欄。
  assert.deepEqual(importLines(f), [
    '已由「合成_WorkingPaper.xlsx」帶入 GL 9 欄、TB 3 欄',
    '下列欄位請重新選擇：',
    'GL 借方代碼',
    'GL 傳票核准人員（原為「核准者」）',
    'TB 會計科目名稱（原為「科目名稱」）'
  ]);
  assert.equal(f.$('[data-bind="mapping-banner-gl"]'), null, 'the GL card does not list them again');
  assert.equal(f.$('[data-bind="mapping-banner-tb"]', 'tb'), null, 'the TB card does not list them again');
  assert.equal(importFailure(f), null);
});

// 讀不到檔案或沒有可帶入的配對時，原因寫在托盤裡的琥珀色提示，不用步驟上方的提示框。
// 原因照後端的原句，前面加上這次選的檔名，不加操作名稱與耗時。再按一次按鈕時提示就拿掉，成功後也不再出現。訊息面板照共用的寫法記一則失敗。
test('mapping: a file that cannot be brought in gives its reason in the tray instead of above the step, until the next press', async () => {
  const f = journey({ tb: null });
  const draftBefore = f.draftNow();
  pressImport(f); await settleAll();
  f.last('hostSelectFile').resolve({ filePath: 'C:\\synthetic\\合成_Other.xlsx', fileName: '合成_Other.xlsx' }); await settleAll();
  f.last('mappingRestoreDraft').reject(new Error('合成原因：這個檔案沒有可帶入的欄位配對。')); await settleAll(); f.timers.run();
  const notice = importFailure(f);
  assert.ok(notice !== null && notice.closest('[data-bind="mapping-import"]') !== null, 'the reason is in the tray');
  assert.equal(notice.textContent, '「合成_Other.xlsx」：合成原因：這個檔案沒有可帶入的欄位配對。', 'the reason names the file chosen this time');
  assert.ok(classes(notice).includes('form-notice--warning'), 'amber, not red');
  assert.equal(notice.getAttribute('role'), 'status');
  assert.equal(f.store.getState().operationFailure, null, 'no notice above the step');
  assert.deepEqual(f.draftNow(), draftBefore, 'the draft is left as it was');
  assert.equal(f.body().querySelector('[data-bind="mapping-import-result"]'), null, 'nothing was brought in');
  assert.ok(messageList(f).some(message => message.level === 'error' && /^由底稿匯入欄位失敗：合成原因/.test(message.text)),
    'the message panel keeps one failure line');
  // 再按一次時，還沒選檔，提示就已經拿掉，取消選檔後也不再出現。
  pressImport(f); await settleAll();
  assert.equal(importFailure(f), null, 'pressing again clears the reason');
  f.last('hostSelectFile').resolve({ filePath: null, fileName: null }); await settleAll();
  assert.equal(importFailure(f), null, 'a cancelled choice does not bring it back');
  // 又失敗一次後接著成功，提示就不再出現，托盤改寫帶入的結果。
  pressImport(f); await settleAll();
  f.last('hostSelectFile').resolve({ filePath: 'C:\\synthetic\\合成_Other.xlsx', fileName: '合成_Other.xlsx' }); await settleAll();
  f.last('mappingRestoreDraft').reject(new Error('合成原因：這個檔案沒有可帶入的欄位配對。')); await settleAll();
  assert.ok(importFailure(f) !== null, 'a second failure is shown again');
  pressImport(f); await settleAll();
  f.last('hostSelectFile').resolve({ filePath: 'C:\\synthetic\\合成_WorkingPaper.xlsx', fileName: '合成_WorkingPaper.xlsx' }); await settleAll();
  f.last('mappingRestoreDraft').resolve({
    formatVersion: 2,
    gl: { mapping: SIDE_DONE, amountMode: 'side', approvalDateMode: 'unmapped', postingStatusPolicy: null,
      manualAutoPolicy: DEFAULT_MANUAL, rdeFields: [], fillDownFields: [] },
    tb: null,
    unmatchedFields: []
  });
  await settleAll(); f.timers.run();
  assert.equal(importFailure(f), null, 'no reason after a success');
  assert.equal(importLines(f)[0], '已由「合成_WorkingPaper.xlsx」帶入 GL 7 欄');
  assert.equal(f.store.getState().operationFailure, null);
});

// 先帶入成功，再選到帶不進來的檔案時，失敗原因寫這次選的檔名，下方仍是上一次帶入的結果，草稿不動。
// 原因本身已寫檔名時（例如檔案被其他程式獨占）不再重複。錯誤用後端實際的代碼與句子。
test('mapping: a failed file after a successful one names the failed file and keeps the earlier result and draft', async () => {
  const f = journey({ tb: null });
  pressImport(f); await settleAll();
  f.last('hostSelectFile').resolve({ filePath: 'C:\\synthetic\\合成_WorkingPaper.xlsx', fileName: '合成_WorkingPaper.xlsx' }); await settleAll();
  f.last('mappingRestoreDraft').resolve({
    formatVersion: 2,
    gl: { mapping: SIDE_DONE, amountMode: 'side', approvalDateMode: 'unmapped', postingStatusPolicy: null,
      manualAutoPolicy: DEFAULT_MANUAL, rdeFields: [], fillDownFields: [] },
    tb: null,
    unmatchedFields: []
  });
  await settleAll(); f.timers.run();
  const draftAfterSuccess = f.draftNow();
  pressImport(f); await settleAll();
  f.last('hostSelectFile').resolve({ filePath: 'C:\\synthetic\\合成_Empty.xlsx', fileName: '合成_Empty.xlsx' }); await settleAll();
  f.last('mappingRestoreDraft').reject(Object.assign(
    new Error('這份檔案裡 GL 的欄位對照表沒有可帶入的欄位，無法帶入。請直接在下方選擇欄位。'),
    { code: 'mapping_metadata_missing' }));
  await settleAll(); f.timers.run();
  assert.equal(importFailure(f).textContent,
    '「合成_Empty.xlsx」：這份檔案裡 GL 的欄位對照表沒有可帶入的欄位，無法帶入。請直接在下方選擇欄位。');
  assert.equal(importLines(f)[0], '已由「合成_WorkingPaper.xlsx」帶入 GL 7 欄', 'the earlier result stays below');
  assert.deepEqual(f.draftNow(), draftAfterSuccess, 'the draft is left as it was');
  assert.equal(f.store.getState().operationFailure, null, 'no notice above the step');

  pressImport(f); await settleAll();
  f.last('hostSelectFile').resolve({ filePath: 'C:\\synthetic\\合成_Locked.xlsx', fileName: '合成_Locked.xlsx' }); await settleAll();
  f.last('mappingRestoreDraft').reject(Object.assign(
    new Error('檔案「合成_Locked.xlsx」正被其他程式開啟（例如 Excel）。請關閉該檔案後重試。'),
    { code: 'file_read_error' }));
  await settleAll(); f.timers.run();
  assert.equal(importFailure(f).textContent, '檔案「合成_Locked.xlsx」正被其他程式開啟（例如 Excel）。請關閉該檔案後重試。',
    'the file is named once');
});

// 帶入的檔名與欄數只屬於當時的案件與 GL 匯入，GL 重新匯入或換案件後就不再顯示，失敗原因也一樣。
// 帶入當時沒有 TB、之後才匯入 TB 時，「尚未匯入 TB」已經不成立，托盤就拿掉這一句。
test('mapping: the tray forgets what was brought in after GL is imported again or another case is opened', async () => {
  const f = journey({ tb: null });
  const bringIn = async () => {
    pressImport(f); await settleAll();
    f.last('hostSelectFile').resolve({ filePath: 'C:\\synthetic\\合成_WorkingPaper.xlsx', fileName: '合成_WorkingPaper.xlsx' }); await settleAll();
    f.last('mappingRestoreDraft').resolve({
      formatVersion: 2,
      gl: { mapping: SIDE_DONE, amountMode: 'side', approvalDateMode: 'unmapped', postingStatusPolicy: null,
        manualAutoPolicy: DEFAULT_MANUAL, rdeFields: [], fillDownFields: [] },
      tb: null,
      unmatchedFields: []
    });
    await settleAll(); f.timers.run();
  };
  await bringIn();
  assert.deepEqual(importLines(f), ['已由「合成_WorkingPaper.xlsx」帶入 GL 7 欄', '尚未匯入 TB，只帶入 GL']);
  f.store.setImportResult('tb', { batchId: 'tb-1', columns: TB_COLUMNS, rowCount: 2 }); f.timers.run();
  assert.deepEqual(importLines(f), ['已由「合成_WorkingPaper.xlsx」帶入 GL 7 欄'], 'TB was imported afterwards');
  f.store.setImportResult('gl', { batchId: 'gl-2', columns: GL_COLUMNS, rowCount: 4 }); f.timers.run();
  assert.deepEqual(importLines(f), [], 'GL was imported again');
  assert.ok(f.body().querySelector('[data-action="restore-mapping-from-report"]') !== null, 'the button stays');

  await bringIn();
  assert.deepEqual(importLines(f), ['已由「合成_WorkingPaper.xlsx」帶入 GL 7 欄', '這份檔案沒有可帶入的 TB 欄位配對']);
  f.window.JetUi.applyLoadedProject({ project: { projectId: 'usage-synthetic-other', periodStart: '2025-01-01', periodEnd: '2025-11-30', currentStep: 2 },
    importState: { gl: { batchId: 'gl-other', columns: GL_COLUMNS, rowCount: 3 } } }, { stayOnCurrentStep: true });
  await settleAll(); f.timers.run();
  assert.ok(f.body().querySelector('[data-bind="mapping-import"]') !== null, 'the other case has GL imported, so the tray is there');
  assert.deepEqual(importLines(f), [], 'another case does not show the file of the first one');

  pressImport(f); await settleAll();
  f.last('hostSelectFile').resolve({ filePath: 'C:\\synthetic\\合成_Other.xlsx', fileName: '合成_Other.xlsx' }); await settleAll();
  f.last('mappingRestoreDraft').reject(new Error('合成原因：這個檔案沒有可帶入的欄位配對。')); await settleAll();
  assert.ok(importFailure(f) !== null);
  f.store.setImportResult('gl', { batchId: 'gl-other-2', columns: GL_COLUMNS, rowCount: 5 }); f.timers.run();
  assert.equal(importFailure(f), null, 'the reason goes when GL is imported again');
});

/* ---- 確認欄位配對後訊息面板的句子 ----------------------------------- */
// 後端提醒與原因一律用合成字串。讀取來源值時來源欄已不在匯入資料中的句子由後端產生，畫面只照原樣顯示，所以這裡不比對。
// 只設單邊代碼的句子已在 frontend-mapping.test.cjs 的「single-side codes…」逐字比對，
// 另一句在 frontend-workflow.test.cjs，這裡不重複寫。預覽沒有資料列時的句子在實際操作中碰不到，所以不另外造情境。
const ELAPSED = /耗時(?: \d+\.\d 秒|不到 0\.1 秒|\d+ 分 \d+ 秒)/.source;
const messageList = f => plain(f.store.getState().messages.map(m => ({ text: m.text, level: m.level })));

test('mapping messages: a confirmed mapping logs the row count with the elapsed time, each backend reminder separately, and a failed confirm is an error line', async () => {
  const f = journey({ tb: TB_COLUMNS, mode: 'side', draft: SIDE_DONE });
  f.press('[data-action="commit-gl"]');
  f.last('mappingCommitGl').resolve(commitReply({ projectedRowCount: 12345, warnings: ['合成提醒一。', '合成提醒二。'] }));
  await settleAll();
  const messages = messageList(f);
  // 完成句與配對提醒逐字比對，耗時寫在完成句裡。
  assert.match(messages[0].text, new RegExp('^GL 已確認配對，共 12,345 筆，' + ELAPSED + '。$'));
  assert.equal(messages[0].level, 'info');
  assert.deepEqual(messages.slice(1, 3), [{ text: 'GL 配對提醒：合成提醒二。', level: 'warn' }, { text: 'GL 配對提醒：合成提醒一。', level: 'warn' }]);
  assert.equal(messages.filter(m => m.text.includes('已確認配對')).length, 1, 'one completion line');

  // TB 用自己的名稱。
  for (const [key, column] of [['accountNumber', 'TbAccount'], ['accountName', 'TbName'], ['debitAmount', 'TbDebit'], ['creditAmount', 'TbCredit']]) {
    f.choose('select[data-mapping-key="' + key + '"]', column, 'tb');
  }
  f.timers.run();
  f.press('[data-action="commit-tb"]', 'tb');
  f.last('mappingCommitTb').resolve({ projectedRowCount: 7 });
  await settleAll();
  assert.match(messageList(f)[0].text, new RegExp('^TB 已確認配對，共 7 筆，' + ELAPSED + '。$'));

  // 確認失敗時，原因寫在配對區的錯誤框，這部分前面的測試已測過。訊息面板留一則錯誤，耗時放在括號裡，句號在括號後面。
  f.press('[data-action="remap-gl"]'); f.timers.run();
  f.press('[data-action="commit-gl"]');
  f.last('mappingCommitGl').reject(Object.assign(new Error('合成：配對未通過檢查。'), { code: 'mapping_failed' }));
  await settleAll();
  // 作業名稱只確認提到 GL 與配對。
  assert.match(messageList(f)[0].text, new RegExp('^[^：]*GL[^：]*配對[^：]*失敗：合成：配對未通過檢查（' + ELAPSED + '）。$'));
  assert.equal(messageList(f)[0].level, 'error');
});

// query.dataPreview 的總筆數只在第一頁計算，續頁回 null。
// 對照表格換頁後仍沿用第一頁的總頁數，不會因為續頁沒有總數就失去頁碼。
test('mapping grid keeps the first page count when the next page arrives without a total', async () => {
  const f = journey({ ui: 'grid', columns: ['Doc'], draft: { voucherNumber: 'Doc' } });
  f.last('queryDataPreview').resolve({ columns: ['Doc'], rows: Array.from({ length: 200 }, (_, i) => ['FIRST-' + (i + 1)]), totalCount: 401 });
  await settleAll();
  assert.equal(f.need('[data-page-position]').textContent, '1/3');
  f.press('[data-source-next]');
  assert.deepEqual(plain(f.last('queryDataPreview').payload), { dataset: 'pbcGl', limit: 200, offset: 200 });
  f.last('queryDataPreview').resolve({ columns: ['Doc'], rows: [['SECOND-1']], totalCount: null, stats: null }); await settleAll();
  assert.equal(f.need('.map-grid tbody').textContent, 'SECOND-1');
  assert.equal(f.need('[data-page-position]').textContent, '2/3');
  assert.equal(f.need('[data-source-next]').disabled, false, 'the third page is still reachable');
});

// 對照表格把還沒選的必填欄位寫在表格上方。表格 480px 高、佔滿整寬，旁邊沒有必填清單，分頁列排在表格下方。
// 實際高度只有瀏覽器量得到，這裡核對結構與樣式規則。
test('mapping grid keeps its 480px table with the required fields above it and the pager below the table', async () => {
  const f = journey({ ui: 'grid', columns: ['Doc'], draft: { voucherNumber: 'Doc' } });
  f.last('queryDataPreview').resolve({ columns: ['Doc'], rows: Array.from({ length: 200 }, (_, i) => ['ROW-' + (i + 1)]), totalCount: 401 });
  await settleAll();
  const layout = f.need('.map-layout--grid');
  const main = layout.querySelector('.map-layout__main');
  assert.ok(main.querySelector('.map-grid-wrap'), 'the table is in the layout');
  assert.equal(f.$$('.map-rail').length, 0, 'no required list beside the table');
  const parts = f.section().children.map(node => classes(node));
  assert.ok(parts.findIndex(name => name.includes('map-required')) >= 0, 'the required line is shown');
  assert.ok(parts.findIndex(name => name.includes('map-required')) < parts.findIndex(name => name.includes('map-layout--grid')), 'the required line is above the table');
  const children = main.children.map(node => (node.getAttribute('class') || ''));
  assert.ok(children.indexOf('map-grid-wrap') < children.findIndex(name => name.split(/\s+/).includes('table-pager')), 'the pager follows the table');
  const css = readWwwroot('css/app.css');
  assert.match(css, /\.map-layout--grid \.map-grid-wrap \{\s*height: 480px;\s*max-height: none;\s*\}/);
  assert.doesNotMatch(css, /\.map-rail/, 'the required list styles are gone');
});

// 必填欄位在簡易清單那一列標「必填」，還沒選的顯示琥珀色。兩種介面都在表格上方寫還差幾個，
// 全部選好時寫「必填欄位皆已配對」。對照表格再接著列出每個必填欄位的名稱標籤，標籤不能點。
test('mapping: required fields are tagged where they are chosen, and the grid lists their names above the table without links', () => {
  const f = journey({ draft: { voucherNumber: 'Doc' } });
  assert.equal(f.$$('.mapping-table .form__req').length, 0, 'no star is left in the list');
  const doc = f.$$('tr.mapping-table__row').find(row => rowLabel(row) === '傳票號碼');
  const date = f.$$('tr.mapping-table__row').find(row => rowLabel(row) === '總帳日期');
  const approval = f.$$('tr.mapping-table__row').find(row => rowLabel(row) === '傳票核准日');
  assert.equal(doc.querySelector('.mapping-table__req-tag').textContent, '必填');
  assert.ok(!classes(doc).includes('is-missing'), 'a chosen required field is not marked as missing');
  assert.ok(classes(date).includes('is-missing'), 'a required field not chosen yet is marked');
  assert.ok(approval.querySelector('.mapping-table__req-tag') === null, 'an optional field has no tag');
  assert.equal(f.need('.map-required__title').textContent, '還有 6 個必填欄位沒選');
  assert.equal(f.$$('.map-required__tag').length, 0, 'the list carries the tags on its rows, not above them');
  for (const [key, column] of Object.entries(DUAL)) f.choose('select[data-mapping-key="' + key + '"]', column);
  assert.equal(f.need('.map-required__title').textContent, '必填欄位皆已配對');
  assert.equal(f.$$('tr.mapping-table__row').filter(row => classes(row).includes('is-missing')).length, 0);
  // 借方代碼與貸方代碼共同標示至少填一個，只填一側也能確認。
  const side = journey({ mode: 'side', draft: { voucherNumber: 'Doc', glDate: 'Date', accountNumber: 'Account', accountName: 'Name', description: 'Memo', amount: 'Amount', drCr: 'Side' } });
  for (const key of ['drCrDebitCode', 'drCrCreditCode']) {
    const row = side.need('input[data-mapping-key="' + key + '"]').closest('.mapping-table__row');
    // 兩個代碼各自的那一列都有必填提示。
    assert.equal(row.querySelector('.mapping-table__req-tag').textContent, '借貸代碼至少填一個');
  }
  assert.match(side.problems(), /借方代碼|貸方代碼/);

  const grid = journey({ ui: 'grid', draft: { voucherNumber: 'Doc' } });
  assert.equal(grid.need('.map-required__title').textContent, '還有 6 個必填欄位沒選');
  const tags = grid.$$('.map-required__tag');
  assert.equal(tags.length, 7, 'one tag for each required field');
  assert.deepEqual(tags.filter(tag => !classes(tag).includes('is-missing')).map(tag => tag.textContent.replace('✓', '').replace(/，(已配對|還沒選)$/, '')), ['傳票號碼']);
  assert.ok(tags.every(tag => tag.tagName === 'LI' && tag.querySelector('button, a') === null), 'the tags are not links');
  assert.equal(grid.$$('.map-required [data-focus-mapping-field]').length, 0, 'no tag jumps back to the list');
  assert.equal(grid.$$('.map-rail').length, 0, 'no required list beside the table');
});

// 已確認配對的摘要裡，「資料預覽」和「重新配對」從左邊並排，因為兩個按鈕相隔太遠就不容易察覺。
test('the confirmed mapping summary keeps preview and remap side by side', async () => {
  const f = journey({ draft: DUAL });
  f.press('[data-action="commit-gl"]');
  f.last('mappingCommitGl').resolve(commitReply()); await settleAll(); f.timers.run();
  const remap = f.need('[data-action="remap-gl"]');
  const actions = remap.parentNode;
  assert.ok(actions.getAttribute('class').split(/\s+/).includes('panel__actions--start'), 'both buttons start from the left');
  // 打開右側資料預覽的檢視一律寫「資料預覽」，兩個按鈕並排。
  assert.deepEqual(actions.children.map(node => node.textContent), ['資料預覽', '重新配對']);
  assert.equal(actions.querySelector('.panel__action--start'), null, 'no button pushes the other to the far side');
});

/* ---- 確認配對時往下填補空白 ------------------------------------------------ */

// 往下填補在第三步確認配對時一起做。使用者勾選已配對的欄位，確認配對時只送勾選的欄位，沒有勾選就不帶 fillDownFields 這個鍵。
// 配到同一個來源欄的欄位算一起勾選，見後面成組的那則測試。後端回填了幾格，摘要與完成訊息都會寫出來。
// 拿掉欄位的來源欄時，勾選跟著消失。借方、貸方代碼是字面值，不在清單裡。
test('mapping: one example shows which column to check when only the first row has a voucher number', () => {
  const f = journey({ draft: DUAL });
  const notes = f.legendGroup('往下填補空白').querySelectorAll('.map-options__note');
  const examples = notes.filter(node => node.textContent.includes('例如'));
  assert.equal(examples.length, 1);
  assert.match(examples[0].textContent, /例如，若每張傳票.*(第一列|首列|首筆).*號碼/);
  assert.match(examples[0].textContent, /勾選.*傳票號碼/);
  const note = notes.map(node => node.textContent).join('');
  assert.match(note, /確認配對.*勾選.*空白.*同欄.*上方.*最近/);
  assert.match(note, /原始檔.*內容.*格式.*不變/);
  const list = f.need('[data-preserve-scroll="fill-down-fields"]');
  assert.equal(list.querySelectorAll('[data-fill-down-field]').length, 7);
  assert.ok(list.classList.contains('fill-down-list'));
});

test('mapping: the item option explains repeated numbers without suggesting an unmapped voucher field', () => {
  const f = journey({ draft: { lineItem: 'Line' }, columns: ['Line'] });
  const group = f.legendGroup('往下填補空白');
  assert.doesNotMatch(group.textContent, /勾選.*傳票號碼/);
  const item = f.need('[data-fill-down-field="lineItem"]');
  assert.match(item.closest('li').textContent, /1.*空白.*1.*不會.*編號/);
  assert.equal(item.checked, false);
});

test('mapping: changing to automatic numbering in the grid marks the previous conversion error as stale', async () => {
  const f = journey({ ui: 'grid', draft: { ...DUAL, lineItem: 'Dept' } });
  f.press('[data-action="commit-gl"]');
  f.last('mappingCommitGl').reject(Object.assign(new Error('有 1 列的值無法讀取。'), {
    code: 'projection_failed', details: [{ sourceColumn: 'Debit', message: '第 3 列的金額無法讀取。' }]
  }));
  await settleAll();
  const error = () => f.need('[data-bind="mapping-commit-error-gl"]').textContent;
  assert.doesNotMatch(error(), /已修改/);
  f.press('[data-action="auto-line-item"]');
  assert.match(error(), /已修改/);
  assert.match(error(), /第 3 列/);
});

test('mapping: both layouts let the user replace source items with numbering per voucher', () => {
  for (const ui of ['classic', 'grid']) {
    const f = journey({ ui, draft: { ...DUAL, lineItem: 'Dept' } });
    const item = f.need('[data-fill-down-field="lineItem"]');
    const row = item.closest('li');
    assert.equal(row.querySelector('.value-option__text').textContent, '傳票文件項次');
    assert.match(row.querySelector('.fill-down-field__hint').textContent, /1.*空白.*1.*不會.*編號/);
    assert.equal(item.getAttribute('aria-describedby'), row.querySelector('.fill-down-field__hint').getAttribute('id'));
    f.tick('[data-fill-down-field="lineItem"]', true);
    if (ui === 'classic') {
      const hint = f.need('[data-mapping-key="lineItem"]').closest('td').querySelector('.mapping-item-note');
      assert.match(hint.textContent, /傳票號碼.*1.*自動編號/);
      f.choose('[data-mapping-key="lineItem"]', '');
    } else {
      assert.match(f.need('.mapping-item-note').textContent, /傳票文件項次.*Dept.*自動編號/);
      f.press('[data-action="auto-line-item"]');
    }
    assert.equal(f.draftNow().lineItem, undefined);
    assert.equal(f.$('[data-fill-down-field="lineItem"]'), null);
    assert.deepEqual(f.optionsNow().fillDownFields, []);
    assert.match(f.need('.mapping-item-note').textContent, /傳票號碼.*匯入順序.*1/);
    f.press('[data-action="commit-gl"]');
    const payload = plain(f.last('mappingCommitGl').payload);
    assert.equal(Object.hasOwn(payload.mapping, 'lineItem'), false);
  }
});

test('mapping: voucher fill-down precedes automatic numbering only when both are selected', async () => {
  const f = journey({ draft: DUAL });
  const voucher = () => f.need('[data-fill-down-field="voucherNumber"]').closest('li');
  assert.doesNotMatch(voucher().textContent, /項次/);
  f.tick('[data-fill-down-field="voucherNumber"]', true);
  assert.match(voucher().textContent, /先.*傳票號碼.*再.*項次/);
  f.choose('[data-mapping-key="lineItem"]', 'Dept');
  assert.doesNotMatch(voucher().textContent, /項次/);
  f.choose('[data-mapping-key="lineItem"]', '');
  f.press('[data-action="commit-gl"]');
  f.last('mappingCommitGl').resolve(commitReply({ fillDownFields: ['voucherNumber'], fillDownCount: 1 }));
  await settleAll();
  f.timers.run();
  assert.match(f.need('.mapping-summary__facts').textContent, /傳票文件項次.*自動編號/);
});

test('mapping: four fill-down rows fit before scrolling and the RDE editor stays beside its source', () => {
  const css = require('node:fs').readFileSync(require('node:path').join(__dirname, '../../JET/wwwroot/css/app.css'), 'utf8');
  const rule = selector => css.split(selector + ' {')[1]?.split('}')[0] || '';
  assert.match(rule('.fill-down-list'), /max-height:\s*calc\(4 \* var\(--fill-row-height\)\)/);
  assert.match(rule('.fill-down-field'), /min-height:\s*var\(--fill-row-height\)/);
  assert.doesNotMatch(rule('.rde-field__controls'), /margin-left:\s*auto/);
  const f = journey({ draft: DUAL });
  assert.equal(f.$('[data-rde-created-date]'), null);
  f.choose('[data-rde-column="Dept"]', 'text');
  const row = f.need('[data-rde-column="Dept"]').closest('li');
  assert.ok(row.querySelector('[data-rde-label="Dept"]') && row.querySelector('select[data-rde-column="Dept"]'));
  assert.ok(row.querySelector('option[value="createdDate"]'));
});

test('mapping: fill-down ticks follow the mapped fields, go out only when chosen and come back with the filled count', async () => {
  const f = journey({ draft: DUAL });
  assert.ok(f.legendGroup('往下填補空白') !== null, 'the fill-down group is rendered');
  const offered = () => f.$$('[data-fill-down-field]').map(box => box.getAttribute('data-fill-down-field'));
  assert.deepEqual(offered(), ['voucherNumber', 'glDate', 'accountNumber', 'accountName', 'description', 'debitAmount', 'creditAmount'],
    'only fields with a source column, in field order');
  const row = f.need('[data-fill-down-field="voucherNumber"]').closest('li');
  assert.equal(row.textContent.trim(), '傳票號碼');
  assert.match(row.querySelector('label').getAttribute('title'), /來源欄.*Doc/);

  f.tick('[data-fill-down-field="glDate"]', true);
  f.tick('[data-fill-down-field="voucherNumber"]', true);
  assert.deepEqual(f.optionsNow().fillDownFields, ['voucherNumber', 'glDate'], 'ticks are kept in field order');
  f.press('[data-action="commit-gl"]');
  const first = plain(f.last('mappingCommitGl').payload);
  assertNoInternalKeys(first);
  assert.deepEqual(first, { mapping: DUAL, amountMode: 'dual', approvalDateMode: 'unmapped', manualAutoPolicy: DEFAULT_MANUAL, rdeFields: [],
    fillDownFields: ['voucherNumber', 'glDate'] });
  f.last('mappingCommitGl').resolve(commitReply({ fillDownFields: ['voucherNumber', 'glDate'], fillDownCount: 6 }));
  await settleAll();
  f.timers.run();
  const facts = f.$$('[data-bind="gl-committed-options"] li').map(item => item.textContent);
  assert.ok(facts.includes('往下填補空白：傳票號碼、總帳日期'), facts.join(' | '));
  assert.match(f.need('.mapping-summary__facts').textContent, /往下填補 6 格空白/);
  const messages = f.store.getState().messages.map(message => message.text);
  assert.ok(messages.some(text => /已確認配對/.test(text) && /往下填補 6 格空白/.test(text)), messages.join(' | '));

  // 重新配對後全部取消勾選，送出時就不帶 fillDownFields。
  f.press('[data-action="remap-gl"]');
  f.tick('[data-fill-down-field="voucherNumber"]', false);
  f.tick('[data-fill-down-field="glDate"]', false);
  f.press('[data-action="commit-gl"]');
  const second = plain(f.last('mappingCommitGl').payload);
  assert.ok(!Object.hasOwn(second, 'fillDownFields'), 'nothing chosen, nothing sent');
  f.last('mappingCommitGl').reject(new Error('synthetic'));
  await settleAll();

  // 拿掉欄位的來源欄，勾選跟著消失，清單也不再列它。
  f.tick('[data-fill-down-field="accountNumber"]', true);
  assert.deepEqual(f.optionsNow().fillDownFields, ['accountNumber']);
  f.choose('select[data-mapping-key="accountNumber"]', '');
  assert.deepEqual(f.optionsNow().fillDownFields, []);
  assert.ok(!offered().includes('accountNumber'));
});

/* ---- 確認配對後的日期提醒 ------------------------------------------------ */

// 來源的日期有讀不成日期的值，或年份不尋常的日期時，確認配對照常完成，摘要裡多一塊日期提醒。
// 每個欄位寫出來源欄、筆數與 JET 怎麼處理，每個值把有問題的那一段標出來，旁邊寫原因、筆數與列號。
test('mapping: date notices mark the wrong part of each value and say how the rows were handled', async () => {
  const f = journey({ draft: DUAL });
  f.press('[data-action="commit-gl"]');
  f.last('mappingCommitGl').resolve(commitReply({ dateNotices: [
    { field: 'glDate', label: '總帳日期', sourceColumn: 'Date', kind: 'unrecognized', handling: 'excluded', count: 14, omittedValueRowCount: 2,
      values: [
        { value: '2025-13-45', count: 1, markStart: 5, markLength: 2, problem: 'noSuchDate', rows: [{ source: null, row: 3 }] },
        { value: '45292', count: 11, markStart: 0, markLength: 5, problem: 'number', rows: [{ source: null, row: 4 }, { source: null, row: 9 }] },
      ] },
    { field: 'approvalDate', label: '傳票核准日', sourceColumn: 'Approved', kind: 'unrecognized', handling: 'notUsed', count: 1, omittedValueRowCount: 0,
      values: [{ value: '<b>N/A</b>', count: 1, markStart: 0, markLength: 10, problem: 'notDate', rows: [{ source: null, row: 7 }] }] },
    { field: 'rde-1', label: '到期日', sourceColumn: 'Due', kind: 'unusualYear', handling: 'kept', count: 2, omittedValueRowCount: 0,
      values: [{ value: '9999-12-31', count: 2, markStart: 0, markLength: 4, problem: null,
        rows: [{ source: '甲.xlsx', row: 5 }, { source: '乙.xlsx', row: 5 }] }] },
  ] }));
  await settleAll();
  f.timers.run();

  const box = f.need('[data-bind="mapping-date-notices"]');
  assert.equal(box.getAttribute('role'), 'status');
  assert.match(box.querySelector('.date-notice__title').textContent, /日期提醒/);
  const fields = box.querySelectorAll('.date-notice__field');
  assert.equal(fields.length, 3);
  const head = index => fields[index].querySelector('.date-notice__head').textContent;
  assert.match(head(0), /總帳日期/); assert.match(head(0), /來源欄「Date」/);
  assert.match(head(0), /14 筆無法辨識/); assert.match(head(0), /列入 GL\(未納入測試\)/);
  assert.match(head(1), /傳票核准日/); assert.match(head(1), /1 筆無法辨識/); assert.match(head(1), /當成沒有日期/);
  assert.match(head(2), /到期日/); assert.match(head(2), /2 筆年份不尋常/); assert.match(head(2), /照來源資料保留/);

  // 值照原文顯示，標出來的只有後端指的那一段。
  const specimens = box.querySelectorAll('.date-specimen');
  assert.deepEqual(specimens.map(node => node.textContent), ['2025-13-45', '45292', '<b>N/A</b>', '9999-12-31']);
  assert.deepEqual(specimens.map(node => node.querySelector('mark').textContent), ['13', '45292', '<b>N/A</b>', '9999']);
  assert.equal(box.querySelector('b'), null, 'source text is never rendered as markup');

  const values = fields[0].querySelectorAll('.date-notice__value');
  assert.match(values[0].textContent, /日曆上沒有這一天/); assert.match(values[0].textContent, /第 3 列/);
  assert.doesNotMatch(values[0].textContent, /1 筆/, 'a value seen once carries no count');
  assert.match(values[1].textContent, /只有數字，看不出年月日/); assert.match(values[1].textContent, /11 筆/);
  assert.match(values[1].textContent, /第 4、9 列等/, 'more rows than the ones listed');
  assert.match(fields[0].querySelector('.date-notice__more').textContent, /另有 2 筆其他的值未列出/);
  assert.equal(fields[1].querySelector('.date-notice__more'), null);
  assert.match(fields[1].querySelector('.date-notice__value').textContent, /不是日期/);
  const kept = fields[2].querySelector('.date-notice__value').textContent;
  assert.match(kept, /年份不在 1900 到 2100 年之間/); assert.match(kept, /甲\.xlsx 第 5 列、乙\.xlsx 第 5 列/);
  assert.doesNotMatch(kept, /列等/, 'every row of the value is listed');

  // 列入 GL(未納入測試) 的那一則可以直接打開那份資料，其他兩則沒有這個入口。
  assert.equal(box.querySelectorAll('[data-action="preview-date-excluded"]').length, 1);
  assert.ok(fields[0].querySelector('[data-action="preview-date-excluded"].jet-view--preview') !== null);

  // 訊息面板只留一則摘要，細節在配對區。無法辨識的日期照舊版的說法，逐欄寫出對應的來源欄位與筆數，
  // 其他需要留意的日期只寫筆數。
  const messages = f.store.getState().messages.filter(message => /日期/.test(message.text));
  assert.deepEqual(plain(messages.map(message => ({ text: message.text, level: message.level }))),
    [{ text: 'GL 配對提醒：【總帳日期】對應的來源欄位「Date」有 14 筆無法辨識的日期，' +
      '【傳票核准日】對應的來源欄位「Approved」有 1 筆無法辨識的日期，另有 2 筆日期需要留意。', level: 'warn' }]);

  // 重新配對並再確認一次，這次沒有任何提醒，日期提醒那一塊就跟著消失。
  f.press('[data-action="remap-gl"]');
  f.press('[data-action="commit-gl"]');
  f.last('mappingCommitGl').resolve(commitReply({ dateNotices: [] }));
  await settleAll();
  f.timers.run();
  assert.equal(f.$('[data-bind="mapping-date-notices"]'), null);
});

// 年份多打成五位數以上的日期只標出年份那一段，原因寫年份超過四位數，不會寫成「不是日期」。
test('mapping: a date whose year has more than four digits says so and marks only the year', async () => {
  const f = journey({ draft: DUAL });
  f.press('[data-action="commit-gl"]');
  f.last('mappingCommitGl').resolve(commitReply({ dateNotices: [
    { field: 'approvalDate', label: '傳票核准日', sourceColumn: 'Approved', kind: 'unrecognized', handling: 'notUsed', count: 1, omittedValueRowCount: 0,
      values: [{ value: '99999/02/01', count: 1, markStart: 0, markLength: 5, problem: 'yearTooLong', rows: [{ source: null, row: 2 }] }] },
  ] }));
  await settleAll();
  f.timers.run();

  const box = f.need('[data-bind="mapping-date-notices"]');
  const specimen = box.querySelector('.date-specimen');
  assert.equal(specimen.textContent, '99999/02/01');
  assert.equal(specimen.querySelector('mark').textContent, '99999');
  const value = box.querySelector('.date-notice__value').textContent;
  assert.match(value, /年份超過四位數/);
  assert.doesNotMatch(value, /不是日期/);
});

// 三位數年份，以及年份不在 1900 到 2100 年的帶時間寫法，各自寫出自己的原因，不會退回寫成「不是日期」或「日曆上沒有這一天」。
test('mapping: a three-digit year and a worded date outside 1900 to 2100 each name their own reason', async () => {
  const f = journey({ draft: DUAL });
  f.press('[data-action="commit-gl"]');
  f.last('mappingCommitGl').resolve(commitReply({ dateNotices: [
    { field: 'approvalDate', label: '傳票核准日', sourceColumn: 'Approved', kind: 'unrecognized', handling: 'notUsed', count: 2, omittedValueRowCount: 0,
      values: [
        { value: '114/6/11', count: 1, markStart: 0, markLength: 3, problem: 'yearTooShort', rows: [{ source: null, row: 2 }] },
        { value: '1899/6/11 08:30', count: 1, markStart: 0, markLength: 4, problem: 'looseYearOutOfRange', rows: [{ source: null, row: 3 }] },
      ] },
  ] }));
  await settleAll();
  f.timers.run();

  const box = f.need('[data-bind="mapping-date-notices"]');
  assert.deepEqual(box.querySelectorAll('.date-specimen mark').map(node => node.textContent), ['114', '1899']);
  const values = box.querySelectorAll('.date-notice__value').map(node => node.textContent);
  assert.match(values[0], /年份不到四位數/);
  assert.match(values[1], /這種寫法只收 1900 到 2100 年/);
  for (const text of values) {
    assert.doesNotMatch(text, /不是日期/);
    assert.doesNotMatch(text, /日曆上沒有這一天/);
  }
});

// 1900-01-01 到 1900-02-28 的日期讀得成，年份也不算不尋常，但底稿會把它們寫成文字。
// 日期提醒因此另列一則，寫出筆數、底稿寫成文字與照來源資料保留，值旁邊寫早於 1900-03-01。
test('mapping: dates before 1900-03-01 within 1900 say they are written as text in the working paper', async () => {
  const f = journey({ draft: DUAL });
  f.press('[data-action="commit-gl"]');
  f.last('mappingCommitGl').resolve(commitReply({ dateNotices: [
    { field: 'approvalDate', label: '傳票核准日', sourceColumn: 'Approved', kind: 'textInWorkingPaper', handling: 'kept', count: 2, omittedValueRowCount: 0,
      values: [
        { value: '1900-01-15', count: 1, markStart: 0, markLength: 10, problem: null, rows: [{ source: null, row: 2 }] },
        { value: '1900/2/28', count: 1, markStart: 0, markLength: 9, problem: null, rows: [{ source: null, row: 3 }] },
      ] },
  ] }));
  await settleAll();
  f.timers.run();

  const box = f.need('[data-bind="mapping-date-notices"]');
  const head = box.querySelector('.date-notice__head').textContent;
  assert.match(head, /2 筆底稿寫成文字/);
  assert.match(head, /照來源資料保留/);
  const values = box.querySelectorAll('.date-notice__value').map(node => node.textContent);
  assert.equal(values.length, 2);
  for (const text of values) {
    assert.match(text, /早於 1900-03-01/);
    assert.doesNotMatch(text, /年份不在 1900 到 2100 年之間/);
    assert.doesNotMatch(text, /不是日期/);
  }
  assert.equal(box.querySelectorAll('[data-action="preview-date-excluded"]').length, 0);
});

// 沒有無法辨識的日期，只有年份不尋常或底稿寫成文字的日期時，訊息面板只寫筆數。
test('mapping: the message keeps the plain count when no date is unrecognized', async () => {
  const f = journey({ draft: DUAL });
  f.press('[data-action="commit-gl"]');
  f.last('mappingCommitGl').resolve(commitReply({ dateNotices: [
    { field: 'approvalDate', label: '傳票核准日', sourceColumn: 'Approved', kind: 'unusualYear', handling: 'kept', count: 1, omittedValueRowCount: 0,
      values: [{ value: '9999-12-31', count: 1, markStart: 0, markLength: 4, problem: null, rows: [{ source: null, row: 2 }] }] },
    { field: 'approvalDate', label: '傳票核准日', sourceColumn: 'Approved', kind: 'textInWorkingPaper', handling: 'kept', count: 2, omittedValueRowCount: 0,
      values: [{ value: '1900-01-15', count: 2, markStart: 0, markLength: 10, problem: null, rows: [{ source: null, row: 3 }, { source: null, row: 4 }] }] },
  ] }));
  await settleAll();
  f.timers.run();

  const messages = f.store.getState().messages.filter(message => /日期/.test(message.text));
  assert.deepEqual(plain(messages.map(message => ({ text: message.text, level: message.level }))),
    [{ text: 'GL 配對提醒：來源有 3 筆日期需要留意。', level: 'warn' }]);
});

// 確認配對時的日期提醒和配對一起存在案件資料庫，重開案件時，第三步摘要的同一個位置照樣列出，
// 這樣訊息面板那則配對提醒的明細才找得到。開啟案件時不再多寫一則訊息。
// 後端存下、讀回與清除由 GlDateNoticeReopenTests 核對。
test('mapping: a reopened case shows the date notices saved with the confirmed mapping', () => {
  const f = journey();
  const reopen = dateNotices => f.window.JetUi.applyLoadedProject({ project: { projectId: 'reopened-notices', currentStep: 2 },
    importState: { gl: { batchId: 'gl-n', columns: GL_COLUMNS, rowCount: 3 } },
    mapping: { gl: { mapping: DUAL, amountMode: 'dual', approvalDateMode: 'unmapped', committedUtc: '2025-12-31T00:00:00Z',
      ...(dateNotices ? { dateNotices } : {}) } } },
  { stayOnCurrentStep: true });
  reopen([
    { field: 'glDate', label: '總帳日期', sourceColumn: 'Date', kind: 'unrecognized', handling: 'excluded', count: 2, omittedValueRowCount: 0,
      values: [{ value: '2025-13-45', count: 2, markStart: 5, markLength: 2, problem: 'noSuchDate',
        rows: [{ source: null, row: 3 }, { source: null, row: 8 }] }] },
  ]);

  const box = f.need('[data-bind="mapping-date-notices"]');
  const fields = box.querySelectorAll('.date-notice__field');
  assert.equal(fields.length, 1);
  const head = fields[0].querySelector('.date-notice__head').textContent;
  assert.match(head, /總帳日期/); assert.match(head, /來源欄「Date」/); assert.match(head, /2 筆無法辨識/);
  assert.deepEqual(box.querySelectorAll('.date-specimen').map(node => node.textContent), ['2025-13-45']);
  assert.match(fields[0].querySelector('.date-notice__value').textContent, /第 3、8 列/);
  assert.equal(box.querySelectorAll('[data-action="preview-date-excluded"]').length, 1);
  assert.deepEqual(plain(f.store.getState().messages.filter(message => /日期/.test(message.text))), []);

  // 沒有存下提醒的案件（確認配對時沒有提醒，或開啟案件的回應沒有這一項），摘要裡沒有這一塊。
  reopen([]);
  assert.equal(f.$('[data-bind="mapping-date-notices"]'), null);
  reopen(null);
  assert.equal(f.$('[data-bind="mapping-date-notices"]'), null);
});

// 欄位改選另一個來源欄時，勾選保留並改填新的來源欄。重新匯入後新資料沒有那個來源欄時，勾選跟著消失。
test('mapping: a fill-down tick stays when the field moves to another source column and goes when a reimport drops the column', () => {
  const f = journey({ draft: DUAL });
  f.tick('[data-fill-down-field="accountName"]', true);
  f.choose('select[data-mapping-key="accountName"]', 'Dept');
  assert.deepEqual(f.optionsNow().fillDownFields, ['accountName'], 'the tick follows the field to its new source column');
  assert.equal(f.need('[data-fill-down-field="accountName"]').checked, true);
  f.store.setImportResult('gl', { batchId: 'gl-2', columns: GL_COLUMNS.filter(column => column !== 'Dept'), rowCount: 3 });
  assert.deepEqual(f.optionsNow().fillDownFields, [], 'a reimport without the source column drops the tick');
});

test('mapping: a reopened case shows its fill-down choices ticked', () => {
  const f = journey({ draft: DUAL, options: { fillDownFields: ['glDate'] } });
  assert.equal(f.need('[data-fill-down-field="glDate"]').checked, true);
  assert.equal(f.need('[data-fill-down-field="voucherNumber"]').checked, false);
});

// 勾選依來源欄成組。填補是對來源欄做的，所以配到同一個來源欄的欄位一起勾、一起取消，送出時也一起送。
// 後端的成組規則由 GlFillDownWorkflowTests 核對。
test('mapping: fields sharing one source column are ticked, unticked and sent together for fill-down', async () => {
  const f = journey({ draft: { ...DUAL, approvalDate: 'Date' } });
  f.tick('[data-fill-down-field="glDate"]', true);
  assert.deepEqual(f.optionsNow().fillDownFields, ['glDate', 'approvalDate'], 'the other field on the same source column joins');
  assert.equal(f.need('[data-fill-down-field="approvalDate"]').checked, true);
  f.press('[data-action="commit-gl"]');
  assert.deepEqual(plain(f.last('mappingCommitGl').payload).fillDownFields, ['glDate', 'approvalDate']);
  f.last('mappingCommitGl').reject(new Error('synthetic'));
  await settleAll();
  f.tick('[data-fill-down-field="approvalDate"]', false);
  assert.deepEqual(f.optionsNow().fillDownFields, [], 'unticking one unticks the other on the same source column');
  assert.equal(f.need('[data-fill-down-field="glDate"]').checked, false);
});

// 填補格數和配對一起儲存，重開案件時第三步摘要照樣列出填了幾格。
// 後端儲存的格數由 GlFillDownWorkflowTests 核對。
test('mapping: a reopened case lists how many blank cells the confirmed mapping filled', () => {
  const f = journey();
  f.window.JetUi.applyLoadedProject({ project: { projectId: 'filled', currentStep: 2 },
    importState: { gl: { batchId: 'gl-f', columns: GL_COLUMNS, rowCount: 3 } },
    mapping: { gl: { mapping: DUAL, amountMode: 'dual', approvalDateMode: 'unmapped', fillDownFields: ['voucherNumber'], fillDownCount: 4,
      committedUtc: '2025-12-31T00:00:00Z' } } },
  { stayOnCurrentStep: true });
  assert.match(f.need('.mapping-summary__facts').textContent, /往下填補 4 格空白/);
  const facts = f.$$('[data-bind="gl-committed-options"] li').map(item => item.textContent);
  assert.ok(facts.includes('往下填補空白：傳票號碼'), facts.join(' | '));
});

// 「讀取來源值」依勾選先填補再計數，來源欄勾了往下填補時請求帶 fillDown，畫面寫填補後的列數，確認前的提醒寫空白列數。
// 改勾選時就地重新計數，清單留在原處並說明正在重新計數，回覆到了才換成新的列數。沒勾時請求不帶這一項。
test('mapping: reading source values of a filled-down column counts after filling and recounts in place when the tick changes', async () => {
  const f = journey({ draft: { ...DUAL, isManual: 'Manual' } });
  const manual = () => f.legendGroup('人工/自動分錄代碼');
  const preflight = () => { const node = f.body().querySelector('[data-bind="mapping-preflight-gl"]'); return node === null ? '' : node.textContent; };
  f.tick('[data-fill-down-field="isManual"]', true);
  f.press('[data-action="load-manual-profile"]');
  assert.deepEqual(plain(f.last('mappingValueProfile').payload),
    { dataset: 'gl', sourceColumn: 'Manual', limit: 50, comparisonValues: ['1', '0'], checkSourceValues: true, fillDown: true });
  f.last('mappingValueProfile').resolve({ blankCount: 1, distinctCount: 2, truncated: false,
    values: [{ value: '1', count: 5 }, { value: '0', count: 4 }], comparisonGroups: [['1'], ['0']], missingComparisonValues: [] });
  await settleAll();
  assert.match(manual().textContent, /往下填補後共 2 種值、空白 1 列/);
  assert.match(preflight(), /來源空白有 1 列/);

  const before = f.sent('mappingValueProfile').length;
  f.tick('[data-fill-down-field="isManual"]', false);
  await settleAll();
  const recounts = f.sent('mappingValueProfile').slice(before).filter(request => !plain(request.payload).comparisonOnly);
  assert.equal(recounts.length, 1, 'unticking asks for the counts again once');
  assert.deepEqual(plain(recounts[0].payload),
    { dataset: 'gl', sourceColumn: 'Manual', limit: 50, comparisonValues: ['1', '0'], checkSourceValues: true });
  assert.equal(manual().querySelectorAll('.value-assign').length, 2, 'the value list stays while recounting');
  assert.match(manual().textContent, /重新計數/);
  assert.ok(!/來源空白有/.test(preflight()), 'the old blank warning is not shown while recounting');

  recounts[0].resolve({ blankCount: 6, distinctCount: 2, truncated: false,
    values: [{ value: '1', count: 2 }, { value: '0', count: 2 }], comparisonGroups: [['1'], ['0']], missingComparisonValues: [] });
  await settleAll();
  assert.match(manual().textContent, /共 2 種值、空白 6 列/);
  assert.ok(!/往下填補後/.test(manual().textContent));
  assert.ok(!/重新計數/.test(manual().textContent));
  assert.match(preflight(), /來源空白有 6 列/);
});

// 過帳狀態的來源欄被往下填補時，讀取來源值同樣要填補後的列數。填補是對來源欄做的，所以看的是來源欄有沒有被填。
test('mapping: reading posting-status values asks for filled counts when its source column is filled down', () => {
  const f = journey({ draft: DUAL });
  f.choose('select[data-mapping-key="postingStatus"]', 'Posting');
  f.tick('[data-fill-down-field="postingStatus"]', true);
  f.press('[data-action="load-posting-profile"]');
  assert.deepEqual(plain(f.last('mappingValueProfile').payload),
    { dataset: 'gl', sourceColumn: 'Posting', limit: 50, comparisonValues: [], checkSourceValues: false, fillDown: true });
});

// 改配對時，往下填補的勾選不會因為先勾哪一個欄位而不同。把配對改回已確認的樣子也不算有修改，這一點由下一則測試核對。
// 畫面上看到的勾選，就是送出與比對時的勾選。
test('mapping: remapping a field that shares a filled-down source column keeps what the screen showed ticked', async () => {
  // 先勾傳票號碼，再把總帳日期也配到同一個來源欄，畫面兩個都勾。把總帳日期配回原本的來源欄時，勾選跟著它過去。
  const f = journey({ draft: DUAL });
  f.tick('[data-fill-down-field="voucherNumber"]', true);
  f.choose('select[data-mapping-key="glDate"]', 'Doc');
  assert.equal(f.need('[data-fill-down-field="glDate"]').checked, true, 'the field on the same source column shows ticked');
  f.choose('select[data-mapping-key="glDate"]', 'Date');
  assert.equal(f.need('[data-fill-down-field="glDate"]').checked, true, 'the tick follows the field to its new source column');
  f.press('[data-action="commit-gl"]');
  assert.deepEqual(plain(f.last('mappingCommitGl').payload).fillDownFields, ['voucherNumber', 'glDate']);
});

test('mapping: taking a field off a filled-down source column and putting it back matches the confirmed mapping again', async () => {
  const f = journey({ draft: { ...DUAL, glDate: 'Doc' } });
  f.tick('[data-fill-down-field="voucherNumber"]', true);
  f.press('[data-action="commit-gl"]');
  assert.deepEqual(plain(f.last('mappingCommitGl').payload).fillDownFields, ['voucherNumber', 'glDate']);
  f.last('mappingCommitGl').resolve(commitReply({ fillDownFields: ['voucherNumber', 'glDate'], fillDownCount: 2 }));
  await settleAll();
  f.timers.run();
  f.press('[data-action="remap-gl"]');
  f.timers.run();
  f.choose('select[data-mapping-key="glDate"]', '');
  assert.match(f.need('[data-bind="mapping-banner-gl"]').textContent, /修改/);
  f.choose('select[data-mapping-key="glDate"]', 'Doc');
  assert.ok(f.$('[data-bind="mapping-banner-gl"]') === null, 'putting the field back on the same source column is no change');
  assert.equal(f.need('[data-fill-down-field="glDate"]').checked, true);
});
