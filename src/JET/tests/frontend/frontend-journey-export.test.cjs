'use strict';
// 第六步匯出工作底稿的情境測試。
//
// 這裡測的使用者操作：到第六步依預篩選的狀態匯出，狀態包括有目前的預篩選結果、還沒有、結果已過期，以及資料驗證判定不能繼續。
// 另外還有取消勾選「預篩選報告」、匯出途中換了案件、重新驗證或改了情境，以及看匯出途中忙碌畫面的進度。
// 匯出失敗時第六步標題下方的紅色提示框，由 frontend-workflow.test.cjs 的「a failed workingPaper export shows a red notice…」
// 經同一個匯出按鈕核對，這裡不重寫。按「取消作業」時保留已完成的預篩選報告，
// 由 frontend-workflow.test.cjs 的「cancellation through the actual export button…」核對。
//
// 夾具是支援模組的 fullAppFixture，經 bootFullApp 開啟 JET，本檔把 bootFullApp 叫做 boot。它載入整個 index.html 的 body 標記與全部前端腳本，
// 正式的 jet-api.js 經假的 chrome.webview 收發，app.js 也像在瀏覽器裡一樣執行正式的 init()。匯出進度事件經 jet-api.js 正式的事件通道
// 送進 app.js 的訂閱，而 usageJourneyFixture 與 remapAppFixture 都沒有 app.js 的進度訂閱，所以這裡用整個畫面。
//
// 預期值使用固定文字，action payload 用 deepEqual 精確比對，並確認沒有 `__` 鍵。
// 第六步的按鈕與作業名稱只比對意思，但作業名稱和按下的那顆按鈕同字這一點逐字比對。
// 每個測試都有 30 秒上限，有請求永遠等不到回應時，測試會直接失敗，不會一直等下去。
const nodeTest = require('node:test');
const test = (name, fn) => nodeTest(name, { timeout: 30000 }, fn);
const assert = require('node:assert/strict');
const { plain, savedBlankDescription, remapPrescreen, validationResultData, flush, bootFullApp: boot, noDunderKeys, LOADED_RULE_DEFAULTS } = require('./support/frontend-fixtures.cjs');

const CASE = { projectId: '合成匯出案', databaseProvider: 'sqlite' };
const EXPORT_INDEX = 5;

function validation(resultId, eligibility = { isEligible: true, reason: null, warning: null }) {
  return { resultRef: { resultId, generatedUtc: '2026-01-01T00:00:00Z' }, completenessTest: { eligibility } };
}

function listedReport(reportId, kind, sourceRef = {}) {
  return { reportId, kind, fileName: reportId + '.xlsx', fileState: 'present', stale: false,
    generatedUtc: '2026-01-02T03:04:05Z', sourceRef };
}

// 從案件清單開啟案件並切換到第六步：GL 與 TB 已確認配對、資料驗證 v1 判定可繼續，並帶有兩個已儲存情境（版本 r1）。
// prescreen 指定目前的預篩選結果（null 表示還沒有結果），eligibility 指定資料驗證的判定結果。
async function openExport({ prescreen = 'p1', eligibility } = {}) {
  const f = await boot([CASE]);
  f.click('[data-action="picker-open"]');
  f.reply('project.load', { ...LOADED_RULE_DEFAULTS, project: { ...CASE, periodStart: '2025-01-01', periodEnd: '2025-12-31', currentStep: 1 } }); await flush();
  f.reply('log.recent', { messages: [] }); await flush();
  for (const kind of ['gl', 'tb']) {
    f.store.setImportResult(kind, { batchId: kind + '-source', columns: ['Account'], rowCount: 2 });
    f.store.setMappingCommitted(kind, { mode: kind === 'gl' ? 'signed' : 'direct', mapping: {} });
  }
  f.store.setResult('validate', validation('v1', eligibility));
  if (prescreen) f.store.setResult('prescreen', plain(remapPrescreen(prescreen)));
  f.store.setSavedScenarios([savedBlankDescription('第一個'), savedBlankDescription('第二個')]);
  f.store.setFilterResultRef({ revision: 'r1', populationScope: 'auditPeriod' });
  f.store.setStepIndex(EXPORT_INDEX);
  await flush();
  return f;
}

// 第六步目前的內容。
function step(f) { const node = f.$('.stepflow-item--current .stepflow-item__body'); assert.ok(node !== null, 'step six is shown'); return node; }

test('exported scenario selection uses the shared deselection wording', async () => {
  const f = await openExport();
  assert.equal(step(f).querySelector('[data-action="clear-scenario-selection"]').textContent, '全部取消');
});
function exportButton(f) { const node = step(f).querySelector('[data-action="export-working-paper"]'); assert.ok(node !== null, 'export button rendered'); return { text: node.textContent, disabled: node.disabled }; }
function pressExport(f) { const node = step(f).querySelector('[data-action="export-working-paper"]'); assert.equal(node.disabled, false, 'export button enabled'); node.dispatch('click'); }
function toggleReport(f, checked) { const node = step(f).querySelector('[data-bind="include-prescreen-report"]'); assert.ok(node !== null, 'prescreen report option rendered'); node.checked = checked; node.dispatch('change'); }
function notice(f) { const node = step(f).querySelector('[data-bind="prescreen-export-notice"]'); return node === null ? null : node.textContent; }
function exportActions(f, from = 0) { return f.posted.slice(from).map(r => r.action).filter(action => !['log.append', 'project.saveProgress'].includes(action)); }

const WORKING_PAPER_PAYLOAD = { validationResultId: 'v1', scenarioRevision: 'r1', scenarioPositions: [1, 2] };

// 底稿卡片分成圖示、檔名與按鈕三欄。工作表列數表放進卡片時會擠進圖示那一欄而被截斷，所以表格要接在版本紀錄清單下方。
test('worksheet counts are listed below the version record instead of inside the paper card', async () => {
  const f = await openExport();
  toggleReport(f, false);
  pressExport(f); await flush();
  const paper = listedReport('published', 'workingPaper', WORKING_PAPER_PAYLOAD);
  f.reply('export.workingPaperStream', { publishedReport: paper, reports: [paper],
    sheetStats: [{ sheetName: '合成核對表', rowsWritten: 9876 }] });
  await flush();
  const counts = step(f).querySelector('.report-output > .sheet-counts');
  assert.ok(counts !== null, 'the worksheet counts sit directly under the version record');
  assert.match(counts.textContent, /published\.xlsx.*合成核對表.*9,876/, 'the counts name the working paper they belong to');
  assert.doesNotMatch(step(f).querySelector('[data-report-id="published"]').textContent, /合成核對表|9,876/);
});

test('paging back to the exported working paper keeps worksheet counts outside every version card', async () => {
  const f = await openExport();
  toggleReport(f, false);
  pressExport(f); await flush();
  const paper = listedReport('published', 'workingPaper', WORKING_PAPER_PAYLOAD);
  const prior = Array.from({ length: 50 }, (_, i) => listedReport('old-' + i, 'workingPaper', { validationResultId: 'v0' }));
  f.reply('export.workingPaperStream', { publishedReport: paper, reports: [...prior, paper],
    sheetStats: [{ sheetName: '合成核對表', rowsWritten: 9876 }] });
  await flush();
  assert.ok(step(f).querySelector('[data-report-id="published"]'));
  f.click('[data-history-page="1"]'); await flush();
  assert.equal(step(f).querySelector('[data-report-id="published"]'), null);
  assert.match(step(f).querySelector('.sheet-counts').textContent, /published\.xlsx/, 'other pages still name the exported paper');
  assert.doesNotMatch(step(f).querySelector('[data-report-id="old-0"]').textContent, /合成核對表|9,876/);
  f.click('[data-history-page="-1"]'); await flush();
  assert.ok(step(f).querySelector('[data-report-id="published"]'));
  assert.match(step(f).querySelector('.report-output > .sheet-counts').textContent, /published\.xlsx.*合成核對表.*9,876/);
  for (const card of step(f).querySelectorAll('[data-report-id]')) {
    assert.doesNotMatch(card.textContent, /合成核對表|9,876/);
  }
});

test('the prescreen report is ticked by default and named on the button, unticking makes only the working paper, and reopening the case ticks it again', async () => {
  const f = await openExport();
  assert.equal(step(f).querySelector('[data-bind="include-prescreen-report"]').checked, true);
  // 按鈕文字寫出會一併產生預篩選報告，這裡只比對意思。
  assert.match(exportButton(f).text, /工作底稿.*預篩選報告/);
  // 情境用勾選框選，預設全選，畫面上沒有選工作表或存檔位置的控制項。
  assert.deepEqual(step(f).querySelectorAll('[data-scenario-position]').map(node => [node.getAttribute('data-scenario-position'), node.checked]), [['1', true], ['2', true]]);
  assert.ok(step(f).querySelector('[data-sheet-index]') === null, 'no worksheet picker');
  toggleReport(f, false);
  assert.doesNotMatch(exportButton(f).text, /預篩選/);
  const from = f.posted.length;
  pressExport(f); await flush();
  // 只送出工作底稿的匯出請求，payload 正好三個鍵，也沒有選存檔位置的請求。
  assert.deepEqual(exportActions(f, from), ['export.workingPaperStream']);
  const sent = f.request('export.workingPaperStream');
  assert.deepEqual(plain(sent.payload), WORKING_PAPER_PAYLOAD);
  assert.ok(noDunderKeys(sent.payload));
  f.clock.advance(3000);
  const paper = listedReport('paper-1', 'workingPaper', { validationResultId: 'v1', scenarioRevision: 'r1', scenarioPositions: [1, 2] });
  f.reply(sent, { publishedReport: paper, reports: [paper], sheetStats: [{ sheetName: '合成情境表', rowsWritten: 12345 }, { sheetName: '合成摘要', rowsWritten: 7 }] }); await flush();
  assert.deepEqual(exportActions(f, from), ['export.workingPaperStream'], 'nothing else is sent afterwards');
  // 工作表統計列出工作表名稱與加上千分位的筆數。
  const rows = step(f).querySelectorAll('.preview-table tbody tr').map(tr => tr.querySelectorAll('td').map(td => td.textContent));
  assert.deepEqual(rows, [['合成情境表', '12,345'], ['合成摘要', '7']]);
  // 完成句的句尾接上耗時，成功時只記這一則。
  assert.deepEqual(f.messages()[0], { text: '已在案件資料夾產生工作底稿（2 張工作表），耗時 3.0 秒。', level: 'info' });

  // 回首頁再開同一個案件時，預篩選報告又是預設勾選。
  f.click('[data-action="app-back-picker"]'); await flush();
  f.reply('project.saveProgress', {}); await flush();
  f.reply('project.releaseLock', {}); await flush();
  f.reply(f.sent('project.listLocal').at(-1), { projects: [CASE] }); await flush();
  f.click('[data-action="picker-open"]');
  f.reply(f.sent('project.load').at(-1), { ...LOADED_RULE_DEFAULTS, project: { ...CASE, periodStart: '2025-01-01', periodEnd: '2025-12-31', currentStep: 1 } }); await flush();
  f.reply(f.sent('log.recent').at(-1), { messages: [] }); await flush();
  f.store.setResult('validate', validation('v1'));
  f.store.setResult('prescreen', plain(remapPrescreen('p1')));
  f.store.setSavedScenarios([savedBlankDescription('第一個')]);
  f.store.setFilterResultRef({ revision: 'r1', populationScope: 'auditPeriod' });
  f.store.setStepIndex(EXPORT_INDEX); await flush();
  assert.equal(step(f).querySelector('[data-bind="include-prescreen-report"]').checked, true);
});

test('with a current prescreen result the report for that run is made first and the working paper only after it, and both are listed', async () => {
  const f = await openExport({ prescreen: 'p1' });
  assert.equal(notice(f), null, 'nothing to announce when the prescreen result is current');
  const from = f.posted.length;
  pressExport(f); await flush();
  assert.deepEqual(exportActions(f, from), ['export.prescreenReport']);
  const report = f.request('export.prescreenReport');
  assert.deepEqual(plain(report.payload), { resultId: 'p1' });
  const prescreenReport = listedReport('prescreen-1', 'prescreenReport', { prescreenResultId: 'p1' });
  f.reply(report, { publishedReport: prescreenReport, reports: [prescreenReport] }); await flush();
  assert.deepEqual(exportActions(f, from), ['export.prescreenReport', 'export.workingPaperStream']);
  const sent = f.request('export.workingPaperStream');
  assert.deepEqual(plain(sent.payload), WORKING_PAPER_PAYLOAD);
  const paper = listedReport('paper-1', 'workingPaper', { validationResultId: 'v1', scenarioRevision: 'r1', scenarioPositions: [1, 2] });
  f.reply(sent, { publishedReport: paper, reports: [prescreenReport, paper], sheetStats: [{ sheetName: '合成情境表', rowsWritten: 2 }] }); await flush();
  assert.deepEqual(plain(f.state().reports.map(a => a.reportId)), ['prescreen-1', 'paper-1']);
  assert.match(step(f).textContent, /paper-1\.xlsx/);
  const counts = step(f).querySelector('.report-output > .sheet-counts');
  assert.ok(counts !== null, 'the combined export lists worksheet counts below the version record');
  assert.deepEqual(counts.querySelectorAll('tbody td').map(cell => cell.textContent), ['合成情境表', '2']);
  assert.doesNotMatch(step(f).querySelector('[data-report-id="paper-1"]').textContent, /合成情境表/);
  assert.deepEqual(f.messages().slice(0, 2).map(m => m.text), ['已在案件資料夾產生工作底稿（1 張工作表），耗時不到 0.1 秒。', '已在案件資料夾產生預篩選報告。']);
});

for (const situation of ['none', 'stale']) test('with ' + (situation === 'none' ? 'no prescreen result yet' : 'an outdated prescreen result') + ' the button says it will run the prescreen first, then runs it, reports on the new run and makes the working paper', async () => {
  const f = await openExport({ prescreen: situation === 'none' ? null : 'p-old' });
  if (situation === 'stale') {
    // 例如科目分類儲存後，後端回報預篩選結果已過期。
    f.store.applyMutationEffects({ staleState: { validation: false, prescreen: true, filter: false } }); await flush();
  }
  // 按下之前，按鈕就寫出匯出時會先執行預篩選。
  assert.match(exportButton(f).text, /先執行預篩選/);
  const from = f.posted.length;
  pressExport(f); await flush();
  assert.deepEqual(exportActions(f, from), ['prescreen.run']);
  assert.deepEqual(plain(f.request('prescreen.run').payload), {});
  f.reply('prescreen.run', plain(remapPrescreen('p-new'))); await flush();
  assert.deepEqual(exportActions(f, from), ['prescreen.run', 'export.prescreenReport']);
  assert.deepEqual(plain(f.request('export.prescreenReport').payload), { resultId: 'p-new' });
  const prescreenReport = listedReport('prescreen-new', 'prescreenReport', { prescreenResultId: 'p-new' });
  f.reply('export.prescreenReport', { publishedReport: prescreenReport, reports: [prescreenReport] }); await flush();
  assert.deepEqual(exportActions(f, from), ['prescreen.run', 'export.prescreenReport', 'export.workingPaperStream']);
  assert.deepEqual(plain(f.request('export.workingPaperStream').payload), WORKING_PAPER_PAYLOAD);
});

// 忙碌畫面、仍在執行的提醒與失敗訊息都寫作業名稱。第六步的作業名稱和按下的那顆按鈕同字，要先執行預篩選的時候也一樣。
for (const situation of ['none', 'stale', 'current', 'unticked']) test('the busy screen names the export after the button that was pressed (' + situation + ')', async () => {
  const f = await openExport({ prescreen: situation === 'none' ? null : situation === 'stale' ? 'p-old' : 'p1' });
  if (situation === 'stale') { f.store.applyMutationEffects({ staleState: { validation: false, prescreen: true, filter: false } }); await flush(); }
  if (situation === 'unticked') toggleReport(f, false);
  const label = exportButton(f).text;
  pressExport(f); await flush();
  assert.equal(f.state().busy, true, 'the export is running');
  assert.equal(f.state().busyLabel, label);
});

// 上游修改清掉已儲存情境後，第六步不再顯示上一次匯出的工作表與資料列數。
// 重新儲存情境以後也不顯示，因為那張表描述的是舊版本的匯出。
test('the sheet table of the last export goes away once an upstream change clears the scenarios', async () => {
  const f = await openExport();
  toggleReport(f, false);
  pressExport(f); await flush();
  const paper = listedReport('paper-1', 'workingPaper', { validationResultId: 'v1', scenarioRevision: 'r1', scenarioPositions: [1, 2] });
  f.reply('export.workingPaperStream', { publishedReport: paper, reports: [paper], sheetStats: [{ sheetName: '合成情境表', rowsWritten: 2 }] }); await flush();
  assert.equal(step(f).querySelectorAll('.preview-table tbody tr').length, 1);
  f.store.applyMutationEffects({ invalidatedResults: { validation: false, prescreen: true, filter: true, filterScenarios: true } });
  f.store.setSavedScenarios([savedBlankDescription('第一個'), savedBlankDescription('第二個')]);
  f.store.setFilterResultRef({ revision: 'r2', populationScope: 'auditPeriod' });
  f.store.setStepIndex(EXPORT_INDEX); await flush();
  assert.equal(step(f).querySelectorAll('.preview-table tbody tr').length, 0, 'the table belonged to the export of the older scenarios');
});

// 第六步要先補跑預篩選時，和第四步的「執行預篩選」一樣，先詢問還沒儲存的科目分類。
// 選「留在這裡」時什麼都不送，選擇繼續才執行預篩選。選「儲存並繼續」時，儲存會清掉已儲存情境，匯出就此停止。
for (const choice of ['stay', 'continue', 'save']) test('unsaved account categories are asked about before the export runs the prescreen (' + choice + ')', async () => {
  const f = await openExport({ prescreen: null });
  const editor = f.window.JetUi.accountMappingEditor, calls = [];
  editor.pendingCount = () => 1;
  editor.confirmPending = (consequence, label) => {
    calls.push([consequence, label]);
    if (choice === 'save') {
      f.store.applyMutationEffects({ invalidatedResults: { validation: false, prescreen: true, filter: true, filterScenarios: true, accountMapping: false },
        staleState: { validation: false, prescreen: true, filter: false }, reports: [] });
    }
    return Promise.resolve(choice !== 'stay');
  };
  const from = f.posted.length;
  pressExport(f); await flush();
  assert.deepEqual(calls, [['不儲存就執行預篩選會沿用 {count} 個科目原本的分類', '先不儲存']]);
  // 儲存清掉情境後畫面回到第五步，第五步會自己查詢資料預覽，所以這裡只看匯出相關的三個 action。
  const exportSequence = exportActions(f, from).filter(action => ['prescreen.run', 'export.prescreenReport', 'export.workingPaperStream'].includes(action));
  assert.deepEqual(exportSequence, choice === 'continue' ? ['prescreen.run'] : [],
    choice === 'save' ? 'saving clears the scenarios, so this export stops' : 'nothing is sent before the auditor chooses to continue');
});

// 第四步改了一個科目的分類沒有儲存，就到第六步按匯出。這裡用正式的對話框。
async function pressExportWithUnsavedCategory(scenarios) {
  const f = await openExport({ prescreen: null });
  f.store.setResult('validate', validationResultData('v1'));
  if (!scenarios) { f.store.setSavedScenarios([]); f.store.setFilterResultRef(null); }
  f.store.setStepIndex(3); await flush();
  f.reply('query.accountMappingPage', { rows: [{ accountNumber: '1000', accountName: '合成科目', categoryId: 'builtin.cash' }], nextCursor: null }); await flush();
  const set = (selector, property, value) => { const node = f.$(selector); node[property] = value; node.dispatch('change'); };
  set('[data-account-select-page]', 'checked', true); set('[data-account-bulk-category]', 'value', 'builtin.revenue'); await flush();
  f.click('[data-account-apply]'); await flush();
  assert.equal(f.ui.accountMappingEditor.pendingCount(), 1);
  f.store.setStepIndex(EXPORT_INDEX); await flush();
  pressExport(f); await flush();
  const save = f.$('[data-bind="account-pending-modal"]').querySelector('.modal__actions [data-pending-choice="save"]');
  save.dispatch('click'); await flush();
  return f;
}
const categorySaved = { batchId: 'mapping-saved', rowCount: 1, hasAnyCategory: true,
  invalidatedResults: { validation: false, prescreen: true, filter: true, filterScenarios: true, accountMapping: false },
  staleState: { validation: false, prescreen: true, filter: false }, reports: [] };
const EXPORT_ACTIONS = ['prescreen.run', 'export.prescreenReport', 'export.workingPaperStream'];
const sentExports = f => f.posted.map(r => r.action).filter(action => EXPORT_ACTIONS.includes(action));
const exportStepNotice = f => f.$('.stepflow-item--current > .stepflow-item__failure');

// 儲存科目分類清掉篩選情境後，這次匯出就停止。對話框剛說過儲存會清除情境，所以提示只寫情境已清除與接下來做什麼。
test('when saving the categories clears the scenarios, the stopped export says so below the step title and can be started again', async () => {
  const f = await pressExportWithUnsavedCategory(true);
  assert.equal(exportStepNotice(f), null, 'nothing is said before the save finishes');
  f.reply('accountMapping.save', categorySaved); await flush();
  assert.equal(f.state().filter.savedScenarios.length, 0);
  assert.deepEqual(sentExports(f), [], 'the export stays stopped');
  assert.equal(f.state().currentStepIndex, EXPORT_INDEX);
  const notice = exportStepNotice(f);
  assert.ok(notice !== null, 'the auditor is told below the step title');
  assert.ok(notice.classList.contains('form-notice--warning'), 'amber: nothing failed');
  assert.match(notice.textContent, /篩選情境已清除/);
  assert.match(notice.textContent, /重新設定.*產生工作底稿/, 'what to do next');
  assert.ok(notice.textContent.split(/[，。]/).length <= 2, 'one sentence with at most one comma');
  // 取消勾選預篩選報告後按鈕會換名稱，提示不寫按鈕名稱，才不會請使用者按畫面上已經沒有的按鈕。
  assert.ok(!notice.textContent.includes(exportButton(f).text));

  // 再按一次就照目前的狀態匯出，提示也拿掉。
  pressExport(f); await flush();
  assert.equal(exportStepNotice(f), null);
  assert.deepEqual(sentExports(f), ['prescreen.run']);
});

test('without saved scenarios the export goes on after the categories are saved, with no notice', async () => {
  const f = await pressExportWithUnsavedCategory(false);
  f.reply('accountMapping.save', categorySaved); await flush();
  assert.deepEqual(sentExports(f), ['prescreen.run']);
  assert.equal(exportStepNotice(f), null);
});

test('when validation says the data cannot continue, the step shows the backend reason and export stays off', async () => {
  const reason = '合成原因：後端判定這份資料不能繼續';
  const f = await openExport({ prescreen: null, eligibility: { isEligible: false, reason, warning: null } });
  // 提示照後端原樣顯示原因。
  assert.match(notice(f), /合成原因：後端判定這份資料不能繼續/);
  assert.equal(exportButton(f).disabled, true);
  assert.doesNotMatch(exportButton(f).text, /預篩選/);
});

test('if the case, the validation or the saved scenarios change during export, nothing more is sent and finished reports stay listed', async () => {
  // 預篩選還在執行時換了案件，就不再產生預篩選報告。
  let f = await openExport({ prescreen: null });
  let from = f.posted.length;
  pressExport(f); await flush();
  f.store.setProject({ ...CASE, periodStart: '2025-01-01', periodEnd: '2025-12-31' });
  f.reply('prescreen.run', plain(remapPrescreen('p-new'))); await flush();
  assert.deepEqual(exportActions(f, from), ['prescreen.run']);
  assert.equal(f.state().busy, false);
  // 作業名稱和按下的按鈕同字，要先執行預篩選時就是「先執行預篩選並產生底稿」。
  const cancelled = f.messages()[0].text.match(/^(.+)已取消（耗時[^）]*）。$/);
  assert.ok(cancelled !== null, 'the cancellation sentence: ' + f.messages()[0].text);
  assert.doesNotMatch(f.messages()[0].text, /仍保留/);
  assert.equal(cancelled[1], '先執行預篩選並產生底稿');

  // 預篩選報告還在產生時重新驗證，就不再產生工作底稿。
  f = await openExport({ prescreen: 'p1' });
  from = f.posted.length;
  pressExport(f); await flush();
  f.store.setResult('validate', validation('v2'));
  const lateReport = listedReport('prescreen-late', 'prescreenReport', { prescreenResultId: 'p1' });
  f.reply('export.prescreenReport', { publishedReport: lateReport, reports: [lateReport] }); await flush();
  assert.deepEqual(exportActions(f, from), ['export.prescreenReport']);

  // 工作底稿還在產生時改了情境，已完成的預篩選報告留在清單，晚到的工作底稿不算數。
  f = await openExport({ prescreen: 'p1' });
  from = f.posted.length;
  pressExport(f); await flush();
  const report = listedReport('prescreen-1', 'prescreenReport', { prescreenResultId: 'p1' });
  f.reply('export.prescreenReport', { publishedReport: report, reports: [report] }); await flush();
  f.store.setFilterResultRef({ revision: 'r2', populationScope: 'auditPeriod' });
  const paper = listedReport('paper-late', 'workingPaper', { validationResultId: 'v1', scenarioRevision: 'r1', scenarioPositions: [1, 2] });
  f.reply('export.workingPaperStream', { publishedReport: paper, reports: [report, paper], sheetStats: [{ sheetName: '合成情境表', rowsWritten: 2 }] }); await flush();
  assert.deepEqual(exportActions(f, from), ['export.prescreenReport', 'export.workingPaperStream']);
  assert.deepEqual(plain(f.state().reports.map(a => a.reportId)), ['prescreen-1']);
  assert.ok(step(f).querySelector('.preview-table') === null, 'the late workingPaper statistics are not shown');
  // 訊息只寫作業已取消，已完成的預篩選報告留在清單由上面核對。
  assert.match(f.messages()[0].text, /已取消（耗時[^）]*）。$/);
  assert.doesNotMatch(f.messages()[0].text, /仍保留/);
  assert.equal(f.messages()[0].level, 'info');
});

test('export progress shows each reported phase on the busy screen without percentages or early success, and odd progress events are ignored', async () => {
  const f = await openExport({ prescreen: 'p1' });
  toggleReport(f, false);
  pressExport(f); await flush();
  const before = f.messages().length;
  const label = () => f.$('[data-bind="busy-label"]').textContent;
  const progress = (phase, sheetName, sheetsCompleted, rowsWritten) => ({ reportKind: 'workingPaper', phase, sheetName, sheetsCompleted, rowsWritten, elapsedMilliseconds: 4200 });
  const seen = [];
  for (const [event, meaning] of [
    [progress('preparingData', null, 0, 0), /準備資料/],
    [progress('writingSheet', '合成情境表', 1, 1500), /寫入「合成情境表」.*1 張工作表.*1,500 列/],
    [progress('finalizingWorkbook', null, 2, 3000), /完成檔案.*2 張工作表.*3,000 列/],
    [progress('publishingReport', null, 2, 3000), /存進案件資料夾/]
  ]) {
    f.emit('export.progress', event);
    assert.match(f.state().busyDetail, meaning);
    assert.match(label(), meaning, 'the busy screen shows the phase');
    seen.push(f.state().busyDetail);
  }
  // 四個階段的進度句。
  assert.deepEqual(seen, [
    '工作底稿：正在準備資料',
    '工作底稿：正在寫入「合成情境表」，已完成 1 張工作表、寫入 1,500 列',
    '工作底稿：正在完成檔案，已完成 2 張工作表、寫入 3,000 列',
    '工作底稿：正在存進案件資料夾，已完成 2 張工作表、寫入 3,000 列'
  ]);
  // 沒有總量可以推算比例，所以不顯示百分比，也不提前說匯出完成。
  for (const text of seen) assert.doesNotMatch(text, /%|％|百分|匯出(?:成功|完成)/);
  // 契約的六個欄位少一個或多一個、數字是負的或不是整數，或是不認得的階段，這樣的進度事件都不採用。
  const last = f.state().busyDetail;
  const valid = progress('writingSheet', '合成情境表', 3, 4500);
  const missing = { ...valid }; delete missing.elapsedMilliseconds;
  for (const odd of [missing, { ...valid, rowsTotal: 9000 }, { ...valid, rowsWritten: -1 }, { ...valid, sheetsCompleted: 1.5 }, { ...valid, phase: 'done' }]) {
    f.emit('export.progress', odd);
    assert.equal(f.state().busyDetail, last, 'an odd progress event leaves the busy screen as it was');
  }
  // 進度只更新忙碌畫面，訊息面板不會多出新的訊息。
  assert.equal(f.messages().length, before);
  // 正式後端匯出成功時一定會帶回這份底稿（ExportWorkingPaperStreamHandler）。
  const finished = listedReport('paper-progress', 'workingPaper', { validationResultId: 'v1', scenarioRevision: 'r1', scenarioPositions: [1, 2] });
  f.reply('export.workingPaperStream', { publishedReport: finished, reports: [finished], sheetStats: [] }); await flush();
});

// 剛複製、還沒改過的情境也沒有存成情境，不會納入底稿，第六步同樣要提醒。
// 第五步改編輯別的情境時，沒改過的副本照舊直接換掉，不詢問。
test('a scenario that was just copied is announced as unsaved in the export step, but is still replaced without a question', async () => {
  const f = await openExport({ prescreen: 'p1' });
  const reminder = () => step(f).querySelector('[data-bind="export-unsaved-draft"]');
  const goto = async index => { f.store.setStepIndex(index); await flush(); };
  await goto(4);
  f.click('[data-action="edit-scenario"][data-index="0"]'); await flush();
  await goto(EXPORT_INDEX);
  assert.ok(reminder() === null, 'a saved scenario opened for editing and left unchanged needs no reminder');
  await goto(4);
  f.click('[data-action="copy-scenario"][data-index="0"]'); await flush();
  assert.equal(f.ui.FilterStep.hasUnsavedScenarioChanges(), false, 'the copy has not been changed');
  await goto(EXPORT_INDEX);
  assert.ok(reminder() !== null, 'the copy is not saved as a scenario yet');
  assert.match(reminder().textContent, /尚未儲存.*儲存成情境.*納入底稿/);
  await goto(4);
  f.click('[data-action="edit-scenario"][data-index="1"]'); await flush();
  assert.equal(f.$('[data-bind="filter-pending-modal"]'), null, 'an unchanged copy is replaced without asking');
  assert.equal(f.state().filter.draft.__editingIndex, 1, 'the other scenario is being edited');
  await goto(EXPORT_INDEX);
  assert.ok(reminder() === null);
});

test('the scenario choice says it uses the saved conditions, exporting needs no criteria report, and the step uses no internal wording', async () => {
  const f = await openExport({ prescreen: 'p1' });
  const text = step(f).textContent;
  // 第六步不常駐說明草稿不納入底稿，也不常駐說明底稿的標示方式。
  // 只有「進階條件篩選」真的有尚未儲存的修改時，才提醒要先儲存成情境。
  assert.doesNotMatch(text, /草稿不會自動納入|同傳票/);
  assert.equal(step(f).querySelector('[data-bind="export-unsaved-draft"]'), null, 'no reminder without unsaved changes');
  const hasUnsavedScenarioChanges = f.ui.FilterStep.hasUnsavedScenarioChanges;
  f.ui.FilterStep.hasUnsavedScenarioChanges = () => true;
  f.store.touch(); await flush();
  assert.match(step(f).querySelector('[data-bind="export-unsaved-draft"]').textContent, /尚未儲存.*儲存成情境.*納入底稿/);
  f.ui.FilterStep.hasUnsavedScenarioChanges = hasUnsavedScenarioChanges;
  f.store.touch(); await flush();
  // 沒有條件篩選報告也能匯出，畫面不會叫使用者回第五步先產生報告。
  assert.equal(f.state().reports.some(a => a.kind === 'criteriaSelectionReport'), false);
  assert.equal(exportButton(f).disabled, false);
  for (const jargon of ['版本參照', '測試母體區', '有界預覽', 'CriteriaSelectionReport', '匯出時會依目前資料重新計算']) {
    assert.equal(text.includes(jargon), false, 'no internal wording: ' + jargon);
  }
  // 一個情境都沒勾選時仍能匯出，底稿的第三步與第四步留空。
  // 全部取消勾選後匯出按鈕可以按，也沒有要求至少選一個的提示。
  step(f).querySelector('[data-action="clear-scenario-selection"]').dispatch('click');
  assert.equal(exportButton(f).disabled, false);
  assert.equal(step(f).querySelector('[data-bind="scenario-selection-error"]'), null);
  step(f).querySelector('[data-scenario-position="2"]').checked = true;
  step(f).querySelector('[data-scenario-position="2"]').dispatch('change');
  toggleReport(f, false);
  pressExport(f); await flush();
  assert.deepEqual(plain(f.request('export.workingPaperStream').payload), { validationResultId: 'v1', scenarioRevision: 'r1', scenarioPositions: [2] });
});
