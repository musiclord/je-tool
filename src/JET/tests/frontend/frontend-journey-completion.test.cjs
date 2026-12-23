'use strict';
// 第六步完成狀態、版本紀錄與三處進度顯示的情境測試。
//
// 這裡測的使用者操作有：只有過期底稿時查看第六步、匯出成功、上游重跑資料驗證、刪光情境後進第六步查看紀錄、
// 新增一般報告與新底稿，在流程總覽查看條件篩選結果的時間、寫入後讀不到結果的提示，以及規則更新後只匯出部分情境的狀態。
// 夾具用 support/frontend-fixtures.cjs 的 usageJourneyFixture 測第六步重繪，用 remapAppFixture 測左側目錄、步驟文件流與流程總覽。
// 測試直接用 Store.setSavedScenarios([]) 把情境清空，省去第五步的移除操作。
//
// 斷言不直接拿假 DOM 節點當失敗值，而是先用 === 轉成布林值，免得失敗報告把整棵假 DOM 展開。
// 預期值都寫成固定文字，有的案例逐字比對，有的只比對意思。
const test = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const { usageJourneyFixture, remapAppFixture: baseRemapAppFixture, settle, plain, savedBlankDescription, validationResultData, remapPaper, remapPrescreen, readWwwroot } = require('./support/frontend-fixtures.cjs');

// 這個檔案在 remapAppFixture 上多做兩件事，因為只有這裡用到，所以沒有收進共用的支援模組。
// 它會載入流程總覽分析區需要的 overview-bi.js。renderContent 排統計數字時會讀 getComputedStyle，但 vm 沒有版面，所以讓它回傳不影響結果的固定值。
function remapAppFixture() {
  const f = baseRemapAppFixture();
  f.window.getComputedStyle = () => ({ gridTemplateColumns: 'none', display: 'block', position: 'static' });
  vm.runInContext(readWwwroot('js/overview-bi.js'), f.context, { filename: 'overview-bi.js' });
  return f;
}

// 時間顯示成當地的年月日時分，例如「2026/10/02 12:57」。
// 執行環境的 ICU 在日期與時間之間可能放一般空白以外的空白字元，所以用 \s 比對任何一種空白。因為時區會變，這裡只比對格式，不比對固定的時刻。
const LOCAL_TIME = /\d{4}\/\d{2}\/\d{2}\s\d{2}:\d{2}/;

function paper(id, { stale = false, validationResultId = 'v1', scenarioRevision = 'r1', generatedUtc = '2026-01-01T00:00:00Z' } = {}) {
  return { reportId: id, kind: 'workingPaper', fileName: id + '.xlsx', fileState: 'asPublished', stale, generatedUtc,
    sourceRef: { validationResultId, scenarioRevision, scenarioPositions: [1, 2, 3] } };
}

function criteria(id, positions) {
  return { reportId: id, kind: 'criteriaSelectionReport', fileName: id + '.xlsx', fileState: 'asPublished', stale: false,
    generatedUtc: '2026-01-01T00:00:00Z', sourceRef: { validationResultId: 'v1', scenarioRevision: 'r1', scenarioPositions: positions } };
}

// 依流程逐步建立的七種狀態，加上「前五步完成、只有過期底稿」。expectedDone 是寫死的完成步數。
const STATES = [
  { name: 'no case', level: 0, expectedDone: 0 },
  { name: 'case created', level: 1, expectedDone: 1 },
  { name: 'GL and TB imported', level: 2, expectedDone: 2 },
  { name: 'both mappings confirmed', level: 3, expectedDone: 3 },
  { name: 'validation eligible', level: 4, expectedDone: 4 },
  { name: 'scenarios saved', level: 5, expectedDone: 5 },
  { name: 'current workingPaper exported', level: 6, expectedDone: 6 },
  { name: 'only an outdated workingPaper', level: 5, stalePaper: true, expectedDone: 5 }
];

function buildState(f, { level, stalePaper = false }) {
  const store = f.store;
  store.resetWorkflow();
  if (level >= 1) store.setProject({ projectId: 'completion-synthetic', periodStart: '2025-01-01', periodEnd: '2025-12-31' });
  if (level >= 2) for (const kind of ['gl', 'tb']) store.setImportResult(kind, { batchId: kind, rowCount: 2, columns: ['Account'] });
  if (level >= 3) for (const kind of ['gl', 'tb']) store.setMappingCommitted(kind, { mapping: {}, mode: kind === 'gl' ? 'dual' : 'debitCredit' });
  if (level >= 4) store.setResult('validate', validationResultData('v1'));
  if (level >= 5) { store.setSavedScenarios([savedBlankDescription('第一個'), savedBlankDescription('第二個'), savedBlankDescription('第三個')]); store.setFilterResultRef({ revision: 'r1', populationScope: 'auditPeriod' }); }
  if (level >= 6) store.setReports([paper('current')]);
  if (stalePaper) store.setReports([paper('outdated', { stale: true })]);
  store.setView('workflow');
}

function overviewOf(f) { const element = f.dom.element(); element.innerHTML = f.app.overviewHtml(f.state); return element; }

test('a working paper without scenarios does not ask for a filter rerun or another save', () => {
  const f = remapAppFixture();
  buildState(f, { level: 4 });
  f.store.setStepIndex(4);
  f.store.setStepFlowCollapsed(true);
  const value = key => overviewOf(f).querySelector('[data-overview-fact-key="' + key + '"] .overview-step-fact__value').textContent;
  const summary = () => {
    f.app.renderContent(f.state, f.store.STEPS[4]);
    return f.$('.stepflow-item--current .stepflow-item__summary').textContent;
  };
  assert.equal(value('filter.saved-scenarios'), '0 個');
  assert.doesNotMatch(value('filter.current-result'), /重新|已有結果|已匯出/);
  assert.match(summary(), /設定並儲存篩選情境/);
  const report = paper('without-scenarios', { scenarioRevision: null });
  report.sourceRef.scenarioPositions = [];
  f.store.setReports([report]);
  for (const text of [summary(), value('filter.current-result')]) {
    assert.match(text, /已匯出.*底稿/);
    assert.match(text, /沒有.*儲存.*情境/);
    assert.match(text, /不含.*篩選結果/);
    assert.doesNotMatch(text, /重新|設定並儲存/);
  }
  f.store.setReports([{ ...report, stale: true }]);
  assert.doesNotMatch(summary(), /已匯出/);
});

test('saved scenarios do not make a locked step clickable before validation is usable again', () => {
  const f = remapAppFixture();
  buildState(f, { level: 5 });
  f.store.setStepIndex(3);
  f.store.setResult('validate', null);
  f.store.setStaleState({ validation: true });
  f.app.renderStepNav(f.state, f.store.STEPS);
  assert.equal(f.$('.toc-item[data-step-index="4"]').disabled, true);
  assert.match(f.$('.toc-progress').textContent, /3\/6/);
  assert.match(overviewOf(f).querySelectorAll('.overview-stage__status')[4].textContent, /等待前置步驟/);
  f.app.renderContent(f.state, f.store.STEPS[3]);
  assert.match(f.$('.stepflow-item--locked .stepflow-item__name').textContent, /進階條件篩選/);
  f.store.setResult('validate', validationResultData('v2'));
  f.app.renderStepNav(f.state, f.store.STEPS);
  assert.equal(f.$('.toc-item[data-step-index="4"]').disabled, false);
  assert.match(f.$('.toc-progress').textContent, /5\/6/);
  assert.equal(f.state.filter.savedScenarios.length, 3);
});

test('the overview distinguishes an unusable prescreen result from an optional first run', () => {
  const f = remapAppFixture();
  buildState(f, { level: 4 });
  f.store.setStepIndex(3);
  const line = () => overviewOf(f).querySelector('[data-overview-fact-key="prescreen.current-result"]').textContent;
  assert.match(line(), /尚未執行/);
  f.store.setStaleState({ prescreen: true });
  assert.match(line(), /選用.*無法沿用/);
  f.store.setResult('prescreen', {
    resultRef: { resultId: 'p1', generatedUtc: '2026-01-01T00:00:00Z' },
    concentration: { status: 'NA' }, rulePeriod: { population: 2, rules: [] }
  });
  assert.match(line(), /已有結果/);
  f.store.setStaleState({ prescreen: true });
  assert.doesNotMatch(line(), /已有結果|尚未執行|2026/);
});

test('the workflow keeps six steps with mapping on its own and export last, and the table of contents lists exactly those', () => {
  const f = remapAppFixture();
  // 流程是這六步，欄位配對自成一步，最後一步是匯出底稿。
  assert.deepEqual(plain(f.store.STEPS), [
    { id: 'create', label: '建立案件' },
    { id: 'import', label: '匯入資料' },
    { id: 'mapping', label: '欄位配對' },
    { id: 'validate', label: '資料驗證與測試' },
    { id: 'filter', label: '進階條件篩選' },
    { id: 'export', label: '匯出底稿' }
  ]);
  f.store.setView('workflow'); f.app.renderStepNav(f.state, f.store.STEPS);
  const items = f.$('[data-bind="step-nav"]').querySelectorAll('.toc-item');
  assert.equal(items.length, 6);
  assert.equal(items.at(-1).querySelector('.toc-item__label').textContent, '匯出底稿');
});

// 左側進度、總覽與第六步共用同一個完成判斷，只認目前版本的底稿。
test('the left progress, the overview count and the step-six completion agree in every state and wherever the auditor stands', () => {
  const f = remapAppFixture();
  for (const entry of STATES) {
    for (const currentStepIndex of [0, 3, 5]) {
      buildState(f, entry); f.store.setStepIndex(currentStepIndex);
      const label = entry.name + ' at step ' + (currentStepIndex + 1);
      f.app.renderStepNav(f.state, f.store.STEPS);
      assert.match(f.$('.toc-progress').textContent, new RegExp('進度 ' + entry.expectedDone + '/6'), label + ': left progress');
      // 目錄裡完成的步驟會打勾，只有目前所在的那一步改標成目前位置。
      const tocDone = f.$('[data-bind="step-nav"]').querySelectorAll('.toc-item').map((item, index) => item.className.includes('toc-item--done') ? index : -1).filter(index => index >= 0);
      assert.deepEqual(tocDone, [0, 1, 2, 3, 4, 5].slice(0, entry.expectedDone).filter(index => index !== currentStepIndex), label + ': table of contents marks');
      const overview = overviewOf(f);
      assert.equal(overview.querySelector('[role="progressbar"]').getAttribute('aria-valuenow'), String(entry.expectedDone), label + ': overview count');
      const doneStages = overview.querySelectorAll('.overview-stage').map((stage, index) => stage.className.includes('overview-stage--done') ? index : -1).filter(index => index >= 0);
      assert.deepEqual(doneStages, [0, 1, 2, 3, 4, 5].slice(0, entry.expectedDone), label + ': overview stage marks');
      const exportStep = f.draw('export');
      assert.equal(!!exportStep.querySelector('.completion'), entry.expectedDone === 6, label + ': completion area');
      assert.equal(f.state.currentStepIndex, currentStepIndex, label + ': nothing moves the auditor');
    }
  }
});

function withoutSavedScenarios() {
  const f = usageJourneyFixture();
  f.store.setSavedScenarios([]);
  f.store.setFilterResultRef(null);
  return f;
}

test('the first unsaved draft is signalled without requiring a scenario to export', async () => {
  const f = withoutSavedScenarios();
  f.draw('export');
  assert.equal(f.$('[data-bind="export-unsaved-draft"]'), null);
  f.draw('filter');
  f.click('[data-common-card="blankDescription"]');
  f.draw('export');
  assert.ok(!!f.$('[data-bind="export-unsaved-draft"]'));
  assert.equal(f.$('[data-action="export-working-paper"]').disabled, false);
  f.change('[data-bind="include-prescreen-report"]', false);
  f.click('[data-action="export-working-paper"]'); await settle();
  assert.deepEqual(plain(f.request('exportWorkingPaperStream').payload.scenarioPositions), []);
});

for (const action of ['revalidate', 'edit project', 'change account mapping']) {
  test('an outdated working paper without scenarios no longer completes the case or shows its counts after ' + action, async () => {
    const f = withoutSavedScenarios();
    f.draw('export');
    f.change('[data-bind="include-prescreen-report"]', false);
    f.click('[data-action="export-working-paper"]'); await settle();
    const publishedReport = paper('first', { scenarioRevision: null });
    f.request('exportWorkingPaperStream').resolve({ publishedReport, reports: [publishedReport],
      sheetStats: [{ sheetName: 'Synthetic', rowsWritten: 12345 }] });
    await settle(); f.draw();
    assert.ok(!!f.$('.completion'));
    assert.match(f.dom.content.textContent, /12,345/);
    if (action === 'revalidate') {
      f.store.setResult('validate', { resultRef: { resultId: 'v2' }, completenessTest: { eligibility: { isEligible: true } } });
      f.store.applyMutationEffects({ reports: [{ ...publishedReport, stale: true }] });
    } else if (action === 'change account mapping') {
      const validation = { reportId: 'validation', kind: 'validationReport', stale: false };
      f.store.setReports([publishedReport, validation]);
      f.store.applyMutationEffects({ invalidatedResults: { validation: false, prescreen: true, filter: true, filterScenarios: true },
        staleState: null, reports: null, reportWarning: 'Synthetic' });
      assert.equal(f.state.reports[1].stale, false);
    } else {
      f.store.updateProjectMetadata({ project: { ...f.state.project, projectCode: 'P2' }, reports: null, reportWarning: 'Synthetic' });
    }
    f.draw();
    assert.equal(!!f.$('.completion'), false);
    assert.doesNotMatch(f.dom.content.textContent, /12,345/);
    assert.equal(f.state.reports[0].reportId, 'first');
  });
}

test('exporting a workingPaper completes the case inside step six, and a re-run validation withdraws it while the history stays', async () => {
  const f = usageJourneyFixture('export', { redraw: true });
  f.store.setStepIndex(5);
  f.store.setReports([remapPaper('older', true)]);
  assert.ok(f.$('.completion') === null, 'an outdated workingPaper does not complete the case');

  f.change('[data-bind="include-prescreen-report"]', false);
  f.click('[data-action="export-working-paper"]'); await settle();
  // 沒有條件篩選報告也能匯出，匯出的是全部已儲存的情境。
  assert.deepEqual(plain(f.request('exportWorkingPaperStream').payload), { validationResultId: 'v1', scenarioRevision: 'r1', scenarioPositions: [1, 2, 3] });
  const fresh = remapPaper('fresh');
  f.request('exportWorkingPaperStream').resolve({ publishedReport: fresh, reports: [remapPaper('older', true), fresh],
    sheetStats: [{ sheetName: 'Synthetic', rowsWritten: 3 }], filterResultsCurrent: true });
  await settle(); await settle();

  const completion = f.$('.completion');
  assert.ok(completion, 'completion appears after a successful export');
  assert.equal(completion.getAttribute('role'), 'status');
  // 「案件流程已完成」是第六步的完成標題，所以逐字比對。
  assert.equal(completion.querySelector('.completion__title').textContent, '案件流程已完成');
  assert.equal(f.state.currentStepIndex, 5, 'completion is a state of step six, not a seventh step');
  assert.equal(f.requests.some(r => r.action === 'projectSaveProgress'), false, 'completion does not save a new position');

  f.store.setResult('validate', { resultRef: { resultId: 'v2' }, completenessTest: { eligibility: { isEligible: true } } });
  assert.ok(f.$('.completion') === null, 'a re-run validation makes the exported workingPaper outdated');
  assert.deepEqual(f.$('.report-output').querySelectorAll('[data-report-id]').map(node => node.getAttribute('data-report-id')), ['fresh', 'older'],
    'both versions stay in the history');
});

// 左側目錄、流程總覽與第六步用同一個完成判斷。前面的步驟失效時，第六步不會獨自顯示流程已完成。
test('step six does not claim the case is complete while the sidebar treats the step as unfinished', () => {
  const f = usageJourneyFixture('export', { redraw: true });
  f.store.setReports([remapPaper('fresh')]);
  assert.ok(f.$('.completion'), 'a current working paper completes the case');
  f.store.setResult('validate', { resultRef: { resultId: 'v1' }, completenessTest: { eligibility: { isEligible: false, reason: '請按「重新執行驗證」' } } });
  assert.equal(f.window.JetUi.stepComplete(f.state, 5), false);
  assert.equal(f.$('.completion'), null);
});

test('a criteria report counts toward completion only when it covers every saved scenario, whatever is ticked for export', () => {
  const f = usageJourneyFixture('export', { redraw: true });
  const tags = () => f.$('.completion').querySelectorAll('.completion__tag').map(node => node.textContent);
  f.store.setReports([remapPaper('fresh'), criteria('criteria-all', [1, 2, 3])]);
  assert.deepEqual(tags(), ['條件篩選報告', '工作底稿']);
  const output = () => f.$('.completion__tags').textContent;
  assert.match(output(), /已產生.*條件篩選報告、工作底稿/);
  const css = require('node:fs').readFileSync(require('node:path').join(__dirname, '../../JET/wwwroot/css/app.css'), 'utf8');
  assert.doesNotMatch(css, /\.completion__tag::before/);
  // 只匯出其中兩個情境時，涵蓋全部情境的條件篩選報告仍算目前版本。
  f.change('[data-scenario-position="3"]', false); f.store.touch();
  assert.deepEqual(tags(), ['條件篩選報告', '工作底稿']);
  f.store.setReports([remapPaper('fresh'), criteria('criteria-part', [1, 2])]);
  assert.deepEqual(tags(), ['工作底稿'], 'a report for only some scenarios is not the current one');
  assert.match(output(), /已產生.*工作底稿$/);
  assert.doesNotMatch(output(), /、|條件篩選報告/);
  f.store.setReports([]);
  assert.equal(f.window.JetUi.stepGate(f.state, 5).ok, true, 'step six needs saved scenarios, not an intermediate report file');
});

// 完成摘要列出目前版本的預篩選報告、條件篩選報告與工作底稿，順序照產生的步驟。
// 沒有產生，或預篩選已經重新執行而報告是舊的，就不列。
test('the completion summary lists the prescreen report only when it belongs to the current prescreen result', () => {
  const f = usageJourneyFixture('export', { redraw: true });
  const output = () => f.$('.completion__tags').textContent;
  const prescreen = resultId => ({ reportId: 'prescreen-' + resultId, kind: 'prescreenReport', fileName: 'prescreen.xlsx', fileState: 'asPublished', stale: false,
    generatedUtc: '2026-01-01T00:00:00Z', sourceRef: { prescreenResultId: resultId } });
  f.store.setResult('prescreen', remapPrescreen('p1'));
  f.store.setReports([remapPaper('fresh'), criteria('criteria-all', [1, 2, 3]), prescreen('p1')]);
  assert.equal(output(), '已產生預篩選報告、條件篩選報告、工作底稿');
  f.store.setReports([remapPaper('fresh'), prescreen('p1')]);
  assert.equal(output(), '已產生預篩選報告、工作底稿');
  f.store.setReports([remapPaper('fresh'), prescreen('p0')]);
  assert.equal(output(), '已產生工作底稿', 'a report of an earlier prescreen result is not listed');
  f.store.setReports([remapPaper('fresh'), prescreen('p1')]); f.store.setStaleState({ prescreen: true }); f.store.touch();
  assert.equal(output(), '已產生工作底稿', 'an outdated prescreen result has no current report');
});

test('the overview counts a criteria report as current only when it covers every saved scenario', () => {
  const f = remapAppFixture();
  buildState(f, { level: 6 }); f.store.setStepIndex(4);
  const fact = () => overviewOf(f).querySelector('[data-overview-fact-key="filter.criteria-report"] .overview-step-fact__value').textContent;
  f.store.setReports([paper('current'), criteria('criteria-all', [1, 2, 3])]);
  assert.match(fact(), /criteria-all\.xlsx/);
  f.store.setReports([paper('current'), criteria('criteria-part', [1, 2])]);
  assert.doesNotMatch(fact(), /criteria-part/, 'a report for only some scenarios is not shown as the current one');
});

// 流程總覽第五步的「條件篩選」與「條件篩選報告」兩行，只在已儲存的情境有可用版本時寫出結果。
// 開啟案件檢查發現情境還要修改時，後端不給可用版本，這兩行就寫成需要重新執行與尚未產生。用字只比對意思。
test('the overview filter result and criteria report lines show a result only while the saved scenarios have a usable version', () => {
  const f = remapAppFixture();
  buildState(f, { level: 6 }); f.store.setStepIndex(4);
  f.store.setReports([paper('current'), criteria('criteria-all', [1, 2, 3])]);
  const value = key => overviewOf(f).querySelector('[data-overview-fact-key="' + key + '"] .overview-step-fact__value').textContent;
  assert.match(value('filter.current-result'), /已有結果/);
  assert.match(value('filter.criteria-report'), /criteria-all\.xlsx/);
  f.store.setFilterResultRef(null);
  assert.match(value('filter.current-result'), /需重新執行/);
  assert.doesNotMatch(value('filter.criteria-report'), /criteria-all/, 'a report without a usable version is not the current one');
});

test('the overview asks to reopen the case when saved scenario results cannot be read, and lists edits only for rule problems', () => {
  const f = remapAppFixture();
  buildState(f, { level: 6 });
  const scenarios = f.state.filter.savedScenarios;
  const unreadable = { scenarios, resultRef: null, staleState: null, reports: null,
    reportWarning: '變更已儲存，但畫面上的結果狀態與報告清單沒有更新，重新開啟案件就會更新。' };
  f.store.applyFilterCommit({ ...unreadable, filterScenarioCheck: { status: 'current', problems: [] } }, null, false);
  f.store.setStepIndex(4);
  const value = () => overviewOf(f).querySelector('[data-overview-fact-key="filter.current-result"]').textContent;
  const next = () => overviewOf(f).querySelector('.overview-step-detail__attention').textContent;
  assert.match(value(), /篩選情境已儲存，請重新開啟案件以讀取結果/);
  assert.doesNotMatch(value(), /需重新執行|已有結果/);
  assert.match(next(), /重新開啟案件/);
  f.store.setStepIndex(5);
  assert.match(next(), /重新開啟案件/);

  f.store.applyFilterCommit({ ...unreadable, filterScenarioCheck: { status: 'needsEdit',
    problems: [{ position: 1, name: '第一個', messages: ['尚未選擇比較方式'] }] } }, null, false);
  assert.match(next(), /修改.*篩選情境/);
  assert.match(f.draw('export').querySelector('.filter-scenario-problems').textContent, /第一個.*尚未選擇比較方式/);
});

test('the overview does not claim all filter results are ready after a rule upgrade or a partial export', () => {
  const f = remapAppFixture();
  buildState(f, { level: 5 }); f.store.setStepIndex(4);
  f.store.setFilterScenarioCheck({ status: 'recalculated', recalculatedCount: 3, problems: [] });
  f.store.setStaleState({ filter: true });
  const value = () => overviewOf(f).querySelector('[data-overview-fact-key="filter.current-result"]').textContent;
  assert.match(value(), /查看.*匯出.*重算/);
  assert.doesNotMatch(value(), /已有結果|已重算/);
  const selected = paper('one');
  selected.sourceRef.scenarioPositions = [1];
  f.store.applyReportExport({ publishedReport: selected, reports: [selected], filterResultsCurrent: false });
  assert.match(value(), /查看.*匯出.*重算/);
  const report = criteria('all', [1, 2, 3]);
  f.store.applyReportExport({ publishedReport: report, reports: [report, selected] });
  assert.match(value(), /已有結果/);
});

test('export stays off without a current validation result or when validation says the data cannot continue', () => {
  const f = usageJourneyFixture('export', { redraw: true });
  const exportOff = () => f.$('[data-action="export-working-paper"]').disabled;
  assert.equal(exportOff(), false, 'baseline: saved scenarios and an eligible validation allow export');
  f.store.setResult('validate', { resultRef: { resultId: 'v1' }, completenessTest: { eligibility: { isEligible: false, reason: '合成原因' } } });
  assert.equal(exportOff(), true, 'ineligible validation');
  f.store.setResult('validate', null);
  assert.equal(exportOff(), true, 'no validation result');
  // 即使驗證摘要仍在，只要缺少結果識別碼（例如結果已被後端撤回），就沒有可綁定的驗證結果，也無法匯出。
  f.store.setResult('validate', { completenessTest: { eligibility: { isEligible: true } } });
  assert.equal(exportOff(), true, 'no validation result id');
});

test('a new ordinary report replaces the older one of the same kind while every workingPaper version is kept', () => {
  const f = usageJourneyFixture('export', { redraw: true });
  const validation = id => ({ reportId: id, kind: 'validationReport', fileName: id + '.xlsx', stale: false, generatedUtc: '2026-01-01T00:00:00Z', sourceRef: { validationResultId: 'v1' } });
  f.store.setReports([paper('paper-old', { generatedUtc: '2026-01-01T00:00:00Z' }), validation('validation-old')]);
  f.store.applyReportExport({ publishedReport: validation('validation-new') });
  assert.deepEqual(f.state.reports.map(a => a.reportId), ['paper-old', 'validation-new']);
  f.store.applyReportExport({ publishedReport: paper('paper-new', { generatedUtc: '2026-01-02T00:00:00Z' }) });
  assert.deepEqual(f.state.reports.map(a => a.reportId), ['paper-old', 'validation-new', 'paper-new']);
  assert.deepEqual(f.$('.report-output').querySelectorAll('[data-report-id]').map(node => node.getAttribute('data-report-id')), ['paper-new', 'paper-old']);
});

// 情境全刪後仍能進第六步看版本紀錄。
// 沒有已儲存的篩選情境也能匯出底稿，第三步與第四步留空。
test('with every scenario deleted the auditor can still open step six to read the history and export', () => {
  const f = remapAppFixture();
  buildState(f, { level: 6 }); f.store.setSavedScenarios([]);
  assert.equal(f.window.JetUi.stepGate(f.state, 5).ok, true, 'the workingPaper history keeps step six open');
  assert.equal(f.window.JetUi.stepComplete(f.state, 4), false, 'step five is not complete without saved scenarios');

  const step = f.draw('export');
  assert.equal(step.querySelector('[data-bind="export-no-scenario"]'), null, 'no notice asking to save a scenario first');
  assert.ok(step.querySelector('[data-scenario-position]') === null, 'no scenario selection without scenarios');
  assert.equal(step.querySelector('[data-action="export-working-paper"]').disabled, false);
  assert.deepEqual(step.querySelector('.report-output').querySelectorAll('[data-report-id]').map(node => node.getAttribute('data-report-id')), ['current']);

  // 沒有版本紀錄時第六步也不會鎖住，從步驟文件流與左側目錄都能進入。
  f.store.setReports([]); f.store.setStepIndex(3);
  assert.equal(f.window.JetUi.stepGate(f.state, 5).ok, true);
  f.app.renderContent(f.state, f.store.STEPS[3]);
  assert.equal(f.$('.stepflow-item--locked[data-step-index="5"]'), null, 'step six is not locked');
  f.app.renderStepNav(f.state, f.store.STEPS);
  assert.equal(f.$('.toc-item[data-step-index="5"]').disabled, false);
});

test('the step-six line in the workflow says exported only for the current workingPaper', () => {
  const f = remapAppFixture();
  const summary = () => { f.app.renderContent(f.state, f.store.STEPS[3]); const row = f.$('.stepflow-item[data-step-index="5"]'); assert.ok(row); return row.querySelector('.stepflow-item__summary').textContent; };
  buildState(f, { level: 6 }); f.store.setStepIndex(3);
  const current = summary();
  assert.match(current, /已匯出/);
  buildState(f, { level: 5, stalePaper: true }); f.store.setStepIndex(3);
  const outdated = summary();
  assert.doesNotMatch(outdated, /已匯出/, 'an outdated workingPaper is not reported as exported');
  assert.match(outdated, /匯出工作底稿/);
  assert.doesNotMatch(outdated, LOCAL_TIME);
});

test('step six has no save-time line, and the overview still shows the filter result time as a local date and time, never as the raw value', () => {
  const f = remapAppFixture();
  buildState(f, { level: 6 });
  const iso = '2026-03-04T05:06:00Z';
  const rev = '1@2026-03-04T05:06:00.0000000Z;2@2026-03-04T05:06:00.0000000Z;3@2026-03-04T05:06:00.0000000Z';
  f.store.setFilterResultRef({ revision: rev, populationScope: 'auditPeriod', generatedUtc: iso });
  f.store.setReports([paper('current', { scenarioRevision: rev, generatedUtc: iso })]);
  const exportView = f.draw('export');
  const exportText = exportView.textContent;
  assert.equal(exportText.includes('條件儲存時間'), false, 'step six does not show a save-time line');
  assert.equal(exportText.includes('時間未提供'), false);
  assert.equal(exportView.querySelectorAll('.scenario-export-grid .scenario-export-option').length, 3, 'the scenario choices are still drawn');

  f.store.setStepIndex(4);
  const note = () => overviewOf(f).querySelector('[data-overview-fact-key="filter.current-result"] .overview-step-fact__note').textContent;
  const shown = note();
  assert.match(shown, LOCAL_TIME, 'the overview shows the filter result time as a local date and time');
  assert.equal(shown.includes(iso), false);
  assert.doesNotMatch(shown, /T\d|Z/);

  f.store.setFilterResultRef({ revision: rev, populationScope: 'auditPeriod', generatedUtc: 'not-a-time' });
  const unreadable = note();
  assert.equal(unreadable.includes('not-a-time'), false, 'an unreadable value is not shown as is');
  assert.doesNotMatch(unreadable, LOCAL_TIME);
});

test('a workingPaper tied to a result saved under a retired scope does not complete the case anywhere', () => {
  const f = remapAppFixture();
  buildState(f, { level: 6 });
  f.store.setFilterResultRef({ revision: 'r1', populationScope: 'allProjected' });
  f.store.setStepIndex(3);
  assert.equal(f.window.JetUi.stepComplete(f.state, 5), false);
  f.app.renderStepNav(f.state, f.store.STEPS);
  assert.match(f.$('.toc-progress').textContent, /進度 4\/6/);
  assert.equal(overviewOf(f).querySelector('[role="progressbar"]').getAttribute('aria-valuenow'), '4');
  assert.ok(f.draw('export').querySelector('.completion') === null, 'no completion area for a retired-scope workingPaper');
});

test('step six lists each saved scenario that still needs editing and keeps export off until they are fixed', () => {
  const f = usageJourneyFixture('export', { redraw: true });
  // 開啟案件檢查發現還有情境要修改時，後端不給可用版本（resultRef 是 null），並逐筆列出待修改的情境。這裡只核對清單結構與名稱。
  f.store.setFilterResultRef(null);
  f.store.setFilterScenarioCheck({ status: 'needsEdit', recalculatedCount: 1,
    problems: [{ position: 1, name: '第一個', messages: ['合成原因一'] }, { position: 3, name: '第三個', messages: ['合成原因三'] }] });
  const list = f.$('.filter-scenario-problems');
  assert.ok(list, 'the scenarios to fix are listed in step six too');
  const items = list.querySelectorAll('li').map(item => item.textContent);
  assert.equal(items.length, 2);
  assert.match(items[0], /第一個/); assert.match(items[1], /第三個/);
  assert.equal(f.$('[data-action="export-working-paper"]').disabled, true);
  assert.equal(f.window.JetUi.stepComplete(f.state, 4), false);
});
