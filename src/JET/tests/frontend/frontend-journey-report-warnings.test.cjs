'use strict';
// 變更已經儲存、但後端讀不回報告清單時的提醒。
//
// 使用者從案件清單開啟案件，在各步驟按下會改資料的按鈕。後端存好變更後，回應裡沒有報告清單，只有一句提醒。
// 每個動作各測一次：
//   - 第一步修改案件資料。
//   - 第二步匯入 GL、TB、國定假日、補班日與授權編製人員清單，移除授權編製人員清單，以及設定每週休息日。
//   - 第三步確認 GL 與 TB 的欄位配對。
//   - 第四步在 JET 儲存科目分類，以及匯入科目配對檔。
// 夾具是 support/frontend-fixtures.cjs 的 bootFullApp。它載入整個畫面，所以看得到訊息欄實際列出幾則，也看得到提醒有沒有出現在別處。
const nodeTest = require('node:test');
const assert = require('node:assert/strict');
const { plain, flush, bootFullApp, LOADED_RULE_DEFAULTS } = require('./support/frontend-fixtures.cjs');

// 請求等不到回應時，測試在 30 秒後直接失敗。
const test = (name, fn) => nodeTest(name, { timeout: 30000 }, fn);

const WARNING = '變更已儲存，但報告清單沒有更新，重新開啟案件就會更新。';
const CASE = { projectId: '合成案件', databaseProvider: 'sqlite', periodStart: '2025-01-01', periodEnd: '2025-12-31' };
const GL_COLUMNS = ['Doc', 'Date', 'Account', 'Name', 'Memo', 'Amount'];
const TB_COLUMNS = ['Code', 'CodeName', 'Change'];
const GL_DRAFT = { voucherNumber: 'Doc', glDate: 'Date', accountNumber: 'Account', accountName: 'Name', description: 'Memo', amount: 'Amount' };
const TB_DRAFT = { accountNumber: 'Code', accountName: 'CodeName', changeAmount: 'Change' };
const LISTED_REPORT = { reportId: 'validation-1', kind: 'validationReport', fileName: 'validation-1.xlsx', fileState: 'present', stale: false,
  generatedUtc: '2026-01-02T03:04:05Z', sourceRef: { validationResultId: 'v-1' } };

const imported = f => {
  f.store.setImportResult('gl', { batchId: 'gl-1', columns: GL_COLUMNS, rowCount: 3 });
  f.store.setImportResult('tb', { batchId: 'tb-1', columns: TB_COLUMNS, rowCount: 2 });
};
const mapped = f => {
  imported(f);
  f.store.setMappingCommitted('gl', { mode: 'signed', mapping: GL_DRAFT });
  f.store.setMappingCommitted('tb', { mode: 'direct', mapping: TB_DRAFT });
};

async function openCaseAt(stepIndex, arrange = () => {}) {
  const f = await bootFullApp([{ projectId: CASE.projectId, databaseProvider: CASE.databaseProvider }]);
  f.click('[data-action="picker-open"]');
  f.reply('project.load', { ...LOADED_RULE_DEFAULTS, project: { ...CASE, currentStep: stepIndex } }); await flush();
  f.reply('log.recent', { messages: [] }); await flush();
  arrange(f);
  f.store.setReports([LISTED_REPORT]);
  f.store.setStepIndex(stepIndex); await flush();
  const body = () => f.$('.stepflow-item--current .stepflow-item__body');
  const find = selector => { const node = body().querySelector(selector); assert.ok(node !== null, selector + ' rendered'); return node; };
  async function press(selector) {
    const node = find(selector);
    assert.equal(node.disabled, false, selector + ' enabled');
    node.dispatch('click'); await flush();
  }
  async function set(selector, value) {
    const node = find(selector);
    if (typeof value === 'boolean') node.checked = value; else node.value = value;
    node.dispatch('change'); await flush();
  }
  return { ...f, find, press, set };
}

async function importLedger(f, kind) {
  await f.press('[data-task-toggle="' + kind + '"]');
  await f.press('[data-action="wizard-replace-' + kind + '"]');
  f.reply('host.selectFiles', { files: [{ filePath: 'C:\\synthetic\\' + kind + '.csv', fileName: kind + '.csv' }] }); await flush();
  f.reply('import.inspectFile', { fileType: 'csv', columns: ['Code', 'Amount'], encoding: 'utf-8', delimiter: ',' }); await flush();
  await f.press('[data-action="wizard-confirm"]');
}

async function importCalendar(f, action) {
  await f.press('[data-task-toggle="calendar"]');
  await f.press('[data-action="' + action + '"]');
  f.reply('host.selectFile', { filePath: 'C:\\synthetic\\calendar.xlsx', fileName: 'calendar.xlsx' }); await flush();
}

const ledgerReply = { batchId: 'imported', rowCount: 5, addedRowCount: 5, columns: ['Code', 'Amount'], sources: [], warnings: [], openElsewhereWarnings: [] };

// act 從畫面上的按鈕操作到送出 action 為止，data 是後端存好變更後，除了報告清單與提醒之外的回應。
const CHANGES = [
  { action: 'project.update', step: 0, async act(f) {
    await f.press('[data-action="edit-project-metadata"]');
    const form = f.find('[data-bind="project-update-form"]');
    // 瀏覽器的 form 可以用欄位名稱直接取到欄位，假 DOM 沒有這個功能，所以在這裡補上。
    for (const node of form.querySelectorAll('input,select')) { const name = node.getAttribute('name'); if (name) form[name] = node; }
    form.clientName.value = '合成客戶';
    form.dispatch('submit', { target: form }); await flush();
  }, data: { project: { ...CASE, clientName: '合成客戶' }, warnings: [] } },
  { action: 'import.gl.fromFile', step: 1, act: f => importLedger(f, 'gl'), data: ledgerReply },
  { action: 'import.tb.fromFile', step: 1, act: f => importLedger(f, 'tb'), data: ledgerReply },
  { action: 'import.holiday.fromFile', step: 1, act: f => importCalendar(f, 'import-holiday'), data: { count: 3 } },
  { action: 'import.makeupDay.fromFile', step: 1, act: f => importCalendar(f, 'import-makeup'), data: { count: 1 } },
  { action: 'calendar.setNonWorkingDays', step: 1, async act(f) {
    await f.press('[data-task-toggle="calendar"]');
    await f.set('[data-bind="nonworking-days"] input[data-weekday="6"]', false);
  }, data: { nonWorkingDays: [0] } },
  { action: 'import.authorizedPreparer.fromFile', step: 1, async act(f) {
    await f.press('[data-task-toggle="authorizedPreparer"]');
    await f.press('[data-action="import-authorized-preparer"]');
    f.reply('host.selectFile', { filePath: 'C:\\synthetic\\preparers.xlsx', fileName: 'preparers.xlsx' }); await flush();
    f.reply('import.inspectFile', { fileType: 'excel', worksheets: [{ name: '合成表', columns: ['Id'], rowCountEstimate: 2 }] }); await flush();
    f.reply('import.previewFile', { columns: ['Id'], sampleRows: [['合成人員甲']], notices: [] }); await flush();
    await f.set('[data-ap-column]', 'Id');
    await f.press('[data-action="commit-authorized-preparer"]');
  }, data: { batchId: 'preparers', rowCount: 2, sourceColumn: 'Id', sourceRowCount: 2, blankRowCount: 0, duplicateRowCount: 0, matchedPreparerCount: 1 } },
  { action: 'import.authorizedPreparer.clear', step: 1,
    arrange: f => f.store.setAuthorizedPreparerState({ rowCount: 2, sourceColumn: 'Id', sourceRowCount: 2, blankRowCount: 0,
      duplicateRowCount: 0, matchedPreparerCount: 1 }),
    async act(f) {
      await f.press('[data-task-toggle="authorizedPreparer"]');
      await f.press('[data-action="clear-authorized-preparer"]');
    }, data: { cleared: true } },
  { action: 'mapping.commit.gl', step: 2,
    arrange(f) { imported(f); f.store.setMappingMode('gl', 'signed'); f.store.replaceMappingDraft('gl', GL_DRAFT); },
    act: f => f.press('[data-action="commit-gl"]'),
    data: { projectedRowCount: 3, approvalDateMode: 'unmapped', postingStatusPolicy: null, rdeFields: [], warnings: [] } },
  { action: 'mapping.commit.tb', step: 2,
    arrange(f) { imported(f); f.store.setMappingMode('tb', 'direct'); f.store.replaceMappingDraft('tb', TB_DRAFT); },
    act: f => f.press('[data-action="commit-tb"]'),
    data: { projectedRowCount: 2, warnings: [] } },
  { action: 'accountMapping.save', step: 3, arrange: mapped, async act(f) {
    f.reply('query.accountMappingPage', { rows: [{ accountNumber: '1000', accountName: '合成科目', categoryId: 'builtin.cash' }], nextCursor: null }); await flush();
    await f.set('[data-account-select-page]', true);
    await f.set('[data-account-bulk-category]', 'builtin.revenue');
    await f.press('[data-account-apply]');
    await f.press('[data-account-save]');
  }, data: { batchId: 'mapping-saved', rowCount: 1, hasAnyCategory: true, warnings: [] } },
  { action: 'import.accountMapping.fromFile', step: 3, arrange: mapped, async act(f) {
    await f.press('[data-action="toggle-account-excel"]');
    await f.press('[data-action="import-account-mapping"]');
    f.reply('host.selectFile', { filePath: 'C:\\synthetic\\mapping.csv', fileName: 'mapping.csv' }); await flush();
  }, data: { batchId: 'mapping-imported', rowCount: 1, fileName: 'mapping.csv', hasAnyCategory: true, blankCategoryCount: 0,
    mappingOnlyCount: 0, unmappedCount: 0, columnMappingWarning: null, warnings: [] } }
];

for (const { action, step, arrange, act, data } of CHANGES) {
  test(action + ': when the change is saved but the report list cannot be read back, the message panel shows one attention line and nothing else repeats it', async () => {
    const f = await openCaseAt(step, arrange);
    await act(f);
    assert.equal(f.sent(action).length, 1, 'the button sends the change once');
    f.reply(action, { ...data, reports: null, reportWarning: WARNING }); await flush();

    assert.deepEqual(f.messages().filter(message => message.text.includes(WARNING)), [{ text: WARNING, level: 'warn' }]);
    const shown = f.$('[data-bind="message-list"]').querySelectorAll('.messages__text').filter(node => node.textContent.includes(WARNING));
    assert.equal(shown.length, 1, 'the message panel lists it once');
    assert.equal(f.dom.content.textContent.split(WARNING).length - 1, 1, 'no other place on the screen repeats it');
    assert.deepEqual(f.messages().filter(message => message.level === 'error'), [], 'a saved change is not reported as a failure');
    assert.deepEqual(plain(f.state().reports.map(report => report.reportId)), ['validation-1'], 'the report list on screen stays');
  });
}
