'use strict';
// 資料表欄寬的情境測試。
// 使用者想直接看到很長的摘要，所以拖曳表頭右緣的把手把那一欄加寬。也可以聚焦把手後用左右鍵調整，按兩下把手回到原本的寬度。
// 調整過的欄寬在翻頁、換資料表再回來與切換步驟後都還在，而且只是畫面上的寬度，不會送往後端。
// 關掉 JET 再開回到預設寬度：寬度只放在前端的記憶體，這裡核對兩件事：拖曳時不送後端，也不寫進 localStorage 與 sessionStorage。
// 欄名被拉窄截斷時，滑鼠移到表頭看得到完整欄名。用鍵盤聚焦把手時，把手報出目前的寬度。
//
// 欄被拉窄後內容會以省略號收尾。使用者點一下被截斷的那一格，就在原地換行看到全文，再點一次收回一行。
// 翻頁、重新排序或按兩下把手恢復寬度之後，點開的格子都回到一行。拖曳選字或點在放得下的格子上不會點開。
//
// 涵蓋右側資料預覽、第四步的分頁明細表、第五步的傳票表，以及第五步高風險條件彙總的「傳票符合的條件」。
// 夾具都在 support/frontend-fixtures.cjs：資料預覽用 dataPreviewFixture，第四步用 usageJourneyFixture('validate')，
// 第五步的傳票表用 remapFilterPreviewFixture，高風險條件彙總用 usageJourneyFixture('filter')。
// 假 DOM 沒有版面配置，所以拖曳前把那一欄表頭量到的寬度固定成 120px，拖曳的距離與預期寬度都寫字面值。
// 格子有沒有被截斷，也由測試把內容寬度與看得到的寬度填成字面值。
// 全部用合成資料。測試程序的記憶體與時間上限見 support/resource-guard.cjs。
require('./support/resource-guard.cjs');
const { test } = require('node:test');
const assert = require('node:assert/strict');
const F = require('./support/frontend-fixtures.cjs');

const { settle, plain } = F;

const LONG_DESCRIPTION = '合成摘要：這是一段很長的摘要文字，用來確認把欄位加寬之後可以直接看到完整內容，而不必把滑鼠移上去';

// 找出表頭文字是 label 的那一格，以及它右緣的拖曳把手。
function headerOf(table, label) {
  const th = table.querySelectorAll('thead th').find(cell => cell.textContent === label);
  assert.ok(th, label + ' header rendered');
  return th;
}
function handleOf(table, label) {
  const handle = headerOf(table, label).querySelector('[data-column-resize]');
  assert.ok(handle, label + ' header has a resize handle');
  return handle;
}
// 照瀏覽器的順序送出按下、移動與放開。from 與 to 是滑鼠的水平座標。
function drag(table, label, from, to) {
  const th = headerOf(table, label), handle = handleOf(table, label);
  th.getBoundingClientRect = () => ({ top: 0, left: 0, right: 120, bottom: 30, width: 120, height: 30 });
  handle.fire('pointerdown', { clientX: from, pointerId: 7, button: 0 });
  handle.fire('pointermove', { clientX: (from + to) / 2, pointerId: 7 });
  handle.fire('pointermove', { clientX: to, pointerId: 7 });
  handle.fire('pointerup', { clientX: to, pointerId: 7 });
}
const widthOf = (table, label) => headerOf(table, label).style.width || '';
// 同一欄的資料格，依表頭的位置取，跨欄的分頁列與讀取列不算。
function columnCells(table, label) {
  const heads = table.querySelectorAll('thead th'), index = heads.indexOf(headerOf(table, label));
  return table.querySelectorAll('tbody tr').filter(row => row.children.length === heads.length).map(row => row.children[index]);
}

const EXPANDED = 'is-cell-expanded';
// 假 DOM 沒有版面，內容寬度與看得到的寬度由測試填入。內容比看得到的寬，就是被截斷了。
function sizeCell(node, contentWidth, visibleWidth) { node.scrollWidth = contentWidth; node.clientWidth = visibleWidth; return node; }
// 照瀏覽器的順序送出一次點擊，detail 是連點的第幾下。
function clickCell(node, detail = 1) { node.dispatch('click', { detail }); }
const expandedCells = table => table.querySelectorAll('td.' + EXPANDED);

// ---------------------------------------------------------------------------
// 右側資料預覽
// ---------------------------------------------------------------------------

const GL_DETAILS = [
  { key: 'voucherNumber', label: '傳票號碼_JE', valueType: 'text' },
  { key: 'description', label: '傳票摘要_JE', valueType: 'text' },
  { key: 'amount', label: '傳票金額_JE', valueType: 'amount' }
];
function glPage(rows, totalCount) {
  return { dataset: 'gl', columns: GL_DETAILS.map(column => column.key), columnDetails: GL_DETAILS, rows, totalCount };
}
async function glPreview(options) {
  const f = F.dataPreviewFixture(options);
  f.enterWorkflow(); await settle();
  const requests = () => f.requests.filter(request => request.action === 'queryDataPreview');
  requests()[0].resolve({ columns: ['voucherNumber'], rows: [['FIRST']], totalCount: 1 }); await settle();
  f.aside().querySelector('[data-ds="gl"]').fire('click');
  requests().at(-1).resolve(glPage([['JV-1', LONG_DESCRIPTION, '10'], ['JV-2', '短摘要', '20']], 201)); await settle();
  return { ...f, requests, table: () => f.body().querySelector('table') };
}

test('table outlines stay inside the native scroll area, including the first pixel', () => {
  const css = F.readWwwroot('css/app.css');
  for (const selector of ['.preview-table__wrap', '.map-grid-wrap', '.account-editor__table', '.dev-panel__grid']) {
    const rule = css.split(selector + ' {')[1].split('}')[0];
    assert.doesNotMatch(rule, /border:\s*1px/, selector);
  }
});

test('the left edge is part of the native table scroller and only a primary drag there resizes the preview', async () => {
  const f = await glPreview();
  const edge = f.aside().querySelector('.data-preview__resize');
  const css = F.readWwwroot('css/app.css');
  const rule = selector => css.split(selector + ' {')[1]?.split('}')[0] || '';
  assert.match(rule('.data-preview__body'), /padding-inline-start:\s*var\(--preview-grip\)/);
  assert.doesNotMatch(rule('.data-preview__body'), /(?:border|margin)-inline-start/);
  assert.match(rule('.data-preview__resize'), /pointer-events:\s*none/);
  assert.match(rule('.data-preview__gutter'), /position:\s*sticky/);
  assert.equal(f.body().querySelector('.data-preview__gutter')?.getAttribute('aria-hidden'), 'true');
  f.aside().getBoundingClientRect = () => ({ width: 436 });
  edge.getBoundingClientRect = () => ({ left: 844, right: 851 });
  for (const [x, button] of [[844, 1], [850, 1], [844, 2], [851, 0], [950, 0]]) {
    const event = f.body().dispatch('pointerdown', { button, pointerId: 4, clientX: x });
    assert.equal(event.defaultPrevented, false);
    assert.ok(!f.dom.document.body.classList.contains('is-resizing-preview'));
  }
  f.aside().querySelector('[data-ds="pbcGl"]').fire('click');
  f.requests().at(-1).resolve({ columns: ['Doc'], rows: [['V1']], totalCount: 1 });
  await settle();
  assert.equal(f.aside().querySelector('.data-preview__resize'), edge);
  assert.ok(f.table().parentElement === f.body());
  const gutter = f.body().querySelector('.data-preview__gutter');
  assert.ok(gutter);
  for (const x of [844, 850]) {
    const event = gutter.dispatch('pointerdown', { button: 0, pointerId: 4, clientX: x });
    assert.equal(event.defaultPrevented, true);
    assert.ok(f.dom.document.body.classList.contains('is-resizing-preview'));
    gutter.dispatch('pointerup', { pointerId: 4 });
  }
});

test('middle, secondary and non-primary presses leave preview and column handles idle', async () => {
  const f = await glPreview();
  const panel = f.body();
  f.aside().querySelector('.data-preview__resize').getBoundingClientRect = () => ({ left: 700, right: 707 });
  f.aside().getBoundingClientRect = () => ({ width: 436 });
  for (const handle of [panel, handleOf(f.table(), '傳票摘要_JE')]) {
    for (const input of [{ button: 1 }, { button: 2 }, { button: 0, isPrimary: false }]) {
      const event = handle.dispatch('pointerdown', { ...input, pointerId: 8, clientX: 700 });
      assert.equal(event.defaultPrevented, false);
      assert.equal(event.propagationStopped, false);
      assert.ok(!f.dom.document.body.classList.contains('is-resizing-preview'));
      assert.ok(!f.dom.document.body.classList.contains('is-resizing-column'));
    }
  }
});

test('middle scrolling stays with the table where the gesture began, even across the splitter', async () => {
  const f = await glPreview(), preview = f.body();
  const center = f.dom.content.appendChild(f.dom.element('div', { class: 'map-grid-wrap' }));
  const frames = new Map();
  let seq = 0;
  f.window.requestAnimationFrame = cb => { frames.set(++seq, cb); return seq; };
  f.window.cancelAnimationFrame = id => frames.delete(id);
  function step(time) {
    const batch = [...frames.values()]; frames.clear();
    batch.forEach(cb => cb(time));
  }
  for (const wrap of [preview, center]) {
    sizeCell(wrap, 1500, 400);
    wrap.scrollLeft = wrap.scrollTop = 0;
  }
  const edge = preview.querySelector('.data-preview__gutter');
  const start = { button: 1, clientX: 1060, clientY: 280 };
  assert.equal(edge.dispatch('mousedown', start).defaultPrevented, true);
  edge.dispatch('mouseup', start);
  edge.dispatch('mousemove', { clientX: 1180, clientY: 280 });
  step(16); step(32);
  assert.ok(preview.scrollLeft > 0);
  assert.equal(center.scrollLeft, 0);
  const right = preview.scrollLeft;
  center.dispatch('mousemove', { clientX: 904, clientY: 280 });
  step(48);
  assert.ok(preview.scrollLeft < right);
  assert.equal(center.scrollLeft, 0);
  preview.dispatch('keydown', { key: 'Escape' });
  assert.equal(frames.size, 0);
  const left = preview.scrollLeft;
  center.dispatch('mousedown', { ...start, clientX: 800 });
  edge.dispatch('mousemove', { ...start, buttons: 4 });
  step(64); step(80);
  assert.ok(center.scrollLeft > 0);
  assert.equal(preview.scrollLeft, left);
  edge.dispatch('mouseup', start);
  assert.equal(frames.size, 0);
  sizeCell(center, 400, 400);
  assert.equal(center.dispatch('mousedown', start).defaultPrevented, false);
  assert.equal(edge.dispatch('mousedown', { ...start, button: 0 }).defaultPrevented, false);
});

test('middle scrolling leaves the start point invisible and uses a system cursor', () => {
  const css = require('node:fs').readFileSync(require('node:path').join(__dirname, '../../JET/wwwroot/css/app.css'), 'utf8');
  const rules = css.match(/\.table-scroll-anchor[^{]*\{[^}]*\}/g).join(' ');
  assert.doesNotMatch(rules, /\b(?:background|border|box-shadow|outline|url)\b/);
  assert.match(rules, /cursor:\s*all-scroll/);
});

test('clicking again, replacing a table or leaving the page ends middle scrolling', async () => {
  const f = await glPreview(), wrap = sizeCell(f.body(), 700, 400);
  const start = { button: 1, clientX: 700, clientY: 110 };
  let frame = null;
  f.window.requestAnimationFrame = cb => { frame = cb; return 1; };
  f.window.cancelAnimationFrame = () => { frame = null; };
  for (const target of ['input', 'select', 'textarea']) {
    const control = wrap.appendChild(f.dom.element(target));
    assert.equal(control.dispatch('mousedown', start).defaultPrevented, false);
  }
  for (const end of ['mousedown', 'visibilitychange', 'detach']) {
    wrap.dispatch('mousedown', start);
    wrap.dispatch('mouseup', start);
    assert.ok(frame);
    if (end === 'detach') { wrap.remove(); frame(40); }
    else wrap.dispatch(end, start);
    assert.equal(frame, null);
    assert.equal(f.dom.document.body.querySelector('.table-scroll-anchor'), null);
  }
});

test('a resize follows only its initiating pointer and stops on lost capture', async () => {
  const f = await glPreview();
  const aside = f.aside(), panel = f.body();
  aside.querySelector('.data-preview__resize').getBoundingClientRect = () => ({ left: 500, right: 507 });
  aside.getBoundingClientRect = () => ({ width: 436 });
  aside.style.setProperty = function (key, value) { this[key] = value; };
  const table = f.table(), col = handleOf(table, '傳票摘要_JE');
  headerOf(table, '傳票摘要_JE').getBoundingClientRect = () => ({ width: 120 });
  for (const [handle, read, expected] of [
    [panel, () => aside.style['--data-preview-width'], '396px'],
    [col, () => widthOf(table, '傳票摘要_JE'), '160px']
  ]) {
    handle.dispatch('pointerdown', { button: 0, clientX: 500, pointerId: 7 });
    handle.dispatch('pointermove', { clientX: 440, pointerId: 8 });
    assert.ok(!read());
    handle.dispatch('pointerup', { pointerId: 8 });
    handle.dispatch('pointermove', { clientX: 540, pointerId: 7 });
    assert.equal(read(), expected);
    handle.dispatch('lostpointercapture', { pointerId: 7 });
    handle.dispatch('pointermove', { clientX: 420, pointerId: 7 });
    assert.equal(read(), expected);
    assert.ok(!f.dom.document.body.classList.contains('is-resizing-preview'));
    assert.ok(!f.dom.document.body.classList.contains('is-resizing-column'));
  }
});

test('column widths distinguish literal separators and built-in property names in source headers', () => {
  const f = F.usageJourneyFixture();
  function table(labels) {
    f.dom.content.innerHTML = '<table><thead><tr>' + labels.map(x => '<th>' + x + '</th>').join('') + '</tr></thead><tbody></tbody></table>';
    const node = f.$('table');
    f.window.JetUi.bindColumnResize(node);
    return node;
  }
  drag(table(['X', 'A|B', 'C']), 'X', 100, 260);
  assert.equal(widthOf(table(['X', 'A', 'B|C']), 'X'), '');
  assert.equal(widthOf(table(['X', 'A|B', 'C']), 'X'), '280px');
  assert.ok(Number.isFinite(Number(handleOf(table(['constructor', 'X']), 'constructor').getAttribute('aria-valuenow'))));
});

test('dragging a preview column edge widens that column and shows the full text on hover without asking the backend', async () => {
  const f = await glPreview();
  const table = f.table(), sent = f.requests().length;
  // 每個有名稱的表頭都有把手，把手是可以用 Tab 聚焦的分隔線，名稱寫出是哪一欄（只比對意思）。
  for (const detail of GL_DETAILS) {
    const handle = handleOf(table, detail.label);
    assert.equal(handle.getAttribute('role'), 'separator');
    assert.equal(handle.getAttribute('aria-orientation'), 'vertical');
    assert.equal(handle.getAttribute('tabindex'), '0');
    assert.match(handle.getAttribute('aria-label'), new RegExp(detail.label));
    assert.match(handle.getAttribute('aria-label'), /欄寬/);
  }
  assert.equal(widthOf(table, '傳票摘要_JE'), '', 'columns keep the browser width until the auditor drags one');

  drag(table, '傳票摘要_JE', 100, 260);
  assert.equal(widthOf(table, '傳票摘要_JE'), '280px');
  assert.deepEqual(columnCells(table, '傳票摘要_JE').map(cell => cell.style.width), ['280px', '280px']);
  assert.deepEqual(columnCells(table, '傳票摘要_JE').map(cell => cell.style.maxWidth), ['280px', '280px'],
    'the column does not grow past the dragged width, long text ends with an ellipsis');
  assert.equal(columnCells(table, '傳票摘要_JE')[0].getAttribute('title'), LONG_DESCRIPTION, 'the full text stays readable on hover');
  assert.equal(widthOf(table, '傳票號碼_JE'), '', 'other columns are untouched');
  assert.equal(handleOf(table, '傳票摘要_JE').getAttribute('aria-valuenow'), '280');
  assert.equal(f.requests().length, sent, 'resizing a column never asks the backend');
  assert.doesNotMatch(JSON.stringify(plain(f.store.getState())), /280/, 'the width is not written into the case state');
});

test('dragging the second edge follows the pointer without reallocating the first or later columns', async () => {
  const f = await glPreview();
  const table = f.table(), heads = table.querySelectorAll('thead th');
  const original = [160.75, 323.5, 123.75];
  heads.forEach((th, i) => { th.getBoundingClientRect = () => ({ width: original[i] }); });
  const handle = handleOf(table, '傳票摘要_JE');
  const layout = () => [table.style.width, ...heads.map(th => th.style.width)];
  handle.fire('pointerdown', { clientX: 810, pointerId: 7, button: 0 });
  handle.fire('pointermove', { clientX: 785, pointerId: 7 });
  assert.deepEqual(layout(), ['583.5px', '160.75px', '299px', '123.75px']);
  assert.equal(table.style.tableLayout, 'fixed');
  assert.equal(parseFloat(table.style.minWidth), 0, 'the browser must not redistribute the spare width');
  handle.fire('pointermove', { clientX: 824, pointerId: 7 });
  assert.deepEqual(layout(), ['622.5px', '160.75px', '338px', '123.75px']);
  handle.fire('pointerup', { clientX: 824, pointerId: 7 });
  assert.deepEqual(layout(), ['622.5px', '160.75px', '338px', '123.75px']);
  handleOf(table, '傳票號碼_JE').fire('keydown', { key: 'ArrowRight' });
  assert.deepEqual(layout(), ['638.75px', '177px', '338px', '123.75px']);
  handle.fire('dblclick');
  assert.deepEqual(layout(), ['624.25px', '177px', '323.5px', '123.75px']);
  handleOf(table, '傳票號碼_JE').fire('dblclick');
  assert.deepEqual(layout(), ['', '', '', '']);
  assert.equal(table.style.tableLayout, '');
  assert.equal(table.style.minWidth, '');
});

test('the last column fills the viewport without changing the dragged edge or saving the spare width', async () => {
  const resize = F.fakeCharts();
  const f = await glPreview({ ResizeObserver: resize.ResizeObserver });
  const table = f.table(), wrap = table.parentElement, heads = table.querySelectorAll('thead th');
  wrap.clientWidth = 800;
  heads.forEach((th, i) => { th.getBoundingClientRect = () => ({ width: [200, 400, 200][i] }); });
  const handle = handleOf(table, '傳票摘要_JE');
  const last = handleOf(table, '傳票金額_JE');
  const layout = () => [table.style.width, ...heads.map(th => th.style.width)];
  handle.fire('pointerdown', { clientX: 600, pointerId: 7, button: 0 });
  handle.fire('pointermove', { clientX: 450, pointerId: 7 });
  assert.deepEqual(layout(), ['800px', '200px', '250px', '350px']);
  handle.fire('pointerup', { clientX: 450, pointerId: 7 });
  assert.deepEqual(layout(), ['800px', '200px', '250px', '350px']);
  assert.equal(last.getAttribute('aria-valuenow'), '350');
  last.fire('keydown', { key: 'ArrowLeft' });
  assert.deepEqual(layout(), ['800px', '200px', '250px', '350px']);
  wrap.clientWidth = 540;
  resize.observers[0].trigger();
  assert.deepEqual(layout(), ['650px', '200px', '250px', '200px']);
  wrap.clientWidth = 850;
  resize.observers[0].trigger();
  assert.deepEqual(layout(), ['850px', '200px', '250px', '400px']);
  last.fire('keydown', { key: 'ArrowRight' });
  assert.deepEqual(layout(), ['866px', '200px', '250px', '416px']);
  last.fire('dblclick');
  assert.deepEqual(layout(), ['850px', '200px', '250px', '400px']);
  handle.fire('dblclick');
  assert.deepEqual(layout(), ['', '', '', '']);
  assert.equal(resize.observers[0].observed.length, 0);
});

test('the preview divider does not add horizontal overflow when a column is narrowed', async () => {
  const f = await glPreview();
  const table = f.table();
  f.body().clientWidth = 367;
  f.window.getComputedStyle = element => element === f.body() ? { paddingLeft: '7px', paddingRight: '0px' } : {};
  table.querySelectorAll('thead th').forEach(th => { th.getBoundingClientRect = () => ({ width: 120 }); });
  drag(table, '傳票摘要_JE', 120, 90);
  assert.equal(table.style.width, '360px');
  assert.equal(widthOf(table, '傳票金額_JE'), '150px');
});

test('a blocked first drag at the last edge does not fix the widths of future pages', async () => {
  const f = await glPreview();
  const table = f.table();
  table.parentElement.clientWidth = 360;
  table.querySelectorAll('thead th').forEach(th => { th.getBoundingClientRect = () => ({ width: 120 }); });
  drag(table, '傳票金額_JE', 360, 266);
  assert.equal(table.style.tableLayout || '', '');
  assert.equal(table.classList.contains('has-column-widths'), false);
  assert.equal(widthOf(table, '傳票金額_JE'), '');
});

test('shrinking a scrolled table keeps the visible left edge and fills through the right edge', async () => {
  const f = await glPreview();
  const table = f.table(), wrap = table.parentElement;
  wrap.clientWidth = 400;
  wrap.scrollLeft = 200;
  table.querySelectorAll('thead th').forEach(th => { th.getBoundingClientRect = () => ({ width: 200 }); });
  const handle = handleOf(table, '傳票摘要_JE');
  handle.fire('pointerdown', { clientX: 400, pointerId: 7, button: 0 });
  handle.fire('pointermove', { clientX: 340, pointerId: 7 });
  assert.equal(table.style.width, '600px');
  assert.equal(widthOf(table, '傳票摘要_JE'), '140px');
  assert.equal(widthOf(table, '傳票金額_JE'), '260px');
  handle.fire('pointerup', { clientX: 340, pointerId: 7 });
  assert.equal(table.style.width, '600px');
  assert.equal(wrap.scrollLeft, 200);
  assert.equal(widthOf(table, '傳票金額_JE'), '260px');
  handle.fire('keydown', { key: 'ArrowRight' });
  assert.equal(widthOf(table, '傳票金額_JE'), '244px');
  assert.equal(table.style.width, '600px');
  wrap.scrollLeft = 50;
  handle.fire('keydown', { key: 'ArrowLeft' });
  assert.equal(table.style.width, '540px');
  assert.equal(widthOf(table, '傳票金額_JE'), '200px');
  handle.fire('dblclick');
  assert.equal(table.style.width, '');
  assert.equal(table.style.marginRight || '', '');
});

test('a naturally very wide or narrow column never jumps in the opposite direction at the size limits', async () => {
  const f = await glPreview();
  const table = f.table();
  table.querySelectorAll('thead th').forEach((th, i) => { th.getBoundingClientRect = () => ({ width: [44, 1800, 120][i] }); });
  const long = handleOf(table, '傳票摘要_JE');
  const short = handleOf(table, '傳票號碼_JE');
  long.fire('keydown', { key: 'ArrowRight' });
  assert.equal(widthOf(table, '傳票摘要_JE'), '1800px');
  long.fire('keydown', { key: 'ArrowLeft' });
  assert.equal(widthOf(table, '傳票摘要_JE'), '1784px');
  short.fire('keydown', { key: 'ArrowLeft' });
  assert.equal(widthOf(table, '傳票號碼_JE'), '44px');
  short.fire('keydown', { key: 'ArrowRight' });
  assert.equal(widthOf(table, '傳票號碼_JE'), '60px');
});

test('a fixed preview keeps long amounts readable after paging even when only the description was resized', async () => {
  const f = await glPreview();
  drag(f.table(), '傳票摘要_JE', 100, 260);
  f.aside().querySelector('[data-page-next]').fire('click');
  f.requests().at(-1).resolve(glPage([['JV-201', '摘要', '123456789012.3456']], null));
  await settle();
  const [amount] = columnCells(f.table(), '傳票金額_JE');
  assert.equal(amount.textContent, '123,456,789,012.3456');
  assert.equal(amount.getAttribute('title'), '123,456,789,012.3456');
  assert.ok(!amount.classList.contains('is-column-sized'));
  handleOf(f.table(), '傳票摘要_JE').fire('dblclick');
  assert.equal(amount.getAttribute('title'), null);
});

test('a dragged preview width survives the next page and a trip to another dataset', async () => {
  const f = await glPreview();
  drag(f.table(), '傳票摘要_JE', 100, 260);

  f.aside().querySelector('[data-page-next]').fire('click');
  assert.deepEqual(plain(f.requests().at(-1).payload), { dataset: 'gl', offset: 200, limit: 200 });
  f.requests().at(-1).resolve(glPage([['JV-201', LONG_DESCRIPTION + '（第二頁）', '30']], null)); await settle();
  assert.equal(widthOf(f.table(), '傳票摘要_JE'), '280px', 'the next page keeps the width');
  assert.equal(columnCells(f.table(), '傳票摘要_JE')[0].getAttribute('title'), LONG_DESCRIPTION + '（第二頁）');

  f.aside().querySelector('[data-ds="tb"]').fire('click');
  f.requests().at(-1).resolve({ dataset: 'tb', columns: ['accountNumber'], columnDetails: [{ key: 'accountNumber', label: '會計科目編號_TB', valueType: 'text' }],
    rows: [['1101']], totalCount: 1 }); await settle();
  assert.equal(widthOf(f.table(), '會計科目編號_TB'), '', 'another table keeps its own widths');
  f.aside().querySelector('[data-ds="gl"]').fire('click');
  f.requests().at(-1).resolve(glPage([['JV-1', LONG_DESCRIPTION, '10']], 1)); await settle();
  assert.equal(widthOf(f.table(), '傳票摘要_JE'), '280px', 'coming back to GL keeps the width');
});

test('the arrow keys adjust a focused handle and a double click returns the column to its own width', async () => {
  const f = await glPreview();
  const table = f.table(), th = headerOf(table, '傳票摘要_JE'), handle = handleOf(table, '傳票摘要_JE');
  th.getBoundingClientRect = () => ({ top: 0, left: 0, right: 120, bottom: 30, width: 120, height: 30 });
  let prevented = false;
  handle.fire('keydown', { key: 'ArrowRight', preventDefault() { prevented = true; } });
  assert.equal(prevented, true, 'the arrow key does not also scroll the table');
  assert.equal(widthOf(table, '傳票摘要_JE'), '136px');
  handle.fire('keydown', { key: 'ArrowLeft' }); handle.fire('keydown', { key: 'ArrowLeft' });
  assert.equal(widthOf(table, '傳票摘要_JE'), '104px');
  // 很窄也留得下省略號，不會縮成看不見。
  for (let i = 0; i < 20; i++) handle.fire('keydown', { key: 'ArrowLeft' });
  assert.equal(widthOf(table, '傳票摘要_JE'), '48px');
  handle.fire('keydown', { key: 'Enter' });
  assert.equal(widthOf(table, '傳票摘要_JE'), '48px', 'other keys leave the width alone');

  handle.fire('dblclick');
  assert.equal(widthOf(table, '傳票摘要_JE'), '');
  assert.deepEqual(columnCells(table, '傳票摘要_JE').map(cell => cell.style.width || ''), ['', '']);
  assert.deepEqual(columnCells(table, '傳票摘要_JE').map(cell => cell.getAttribute('title')), [null, null],
    'the hover text added for the narrow column goes away with it');

  // 回到原本寬度之後，下一頁也不再帶這個寬度。
  f.aside().querySelector('[data-page-next]').fire('click');
  f.requests().at(-1).resolve(glPage([['JV-201', LONG_DESCRIPTION, '30']], null)); await settle();
  assert.equal(widthOf(f.table(), '傳票摘要_JE'), '');
});

// 欄被拉窄後，表頭的欄名也可能以省略號收尾，所以滑鼠移到表頭時要看得到完整欄名。恢復原本寬度後拿掉這個提示。
test('a narrowed preview header shows its full name on hover until the width is reset', async () => {
  const f = await glPreview();
  assert.equal(headerOf(f.table(), '傳票摘要_JE').getAttribute('title'), null, 'no hover text before the column is resized');
  drag(f.table(), '傳票摘要_JE', 100, 60);
  assert.equal(widthOf(f.table(), '傳票摘要_JE'), '80px');
  assert.equal(headerOf(f.table(), '傳票摘要_JE').getAttribute('title'), '傳票摘要_JE');
  assert.equal(headerOf(f.table(), '傳票號碼_JE').getAttribute('title'), null, 'other headers are untouched');
  handleOf(f.table(), '傳票摘要_JE').fire('dblclick');
  assert.equal(headerOf(f.table(), '傳票摘要_JE').getAttribute('title'), null, 'the hover text goes away with the width');
});

// 用鍵盤聚焦把手時，報讀軟體要讀得到這一欄現在多寬。還沒調整過或剛恢復原本寬度的欄沒有記下寬度，聚焦時才量表頭。
test('focusing a handle reports the current header width even before any resizing and after a reset', async () => {
  const f = await glPreview();
  const th = headerOf(f.table(), '傳票摘要_JE'), handle = handleOf(f.table(), '傳票摘要_JE');
  th.getBoundingClientRect = () => ({ top: 0, left: 0, right: 120, bottom: 30, width: 120, height: 30 });
  handle.fire('focus');
  assert.equal(handle.getAttribute('aria-valuenow'), '120');
  handle.fire('keydown', { key: 'ArrowRight' });
  assert.equal(handle.getAttribute('aria-valuenow'), '136');
  handle.fire('dblclick');
  handle.fire('focus');
  assert.equal(handle.getAttribute('aria-valuenow'), '120', 'after the reset the handle measures the header again');
});

// 拖曳到一半時下一頁剛好讀回來，整張表重畫，原本按住的把手不在畫面上了。瀏覽器這時把放開滑鼠送到游標底下的元素，
// 再往上傳到 document，舊把手收不到。畫面不能因此一直停在拖曳中，否則整頁不能選字，游標也一直是調整欄寬的樣子。
test('releasing the mouse after the table was redrawn mid-drag still ends the drag', async () => {
  const f = await glPreview();
  const body = f.dom.document.body;
  const table = f.table(), th = headerOf(table, '傳票摘要_JE'), handle = handleOf(table, '傳票摘要_JE');
  th.getBoundingClientRect = () => ({ top: 0, left: 0, right: 120, bottom: 30, width: 120, height: 30 });
  handle.fire('pointerdown', { clientX: 100, pointerId: 7, button: 0 });
  handle.fire('pointermove', { clientX: 180, pointerId: 7 });
  assert.ok(body.classList.contains('is-resizing-column'), 'dragging marks the page');

  f.aside().querySelector('[data-page-next]').fire('click');
  f.requests().at(-1).resolve(glPage([['JV-201', LONG_DESCRIPTION, '30']], null)); await settle();
  assert.ok(f.table() !== table, 'the next page draws a new table');

  f.dom.document.dispatch('pointerup', { target: headerOf(f.table(), '傳票摘要_JE'), clientX: 180, pointerId: 7 });
  assert.equal(body.classList.contains('is-resizing-column'), false, 'the page leaves the dragging state');
  assert.equal(widthOf(f.table(), '傳票摘要_JE'), '200px', 'the new table keeps the width reached before the redraw');
});

// 欄寬只記在這次開著 JET 的期間。這裡給頁面兩個會記下每次寫入的儲存空間，拖曳之後不能有任何寫入，
// 所以關掉再開沒有地方可以把寬度讀回來。
test('a dragged width is kept in memory only and is never written to browser storage', async () => {
  const writes = [];
  const recording = name => ({ getItem: () => null, removeItem() {}, clear() {}, key: () => null, length: 0,
    setItem(key, value) { writes.push([name, key, value]); } });
  const f = await glPreview();
  for (const scope of [f.window, f.context]) {
    scope.localStorage = recording('localStorage'); scope.sessionStorage = recording('sessionStorage');
  }
  const sent = f.requests().length;
  drag(f.table(), '傳票摘要_JE', 100, 260);
  assert.equal(widthOf(f.table(), '傳票摘要_JE'), '280px');
  assert.deepEqual(writes, [], 'nothing is persisted');
  assert.equal(f.requests().length, sent, 'the width is not sent to the backend');
});

test('clicking a preview cell cut off by a narrowed column shows its full text in place and a second click folds it back, a fitting cell or a text selection leaves it alone, and the second click of a double click does not fold it back', async () => {
  const f = await glPreview();
  drag(f.table(), '傳票摘要_JE', 100, 84);
  const table = f.table(), sent = f.requests().length;
  const [long, short] = columnCells(table, '傳票摘要_JE');
  assert.equal(long.style.width, '104px');
  sizeCell(long, 600, 104); sizeCell(short, 104, 104);

  clickCell(long);
  assert.ok(long.classList.contains(EXPANDED), 'the cut-off cell opens in place');
  assert.equal(expandedCells(table).length, 1, 'only that cell opens, not the rest of the row or other rows');
  assert.equal(long.style.width, '104px', 'the column keeps its width, the text wraps inside it');
  assert.equal(f.requests().length, sent, 'opening a cell never asks the backend');
  assert.doesNotMatch(JSON.stringify(plain(f.store.getState())), new RegExp(EXPANDED), 'the open cell is not written into the case state');
  clickCell(long);
  assert.equal(long.classList.contains(EXPANDED), false, 'a second click folds it back to one line');

  clickCell(short);
  assert.equal(short.classList.contains(EXPANDED), false, 'a cell that already fits does not open');

  f.window.getSelection = () => ({ isCollapsed: false, toString: () => '合成摘要' });
  try {
    clickCell(long);
    assert.equal(long.classList.contains(EXPANDED), false, 'finishing a text selection does not open the cell');
  } finally { delete f.window.getSelection; }

  clickCell(long, 1); clickCell(long, 2);
  assert.ok(long.classList.contains(EXPANDED), 'the second click of a double click does not fold the cell back');
});

test('an opened preview cell returns to one line on the next page and when the column width is reset', async () => {
  const f = await glPreview();
  drag(f.table(), '傳票摘要_JE', 100, 84);
  const [long] = columnCells(f.table(), '傳票摘要_JE');
  clickCell(sizeCell(long, 600, 104));
  assert.ok(long.classList.contains(EXPANDED));

  f.aside().querySelector('[data-page-next]').fire('click');
  f.requests().at(-1).resolve(glPage([['JV-201', LONG_DESCRIPTION, '30'], ['JV-202', '短摘要', '40']], null)); await settle();
  assert.equal(expandedCells(f.table()).length, 0, 'the next page shows every row on one line');
  assert.equal(widthOf(f.table(), '傳票摘要_JE'), '104px', 'the width stays');

  const [next] = columnCells(f.table(), '傳票摘要_JE');
  clickCell(sizeCell(next, 600, 104));
  assert.ok(next.classList.contains(EXPANDED));
  handleOf(f.table(), '傳票摘要_JE').fire('dblclick');
  assert.equal(expandedCells(f.table()).length, 0, 'resetting the width folds the open cell back');
  assert.deepEqual(columnCells(f.table(), '傳票摘要_JE').map(cell => cell.style.width || ''), ['', '']);
  assert.deepEqual(columnCells(f.table(), '傳票摘要_JE').map(cell => cell.getAttribute('title')), [null, null]);
});

// ---------------------------------------------------------------------------
// 第四步的分頁明細表
// ---------------------------------------------------------------------------

// 來源欄 A 的顯示名稱「傳票金額」和標準欄同名，報告欄名會補上「（A）」。
// 另一欄直接命名為「傳票金額（A）」時，兩欄的報告欄名相同，欄位識別碼仍不同。
const SAME_LABEL_COLUMNS = [
  { key: 'rde.11111111111111111111111111111111', label: '傳票金額（A）_JE', valueType: 'amount', isCustom: true },
  { key: 'rde.22222222222222222222222222222222', label: '傳票金額（A）_JE', valueType: 'amount', isCustom: true }
];
const SAME_LABEL_VALUES = { 'rde.11111111111111111111111111111111': 12, 'rde.22222222222222222222222222222222': 34 };

function checkIndependentWidths(table, row) {
  const headers = table.querySelectorAll('thead th').slice(-2);
  const cells = row.querySelectorAll('td').slice(-2);
  assert.deepEqual(headers.map(th => th.textContent), ['傳票金額（A）_JE', '傳票金額（A）_JE']);
  assert.ok(headers.every(th => !th.querySelector('.th-sort')), 'custom fields cannot be sorted');
  assert.deepEqual(cells.map(td => td.textContent), ['12.00', '34.00']);
  drag(table, '傳票金額（A）_JE', 100, 260);
  assert.deepEqual(headers.map(th => th.style.width || ''), ['280px', '']);
  assert.deepEqual(cells.map(td => td.style.width || ''), ['280px', '']);
  headers[1].querySelector('[data-column-resize]').fire('dblclick');
  assert.equal(cells[0].style.width, '280px', 'resetting the other column leaves the first width alone');
}

test('sample details keep separate widths for two RDE columns with the same report name', async () => {
  const f = F.usageJourneyFixture('validate', { bubbles: true });
  const data = F.validationResultData();
  data.infSamplingTest.sampleSize = 1;
  f.store.setResult('validate', data);
  const root = f.draw(), sample = root.querySelector('[data-dynamic-page="inf"]');
  const detail = sample.closest('.rule-detail');
  root.querySelectorAll('[data-action="toggle-detail"]').find(button =>
    detail.getAttribute('data-bind') === 'rule-detail-' + button.getAttribute('data-scope') + '-' + button.getAttribute('data-idx')).fire('click');
  f.request('queryInfSamplePage').resolve({
    columns: [{ key: 'voucherNumber', label: '傳票號碼_JE', valueType: 'text', sortable: true },
      ...SAME_LABEL_COLUMNS.map(column => ({ ...column, sortable: false }))],
    rows: [{ voucherNumber: 'JV-1', customValues: SAME_LABEL_VALUES }], totalCount: 1, nextCursor: null
  });
  await settle();
  checkIndependentWidths(sample.querySelector('table'), sample.querySelector('tbody tr'));
});

test('a step four detail width stays after the next page and after switching to another step and back', async () => {
  const f = F.usageJourneyFixture('validate', { bubbles: true });
  const data = F.validationResultData();
  data.blankRecordsTest.approvalDateNotInPeriodCount = 201; data.blankRecordsTest.blankRows = [];
  f.store.setResult('validate', data);
  const requests = () => f.requests.filter(request => request.action === 'queryBlankRecordsPage');
  const tableOf = root => {
    const body = root.querySelector('[data-page-query="null-approvalDateNotInPeriod"]'); assert.ok(body, 'approval date detail rendered');
    return body.closest('table');
  };
  const root = f.draw();
  let table = tableOf(root);
  // 展開明細才讀第一頁，展開的開關以 data-bind 對應到明細面板。
  const detail = table.closest('.rule-detail');
  const toggle = root.querySelectorAll('[data-action="toggle-detail"]').find(button =>
    detail.getAttribute('data-bind') === 'rule-detail-' + button.getAttribute('data-scope') + '-' + button.getAttribute('data-idx'));
  assert.ok(toggle, 'the detail has a toggle');
  toggle.fire('click');
  requests()[0].resolve({ rows: [{ voucherNumber: 'JV-1', accountNumber: '1001', glDate: '2025-03-05', approvalDate: '2026-01-05', description: LONG_DESCRIPTION }],
    nextCursor: 'after-1', totalCount: 201 }); await settle();

  drag(table, '傳票摘要_JE', 50, 230);
  assert.equal(widthOf(table, '傳票摘要_JE'), '300px');
  assert.deepEqual(columnCells(table, '傳票摘要_JE').map(cell => cell.getAttribute('title')), [LONG_DESCRIPTION], 'the long summary is readable on hover');

  // 下一頁讀回來的列也套用同一個寬度。
  detail.querySelector('[data-page-next]').fire('click');
  assert.equal(requests()[1].payload.cursor, 'after-1');
  requests()[1].resolve({ rows: [{ voucherNumber: 'JV-2', accountNumber: '2001', glDate: '2025-03-06', approvalDate: '2026-01-06', description: LONG_DESCRIPTION + '（下一頁）' }],
    nextCursor: null, totalCount: null }); await settle();
  assert.match(table.querySelector('tbody').textContent, /JV-2/);
  assert.equal(widthOf(table, '傳票摘要_JE'), '300px');
  assert.deepEqual(columnCells(table, '傳票摘要_JE').map(cell => cell.style.width), ['300px']);
  assert.deepEqual(columnCells(table, '傳票摘要_JE').map(cell => cell.getAttribute('title')), [LONG_DESCRIPTION + '（下一頁）']);

  // 切到第五步再回來，第四步重新畫出的同一張表沿用剛才的寬度。
  f.draw('filter');
  table = tableOf(f.draw('validate'));
  assert.equal(widthOf(table, '傳票摘要_JE'), '300px');
});

test('a step four detail cell opens in place and the next page or a new sort brings it back to one line', async () => {
  const f = F.usageJourneyFixture('validate', { bubbles: true });
  const data = F.validationResultData();
  data.blankRecordsTest.approvalDateNotInPeriodCount = 201; data.blankRecordsTest.blankRows = [];
  f.store.setResult('validate', data);
  const requests = () => f.requests.filter(request => request.action === 'queryBlankRecordsPage');
  const root = f.draw();
  const table = root.querySelector('[data-page-query="null-approvalDateNotInPeriod"]').closest('table');
  const detail = table.closest('.rule-detail');
  root.querySelectorAll('[data-action="toggle-detail"]').find(button =>
    detail.getAttribute('data-bind') === 'rule-detail-' + button.getAttribute('data-scope') + '-' + button.getAttribute('data-idx')).fire('click');
  const row = n => ({ voucherNumber: 'JV-' + n, accountNumber: '1001', glDate: '2025-03-05', approvalDate: '2026-01-05', description: LONG_DESCRIPTION });
  requests()[0].resolve({ rows: [row(1)], nextCursor: 'after-1', totalCount: 201 }); await settle();
  drag(table, '傳票摘要_JE', 50, 0);

  clickCell(sizeCell(columnCells(table, '傳票摘要_JE')[0], 400, 70));
  assert.equal(expandedCells(table).length, 1, 'the cut-off summary opens in place');
  detail.querySelector('[data-page-next]').fire('click');
  requests()[1].resolve({ rows: [row(2)], nextCursor: null, totalCount: null }); await settle();
  assert.equal(expandedCells(table).length, 0, 'the next page is back to one line');

  clickCell(sizeCell(columnCells(table, '傳票摘要_JE')[0], 400, 70));
  assert.equal(expandedCells(table).length, 1);
  const sort = headerOf(table, '傳票號碼_JE').querySelector('.th-sort');
  assert.ok(sort, 'the voucher number column can be sorted');
  sort.fire('click');
  assert.equal(requests().length, 3, 'sorting asks for the first page again');
  requests()[2].resolve({ rows: [row(3)], nextCursor: null, totalCount: 1 }); await settle();
  assert.equal(expandedCells(table).length, 0, 'a new sort is back to one line');
});

// 可以排序的表頭，整格是一顆「排序」按鈕，按鈕自己的滑鼠提示是「排序」。欄被拉窄時，完整欄名補在按鈕裡的欄名上。
test('a narrowed sortable step four header shows its full name on hover over the name, and the reset removes it', async () => {
  const f = F.usageJourneyFixture('validate', { bubbles: true });
  const data = F.validationResultData();
  data.blankRecordsTest.approvalDateNotInPeriodCount = 1; data.blankRecordsTest.blankRows = [];
  f.store.setResult('validate', data);
  const requests = () => f.requests.filter(request => request.action === 'queryBlankRecordsPage');
  const root = f.draw();
  const table = root.querySelector('[data-page-query="null-approvalDateNotInPeriod"]').closest('table');
  const detail = table.closest('.rule-detail');
  root.querySelectorAll('[data-action="toggle-detail"]').find(button =>
    detail.getAttribute('data-bind') === 'rule-detail-' + button.getAttribute('data-scope') + '-' + button.getAttribute('data-idx')).fire('click');
  requests()[0].resolve({ rows: [{ voucherNumber: 'JV-1', accountNumber: '1001', glDate: '2025-03-05', approvalDate: '2026-01-05', description: LONG_DESCRIPTION }],
    nextCursor: null, totalCount: 1 }); await settle();

  const label = () => headerOf(table, '傳票號碼_JE').querySelector('.th-sort__label');
  assert.ok(label(), 'the voucher number header is a sort button with a name');
  assert.equal(headerOf(table, '傳票號碼_JE').querySelector('.th-sort').getAttribute('title'), '排序');
  drag(table, '傳票號碼_JE', 100, 60);
  assert.equal(widthOf(table, '傳票號碼_JE'), '80px');
  assert.equal(label().getAttribute('title'), '傳票號碼_JE');
  assert.equal(headerOf(table, '傳票號碼_JE').querySelector('.th-sort').getAttribute('title'), '排序', 'the button keeps its own hover text');
  handleOf(table, '傳票號碼_JE').fire('dblclick');
  assert.equal(label().getAttribute('title'), null, 'the reset removes the hover text that was added');
});

// ---------------------------------------------------------------------------
// 第五步的傳票表
// ---------------------------------------------------------------------------

function voucherJourney() {
  const f = F.remapFilterPreviewFixture();
  return { ...f, requestsOf: action => f.requests.filter(request => request.action === action) };
}

test('voucher entries keep separate widths for two RDE columns with the same report name', async () => {
  const f = F.usageJourneyFixture('filter');
  const preview = {
    voucherRequest: { scenarioPosition: 1, scenarioRevision: 'r1', populationScope: 'auditPeriod' },
    voucherPage: { queryRevision: 'q1', columns: SAME_LABEL_COLUMNS, totalCount: 1, nextCursor: null,
      rows: [{ voucherNumber: 'JV-1', glDate: '2025-01-01', hitRowCount: 1, totalRowCount: 1, voucherTotal: 5 }] }
  };
  f.dom.content.innerHTML = f.window.JetUi.FilterVouchers.summary(preview);
  f.window.JetUi.FilterVouchers.mount(f.$('.filter-voucher-host'), preview);
  f.$('[data-voucher-row="0"]').onclick();
  f.request('queryFilterVoucherRowsPage').resolve({ queryRevision: 'q1', columns: SAME_LABEL_COLUMNS, nextCursor: null,
    rows: [{ lineItem: '1', isHit: true, amount: 5, customValues: SAME_LABEL_VALUES }] });
  await settle();
  checkIndependentWidths(f.$('table.voucher-table'), f.$('tr.voucher-table__entry'));
});

test('a step five voucher summary width covers the entries, survives the next voucher page and resets on double click', async () => {
  const f = voucherJourney();
  f.click('[data-common-card="blankDescription"]'); f.click('[data-action="preview-scenario"]');
  f.request('filterPreview').resolve({ scenario: { count: 2, voucherCount: 2, summaryRowCount: 2, populationScope: 'auditPeriod' } }); await settle();
  f.request('queryFilterVoucherPage').resolve({ queryRevision: 'q1', totalCount: 201, nextCursor: 'v-next',
    rows: [{ voucherNumber: 'SYN-1', glDate: '2025-01-01', hitRowCount: 1, totalRowCount: 1, voucherTotal: 5 }] }); await settle();
  const host = f.$('.filter-voucher-host');
  f.$('[data-voucher-row="0"]').onclick();
  f.request('queryFilterVoucherRowsPage').resolve({ queryRevision: 'q1', nextCursor: null,
    rows: [{ lineItem: '1', isHit: true, amount: 5, description: LONG_DESCRIPTION }] }); await settle();

  let table = host.querySelector('table.voucher-table');
  // 最前面的展開欄沒有名稱，也不能調整。
  assert.equal(table.querySelector('thead th').querySelector('[data-column-resize]'), null);
  drag(table, '傳票摘要_JE', 400, 580);
  table = host.querySelector('table.voucher-table');
  assert.equal(widthOf(table, '傳票摘要_JE'), '300px');
  const entry = table.querySelector('tr.voucher-table__entry td.voucher-table__description');
  assert.equal(entry.style.width, '300px', 'the expanded entry uses the same width');
  assert.equal(entry.querySelector('.voucher-table__clip').getAttribute('title'), LONG_DESCRIPTION, 'the entry keeps its own hover text');

  host.querySelector('[data-voucher-next]').onclick();
  f.request('queryFilterVoucherPage').resolve({ queryRevision: 'q1', nextCursor: null,
    rows: [{ voucherNumber: 'SYN-201', glDate: '2025-01-02', hitRowCount: 1, totalRowCount: 1, voucherTotal: 7 }] }); await settle();
  table = host.querySelector('table.voucher-table');
  assert.equal(widthOf(table, '傳票摘要_JE'), '300px', 'the next voucher page keeps the width');

  handleOf(table, '傳票摘要_JE').fire('dblclick');
  assert.equal(widthOf(host.querySelector('table.voucher-table'), '傳票摘要_JE'), '');
});

test('a long voucher entry summary opens in place without reloading the voucher, while the voucher row keeps opening and closing its entries', async () => {
  const f = voucherJourney();
  f.click('[data-common-card="blankDescription"]'); f.click('[data-action="preview-scenario"]');
  f.request('filterPreview').resolve({ scenario: { count: 2, voucherCount: 2, summaryRowCount: 2, populationScope: 'auditPeriod' } }); await settle();
  f.request('queryFilterVoucherPage').resolve({ queryRevision: 'q1', totalCount: 201, nextCursor: 'v-next',
    rows: [{ voucherNumber: 'SYN-1', glDate: '2025-01-01', hitRowCount: 1, totalRowCount: 1, voucherTotal: 5 }] }); await settle();
  const host = f.$('.filter-voucher-host');
  f.$('[data-voucher-row="0"]').onclick();
  f.request('queryFilterVoucherRowsPage').resolve({ queryRevision: 'q1', nextCursor: null,
    rows: [{ lineItem: '1', isHit: true, amount: 5, description: LONG_DESCRIPTION }] }); await settle();
  const rowRequests = f.requestsOf('queryFilterVoucherRowsPage').length;

  const table = host.querySelector('table.voucher-table');
  const entry = table.querySelector('tr.voucher-table__entry td.voucher-table__description');
  // 分錄的摘要平常就截在固定寬度內，被截斷的是格子裡的文字，不是格子本身。
  clickCell(sizeCell(entry.querySelector('.voucher-table__clip'), 400, 150));
  assert.ok(entry.classList.contains(EXPANDED), 'the entry summary opens in place');
  assert.equal(f.requestsOf('queryFilterVoucherRowsPage').length, rowRequests, 'opening the summary does not reload the entries');
  assert.equal(host.querySelector('[data-voucher-open="0"]').getAttribute('aria-expanded'), 'true', 'the voucher stays open');

  // 傳票那一列整列都是開合分錄的開關，被截斷的格子照舊只用滑鼠提示看全文。
  const voucherCell = host.querySelector('[data-voucher-row="0"]').children[1];
  clickCell(sizeCell(voucherCell, 400, 60));
  assert.equal(voucherCell.classList.contains(EXPANDED), false, 'a cell in the voucher row does not open on its own');

  host.querySelector('[data-voucher-next]').onclick();
  f.request('queryFilterVoucherPage').resolve({ queryRevision: 'q1', nextCursor: null,
    rows: [{ voucherNumber: 'SYN-201', glDate: '2025-01-02', hitRowCount: 1, totalRowCount: 1, voucherTotal: 7 }] }); await settle();
  assert.equal(expandedCells(host.querySelector('table.voucher-table')).length, 0, 'the next voucher page is back to one line');
});

// ---------------------------------------------------------------------------
// 第五步高風險條件彙總的「傳票符合的條件」
// ---------------------------------------------------------------------------

// 已儲存情境換成甲、乙兩個，打開高風險條件彙總並切到「傳票符合的條件」。C 欄的表頭只寫 C1、C2，
// 完整的情境名稱放在滑鼠提示與給輔助技術讀的隱藏文字裡。
function highRiskSummaryJourney() {
  const f = F.usageJourneyFixture('filter', { redraw: true });
  f.window.getComputedStyle = () => ({ gridTemplateColumns: 'none' });
  f.store.setAccountMappingState({ hasAnyCategory: true, hasRevenue: true, hasCounterpart: true });
  f.store.setSavedScenarios([F.savedBlankDescription('甲'), F.savedBlankDescription('乙')]);
  f.store.setFilterResultRef({ revision: 'r1', populationScope: 'auditPeriod' });
  f.click('[data-filter-pane-select="saved"]');
  return { ...f, table: () => f.$('[data-bind="high-risk-summary-vouchers"] table') };
}
const highRiskScenarios = names => ({ scenarios: names.map((name, index) =>
  ({ position: index + 1, name, voucherHitCount: 1, rowHitCount: 1, summaryRowCount: 1 })) });
const HIGH_RISK_VOUCHERS = { rows: [{ voucherNumber: 'SYN-1', glDate: '2025-01-01', createdBy: '合成人員', voucherTotal: 5, matchedPositions: [1] }],
  nextCursor: null, totalCount: 1 };
// C 欄的表頭：文字以 C 欄代號開頭，後面是隱藏的情境名稱。
function tagHeader(table, code) {
  const th = table.querySelectorAll('thead th.preview-table__tag').find(cell => cell.textContent.startsWith(code));
  assert.ok(th, code + ' header rendered');
  return th;
}

test('a dragged width in the high-risk summary voucher table stays after a scenario is renamed, and the C column handle names the code and the scenario apart', async () => {
  const f = highRiskSummaryJourney();
  f.click('[data-action="toggle-high-risk-summary"]'); await settle();
  f.request('queryHighRiskSummaryScenarios').resolve(highRiskScenarios(['甲', '乙'])); await settle(); await settle();
  f.click('[data-high-risk-summary-view="vouchers"]'); await settle();
  f.request('queryHighRiskSummaryVoucherPage').resolve(HIGH_RISK_VOUCHERS); await settle();
  const first = f.table();
  drag(first, '傳票號碼_JE', 100, 260);
  assert.equal(widthOf(first, '傳票號碼_JE'), '280px');
  // 把手的名稱寫出 C 欄代號與情境名稱，兩者分開，不黏成「C1甲」。
  const name = tagHeader(first, 'C1').querySelector('[data-column-resize]').getAttribute('aria-label');
  assert.ok(name.includes('C1') && name.includes('甲'), name);
  assert.ok(!name.includes('C1甲'), 'the code and the scenario name are kept apart: ' + name);

  // 用「改名稱與動機」改第一個情境的名稱，彙總重新讀取，讀回新的名稱。
  f.click('[data-action="rename-scenario"][data-index="0"]');
  const field = f.$('[data-bind="rename-name-0"]'); field.value = '甲改名'; field.fire('input');
  f.click('[data-action="confirm-rename-scenario"][data-index="0"]'); await settle();
  f.request('filterScenarioRename').resolve({ ok: true, position: 1, savedCount: 2,
    scenarios: [F.savedBlankDescription('甲改名'), F.savedBlankDescription('乙')], resultRef: { revision: 'r2', populationScope: 'auditPeriod' },
    filterScenarioCheck: { status: 'current', recalculatedCount: 0, problems: [] }, staleState: { validation: false, prescreen: false, filter: false } });
  await settle(); await settle();
  f.request('queryHighRiskSummaryScenarios').resolve(highRiskScenarios(['甲改名', '乙'])); await settle(); await settle();
  f.request('queryHighRiskSummaryVoucherPage').resolve(HIGH_RISK_VOUCHERS); await settle();

  assert.ok(f.table() !== first, 'the summary is drawn again after the rename');
  assert.equal(tagHeader(f.table(), 'C1').getAttribute('title'), '甲改名', 'the new name is read back');
  assert.equal(widthOf(f.table(), '傳票號碼_JE'), '280px', 'the dragged width still applies after the rename');
});
