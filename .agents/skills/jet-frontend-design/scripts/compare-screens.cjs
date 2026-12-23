'use strict';
// 把舊前端和現在的前端接到同一台 QA 瀏覽器主機，走過同樣的固定畫面，列出每個畫面多了哪些字、少了哪些字，並存新舊並排的截圖。
// 同時在三種視窗寬度量現在的前端，列出被擠扁的表格與文字。工具只列出找到的東西，不判定通過或失敗。
//
// 用法：
//   node compare-screens.cjs [--only=compare|measure] [--base=<舊的 wwwroot>] [--current=<另一份 wwwroot>] [--port=4246] [--out=<資料夾>]
//   node compare-screens.cjs --self-check
//
// 沒給 --base 時，舊前端從上次提交取出。沒給 --current 時，現在的前端就是主機正在提供的工作資料夾。
// 主機要用 taiwan-sme 的合成案件啟動。執行期間不要在別的分頁操作同一台主機，因為主機一次只能開啟一個案件。
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { execFileSync } = require('node:child_process');
const { parseArgs, findPlaywrightCore, addPageStyle } = require('./headless.cjs');
const measureWidths = require('./measure-widths.cjs');

const REPOSITORY = path.resolve(__dirname, '..', '..', '..', '..');
const WWWROOT = 'src/JET/JET/wwwroot';
const COMPARE_SIZE = { width: 1366, height: 864 };
const MEASURE_WIDTHS = [1024, 1366, 1536];
const READY_CASE = '常用篩選情境', UNMAPPED_CASE = '待配對';

// 每次執行都不同的字先換成固定的記號，才不會被當成差異。日期沒有換掉，日期寫法改變時照樣會列出來。
const VOLATILE = [
  [/_\d{8}-\d{6}(?!\d)/g, '_〈檔名的時間戳〉'],
  [/(?<!\d)\d{1,2}:\d{2}(:\d{2})?(?!\d)/g, '〈時刻〉'],
  [/(不到 ?)?(\d+ ?小時 ?)?(\d+ ?分 ?)?\d+(\.\d+)? ?秒/g, '〈耗時〉'],
];

// 只有這些唯讀的動作，以及開啟與放開案件，會送到主機。開啟案件時主機會記下上次開啟時間與支援日誌，其他案件資料不變。
const READ_ACTIONS = /^(system\.(ping|whoAmI)|project\.(listLocal|load|releaseLock)|query\.\w+|log\.recent|mapping\.valueProfile)$/;

// 前一個畫面出錯時頁面會重新載入，所以每個畫面都自己走到定位，不靠前一個畫面停在哪裡。
const SCREENS = [
  { name: '案件清單', open: async () => {} },
  { name: '第一步 建立案件', project: READY_CASE, open: page => goStep(page, 0) },
  { name: '第二步 匯入資料', project: READY_CASE, open: page => goStep(page, 1) },
  { name: '第三步 欄位配對', project: READY_CASE, open: page => goStep(page, 2) },
  { name: '第四步 資料驗證與測試', project: READY_CASE, open: page => goStep(page, 3) },
  { name: '第四步 展開第一項明細', project: READY_CASE, open: async page => {
    await goStep(page, 3);
    await click(page, '[data-action="toggle-detail"]');
  } },
  { name: '第五步 篩選條件', project: READY_CASE, open: page => goStep(page, 4) },
  { name: '第五步 展開第一個已儲存情境', project: READY_CASE, open: async page => {
    await goStep(page, 4);
    await click(page, '[data-filter-pane-select="saved"]');
    await click(page, '[data-action="toggle-scenario"]');
  } },
  { name: '第六步 匯出底稿', project: READY_CASE, open: page => goStep(page, 5) },
  // 各工作表的列數只在匯出完成後出現。這裡的匯出回應是假的，主機沒有收到匯出要求，也不會產生檔案。
  { name: '第六步 匯出完成後', project: READY_CASE, open: async page => {
    await goStep(page, 5);
    const prescreen = page.locator('[data-bind="include-prescreen-report"]');
    if (await prescreen.count()) await prescreen.uncheck();
    await click(page, '[data-action="export-working-paper"]');
  } },
  { name: '流程總覽', project: READY_CASE, open: async page => {
    await click(page, '[data-action="overview-open"]');
    for (const analysis of await page.locator('[data-overview-analysis] > summary').all()) await analysis.click();
  }, close: page => click(page, '[data-action="overview-close"]') },
  { name: '第三步 尚未確認配對', project: UNMAPPED_CASE, open: page => goStep(page, 2) },
];

const click = (page, selector) => page.locator(selector).filter({ visible: true }).first().click();

async function goStep(page, index) {
  await click(page, `.toc-item[data-step-index="${index}"]`);
  await page.waitForFunction(step => JetStore.getState().currentStepIndex === step, index);
}

function syntheticExport(payload) {
  const report = { reportId: 'compare-screens', kind: 'workingPaper', fileName: '合成案件_工作底稿.xlsx', fullPath: 'C:\\合成案件_工作底稿.xlsx',
    fileState: 'present', stale: false, bytes: 1024, generatedUtc: '2026-01-02T03:04:05Z', sourceRef: payload };
  return { ok: true, publishedReport: report, reports: [report], reportWarning: null, filterResultsCurrent: true, warnings: [],
    sheetStats: [{ sheetName: 'V_Report 5', rowsWritten: 9876 }, { sheetName: '合成工作表', rowsWritten: 12 }] };
}

// 在頁面裡執行，回傳畫面上看得到的字，表格一格算一段。輸入框與滑鼠提示的字不在 innerText 裡，另外加上來源。
function visibleTexts() {
  const shown = element => element.checkVisibility({ checkVisibilityCSS: true });
  // 收合的區塊與只給螢幕報讀念的字，寬或高只剩 0 或 1 像素。innerText 仍會讀到它們，所以取字時先藏起來，取完放回去。
  const collapsed = [...document.body.querySelectorAll('*')].filter(element => {
    const box = element.getBoundingClientRect();
    return (box.width <= 1 || box.height <= 1) && /hidden|clip/.test(getComputedStyle(element).overflow);
  });
  const previous = collapsed.map(element => element.style.display);
  collapsed.forEach(element => { element.style.display = 'none'; });
  const texts = document.body.innerText.split(/[\n\t]+/);
  for (const field of document.querySelectorAll('input:not([type=checkbox],[type=radio]), textarea')) {
    if (shown(field)) texts.push(field.value ? `輸入框內容：${field.value}` : field.placeholder && `輸入框提示：${field.placeholder}`);
  }
  for (const element of document.querySelectorAll('[title]')) {
    if (element.title && shown(element) && (element.innerText || '').trim() !== element.title.trim()) texts.push(`滑鼠提示：${element.title}`);
  }
  collapsed.forEach((element, index) => { element.style.display = previous[index]; });
  return texts.map(text => (text || '').replace(/\s+/g, ' ').trim()).filter(Boolean);
}

// 捲動畫面正中央所在的最外層捲動區。mode 是 'bottom' 時捲到底，是 'top' 時捲回頂端，回傳有沒有可以捲的內容。
function scrollMain(mode) {
  let area = null;
  for (let e = document.elementFromPoint(innerWidth / 2, innerHeight / 2); e; e = e.parentElement) {
    if (/auto|scroll/.test(getComputedStyle(e).overflowY) && e.scrollHeight > e.clientHeight + 8) area = e;
  }
  if (area) area.scrollTop = mode === 'bottom' ? area.scrollHeight : 0;
  return !!area;
}

const maskVolatile = text => VOLATILE.reduce((result, [pattern, mark]) => result.replace(pattern, mark), text);

// 照出現次數比對，不看順序。同樣的字只換位置時不算差異，要從並排的截圖看。
function subtractTexts(texts, others) {
  const counts = new Map();
  for (const text of texts) counts.set(text, (counts.get(text) || 0) + 1);
  for (const text of others) if (counts.has(text)) counts.set(text, counts.get(text) - 1);
  return [...counts].filter(([, count]) => count > 0).map(([text, count]) => (count > 1 ? `${text}（${count} 處）` : text));
}

function withBridge(html) {
  const jetApi = /<script[^>]*js\/jet-api\.js/;
  if (!jetApi.test(html)) throw new Error('index.html 找不到載入 jet-api.js 的那一行，無法接上主機。');
  // 正式頁面不准連線，接上主機的 bridge 要連回同一台主機。還沒有內容安全原則的舊前端找不到這段字，照原樣送出。
  return html.replace(jetApi, script => `<script defer src="/__jet/bridge.js"></script>\n  ${script}`)
    .replace("connect-src 'none'", "connect-src 'self'");
}

function serveFolder(route, folder) {
  const pathname = decodeURIComponent(new URL(route.request().url()).pathname);
  if (pathname === '/') {
    return route.fulfill({ contentType: 'text/html; charset=utf-8', body: withBridge(fs.readFileSync(path.join(folder, 'index.html'), 'utf8')) });
  }
  const file = path.join(folder, pathname);
  return fs.existsSync(file) ? route.fulfill({ path: file }) : route.fulfill({ status: 404, body: '' });
}

async function answerAction(route, shared) {
  const request = route.request().postDataJSON(), { action, payload } = request;
  const reply = (data, error = null) => route.fulfill({ contentType: 'application/json; charset=utf-8',
    body: JSON.stringify({ requestId: request.requestId, ok: !error, data, error, correlationId: 'compare-screens' }) });
  if (action === 'project.listLocal') {
    // 開啟案件會更新上次開啟時間與排序，所以兩份前端都看同一份案件清單。
    shared.projects ??= (await (await route.fetch()).json()).data;
    return reply(shared.projects);
  }
  if (READ_ACTIONS.test(action)) return route.continue();
  if (action === 'project.saveProgress') return reply({ ok: true, currentStep: payload.currentStep });
  if (action === 'log.append' || action.startsWith('host.')) return reply({});
  if (action === 'export.workingPaperStream') return reply(syntheticExport(payload));
  shared.blocked.add(action);
  return reply(null, { code: 'invalid_request', message: '畫面比對工具沒有把這個動作送到主機。' });
}

// 沒有作業在進行、沒有還沒回來的回應，而且畫面上的字連續兩次都一樣，才算畫好。
async function settle(page, traffic) {
  let before = null;
  for (const deadline = Date.now() + 30000; Date.now() < deadline; await page.waitForTimeout(200)) {
    const now = traffic.pending ? null : await page.evaluate(() => (window.JetStore && !JetStore.getState().busy ? document.body.innerText : null));
    if (now !== null && now === before) return;
    before = now;
  }
  throw new Error('等了 30 秒，畫面仍在更新。');
}

async function takeShots(page) {
  const shots = { 第一屏: await page.screenshot({ animations: 'disabled' }) };
  if (await page.evaluate(scrollMain, 'bottom')) {
    shots.捲到底 = await page.screenshot({ animations: 'disabled' });
    await page.evaluate(scrollMain, 'top');
  }
  return shots;
}

// 走過所有固定畫面。某個畫面打不開或頁面報錯時記在那個畫面的 problem，繼續走下一個。
async function walk(browser, base, folder, { compare, measure }, shared) {
  const context = await browser.newContext({ viewport: COMPARE_SIZE, reducedMotion: 'reduce' });
  const page = await context.newPage(), traffic = { pending: 0 }, pageErrors = [], results = [];
  page.setDefaultTimeout(8000);
  page.on('pageerror', error => pageErrors.push(error.message));
  // 被內容安全原則擋下的樣式、字型或圖示不會讓頁面報錯，只會在主控台留下一行。
  page.on('console', message => { if (/Content Security Policy/i.test(message.text())) pageErrors.push(message.text()); });
  const count = change => request => { if (request.url().endsWith('/__jet/action')) traffic.pending += change; };
  page.on('request', count(1));
  page.on('requestfinished', count(-1));
  page.on('requestfailed', count(-1));
  if (folder) await context.route(url => url.origin === base && !url.pathname.startsWith('/__jet/'), route => serveFolder(route, folder));
  await context.route(`${base}/__jet/action`, route => answerAction(route, shared));

  const leave = async () => {
    if (await page.evaluate(() => JetStore.getState().view === 'workflow')) {
      await click(page, '[data-action="app-back-picker"]');
      await page.waitForFunction(() => JetStore.getState().view === 'picker');
    }
  };
  const enter = async project => {
    await leave();
    await click(page, `[data-action="picker-open"][data-project-id*="${project}"]`);
    await page.waitForFunction(() => JetStore.getState().view === 'workflow');
    await settle(page, traffic);
  };
  const load = async () => {
    await page.goto(base, { waitUntil: 'load' });
    // 開發面板只有開發主機會顯示，留著會佔掉畫面下方，截圖和審計員看到的就不一樣。
    await addPageStyle(page, '.dev-panel{display:none!important}');
  };
  try {
    await load();
    let project, projectProblem = null;
    for (const screen of SCREENS) {
      const result = { name: screen.name, texts: [], shots: {}, widths: {}, problem: null };
      results.push(result);
      try {
        if (screen.project !== project) {
          [project, projectProblem] = [screen.project, null];
          await enter(project).catch(error => { projectProblem = error; });
        }
        if (projectProblem) throw projectProblem;
        await screen.open(page);
        await settle(page, traffic);
        const missing = [READY_CASE, UNMAPPED_CASE].filter(name => shared.projects && !JSON.stringify(shared.projects).includes(name));
        if (missing.length) throw Object.assign(new Error(`主機沒有「${missing.join('」「')}」合成案件，請用 taiwan-sme 種子啟動。`), { stop: true });
        if (compare) {
          result.texts = (await page.evaluate(visibleTexts)).map(maskVolatile);
          result.shots = await takeShots(page);
        }
        for (const width of measure ? MEASURE_WIDTHS : []) {
          await page.setViewportSize({ width, height: COMPARE_SIZE.height });
          await settle(page, traffic);
          result.widths[width] = await page.evaluate(measureWidths);
        }
        await page.setViewportSize(COMPARE_SIZE);
        if (screen.close) await screen.close(page);
      } catch (error) {
        if (error.stop) throw error;
        // Playwright 的逾時訊息第一行只寫逾時，等的是哪個元素寫在後面的紀錄裡。
        const [first, ...log] = error.message.replace(/\x1b\[\d+m/g, '').split('\n');
        result.problem = [first, log.find(line => line.includes('waiting for'))].filter(Boolean).join(' ');
        if (compare) result.shots = await takeShots(page).catch(() => ({}));
      }
      if (pageErrors.length) result.problem = `頁面報錯：${pageErrors.splice(0).join('、')}`;
      if (result.problem && !projectProblem) {
        await load();
        project = undefined;
      }
    }
  } finally {
    // 正常情況按「回首頁」就放開案件。畫面壞掉或重新載入過時案件可能還開著，所以再直接請主機放開一次，沒有開啟的案件時主機不做事。
    await leave().catch(() => {});
    await context.request.post(`${base}/__jet/action`, { headers: { origin: base },
      data: { requestId: 'compare-screens-release', action: 'project.releaseLock', payload: {} } });
    await context.close();
  }
  return results;
}

async function saveSideBySide(page, file, before, now) {
  const column = (title, image) => `<section><h1>${title}</h1>${image ? `<img src="data:image/png;base64,${image.toString('base64')}">` : '<p>沒有截圖</p>'}</section>`;
  await page.setContent(`<style>body{margin:0;display:flex;gap:16px;background:#555;font:20px sans-serif}section{width:${COMPARE_SIZE.width}px}
    h1{margin:0;padding:8px;font-size:20px;color:#fff}p{color:#fff}img{display:block}</style>${column('舊的前端', before)}${column('現在的前端', now)}`);
  await page.screenshot({ path: file, fullPage: true });
}

async function comparisonReport(browser, before, now, out) {
  const page = await browser.newPage({ viewport: { width: COMPARE_SIZE.width * 2 + 16, height: COMPARE_SIZE.height } });
  const lines = ['# 新舊畫面的文字比對', ''];
  const differences = now.map((screen, index) => (before[index].problem || screen.problem ? [] : [
    ...subtractTexts(screen.texts, before[index].texts).map(text => `- 多：${text}`),
    ...subtractTexts(before[index].texts, screen.texts).map(text => `- 少：${text}`),
  ]));
  const listed = new Set();
  for (const [index, screen] of now.entries()) {
    const old = before[index];
    lines.push(`## ${screen.name}`, '');
    if (old.problem) lines.push(`無法對照，舊的前端在這個畫面出錯：${old.problem}`);
    if (screen.problem) lines.push(`現在的前端在這個畫面出錯：${screen.problem}`);
    if (!old.problem && !screen.problem && !differences[index].length) lines.push('文字相同。');
    // 標題列與左欄每個畫面都有，同一處差異只在第一次出現的畫面列出，註明另外還有幾個畫面。
    const fresh = differences[index].filter(line => !listed.has(line));
    for (const line of fresh) {
      const others = differences.filter(list => list.includes(line)).length - 1;
      lines.push(others ? `${line}（另外 ${others} 個畫面也有）` : line);
      listed.add(line);
    }
    if (fresh.length < differences[index].length) lines.push(`前面的畫面列過的差異，這裡還有 ${differences[index].length - fresh.length} 處。`);
    lines.push('');
    for (const part of ['第一屏', '捲到底'].filter(name => old.shots[name] || screen.shots[name])) {
      const file = `${String(index + 1).padStart(2, '0')}-${screen.name.replace(/ /g, '-')}-${part}.png`;
      await saveSideBySide(page, path.join(out, file), old.shots[part], screen.shots[part]);
      lines.push(`截圖：${file}`);
    }
    lines.push('');
  }
  await page.close();
  lines.push('沒有列進比對的字：時刻、耗時、檔名的時間戳、開發面板、收合起來的內容，以及只給螢幕報讀念的字。只換位置沒有換字的改動也不會列出來，請看截圖。', '');
  return lines;
}

function widthReport(now) {
  const lines = ['# 寬度量測', ''], found = new Map();
  for (const screen of now) {
    if (screen.problem) lines.push(`- ${screen.name}沒有量完，現在的前端在這個畫面出錯：${screen.problem}`);
    for (const [width, { tables, texts }] of Object.entries(screen.widths)) {
      for (const [item, need] of [...tables.map(table => [table, '表格的第一欄需要']), ...texts.map(text => [text, '兩個字需要'])]) {
        // 同一個元素在好幾個畫面和寬度都被擠扁時合成一列。
        const key = `${need}${item.where}${item.text}`;
        const entry = found.get(key) || { ...item, need, screens: new Set(), sizes: new Set() };
        entry.visible = Math.min(entry.visible, item.visible);
        entry.screens.add(screen.name);
        entry.sizes.add(width);
        found.set(key, entry);
      }
    }
  }
  for (const { text, where, visible, need, needed, screens, sizes } of found.values()) {
    lines.push(`- 「${text}」最窄只看得到 ${visible} 像素，${need} ${needed} 像素。元素是 ${where}，出現在${[...screens].join('、')}，視窗寬 ${[...sizes].join('、')}。`);
  }
  if (lines.length === 2) lines.push(`沒有找到被擠扁的表格或文字，視窗寬度量了 ${MEASURE_WIDTHS.join('、')}。`);
  return [...lines, ''];
}

// 用一小段合成網頁確認量測與取字沒有失效。量測失效時會一直回報「沒有找到」，看起來和畫面正常一樣，所以每次執行都先確認。
async function selfCheck(browser) {
  const page = await browser.newPage({ viewport: COMPARE_SIZE });
  const table = (name, columns) => `<table class="${name}"><tr>${'<th>工作表名稱</th>'.repeat(columns)}</tr><tr>${'<td>合成資料</td>'.repeat(columns)}</tr></table>`;
  await page.setContent(`<style>body{font:14px/1.5 sans-serif}th,td{white-space:nowrap}.scroll{overflow:auto}.fixed{table-layout:fixed;width:20px}</style>
    <div class="scroll" style="width:20px">${table('squeezed', 2)}</div>${table('fixed', 1)}<p class="stacked" style="width:14px">一字一行</p>
    <div class="scroll" style="width:300px">${table('wide', 30)}</div>${table('normal', 2)}
    <p style="width:80px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap">用省略號收尾的長文字</p><p style="writing-mode:vertical-rl">直排的字</p><b>12</b>
    <div style="height:0;overflow:hidden">收合的內容</div><div style="width:1px;height:1px;overflow:hidden">報讀用的字</div><input placeholder="天數">`);
  const { tables, texts } = await page.evaluate(measureWidths), read = await page.evaluate(visibleTexts);
  await page.setContent(`<meta http-equiv="Content-Security-Policy" content="style-src 'self'"><p>合成資料</p>`);
  await addPageStyle(page, 'p{display:none}');
  const styled = await page.evaluate(() => getComputedStyle(document.querySelector('p')).display);
  await page.close();
  const actual = JSON.stringify({
    tables: tables.map(item => item.where.split('.').pop()),
    texts: texts.map(item => item.where),
    read: ['一字一行', '直排的字', '收合的內容', '報讀用的字', '輸入框提示：天數'].filter(text => read.includes(text)),
    masked: maskVolatile('2026/12/22 10:39 耗時 4.2 秒 底稿_20261222-103928.xlsx 200 筆分錄'),
    difference: subtractTexts(['甲', '乙', '乙', '乙'], ['乙', '丙']), styled,
  });
  const expected = JSON.stringify({
    tables: ['squeezed', 'fixed'], texts: ['p.stacked'], read: ['一字一行', '直排的字', '輸入框提示：天數'],
    masked: '2026/12/22 〈時刻〉 耗時 〈耗時〉 底稿_〈檔名的時間戳〉.xlsx 200 筆分錄', difference: ['甲', '乙（2 處）'], styled: 'none',
  });
  if (actual !== expected) throw new Error(`工具自我檢查沒有通過。\n預期 ${expected}\n實際 ${actual}`);
}

function lastCommittedFrontend(folder) {
  execFileSync('git', ['-C', REPOSITORY, 'archive', '--format=tar', `--output=${path.join(folder, 'wwwroot.tar')}`, 'HEAD', WWWROOT]);
  // Git Bash 的 tar 會把「C:」當成遠端主機，所以切到那個資料夾，用相對的檔名解開。
  execFileSync('tar', ['-xf', 'wwwroot.tar'], { cwd: folder });
  return path.join(folder, WWWROOT);
}

function readFolder(value, name) {
  if (value === undefined) return null;
  const folder = path.resolve(String(value));
  if (!fs.existsSync(path.join(folder, 'index.html'))) throw new Error(`--${name} 要指向有 index.html 的 wwwroot 資料夾：${folder}`);
  return folder;
}

async function main() {
  const started = Date.now(), options = parseArgs(process.argv.slice(2)), port = Number(options.port || 4246);
  if (!Number.isInteger(port) || port < 1 || port > 65535) throw new Error('--port 要是 1 到 65535 的整數。');
  if (port === 4244 || port === 4245) throw new Error(`連接埠 ${port} 是使用者操作的主機，這支工具只連 Agent 用的 QA 主機。`);
  if (![undefined, 'compare', 'measure'].includes(options.only)) throw new Error('--only 只接受 compare 或 measure。');
  const modes = { compare: options.only !== 'measure', measure: options.only !== 'compare' };
  const base = `http://127.0.0.1:${port}`, current = readFolder(options.current, 'current');
  let old = readFolder(options.base, 'base'), temporary = null;

  const { chromium } = require(findPlaywrightCore());
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  try {
    await selfCheck(browser);
    if (options['self-check']) return console.log('工具自我檢查通過。');
    await fetch(base).catch(() => { throw new Error(`連不到 ${base}，請先啟動 QA 瀏覽器主機。`); });
    if (modes.compare && !old) {
      temporary = fs.mkdtempSync(path.join(os.tmpdir(), 'jet-compare-'));
      old = lastCommittedFrontend(temporary);
    }
    const stamp = new Date(started - new Date().getTimezoneOffset() * 60000).toISOString().slice(0, 19).replace(/[-:]/g, '').replace('T', '-');
    const out = path.resolve(options.out ? String(options.out) : path.join(REPOSITORY, 'artifacts/frontend-preview/compare', stamp));
    fs.mkdirSync(out, { recursive: true });

    const shared = { projects: null, blocked: new Set() };
    const before = modes.compare ? await walk(browser, base, old, { compare: true }, shared) : null;
    const now = await walk(browser, base, current, modes, shared);
    if (now.every(screen => screen.problem)) throw new Error(`每個畫面都打不開。第一個畫面的原因：${now[0].problem}`);

    const lines = [...(modes.compare ? await comparisonReport(browser, before, now, out) : []), ...(modes.measure ? widthReport(now) : [])];
    if (shared.blocked.size) lines.push(`畫面自己送出、但工具沒有送到主機的動作：${[...shared.blocked].join('、')}`, '');
    fs.writeFileSync(path.join(out, 'report.md'), lines.join('\n'));
    console.log(`${lines.join('\n')}\n花了 ${Math.round((Date.now() - started) / 1000)} 秒，結果放在 ${out}`);
  } finally {
    await browser.close();
    if (temporary) fs.rmSync(temporary, { recursive: true, force: true });
  }
}

main().catch(error => {
  console.error(error.message || error);
  process.exit(1);
});
