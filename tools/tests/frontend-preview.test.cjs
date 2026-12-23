'use strict';
// 測試程序的記憶體與時間上限，見 support/resource-guard.cjs（2026-10-13）。
require('../../src/JET/tests/frontend/support/resource-guard.cjs');
const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const http = require('node:http');
const vm = require('node:vm');
const { dispatch } = require('../harness/frontend-preview/replay.js');
const { checkResponse } = require('../../src/JET/tests/frontend/support/action-contract.cjs');
const { createServer, previewHtml, previewPort } = require('../harness/frontend-preview/server.cjs');
const { modeFrom, prepareBundle, draftFor } = require('../harness/frontend-preview/worst-case.js');
const root = path.resolve(__dirname, '../..');
const scenario = { name: 'Synthetic', groups: [{ conditions: [{ type: 'fieldValue', field: 'amount', operator: 'greaterThan', value: '200' }] }] };
const bundle = { fixtures: [{ scenario, preview: { scenario: { count: 2 } }, page: { queryRevision: 'v1', rows: [] }, detail: { rows: [] } }] };

test('desktop preview configuration binds the same loopback port as its browser URL', () => {
  const config = JSON.parse(fs.readFileSync(path.join(root, '.claude/launch.json'), 'utf8')).configurations[0];
  assert.equal(config.program, 'tools/harness/frontend-preview/server.cjs');
  assert.equal(config.url, 'http://127.0.0.1:' + config.port);
  assert.equal(previewPort(config.env.PORT), config.port);
  assert.equal(config.autoPort, false);
  assert.equal(previewPort(''), 0);
  assert.equal(previewPort('0'), 0);
  assert.equal(previewPort('65535'), 65535);
  for (const value of ['-1', '65536', 'abc', '4243x', '1.5', ' ', '0x1093']) {
    assert.throws(() => previewPort(value));
  }
});
// 預覽自己寫死的回應（開啟 JET 時的連線檢查、目前使用者、本機案件清單）也要是正式後端會回的形狀（2026-10-15 前後端契合）。
// 情境資料來自 C# 用正式後端產生的 fixtures.json，不在這裡核對。
test('the preview fixed answers have the same shape as the real backend', () => {
  // 原本也核對 system.databaseInfo 與 project.heartbeat，兩者隨 SQL Server 移除（裁定 2026-11-06-08）。
  for (const action of ['system.ping', 'system.whoAmI', 'project.listLocal']) {
    assert.doesNotThrow(() => checkResponse(action, dispatch(bundle, action, {})), action);
  }
});

test('prepared action matches exactly; changes never receive a fabricated answer', () => {
  const payload = { populationScope: 'auditPeriod', scenario };
  assert.equal(dispatch(bundle, 'filter.preview', payload).scenario.count, 2);
  assert.equal(dispatch(bundle, 'filter.preview', { ...payload, scenario: { ...scenario, name: 'Renamed' } }).scenario.count, 2);
  const changed = structuredClone(payload); changed.scenario.groups[0].conditions[0].value = '201';
  assert.throws(() => dispatch(bundle, 'filter.preview', changed));
  assert.throws(() => dispatch(bundle, 'filter.commit', payload));
  assert.throws(() => dispatch(bundle, 'export.workingPaperStream', {}));
  assert.throws(() => dispatch(bundle, 'query.filterVoucherPage', { ...payload, pageSize: 50, search: 'A' }));
  assert.throws(() => dispatch(bundle, 'query.filterVoucherPage', { ...payload, pageSize: 50, queryRevision: 'old' }));
  assert.throws(() => dispatch(bundle, 'filter.preview', { ...payload, unexpected: true }));
  const result = dispatch(bundle, 'filter.preview', payload); result.scenario.count = 999;
  assert.equal(dispatch(bundle, 'filter.preview', payload).scenario.count, 2);
});

test('worst-case metadata preserves prepared conditions, quantities and the original fixture', () => {
  const source = { ...structuredClone(bundle), loaded: {
    project: { projectId: 'Synthetic', clientName: '範例', moneyScale: 10000 }, filterScenarios: [],
    reports: [{ fileName: 'report.xlsx', reportId: 'report-1', bytes: 1234, kind: 'validationReport' }]
  } };
  const before = structuredClone(source);
  const stress = prepareBundle(source, 'worst');
  assert.deepEqual(source, before);
  assert.deepEqual(prepareBundle(source, 'demo'), source);
  assert.ok(stress.loaded.project.projectId.length > 70);
  assert.ok(stress.loaded.project.projectId.length <= 100);
  assert.ok(stress.fixtures[0].scenario.name.length <= 400);
  assert.ok(stress.loaded.reports[0].fileName.length > 100);
  assert.equal(stress.loaded.reports[0].reportId, 'report-1');
  assert.equal(stress.loaded.reports[0].bytes, 1234);
  assert.equal(stress.loaded.project.moneyScale, 10000);
  assert.deepEqual(stress.fixtures[0].scenario.groups, source.fixtures[0].scenario.groups);
  assert.equal(stress.fixtures[0].preview.scenario.count, 2);
  assert.equal(stress.loaded.filterScenarios.length, 2);
  assert.equal(stress.loaded.filterScenarios[1].name, 'J');
  for (const saved of stress.loaded.filterScenarios) {
    assert.equal(dispatch(stress, 'filter.preview', { populationScope: 'auditPeriod', scenario: saved }).scenario.count, 2);
  }
});

test('long input enters through the draft and cannot receive the unchanged prepared answer', () => {
  const draft = draftFor(scenario, 'worst-input');
  assert.equal(scenario.groups[0].conditions.length, 1);
  assert.equal(draft.groups[0].conditions.length, 2);
  const condition = draft.groups[0].conditions[1];
  assert.equal(condition.field, 'description');
  assert.equal(condition.operator, 'contains');
  assert.ok(condition.values[0].length > 100);
  assert.doesNotMatch(condition.values[0], /\s/);
  assert.throws(() => dispatch(bundle, 'filter.preview', { populationScope: 'auditPeriod', scenario: draft }));
  assert.equal(modeFrom('?scene=empty&data=worst'), 'worst');
  assert.equal(modeFrom('?data=worst-input'), 'worst-input');
  assert.equal(modeFrom('?data=unknown'), 'demo');
});
test('production JetApi receives success and rejects unprepared action through preview bridge', async () => {
  const window = { JetPreviewReplay: { dispatch }, crypto, setTimeout, clearTimeout };
  const context = vm.createContext({ window, fetch: async () => ({ ok: true, json: async () => bundle }), structuredClone });
  vm.runInContext(fs.readFileSync(path.join(root, 'tools/harness/frontend-preview/bridge.js'), 'utf8'), context);
  vm.runInContext(fs.readFileSync(path.join(root, 'src/JET/JET/wwwroot/js/jet-api.js'), 'utf8'), context);
  assert.equal(window.JetApi.isReady(), true);
  assert.equal((await window.JetApi.filterPreview({ populationScope: 'auditPeriod', scenario })).scenario.count, 2);
  await assert.rejects(window.JetApi.filterCommit({ scenarios: [scenario] }), /此操作需在 JET 桌面程式執行；目前頁面僅供畫面預覽。/);
});

test('account page replays only the prepared bounded request', () => {
  const prepared = { ...bundle, accountMappingPage: { rows: [{ accountNumber: '1000', categoryId: 'builtin.cash' }], nextCursor: null } };
  assert.equal(dispatch(prepared, 'query.accountMappingPage', { pageSize: 100, cursor: null, search: '' }).rows[0].categoryId, 'builtin.cash');
  for (const payload of [{ pageSize: 500 }, { search: 'Cash' }, { cursor: 'next' }, { unexpected: true }])
    assert.throws(() => dispatch(prepared, 'query.accountMappingPage', payload));
  assert.throws(() => dispatch(prepared, 'accountMapping.save', { changes: [{ accountNumber: '1000', categoryId: 'builtin.others' }] }));
});

// 第四步與第五步的科目清單每頁 200 個，第五步另外帶分類。準備好的那一頁已列出全部科目時，這些請求都拿得到答案；
// 指定分類時只列出這一頁裡屬於這個分類的科目。分類有下層、要的筆數比準備好的少或超過 200、帶搜尋字或游標時照樣拒絕。
test('account page also answers the 200-account pages and category reads of steps four and five', () => {
  const page = { rows: [{ accountNumber: '1000', categoryId: 'builtin.cash' }, { accountNumber: '2000', categoryId: 'builtin.receivables' }], nextCursor: null, totalCount: 2 };
  const prepared = { ...bundle, accountMappingPage: page, loaded: { accountCategory: { categories: [
    { categoryId: 'builtin.cash' }, { categoryId: 'builtin.receivables' }, { categoryId: 'custom.parent' }, { categoryId: 'custom.child', parentCategoryId: 'custom.parent' }] } } };
  const answer = (source, payload) => {
    let result;
    assert.doesNotThrow(() => { result = dispatch(source, 'query.accountMappingPage', payload); }, JSON.stringify(payload));
    return result;
  };
  const codes = result => result.rows.map(row => row.accountNumber);
  assert.deepEqual(codes(answer(prepared, { cursor: null, pageSize: 200, search: '' })), ['1000', '2000']);
  assert.deepEqual(codes(answer(prepared, { categoryId: null, search: '', pageSize: 200, cursor: null })), ['1000', '2000']);
  const cash = answer(prepared, { categoryId: 'builtin.cash', search: '', pageSize: 200, cursor: null });
  assert.deepEqual(codes(cash), ['1000']);
  assert.equal(cash.totalCount, 1);
  assert.equal(cash.nextCursor, null);
  assert.deepEqual(codes(answer(prepared, { categoryId: 'custom.child', search: '', pageSize: 200, cursor: null })), []);
  cash.rows.push({ accountNumber: 'changed' });
  assert.deepEqual(codes(answer(prepared, { categoryId: 'builtin.cash', search: '', pageSize: 200, cursor: null })), ['1000']);
  for (const payload of [{ categoryId: 'custom.parent', search: '', pageSize: 200, cursor: null }, { pageSize: 201 }, { pageSize: 1 },
    { categoryId: 'builtin.cash', search: '1', pageSize: 200, cursor: null }, { categoryId: 'builtin.cash', search: '', pageSize: 200, cursor: 'next' }])
    assert.throws(() => dispatch(prepared, 'query.accountMappingPage', payload), JSON.stringify(payload));
  const partial = { ...prepared, accountMappingPage: { ...page, nextCursor: 'more' } };
  assert.throws(() => dispatch(partial, 'query.accountMappingPage', { cursor: null, pageSize: 200, search: '' }));
  assert.throws(() => dispatch(partial, 'query.accountMappingPage', { categoryId: 'builtin.cash', search: '', pageSize: 200, cursor: null }));
  assert.equal(answer(partial, { cursor: null, pageSize: 100, search: '' }).nextCursor, 'more');
});

test('mapping profiles and comparison metadata replay exact backend-prepared outputs only', () => {
  const payload = { dataset: 'gl', sourceColumn: 'Mode', limit: 50, comparisonValues: ['ß', 'SS'] };
  const comparison = { dataset: 'gl', sourceColumn: 'Mode', comparisonOnly: true, comparisonValues: ['ß', 'SS'] };
  const prepared = { ...bundle, mappingValueProfiles: [
    { payload, response: { sourceColumn: 'Mode', blankCount: 0, distinctCount: 2, truncated: false,
      values: [{ value: 'ß', count: 1 }, { value: 'SS', count: 1 }], comparisonGroups: [['ß'], ['SS']] } },
    { payload: comparison, response: { sourceColumn: 'Mode', comparisonGroups: [['ß'], ['SS']] } }
  ] };
  assert.deepEqual(dispatch(prepared, 'mapping.valueProfile', payload).comparisonGroups, [['ß'], ['SS']]);
  assert.deepEqual(dispatch(prepared, 'mapping.valueProfile', comparison), prepared.mappingValueProfiles[1].response);
  assert.throws(() => dispatch(prepared, 'mapping.valueProfile', { ...payload, comparisonValues: ['SS', 'ß'] }));
  assert.throws(() => dispatch(prepared, 'mapping.valueProfile', { ...comparison, comparisonValues: ['ss', 'ß'] }));
  assert.throws(() => dispatch(prepared, 'mapping.valueProfile', { ...comparison, unexpected: true }));
  const result = dispatch(prepared, 'mapping.valueProfile', comparison); result.comparisonGroups[0].push('SS');
  assert.deepEqual(dispatch(prepared, 'mapping.valueProfile', comparison).comparisonGroups, [['ß'], ['SS']]);
});
test('page reuses current production scripts and does not install preview into product', () => {
  const html = previewHtml();
  assert.ok(html.indexOf('/preview/bridge.js') < html.indexOf('/runtime/js/jet-api.js'));
  assert.ok(html.includes('/runtime/js/steps/filter-step.js'));
  assert.ok(html.includes('/runtime/css/app.css'));
  assert.ok(html.indexOf('/preview/worst-case.js') < html.indexOf('/preview/bridge.js'));
  assert.match(html, /data-preview-mode="worst-input"/);
  const productIndex = fs.readFileSync(path.join(root, 'src/JET/JET/wwwroot/index.html'), 'utf8');
  assert.ok(!productIndex.includes('/preview/'));
  const policy = source => /http-equiv="Content-Security-Policy" content="([^"]*)"/.exec(source)[1];
  assert.match(policy(productIndex), /connect-src 'none'/);
  assert.equal(policy(html), policy(productIndex).replace("connect-src 'none'", "connect-src 'self'"));
  assert.ok(!html.includes('<style'), 'inline style blocks are not applied under the content security policy');
  assert.ok(!fs.existsSync(path.join(root, 'src/JET/JET/wwwroot/fixtures.json')));
});

test('long-input bootstrap presents only a draft and keeps the selected scene in the URL', async () => {
  const callbacks = {}, calls = [];
  const buttons = ['demo', 'worst', 'worst-input'].map(mode => ({
    getAttribute() { return mode; }, setAttribute(name, value) { this[name] = value; }
  }));
  const controls = Object.fromEntries(['preview-status', 'preview-scene', 'preview-reload',
    'preview-requests', 'preview-request-output'].map(id => [id, {}]));
  controls['preview-data'] = { querySelectorAll() { return buttons; } };
  const source = { loaded: {}, fixtures: [{ id: 'empty', scenario }] };
  const window = { JetPreviewData: { modeFrom, draftFor }, JetPreview: { ready: Promise.resolve(source), requests: [] },
    JetUi: { applyLoadedProject() {} }, JetStore: {
      setStepIndex() {}, setDataPreviewCollapsed() {}, setFilterDraft(draft) { calls.push(draft); },
      setFilterPreview() { throw Error('long input must not show prepared results'); }
    }, JetApi: { filterPreview() { throw Error('long input must not call a prepared query'); } } };
  const document = { addEventListener(name, callback) { callbacks[name] = callback; }, getElementById(id) { return controls[id]; } };
  const location = { search: '?scene=empty&data=worst-input' };
  vm.runInNewContext(fs.readFileSync(path.join(root, 'tools/harness/frontend-preview/bootstrap.js'), 'utf8'),
    { window, document, location, URLSearchParams, structuredClone });
  await callbacks.DOMContentLoaded();
  assert.equal(calls.length, 1);
  assert.equal(calls[0].groups[0].conditions.length, 2);
  assert.match(controls['preview-status'].textContent, /未執行查詢/);
  assert.equal(buttons[2]['aria-pressed'], 'true');
  buttons[1].onclick();
  assert.equal(location.search, '?scene=empty&data=worst');
  controls['preview-scene'].onchange({ target: { value: 'stale' } });
  assert.equal(location.search, '?scene=stale&data=worst');
});
test('stale preview mirrors a synthetic project-load state without claiming a fresh filter run', async () => {
  assert.match(previewHtml(), /<option value="stale">資料已變更（結果待更新）<\/option>/);
  const callbacks = {};
  const controls = Object.fromEntries(['preview-status', 'preview-scene', 'preview-reload',
    'preview-requests', 'preview-request-output'].map(id => [id, { value: '', textContent: '', hidden: false }]));
  const calls = [];
  const fixture = { id: 'matches', scenario: { name: 'Synthetic condition', groups: [] } };
  const loaded = { staleState: { validation: false, prescreen: false, filter: false },
    prescreenResult: { resultRef: { resultId: 'previous' } },
    reports: [{ kind: 'prescreenReport', stale: false }, { kind: 'validationReport', stale: false }] };
  const window = { JetPreview: { ready: Promise.resolve({ loaded, fixtures: [fixture] }), requests: [] },
    JetUi: { applyLoadedProject(data) { calls.push(['load', data]); } },
    JetStore: {
      setStepIndex(index) { calls.push(['step', index]); },
      setDataPreviewCollapsed(value) { calls.push(['collapsed', value]); },
      setFilterDraft(draft) { calls.push(['draft', draft]); },
      setFilterPreview() { throw Error('stale mode must not claim a fresh result'); }
    }, JetApi: { filterPreview() { throw Error('stale mode must not run a filter preview'); } } };
  const document = { addEventListener(name, callback) { callbacks[name] = callback; }, getElementById(id) { return controls[id]; } };
  vm.runInNewContext(fs.readFileSync(path.join(root, 'tools/harness/frontend-preview/bootstrap.js'), 'utf8'),
    { window, document, location: { search: '?scene=stale' }, URLSearchParams, structuredClone });
  await callbacks.DOMContentLoaded();
  assert.deepEqual(calls.map(([name]) => name), ['load', 'step', 'collapsed', 'draft']);
  assert.deepEqual(JSON.parse(JSON.stringify(calls[0][1].staleState)),
    { validation: false, prescreen: true, filter: true });
  assert.deepEqual(loaded.staleState, { validation: false, prescreen: false, filter: false },
    'the prepared source is not modified');
  assert.equal(calls[0][1].prescreenResult, null, 'do not display old result counts as current');
  assert.equal(loaded.prescreenResult.resultRef.resultId, 'previous');
  assert.equal(calls[0][1].reports[0].stale, true);
  assert.equal(calls[0][1].reports[1].stale, false);
  assert.equal(controls['preview-scene'].value, 'stale');
  assert.equal(controls['preview-status'].textContent, '合成資料預覽（僅供畫面調整）');
});
test('server exposes only preview resources, never repository or write endpoints', async () => {
  const server = createServer();
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  const port = server.address().port;
  const request = (route, method = 'GET', host = '127.0.0.1:' + port) => new Promise((resolve, reject) => {
    const req = http.request({ host: '127.0.0.1', port, path: route, method, headers: { host } }, res => { res.resume(); res.on('end', () => resolve(res.statusCode)); });
    req.on('error', reject); req.end();
  });
  try {
    assert.equal(await request('/runtime/css/app.css'), 200);
    assert.equal(await request('/preview/replay.js'), 200);
    assert.equal(await request('/preview/worst-case.js'), 200);
    assert.equal(await request('/preview/preview.css'), 200);
    assert.equal(await request('/.git/config'), 404);
    assert.equal(await request('/runtime/%2e%2e/%2e%2e/AGENTS.md'), 409);
    assert.equal(await request('/runtime/css/app.css', 'POST'), 405);
    assert.equal(await request('/runtime/css/app.css', 'GET', 'example.com'), 403);
  } finally { await new Promise(resolve => server.close(resolve)); }
});
