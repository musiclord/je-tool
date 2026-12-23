// 用電腦已安裝的 Edge 在背景載入本機內容，字型與截圖都由 Edge 處理。伺服器只綁 127.0.0.1，外部連線全部擋下。
import http from 'node:http';
import fs from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { createRequire } from 'node:module';
// 先用一般的搜尋位置找套件，找不到時改用 Codex 執行環境附的套件。
const runtime = path.join(os.homedir(), '.cache/codex-runtimes/codex-primary-runtime/dependencies/node/node_modules/');
const load = name => { for (const from of [import.meta.url, runtime]) try { return createRequire(from)(name); } catch (error) { if (error.code !== 'MODULE_NOT_FOUND') throw error; } throw new Error(`找不到套件 ${name}，安裝位置見 README.md 的「執行環境」`); };
export const sharp = load('sharp');
const { chromium } = load('playwright-core');
export const viewerFolder = path.join(os.homedir(), '.cache/jet-diagram-tools/drawio-33.0.7');
export async function open(html, mounts = {}, scale = 2) {
  const server = http.createServer(async (request, response) => {
    const url = decodeURIComponent(new URL(request.url, 'http://x').pathname);
    if (url === '/') { response.setHeader('content-type', 'text/html; charset=utf-8'); return response.end(html); }
    for (const [prefix, root] of Object.entries(mounts)) if (url.startsWith(prefix)) {
      const file = path.resolve(root, '.' + url.slice(prefix.length - 1));
      if (!file.startsWith(path.resolve(root) + path.sep)) break;
      try { const body = await fs.readFile(file); response.setHeader('content-type', 'text/javascript'); return response.end(body); } catch { break; }
    }
    response.statusCode = 404; response.end();
  });
  await new Promise(done => server.listen(0, '127.0.0.1', done));
  const base = `http://127.0.0.1:${server.address().port}/`;
  const browser = await chromium.launch({ channel: 'msedge', headless: true });
  const context = await browser.newContext({ deviceScaleFactor: scale, viewport: { width: 1600, height: 1200 } });
  await context.route('**/*', route => /^(data|blob):/.test(route.request().url()) || route.request().url().startsWith(base) ? route.continue() : route.abort());
  const page = await context.newPage();
  await page.goto(base);
  return { page, close: async () => { await browser.close(); server.close(); } };
}
