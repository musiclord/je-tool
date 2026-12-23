'use strict';
// 開啟案件、切換案件、離開與重新開啟案件的情境測試。
//
// 這裡測的使用者操作：開一個本機案件，再從案件清單換開另一個、在案件裡快速切換步驟、按頁首與第四步的「開啟資料夾」、
// 作業進行中想回首頁，以及重新開啟案件後看到情境版本與報告清單，直接到第六步匯出。
// 夾具是 support/frontend-fixtures.cjs 的 remapAppFixture，載入正式的 state、ui-core、各步驟，以及 app.js 的頁首綁定、render 與案件清單。
//
// 前面的測試不檢查訊息面板的句子與後端原因句子，包括離開失敗與進度儲存失敗，也不測第五步的儲存與移除流程。
// 這兩種訊息、換案件時訊息面板只留新案件的訊息，以及離開案件時還沒儲存的內容，用整個 JET 畫面的 bootFullApp 核對。
// 預期值一律寫死，不讀正式常數，action payload 用 deepEqual 精確比對。
const test = require('node:test');
const assert = require('node:assert/strict');
const { remapAppFixture, settle, plain, savedBlankDescription, validationResultData, remapPrescreen, bootFullApp, flush, LOADED_RULE_DEFAULTS } = require('./support/frontend-fixtures.cjs');

const committedMapping = { gl: { mapping: {}, amountMode: 'dual', committedUtc: '2026-01-02T03:04:00Z' },
  tb: { mapping: {}, changeMode: 'debitCredit', committedUtc: '2026-01-02T03:05:00Z' } };
const importedState = { gl: { batchId: 'gl-1', rowCount: 2, columns: ['Account'] }, tb: { batchId: 'tb-1', rowCount: 2, columns: ['Account'] } };

// 組出開啟案件的回應。測試只控制後端這一側，畫面與 Store 都跑正式程式。
function loadResponse(projectId, databaseProvider, extra = {}) {
  return { project: { projectId, databaseProvider, periodStart: '2025-01-01', periodEnd: '2025-12-31', currentStep: 1 }, ...extra };
}

async function openThroughUi(f, projectId, response) {
  const opening = f.window.JetUi.openProject(projectId);
  const load = f.request('projectLoad');
  load.resolve({ ...LOADED_RULE_DEFAULTS, ...response }); await settle();
  f.request('logRecent').resolve({ messages: [] }); await opening; await settle();
  return load;
}

function liveIntervals(f) { return f.intervals.filter(entry => !entry.cleared); }

// 開啟本機案件時不啟動背景計時器，開啟案件請求只帶案件名稱。
test('opening a case starts no background timer, and the case list sends only the case name', async () => {
  const f = remapAppFixture(); f.store.resetWorkflow(); f.store.setView('picker');

  // 本機案件不會定時送出心跳，案件鎖由本機的檔案鎖負責。
  const before = f.intervals.length;
  const first = await openThroughUi(f, 'sqlite-synthetic', loadResponse('sqlite-synthetic', 'sqlite'));
  assert.deepEqual(plain(first.payload), { projectId: 'sqlite-synthetic' });
  assert.equal(f.state.project.projectId, 'sqlite-synthetic');
  assert.equal(f.intervals.length, before, 'a local case starts no timer');

  // 從案件清單點開另一個案件時，請求同樣只帶案件名稱。
  f.store.setView('picker');
  f.store.setProjects([{ projectId: 'second-synthetic', databaseProvider: 'sqlite' }]);
  f.app.renderPicker(f.state);
  const open = f.$('[data-action="picker-open"][data-project-id="second-synthetic"]');
  assert.ok(open, 'case row rendered');
  const loadsBefore = f.requests.filter(r => r.action === 'projectLoad').length;
  open.fire('click');
  const loads = f.requests.filter(r => r.action === 'projectLoad');
  assert.equal(loads.length, loadsBefore + 1);
  assert.deepEqual(plain(loads.at(-1).payload), { projectId: 'second-synthetic' });
  loads.at(-1).resolve(loadResponse('second-synthetic', 'sqlite')); await settle();
  f.request('logRecent').resolve({ messages: [] }); await settle();
  assert.equal(f.state.project.projectId, 'second-synthetic');
  assert.equal(liveIntervals(f).length, 0, 'no timer is running');
});

test('switching steps quickly saves only the first and the last position, each as { currentStep }', async () => {
  const f = remapAppFixture(); f.store.setView('workflow');
  for (const kind of ['gl', 'tb']) {
    f.store.setImportResult(kind, importedState[kind]);
    f.store.setMappingCommitted(kind, { mapping: {}, mode: kind === 'gl' ? 'dual' : 'debitCredit' });
  }
  const saves = () => f.requests.filter(r => r.action === 'projectSaveProgress');
  f.window.JetUi.gotoStep(2); f.window.JetUi.gotoStep(3); f.window.JetUi.gotoStep(4);
  await settle();
  assert.equal(f.state.currentStepIndex, 4, 'the screen follows every click');
  assert.equal(saves().length, 1, 'only one save is in flight');
  assert.deepEqual(plain(saves()[0].payload), { currentStep: 2 });
  saves()[0].resolve({}); await settle();
  assert.equal(saves().length, 2, 'the latest position is sent after the first save returns');
  assert.deepEqual(plain(saves()[1].payload), { currentStep: 4 }, 'the step in between is skipped');
  saves()[1].resolve({}); await settle();
  assert.equal(saves().length, 2, 'nothing else is sent');
});

test('the header "open case folder" button only shows inside a case and asks for the server-resolved folder, like the step-four one', async () => {
  const f = remapAppFixture();
  const folder = () => f.$('[data-action="open-project-folder"]');
  assert.ok(folder(), 'header button comes from index.html');
  assert.equal(folder().hidden, true, 'hidden before any case is open');

  f.store.setView('picker'); f.app.render();
  assert.equal(folder().hidden, true, 'hidden on the case list');
  f.store.setView('workflow'); f.app.render();
  assert.equal(folder().hidden, false, 'shown inside a case');

  folder().fire('click'); await settle();
  const opens = f.requests.filter(r => r.action === 'hostOpenFolder');
  assert.equal(opens.length, 1);
  assert.deepEqual(plain(opens[0].payload), { target: 'projectFolder' }, 'no path is sent from the screen');
  opens[0].resolve({}); await settle();
  assert.equal(f.state.busy, false);

  // 第四步科目配對區的同名按鈕送一樣的請求。
  f.store.setImportResult('gl', importedState.gl); f.store.setImportResult('tb', importedState.tb);
  f.store.setMappingCommitted('gl', { mapping: {}, mode: 'dual' }); f.store.setMappingCommitted('tb', { mapping: {}, mode: 'debitCredit' });
  f.store.setResult('validate', validationResultData('v1')); f.draw('validate');
  // 科目配對檔的「開啟資料夾」按鈕在「用 Excel 配對」分頁裡，所以使用者先切到這個分頁。
  f.$('[data-action="toggle-account-excel"]').fire('click'); f.draw('validate');
  const stepFour = f.$('[data-action="open-account-mapping-folder"]');
  assert.ok(stepFour, 'step-four folder button rendered once the GL mapping is confirmed');
  stepFour.fire('click'); await settle();
  const second = f.requests.filter(r => r.action === 'hostOpenFolder');
  assert.equal(second.length, 2);
  assert.deepEqual(plain(second[1].payload), { target: 'projectFolder' });
  second[1].resolve({}); await settle();

  // 第四步與第五步的報告清單裡，「開啟資料夾」只送後端解析的產物識別碼。
  const reports = [{ reportId: 'validation-v1', kind: 'validationReport', fileName: 'validation.xlsx', fileState: 'present', stale: false,
    generatedUtc: '2026-01-01T00:00:00Z', sourceRef: { validationResultId: 'v1' } },
  { reportId: 'criteria-r1', kind: 'criteriaSelectionReport', fileName: 'criteria.xlsx', fileState: 'present', stale: false,
    generatedUtc: '2026-01-01T00:00:00Z', sourceRef: { validationResultId: 'v1', scenarioRevision: 'r1', scenarioPositions: [1, 2, 3] } }];
  f.store.setReports(reports);
  for (const [step, reportId] of [['validate', 'validation-v1'], ['filter', 'criteria-r1']]) {
    const body = f.draw(step);
    const reveal = body.querySelector('[data-open-report="' + reportId + '"]');
    assert.ok(reveal, step + ': report folder button rendered');
    reveal.fire('click'); await settle();
    const latest = f.requests.filter(r => r.action === 'hostOpenFolder').at(-1);
    assert.deepEqual(plain(latest.payload), { reportId }, step + ': only the server-resolved report id is sent');
    latest.resolve({}); await settle();
  }
});

test('leaving the case while an operation runs stays in the case and points at the cancel button only when one can be cancelled', async () => {
  for (const action of ['app-back-picker', 'app-exit']) {
    const f = remapAppFixture(), project = f.state.project; f.store.setView('workflow');
    f.store.setBusy(true, '執行資料驗證'); f.store.setBusyRequest('synthetic-request');
    f.$('[data-action="' + action + '"]').fire('click'); await settle();
    assert.equal(f.requests.length, 0, action + ': nothing is saved or released');
    assert.equal(f.state.view, 'workflow'); assert.equal(f.state.project, project);
    // 忙碌時畫面被遮住，提示寫在忙碌區看得到的 busyDetail，指向「取消作業」這個按鈕名稱。
    assert.match(f.state.busyDetail || '', /「取消作業」/, action + ': busy detail names the cancel button');

    f.store.setBusy(false); f.store.setBusy(true, '產生工作底稿');
    f.$('[data-action="' + action + '"]').fire('click'); await settle();
    assert.equal(f.requests.length, 0);
    assert.ok(f.state.busyDetail, action + ': busy detail explains why it stayed');
    assert.doesNotMatch(f.state.busyDetail, /取消作業/, action + ': without a cancellable request the detail does not send the auditor to cancel');
  }
});

test('reopening a case brings back the saved scenario version and report list, and step six exports that version', async () => {
  const f = remapAppFixture({ redraw: false }); f.store.resetWorkflow(); f.store.setView('picker');
  const paper = { reportId: 'paper-r9', kind: 'workingPaper', fileName: 'paper-r9.xlsx', fileState: 'asPublished', stale: false,
    generatedUtc: '2026-02-03T04:05:00Z', sourceRef: { validationResultId: 'v9', scenarioRevision: 'r9', scenarioPositions: [1, 2] } };
  const report = { reportId: 'validation-v9', kind: 'validationReport', fileName: 'validation-v9.xlsx', fileState: 'present', stale: false,
    generatedUtc: '2026-02-03T04:00:00Z', sourceRef: { validationResultId: 'v9' } };
  await openThroughUi(f, 'resume-synthetic', {
    ...loadResponse('resume-synthetic', 'sqlite'),
    importState: importedState, mapping: committedMapping,
    validationResult: { resultRef: { resultId: 'v9' }, completenessTest: { eligibility: { isEligible: true } } }, prescreenResult: null,
    filterScenarios: [savedBlankDescription('甲'), savedBlankDescription('乙')],
    filterResultRef: { revision: 'r9', populationScope: 'auditPeriod' },
    reports: [paper, report]
  });

  assert.equal(f.state.view, 'workflow');
  assert.equal(f.state.filter.populationScope, 'auditPeriod', 'the only runtime scope is the audit period');
  assert.deepEqual(plain(f.state.filterResultRef), { revision: 'r9', populationScope: 'auditPeriod' });
  assert.deepEqual(f.state.reports.map(a => a.reportId), ['paper-r9', 'validation-v9']);
  assert.equal(f.window.JetUi.stepGate(f.state, 5).ok, true, 'step six opens after reopening');

  const step = f.draw('export');
  const listed = step.querySelectorAll('.report-output [data-report-id]').map(node => node.getAttribute('data-report-id'));
  assert.deepEqual(listed, ['paper-r9'], 'the version list shows the reloaded workingPaper');
  assert.ok(step.querySelector('.completion'), 'the reloaded current workingPaper still completes the case');

  // 版本紀錄的「開啟資料夾」只送產物識別碼，路徑由後端解析。
  step.querySelector('[data-open-report="paper-r9"]').fire('click'); await settle();
  assert.deepEqual(plain(f.request('hostOpenFolder').payload), { reportId: 'paper-r9' });
  f.request('hostOpenFolder').resolve({}); await settle();

  // 取消勾選「預篩選報告」、只產生底稿時，匯出的情境版本就是重新開啟案件帶回的 r9。
  f.change('[data-bind="include-prescreen-report"]', false);
  f.draw('export'); f.click('[data-action="export-working-paper"]'); await settle();
  assert.deepEqual(plain(f.request('exportWorkingPaperStream').payload),
    { validationResultId: 'v9', scenarioRevision: 'r9', scenarioPositions: [1, 2] });
  f.request('exportWorkingPaperStream').reject({ code: 'operation_cancelled', message: 'synthetic stop' }); await settle();
});

test('reopening a case whose saved result used a retired scope keeps step six locked instead of reviving that scope', async () => {
  const f = remapAppFixture(); f.store.resetWorkflow(); f.store.setView('picker');
  assert.equal(f.state.filter.populationScope, 'auditPeriod', 'a fresh workflow starts with the audit period');
  await openThroughUi(f, 'old-scope-synthetic', {
    ...loadResponse('old-scope-synthetic', 'sqlite'),
    importState: importedState, mapping: committedMapping,
    validationResult: { resultRef: { resultId: 'v9' }, completenessTest: { eligibility: { isEligible: true } } }, prescreenResult: null,
    filterScenarios: [savedBlankDescription('甲')],
    filterResultRef: { revision: 'r-old', populationScope: 'allProjected' }
  });
  assert.equal(f.state.filter.populationScope, 'auditPeriod');
  assert.equal(f.window.JetUi.stepGate(f.state, 5).ok, false, 'a result saved under another scope cannot be exported');
  assert.equal(f.window.JetUi.stepComplete(f.state, 4), false);
  const step = f.draw('export');
  assert.equal(step.querySelector('[data-action="export-working-paper"]').disabled, true);
});

// ---- 離開案件失敗時的訊息 ----
// 前面的測試沒有檢查的訊息句子在這裡逐字比對，後端原因一律用合成字串。
// 先存目前步驟、再釋放案件鎖、釋放成功才離開的順序，另由 frontend-workflow.test.cjs 的「… waits for saving and lock release before departure」
// 與「… blocks departure while busy and preserves the project when lock release fails」測過。
const messageList = f => plain(f.state.messages.map(m => ({ text: m.text, level: m.level })));

for (const action of ['app-back-picker', 'app-exit']) test('leaving the case through ' + action + ' that cannot release the lock keeps the auditor in the case with the reason as an error', async () => {
  const f = remapAppFixture(), project = f.state.project; f.store.setView('workflow');
  f.click('[data-action="' + action + '"]'); await settle();
  f.request('projectSaveProgress').resolve({}); await settle();
  f.request('projectReleaseLock').reject({ code: 'synthetic', message: '合成：案件鎖沒有釋放' }); await settle();
  assert.ok(f.state.project === project, 'still in the same case');
  assert.equal(f.state.view, 'workflow');
  assert.equal(f.state.busy, false);
  assert.equal(f.requests.some(r => r.action === 'hostExitApp'), false);
  // 訊息分三級，離開案件失敗屬於錯誤。
  assert.deepEqual(messageList(f)[0], { text: '無法離開案件：合成：案件鎖沒有釋放', level: 'error' });
});

test('leaving while the backend says another operation is running is an attention line, with the cancel hint only when there is something to cancel', async () => {
  // 後端回覆另一項作業還在進行，而畫面上沒有可以取消的作業。
  let f = remapAppFixture(); f.store.setView('workflow');
  f.click('[data-action="app-back-picker"]'); await settle();
  f.request('projectSaveProgress').resolve({}); await settle();
  f.request('projectReleaseLock').reject({ code: 'operation_in_progress', message: '合成：忙碌' }); await settle();
  assert.deepEqual(messageList(f)[0], { text: '作業還在進行，請等它完成後再試一次。', level: 'warn' });
  assert.equal(f.state.busy, false);
  assert.equal(f.state.view, 'workflow');

  // 作業進行中按「回首頁」，而且有可以取消的作業時，忙碌畫面與訊息都說明要先按「取消作業」。
  f = remapAppFixture(); f.store.setView('workflow');
  f.store.setBusy(true, '產生工作底稿'); f.store.setBusyRequest('synthetic-request');
  f.click('[data-action="app-back-picker"]'); await settle();
  assert.deepEqual(messageList(f)[0], { text: '作業還在進行，請先按「取消作業」。', level: 'warn' });
  assert.equal(f.state.busyDetail, '作業還在進行，請先按「取消作業」。');
  assert.equal(f.requests.some(r => r.action === 'projectReleaseLock'), false);
});

// 作業還在進行時按視窗的關閉鈕，視窗程式呼叫畫面上離開案件用的同一個提示，所以說法和「回首頁」相同。
test('closing the window while an operation runs gives the same hint as leaving the case', () => {
  let f = remapAppFixture(); f.store.setView('workflow');
  f.store.setBusy(true, '產生工作底稿'); f.store.setBusyRequest('synthetic-request');
  assert.equal(typeof f.window.JetUi.showBusyDepartureGuidance, 'function', 'the window program can call the hint');
  f.window.JetUi.showBusyDepartureGuidance('關閉視窗');
  assert.deepEqual(messageList(f)[0], { text: '作業還在進行，請先按「取消作業」。', level: 'warn' });
  assert.equal(f.state.busyDetail, '作業還在進行，請先按「取消作業」。');

  // 畫面上沒有進行中的作業，但後端還在忙時，只記一則需要注意，請使用者等作業完成。
  f = remapAppFixture(); f.store.setView('workflow');
  f.window.JetUi.showBusyDepartureGuidance('關閉視窗');
  assert.deepEqual(messageList(f)[0], { text: '作業還在進行，請等它完成後再試一次。', level: 'warn' });
  assert.equal(f.state.busyDetail, null);
});

// 切換步驟時記下目前步驟，後端回覆另一項作業還在進行。畫面已經切過去，使用者不必做任何事，
// 沒記住只影響下次開啟案件時停在哪一步，所以訊息面板不記任何一則，也不寫後端原句。
test('switching steps while the backend says another operation is running adds no message because the screen already switched', async () => {
  const f = remapAppFixture(); f.store.setView('workflow');
  for (const kind of ['gl', 'tb']) f.store.setImportResult(kind, importedState[kind]);
  const before = messageList(f).length;
  f.window.JetUi.gotoStep(2); await settle();
  assert.equal(f.state.currentStepIndex, 2, 'the screen follows the click');
  f.request('projectSaveProgress').reject({ code: 'operation_in_progress', message: '合成：後端原句' }); await settle(); await settle();
  assert.equal(f.state.currentStepIndex, 2, 'the screen stays on the step that was clicked');
  assert.deepEqual(messageList(f).slice(0, messageList(f).length - before), []);
  assert.ok(!JSON.stringify(messageList(f)).includes('合成：後端原句'), 'the backend sentence is not shown');
});

test('when the current step cannot be saved on the way out, the auditor is told the step was not remembered and still leaves', async () => {
  const f = remapAppFixture(); f.store.setView('workflow');
  f.click('[data-action="app-back-picker"]'); await settle();
  f.request('projectSaveProgress').reject({ code: 'synthetic', message: '合成：位置寫不進去。' }); await settle();
  // 原因結尾已有句號時不重複，整句只留一個句號。
  assert.ok(messageList(f).some(m => m.text === '未能記住目前步驟：合成：位置寫不進去。' && m.level === 'error'),
    'the step that could not be saved is explained');
  f.request('projectReleaseLock').resolve({}); await settle();
  assert.equal(f.state.view, 'picker', 'leaving continues after the position could not be saved');
});

// 瀏覽器的 form 可以用欄位名稱直接取到欄位，假 DOM 沒有這個功能，所以這裡補上。
function namedForm(form) {
  assert.ok(form, 'form rendered');
  for (const node of form.querySelectorAll('input,select')) {
    const name = node.getAttribute('name');
    if (name) form[name] = node;
  }
  return form;
}
// 和瀏覽器一樣，改了欄位的值就送出會冒泡的 input 事件。
function typeInto(field, value) { field.value = value; field.dispatch('input'); }
// 訊息面板畫出來的本文與未讀徽章。
function shownMessages(f) { return f.$('[data-bind="message-list"]').querySelectorAll('.messages__text').map(node => node.textContent); }
function badgeText(f) { const badge = f.$('[data-bind="message-badge"]'); return badge.hidden ? null : badge.textContent; }

// 開啟甲案、讓一項作業失敗留下訊息，再回到案件清單。
async function leaveCaseWithMessages(f) {
  f.click('[data-action="picker-open"][data-project-id="合成甲案"]');
  f.reply('project.load', { project: { projectId: '合成甲案', databaseProvider: 'sqlite', periodStart: '2025-01-01', periodEnd: '2025-12-31', currentStep: 1 } }); await flush();
  f.reply('log.recent', { messages: [{ level: 'info', text: '合成：甲案以前的紀錄。', occurredUtc: '2026-01-01T00:00:00Z' }] }); await flush();
  const done = f.ui.run('合成作業', () => f.api.systemPing({}));
  f.fail(f.sent('system.ping').at(-1), { code: 'synthetic', message: '合成作業原因。' }); await done; await flush();
  assert.ok(f.messages().length >= 2, 'the first case has messages');
  f.click('[data-action="app-back-picker"]'); await flush();
  f.reply('project.saveProgress', {}); await flush();
  f.reply('project.releaseLock', {}); await flush();
  f.reply(f.sent('project.listLocal').at(-1), { projects: f.state().projects }); await flush();
  assert.equal(f.state().view, 'picker');
}

test('after leaving one case, creating and opening a new case shows only the new case\'s messages and counts unread from them', async () => {
  const f = await bootFullApp([{ projectId: '合成甲案', databaseProvider: 'sqlite' }]);
  await leaveCaseWithMessages(f);
  f.click('[data-action="picker-new"]'); await flush();
  const form = namedForm(f.$('.stepflow-item--current .stepflow-item__body').querySelector('[data-bind="create-form"]'));
  for (const [name, value] of Object.entries({ projectName: '合成丙案', periodStart: '2025-01-01', periodEnd: '2025-12-31' })) typeInto(form[name], value);
  form.dispatch('submit', { target: form });
  f.reply('project.create', { projectId: '合成丙案', warnings: ['合成：建案提醒。'] }); await flush();
  f.reply('project.load', { project: { projectId: '合成丙案', databaseProvider: 'sqlite', periodStart: '2025-01-01', periodEnd: '2025-12-31', currentStep: 0 } }); await flush();
  assert.equal(f.state().project.projectId, '合成丙案');
  assert.deepEqual(f.messages(), [{ text: '合成：建案提醒。', level: 'warn' }, { text: '案件「合成丙案」已建立。', level: 'info' }]);
  assert.equal(f.state().messagesUnseen, 2);
  assert.deepEqual(shownMessages(f), ['合成：建案提醒。', '案件「合成丙案」已建立。']);
  assert.equal(badgeText(f), '1', 'one of the two new messages is a reminder, so only that one counts');
});

// 使用者不想打開訊息也能清掉左下角的數字。按鈕只在有新訊息而且訊息收合時出現，按下後焦點回到「訊息」開關。
test('標為已讀 beside the message switch clears the count, disappears and hands focus back to the switch', async () => {
  const f = await bootFullApp([{ projectId: '合成甲案', databaseProvider: 'sqlite' }]);
  const read = () => f.$('[data-action="messages-read"]');
  f.click('[data-action="picker-open"][data-project-id="合成甲案"]');
  f.reply('project.load', { project: { projectId: '合成甲案', databaseProvider: 'sqlite', periodStart: '2025-01-01', periodEnd: '2025-12-31', currentStep: 1 } }); await flush();
  f.reply('log.recent', { messages: [] }); await flush();
  assert.equal(badgeText(f), '1');
  assert.equal(read().hidden, false); assert.equal(read().textContent.trim(), '標為已讀');
  f.click('[data-action="messages-read"]'); await flush();
  assert.equal(badgeText(f), null);
  assert.equal(read().hidden, true);
  assert.equal(f.state().messagesPanelOpen, false);
  assert.ok(f.dom.document.activeElement === f.$('[data-action="messages-toggle"]'), 'focus moves to the switch');
  f.ui.run('合成作業', () => f.api.systemPing({})).catch(() => {});
  f.fail(f.sent('system.ping').at(-1), { code: 'synthetic', message: '合成作業原因。' }); await flush();
  assert.equal(read().hidden, false, 'a new message brings it back');
  f.click('[data-action="messages-toggle"]'); await flush();
  assert.equal(read().hidden, true, 'an open list has nothing left to mark');
});

test('opening another case whose message history cannot be read shows only the line for opening it, without the earlier case or the case list messages', async () => {
  const f = await bootFullApp([{ projectId: '合成甲案', databaseProvider: 'sqlite' }, { projectId: '合成乙案', databaseProvider: 'sqlite' }]);
  await leaveCaseWithMessages(f);
  f.click('[data-action="picker-refresh-local"]'); await flush();
  f.fail(f.sent('project.listLocal').at(-1), { code: 'synthetic', message: '合成：清單讀不出來' }); await flush();
  assert.ok(f.messages().some(m => m.level === 'error'), 'the case list left an error line');
  f.click('[data-action="picker-open"][data-project-id="合成乙案"]');
  f.reply('project.load', { project: { projectId: '合成乙案', databaseProvider: 'sqlite', periodStart: '2025-01-01', periodEnd: '2025-12-31', currentStep: 1 } }); await flush();
  f.fail('log.recent', { code: 'synthetic', message: '合成：紀錄讀不出來' }); await flush();
  assert.equal(f.state().project.projectId, '合成乙案');
  assert.deepEqual(f.messages(), [{ text: '已開啟案件「合成乙案」。', level: 'info' }]);
  assert.equal(f.state().messagesUnseen, 1);
  assert.deepEqual(shownMessages(f), ['已開啟案件「合成乙案」。']);
  assert.equal(badgeText(f), '1');
});

// ---- 離開案件時還沒儲存的內容 ----
// 「退出」與「回首頁」只為還沒儲存的科目分類詢問。第五步還沒儲存的篩選條件不詢問，離開後也不保留。
// 下面的測試用整個 JET 畫面操作：第四步改科目分類，第五步加一張常用篩選條件的卡片，再按頁首的按鈕。
const DEPARTURE_CASE = { projectId: '合成離開案', databaseProvider: 'sqlite' };
const DEPARTURES = [{ action: 'app-exit', name: '退出' }, { action: 'app-back-picker', name: '回首頁' }];

async function openDepartureCase() {
  const f = await bootFullApp([DEPARTURE_CASE]);
  await reopenDepartureCase(f);
  return f;
}
async function reopenDepartureCase(f) {
  f.click('[data-action="picker-open"]');
  f.reply('project.load', { ...LOADED_RULE_DEFAULTS, project: { ...DEPARTURE_CASE, periodStart: '2025-01-01', periodEnd: '2025-12-31', currentStep: 1 } }); await flush();
  f.reply('log.recent', { messages: [] }); await flush();
  f.store.setImportResult('gl', { batchId: 'gl-source', columns: ['Doc', 'Amount'], rowCount: 2 });
  f.store.setImportResult('tb', { batchId: 'tb-source', columns: ['Code', 'Amount'], rowCount: 2 });
  f.store.setMappingCommitted('gl', { mode: 'signed', mapping: { voucherNumber: 'Doc', amount: 'Amount' } });
  f.store.setMappingCommitted('tb', { mode: 'direct', mapping: { accountNumber: 'Code', changeAmount: 'Amount' } });
  await flush();
}
function setField(f, selector, value) {
  const node = f.$(selector); assert.ok(node !== null, selector + ' rendered');
  if (typeof value === 'boolean') node.checked = value; else node.value = value;
  node.dispatch('change');
}
// 第四步改一個科目的分類，不儲存。
async function leaveCategoryUnsaved(f) {
  f.store.setStepIndex(3); await flush();
  f.reply('query.accountMappingPage', { rows: [{ accountNumber: '1000', accountName: '合成科目', categoryId: 'builtin.cash' }], nextCursor: null }); await flush();
  setField(f, '[data-account-select-page]', true); setField(f, '[data-account-bulk-category]', 'builtin.revenue'); await flush();
  f.click('[data-account-apply]'); await flush();
  assert.equal(f.ui.accountMappingEditor.pendingCount(), 1);
}
// 第五步加一個條件，不儲存成情境。
async function leaveConditionsUnsaved(f) {
  f.store.setStepIndex(4); await flush();
  f.click('[data-common-card="blankDescription"]'); await flush();
  assert.equal(conditionCount(f), 1);
}
function conditionCount(f) { return f.state().filter.draft.groups.reduce((sum, group) => sum + group.conditions.length, 0); }
// 「尚未儲存」對話框，科目分類與篩選情境共用同一個元件。
function askedDialogs(f) { return f.dom.content.querySelectorAll('[data-pending-choice="continue"]').map(button => button.closest('.modal')); }
function askedText(f) { const dialogs = askedDialogs(f); assert.equal(dialogs.length, 1, 'one question is shown'); return dialogs[0].querySelector('.modal__body').textContent; }
async function answer(f, choice) { askedDialogs(f)[0].querySelector('.modal__actions [data-pending-choice="' + choice + '"]').dispatch('click'); await flush(); }
// 目前步驟標題下方的提示框，沒有時是 null。
function stepNotice(f) { const node = f.$('.stepflow-item--current > .stepflow-item__failure'); return node === null ? null : { text: node.textContent, amber: node.classList.contains('form-notice--warning') }; }
async function releaseDepartureCase(f) {
  f.reply('project.saveProgress', {}); await flush();
  f.reply('project.releaseLock', {}); await flush();
}
const categorySaved = { batchId: 'mapping-saved', rowCount: 1, hasAnyCategory: true,
  invalidatedResults: { validation: false, prescreen: true, filter: true, filterScenarios: true, accountMapping: false },
  staleState: { validation: false, prescreen: true, filter: false }, reports: [] };

for (const { action, name } of DEPARTURES) test(name + ' with only unsaved filter conditions asks nothing, leaves as usual and does not keep them', async () => {
  const f = await openDepartureCase();
  await leaveConditionsUnsaved(f);
  assert.equal(f.ui.FilterStep.hasUnsavedScenarioChanges(), true, 'the conditions are unsaved');
  f.click('[data-action="' + action + '"]'); await flush();
  assert.equal(askedDialogs(f).length, 0, 'no question about the conditions');
  await releaseDepartureCase(f);
  if (action === 'app-exit') {
    assert.equal(f.sent('host.exitApp').length, 1, 'the window is asked to close');
    return;
  }
  assert.equal(f.state().view, 'picker');
  f.reply('project.listLocal', { projects: [DEPARTURE_CASE] }); await flush();
  await reopenDepartureCase(f);
  assert.equal(conditionCount(f), 0, 'the unsaved conditions are gone after reopening');
});

for (const { action, name } of DEPARTURES) test(name + ' that cannot release the case keeps it open with the unsaved filter conditions and shows the reason below the step title', async () => {
  const f = await openDepartureCase(), project = f.state().project;
  await leaveConditionsUnsaved(f);
  f.click('[data-action="' + action + '"]'); await flush();
  f.reply('project.saveProgress', {}); await flush();
  f.fail('project.releaseLock', { code: 'synthetic', message: '合成：案件鎖沒有釋放' }); await flush();
  assert.ok(f.state().project === project, 'still in the same case');
  assert.equal(f.state().view, 'workflow');
  assert.equal(f.state().currentStepIndex, 4);
  assert.equal(conditionCount(f), 1, 'the unsaved conditions are kept');
  assert.equal(f.sent('host.exitApp').length, 0);
  // 句子和訊息區相同，用紅色提示框。
  const logged = f.messages()[0];
  assert.equal(logged.level, 'error');
  assert.match(logged.text, /合成：案件鎖沒有釋放/);
  assert.deepEqual(stepNotice(f), { text: logged.text, amber: false });

  // 再按一次時，上一次的提示框先拿掉。
  f.click('[data-action="' + action + '"]'); await flush();
  assert.equal(stepNotice(f), null, 'the earlier reason goes away on the next attempt');
  await releaseDepartureCase(f);
  assert.equal(action === 'app-exit' ? f.sent('host.exitApp').length : Number(f.state().view === 'picker'), 1, 'the second attempt leaves');
});

// 新增案件的表單也畫在步驟裡。離開失敗時提示框同樣出現在步驟標題下方，填到一半的內容還在。
test('回首頁 that fails from the new case form shows the reason below the step title and keeps what was typed', async () => {
  const f = await bootFullApp([DEPARTURE_CASE]);
  f.click('[data-action="picker-new"]'); await flush();
  const nameField = () => f.$('.stepflow-item--current .stepflow-item__body').querySelector('[data-bind="create-form"]').querySelector('[name="projectName"]');
  typeInto(nameField(), '填到一半的案件');
  f.click('[data-action="app-back-picker"]'); await flush();
  f.fail('project.releaseLock', { code: 'synthetic', message: '合成：案件鎖沒有釋放' }); await flush();
  assert.equal(f.state().view, 'workflow');
  assert.deepEqual(stepNotice(f), { text: f.messages()[0].text, amber: false });
  assert.equal(nameField().value, '填到一半的案件');
});

// 沒有原因時，提示框和訊息區同樣寫請再試一次。
test('leaving that fails without a reason shows the same retry sentence below the step title', async () => {
  const f = await openDepartureCase();
  f.click('[data-action="app-back-picker"]'); await flush();
  f.reply('project.saveProgress', {}); await flush();
  f.fail('project.releaseLock', { code: 'synthetic' }); await flush();
  assert.match(f.messages()[0].text, /再試一次/);
  assert.deepEqual(stepNotice(f), { text: f.messages()[0].text, amber: false });
});

// 後端還在重算結果時，畫面沒有忙碌遮罩。按下離開後留在原地，使用者要在步驟標題下方看到原因，不必打開訊息區。
for (const { action, name } of DEPARTURES) test(name + ' while the backend is still working shows why it stays, in amber below the step title', async () => {
  const f = await openDepartureCase();
  f.click('[data-action="' + action + '"]'); await flush();
  f.reply('project.saveProgress', {}); await flush();
  f.fail('project.releaseLock', { code: 'operation_in_progress', message: '合成：忙碌' }); await flush();
  assert.equal(f.state().busy, false);
  assert.equal(f.messages()[0].level, 'warn');
  assert.match(f.messages()[0].text, /作業還在進行/);
  assert.deepEqual(stepNotice(f), { text: f.messages()[0].text, amber: true });

  // 再按一次時先收起，離開成功後不留下。
  f.click('[data-action="' + action + '"]'); await flush();
  assert.equal(stepNotice(f), null);
});

// 按視窗的關閉鈕也一樣。有忙碌遮罩時，原因寫在遮罩上，不在步驟標題下方重複。
test('closing the window while the backend is still working shows the same notice, unless the busy screen already says it', async () => {
  const f = await openDepartureCase();
  f.ui.showBusyDepartureGuidance('關閉視窗'); await flush();
  assert.deepEqual(stepNotice(f), { text: f.messages()[0].text, amber: true });
  f.store.clearOperationFailure();
  f.store.setBusy(true, '產生工作底稿'); f.ui.showBusyDepartureGuidance('關閉視窗'); await flush();
  assert.equal(f.state().operationFailure, null);
  assert.equal(f.state().busyDetail, f.messages()[0].text);
});

// 背景重算做完後，請使用者等候的提示就不成立了，留著會讓人以為作業一直沒做完。真的失敗的紅色提示照舊留著。
test('the notice asking to wait goes away once the background work is done, while a real failure stays', async () => {
  const f = await openDepartureCase(), finish = [];
  // 開啟案件後右側資料預覽自己的讀取先做完。
  for (const request of f.sent('query.dataPreview')) f.fail(request, { code: 'synthetic', message: '合成：沒有資料' });
  await flush();
  const background = () => { f.ui.runBackground('合成重算', () => new Promise(resolve => finish.push(resolve))); };
  // 沒有送出去就出錯的讀取不算在進行中，否則後面的提示永遠不會收起。
  assert.throws(() => f.ui.runBackground('合成重算', () => { throw new Error('合成：沒有送出'); }), /合成：沒有送出/);
  background(); background();
  f.ui.showBusyDepartureGuidance('關閉視窗'); await flush();
  finish[0]({}); await flush();
  assert.notEqual(stepNotice(f), null, 'one of the two is still running');
  finish[1]({}); await flush();
  assert.equal(stepNotice(f), null);

  background();
  f.click('[data-action="app-exit"]'); await flush();
  f.reply('project.saveProgress', {}); await flush();
  f.fail('project.releaseLock', { code: 'synthetic', message: '合成：案件鎖沒有釋放' }); await flush();
  finish[2]({}); await flush();
  assert.deepEqual(stepNotice(f), { text: f.messages()[0].text, amber: false });
});

// 離開時的提示和作業進度寫在忙碌畫面的同一行。它不是進度，取消後不能記成當時或最後的進度。
test('cancelling after the hint to cancel first does not record the hint as progress', async () => {
  const f = await openDepartureCase();
  let cancelled;
  f.ui.run('合成作業', () => new Promise((resolve, reject) => { cancelled = reject; })); await flush();
  f.store.setBusyRequest('synthetic-request'); f.ui.showBusyDepartureGuidance('關閉視窗'); await flush();
  assert.match(f.state().busyDetail, /請先按「取消作業」/);
  f.click('[data-action="cancel-operation"]'); await flush();
  f.reply('operation.cancel', { requested: true }); await flush();
  assert.equal(f.messages()[0].text, '已要求取消「合成作業」。');
  cancelled(Object.assign(new Error('合成'), { code: 'operation_cancelled' })); await flush();
  assert.match(f.messages()[0].text, /^合成作業已取消（耗時[^，]*）。$/);

  // 不能取消的作業請使用者等候，之後作業失敗時也一樣。
  let failed;
  f.ui.run('合成作業', () => new Promise((resolve, reject) => { failed = reject; })); await flush();
  f.ui.showBusyDepartureGuidance('關閉視窗'); await flush();
  assert.match(f.state().busyDetail, /請等它完成/);
  failed(Object.assign(new Error('合成：原因'), { code: 'synthetic' })); await flush();
  assert.match(f.messages()[0].text, /^合成作業失敗：合成：原因（耗時[^，]*）。$/);
});

// 案件清單沒有步驟標題，離開失敗只記在訊息區。
test('leaving that fails from the case list adds no notice below a step title', async () => {
  const f = await bootFullApp([DEPARTURE_CASE]);
  f.click('[data-action="app-exit"]'); await flush();
  f.fail('project.releaseLock', { code: 'synthetic', message: '合成：案件鎖沒有釋放' }); await flush();
  assert.equal(f.state().view, 'picker');
  assert.equal(f.messages()[0].level, 'error');
  assert.equal(f.state().operationFailure, null);
});

test('退出 that saves the categories first stays in the case when the save fails, and asks again next time', async () => {
  const f = await openDepartureCase(), project = f.state().project;
  await leaveCategoryUnsaved(f);
  f.click('[data-action="app-exit"]'); await flush();
  await answer(f, 'save');
  f.fail('accountMapping.save', { code: 'synthetic', message: '合成：分類沒有存進去' }); await flush();
  assert.ok(f.state().project === project, 'still in the same case');
  assert.equal(f.state().view, 'workflow');
  assert.equal(f.ui.accountMappingEditor.pendingCount(), 1, 'the category is still waiting to be saved');
  assert.equal(f.sent('project.releaseLock').length, 0, 'the case is not released');
  assert.equal(f.sent('host.exitApp').length, 0);
  assert.match(stepNotice(f).text, /合成：分類沒有存進去/, 'the reason is shown below the step title');
  assert.equal(askedDialogs(f).length, 0);
  f.click('[data-action="app-exit"]'); await flush();
  assert.equal(askedDialogs(f).length, 1, 'the next attempt asks again');
});

test('回首頁 that saves the categories first goes back to the case list once they are saved', async () => {
  const f = await openDepartureCase();
  await leaveCategoryUnsaved(f);
  f.click('[data-action="app-back-picker"]'); await flush();
  await answer(f, 'save');
  assert.equal(f.sent('project.releaseLock').length, 0, 'leaving waits for the save');
  assert.deepEqual(plain(f.request('accountMapping.save').payload), { changes: [{ accountNumber: '1000', categoryId: 'builtin.revenue' }] });
  f.reply('accountMapping.save', categorySaved); await flush();
  assert.equal(askedDialogs(f).length, 0, 'the question is not repeated');
  await releaseDepartureCase(f);
  assert.equal(f.state().view, 'picker');
  assert.equal(f.state().project, null);
});

// 使用者 2026-12-22 說過，對話框的內容應該一兩句就能講完，「退出後」這種開頭也不能自成一段。
function assertBrief(text) {
  const sentences = text.split('。');
  assert.ok(sentences.length <= 2, 'at most two sentences: ' + text);
  assert.ok(sentences.every(sentence => sentence.split('，').length <= 2), 'at most one comma in each sentence: ' + text);
  assert.doesNotMatch(text, /後，/, text);
}

// 離開案件時，還沒儲存的篩選條件不論選哪一顆按鈕都不保留，儲存科目分類還會清除已儲存的篩選情境。
// 這兩件事都要使用者重做，所以有的時候一定要寫。預篩選結果重新執行就有，不寫。
for (const { action, name } of DEPARTURES) for (const conditions of [false, true]) for (const scenarios of [false, true]) {
  test(name + ' with unsaved categories says what is lost' + (conditions ? ', including the unsaved conditions' : '') + (scenarios ? ', and that saving clears the scenarios' : ''), async () => {
    const f = await openDepartureCase();
    await leaveCategoryUnsaved(f);
    if (conditions) await leaveConditionsUnsaved(f);
    if (scenarios) { f.store.setSavedScenarios([savedBlankDescription('甲')]); await flush(); }
    f.store.setResult('prescreen', plain(remapPrescreen('p1'))); await flush();
    f.click('[data-action="' + action + '"]'); await flush();
    const text = askedText(f);
    assertBrief(text);
    assert.match(text, new RegExp('直接' + name + '會捨棄 1 個科目的分類變更'));
    assert.equal(/儲存則會清除全部篩選情境/.test(text), scenarios, text);
    assert.equal(/未儲存的篩選條件一律不會保留/.test(text), conditions, text);
    assert.doesNotMatch(text, /預篩選|篩選草稿/, 'losing the conditions is not described as an effect of saving');
    assert.deepEqual(askedDialogs(f)[0].querySelectorAll('.modal__actions button').map(button => button.textContent),
      ['留在這裡', '不儲存，直接' + name, '儲存並繼續']);
    assert.equal(f.dom.document.activeElement.getAttribute('data-pending-choice'), conditions || scenarios ? 'stay' : 'save');

    // 對話框寫的和實際相同：只送出科目分類，篩選條件清掉。
    await answer(f, 'save');
    f.reply('accountMapping.save', categorySaved); await flush();
    assert.equal(conditionCount(f), 0);
  });
}

// 視窗寬度 900 到 1535 像素時，頁首這兩顆按鈕只剩圖示，要靠滑鼠提示分辨是哪一顆。
test('the header buttons for leaving name themselves and say that unsaved content is not kept', async () => {
  const f = await openDepartureCase();
  for (const { action, name } of DEPARTURES) {
    const title = f.$('[data-action="' + action + '"]').getAttribute('title');
    assert.ok(title.startsWith(name), action + ': ' + title);
    assert.match(title, /不會保留未儲存/, action);
    assertBrief(title);
  }
});

// 第四步選了有多個工作表的 Excel 檔、還沒匯入就回首頁時，再開同一個案件不留著上一次的選擇。
test('reopening the same case does not bring back the worksheet choice left in the Excel mapping tray', async () => {
  const f = await openDepartureCase();
  f.store.setStepIndex(3); await flush();
  f.click('[data-action="toggle-account-excel"]'); await flush();
  f.click('[data-action="import-account-mapping"]'); await flush();
  f.reply('host.selectFile', { filePath: 'C:\\synthetic\\合成配對.xlsx', fileName: '合成配對.xlsx' }); await flush();
  f.reply('import.inspectFile', { fileType: 'xlsx', worksheets: [{ name: '甲', columns: ['a'], rowCountEstimate: 2 }, { name: '乙', columns: ['b'], rowCountEstimate: 2 }] }); await flush();
  assert.ok(f.$('[data-bind="account-mapping-sheet-pick"]') !== null, 'the worksheet choice is shown');
  f.click('[data-action="app-back-picker"]'); await flush();
  await releaseDepartureCase(f);
  f.reply('project.listLocal', { projects: [DEPARTURE_CASE] }); await flush();
  await reopenDepartureCase(f);
  f.store.setStepIndex(3); await flush();
  f.click('[data-action="toggle-account-excel"]'); await flush();
  assert.ok(f.$('[data-action="import-account-mapping"]') !== null, 'the tray is open');
  assert.ok(f.$('[data-bind="account-mapping-sheet-pick"]') === null, 'the earlier worksheet choice is gone');
});
