'use strict';
// 畫面上的數量與主畫面步驟標題旁的狀態字的情境測試。
//
// 這裡測的使用者操作：
//   - 匯入一萬多列的 GL 後，看匯入卡寫的列數，以及來源清單上的列數與「欄名在第幾列」。
//   - 在六個步驟之間移動，看目前步驟標題旁的狀態字，收合目前步驟後看那一列，再打開流程總覽對照。
// 夾具用 support/frontend-fixtures.cjs 的 usageJourneyFixture 只畫中欄的步驟，用 remapAppFixture 畫步驟文件流與流程總覽。
// 畫面上的數量加千分位，Excel 列號這類位置不加。
// 步驟標題旁的狀態字和流程總覽用同一套。預期值一律寫死，不由被測程式算出。資料都是程式生成的合成資料。
const test = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const { usageJourneyFixture, remapAppFixture: baseRemapAppFixture, validationResultData, savedBlankDescription, readWwwroot } =
  require('./support/frontend-fixtures.cjs');

// 流程總覽需要 overview-bi.js。vm 沒有版面，所以 getComputedStyle 回傳不影響結果的固定值，做法和 frontend-journey-completion.test.cjs 相同。
function remapAppFixture() {
  const f = baseRemapAppFixture();
  f.window.getComputedStyle = () => ({ gridTemplateColumns: 'none', display: 'block', position: 'static' });
  vm.runInContext(readWwwroot('js/overview-bi.js'), f.context, { filename: 'overview-bi.js' });
  return f;
}

// 依流程逐步建立狀態：1 建立案件、2 匯入 GL 與 TB、3 兩邊配對都確認、4 資料驗證可繼續、5 已儲存情境。
function buildState(f, level) {
  const store = f.store;
  store.resetWorkflow();
  if (level >= 1) store.setProject({ projectId: 'wording-synthetic', periodStart: '2025-01-01', periodEnd: '2025-12-31' });
  if (level >= 2) for (const kind of ['gl', 'tb']) store.setImportResult(kind, { batchId: kind, rowCount: 2, columns: ['Account'] });
  if (level >= 3) for (const kind of ['gl', 'tb']) store.setMappingCommitted(kind, { mapping: {}, mode: kind === 'gl' ? 'dual' : 'debitCredit' });
  if (level >= 4) store.setResult('validate', validationResultData('v1'));
  if (level >= 5) { store.setSavedScenarios([savedBlankDescription('第一個')]); store.setFilterResultRef({ revision: 'r1', populationScope: 'auditPeriod' }); }
  store.setView('workflow');
}

test('the shared count format adds thousands separators to quantities', () => {
  const ui = usageJourneyFixture('import').window.JetUi;
  assert.equal(typeof ui.countText, 'function', 'one shared count format');
  assert.equal(ui.countText(1234567), '1,234,567');
  assert.equal(ui.countText(12345), '12,345');
  assert.equal(ui.countText('12345'), '12,345', 'a count that arrives as text is formatted the same way');
  assert.equal(ui.countText(-1234), '-1,234');
  assert.equal(ui.countText(999), '999');
  assert.equal(ui.countText(0), '0');
  assert.equal(ui.countText(null), '—', 'a missing count stays a dash');
});

test('the import task and its source list write row counts with thousands separators and leave the header row number as it is', () => {
  const f = usageJourneyFixture('import', { redraw: true });
  f.store.setImportResult('gl', { batchId: 'gl', rowCount: 12345, columns: ['Account', 'Amount'],
    sources: [{ sourceNo: 1, fileName: '合成總帳.xlsx', sheetName: 'GL', headerRow: 1200, rowCount: 12345, importedUtc: '2026-01-01T00:00:00Z' }] });
  f.draw('import');
  f.click('[data-task-toggle="gl"]');
  const card = f.$('[data-bind="import-card-gl"]');
  assert.ok(card !== null, 'the GL import card is drawn');
  const meta = f.$('[data-task-toggle="gl"]').closest('.import-task').querySelector('.import-task__meta').textContent;
  assert.equal(meta, '12,345 列，2 欄，1 來源');
  assert.equal(card.querySelector('td.source-list__rows').textContent, '12,345');
  // 欄名所在的列是 Excel 列號，表示位置，所以不加千分位。
  assert.match(card.querySelector('.source-list__detail').textContent, /欄名在第 1200 列/);
});

// 標題旁的狀態字和流程總覽同一階段的狀態字逐字相同，「尚缺」接在狀態字後面。
const HEADINGS = [
  { name: 'case created, standing on import', level: 1, step: 1, status: '可處理', missing: '尚缺：匯入 PBC-GL' },
  { name: 'GL imported, standing on import', level: 2, step: 1, status: '✓ 完成', missing: null },
  { name: 'GL imported, standing on validation before mapping', level: 2, step: 3, status: '等待前置步驟', missing: '尚缺：按「執行驗證」' },
  { name: 'validation eligible, standing on step five without scenarios', level: 4, step: 4, status: '可處理', missing: null },
  { name: 'scenarios saved, standing on step five', level: 5, step: 4, status: '✓ 完成', missing: null }
];

test('the current step heading uses the overview status words instead of a separate in-progress label', () => {
  const f = remapAppFixture();
  for (const entry of HEADINGS) {
    buildState(f, entry.level); f.store.setStepIndex(entry.step);
    f.app.renderContent(f.state, f.store.STEPS[entry.step]);
    const head = f.$('.stepflow-item--current .stepflow-item__status');
    assert.ok(head !== null, entry.name + ': heading status drawn');
    assert.equal(head.querySelector('.stepflow-item__flag').textContent, entry.status, entry.name + ': heading status');
    const missing = head.querySelector('.stepflow-item__cond');
    assert.equal(missing === null ? null : missing.textContent, entry.missing, entry.name + ': missing items');
    const overview = f.dom.element(); overview.innerHTML = f.app.overviewHtml(f.state);
    assert.equal(overview.querySelectorAll('.overview-stage__status')[entry.step].textContent, entry.status, entry.name + ': same words as the overview');
    assert.doesNotMatch(f.$('[data-bind="content"]').textContent, /進行中/, entry.name + ': no in-progress label');
  }
});

// 資料驗證執行過但不能繼續時，後端給的原因是一句完整的話。標題旁照原句寫，不接在「尚缺：」後面，
// 流程總覽同一步的提示也只寫那一句。
test('a backend reason beside the heading and in the overview stands as its own sentence instead of following 尚缺', () => {
  const f = remapAppFixture();
  const reason = '合成原因：資料驗證結果已過期，請按「重新執行驗證」。';
  buildState(f, 3);
  const validation = validationResultData('v1');
  validation.completenessTest = { ...validation.completenessTest, eligibility: { isEligible: false, reason } };
  f.store.setResult('validate', validation);
  f.store.setStepIndex(3);
  f.app.renderContent(f.state, f.store.STEPS[3]);
  assert.equal(f.$('.stepflow-item--current .stepflow-item__cond').textContent, reason);
  const overview = f.dom.element(); overview.innerHTML = f.app.overviewHtml(f.state);
  assert.equal(overview.querySelector('.overview-step-detail__attention p').textContent, reason);
});

test('validation overview and rerun button distinguish no result, unusable results and usable warnings', () => {
  const f = remapAppFixture();
  buildState(f, 3);
  f.store.setStepIndex(3);
  const current = () => {
    const overview = f.dom.element();
    overview.innerHTML = f.app.overviewHtml(f.state);
    return overview.querySelector('[data-overview-fact-key="validation.current-result"] .overview-step-fact__value').textContent;
  };
  assert.match(current(), /尚無/);
  const result = validationResultData('old');
  result.completenessTest.eligibility = { isEligible: false, reason: '合成結果已過期，請按「重新執行驗證」。' };
  f.store.setResult('validate', result);
  assert.match(current(), /需重新執行/);
  f.app.renderContent(f.state, f.store.STEPS[3]);
  assert.equal(f.$('[data-action="run-validate"]').classList.contains('btn--ghost'), false);
  const usable = validationResultData('current');
  usable.completenessTest.eligibility.warning = '合成差異';
  f.store.setResult('validate', usable);
  assert.match(current(), /已有結果/);
  f.app.renderContent(f.state, f.store.STEPS[3]);
  assert.equal(f.$('[data-action="run-validate"]').classList.contains('btn--ghost'), true);
});

test('a collapsed validation step announces the same recovery action and clears it after a usable result', () => {
  const f = remapAppFixture();
  buildState(f, 3);
  f.store.setStepIndex(3);
  f.store.setStepFlowCollapsed(true);
  const summary = () => {
    f.app.renderContent(f.state, f.store.STEPS[3]);
    return f.$('.stepflow-item--collapsed .stepflow-item__summary').textContent;
  };
  assert.match(summary(), /準備執行/);
  const reason = '合成結果已過期，請按「重新執行驗證」。';
  const previous = validationResultData('old');
  previous.completenessTest.eligibility = { isEligible: false, reason };
  f.store.setResult('validate', previous);
  assert.equal(summary(), reason);
  f.store.setResult('validate', validationResultData('new'));
  assert.equal(summary(), '已完成資料驗證');
});

test('consecutive locked steps share one visible reason and retain each accessible explanation', () => {
  const f = remapAppFixture();
  for (const [level, reason] of [[0, '需先建立案件'], [1, '需先完成資料匯入'], [2, '需先確認配對']]) {
    buildState(f, level);
    f.store.setStepIndex(level);
    f.app.renderContent(f.state, f.store.STEPS[level]);
    const rows = f.$('[data-bind="content"]').querySelectorAll('.stepflow-item--locked');
    assert.equal(rows.length, f.store.STEPS.length - level - 1);
    const labels = rows.map(row => row.querySelector('.stepflow-item__reason'));
    assert.ok(labels.every(label => label.textContent === reason));
    assert.deepEqual(labels.map(label => !label.classList.contains('visually-hidden')), labels.map((_, i) => i === 0));
  }
});

test('the collapsed current step shows the same status words', () => {
  const f = remapAppFixture();
  buildState(f, 2); f.store.setStepIndex(1); f.store.setStepFlowCollapsed(true);
  f.app.renderContent(f.state, f.store.STEPS[1]);
  const row = f.$('.stepflow-item--collapsed');
  assert.ok(row !== null, 'the collapsed row is drawn');
  assert.equal(row.querySelector('.stepflow-item__flag').textContent, '✓ 完成');
  buildState(f, 1); f.store.setStepIndex(1); f.store.setStepFlowCollapsed(true);
  f.app.renderContent(f.state, f.store.STEPS[1]);
  assert.equal(f.$('.stepflow-item--collapsed .stepflow-item__flag').textContent, '可處理');
  assert.doesNotMatch(f.$('[data-bind="content"]').textContent, /進行中/);
});
