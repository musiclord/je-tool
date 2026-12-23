'use strict';
// 這個資料夾裡的腳本共用的兩件事：讀命令列參數，以及尋找這台電腦已經有的 playwright-core。
// 儲存庫沒有安裝 playwright-core，找不到時停下來說明，不自行下載。
const fs = require('node:fs');
const path = require('node:path');

function parseArgs(argv) {
  const options = {};
  for (const arg of argv) {
    const match = /^--([a-z-]+)(?:=(.*))?$/.exec(arg);
    if (!match) throw new Error(`Unknown argument: ${arg}`);
    options[match[1]] = match[2] === undefined ? true : match[2];
  }
  return options;
}

function findPlaywrightCore() {
  const isPackage = dir => fs.existsSync(path.join(dir, 'package.json'));
  const fromEnv = process.env.JET_PLAYWRIGHT_CORE;
  if (fromEnv) {
    if (!isPackage(fromEnv)) throw new Error(`JET_PLAYWRIGHT_CORE has no package.json: ${fromEnv}`);
    return fromEnv;
  }
  const npxRoot = path.join(process.env.LOCALAPPDATA || '', 'npm-cache', '_npx');
  const fromNpx = (fs.existsSync(npxRoot) ? fs.readdirSync(npxRoot) : [])
    .map(name => path.join(npxRoot, name, 'node_modules', 'playwright-core'))
    .filter(isPackage)
    .sort((a, b) => fs.statSync(b).mtimeMs - fs.statSync(a).mtimeMs);
  const fromCodex = path.join(process.env.USERPROFILE || '', '.cache', 'codex-runtimes', 'codex-primary-runtime',
    'dependencies', 'node', 'node_modules', 'playwright-core');
  const found = [...fromNpx, fromCodex].find(isPackage);
  if (!found) {
    throw new Error('playwright-core not found. Set JET_PLAYWRIGHT_CORE to an existing playwright-core folder; ' +
      'ask the user before installing anything.');
  }
  return found;
}

// 截圖前蓋掉不要拍到的東西。頁面的內容安全原則不套用插進去的 <style>，改用樣式表物件就不必放寬設定，
// 工具也仍然看得到頁面自己違反設定的錯誤。
const addPageStyle = (page, css) => page.evaluate(text => {
  const sheet = new CSSStyleSheet();
  sheet.replaceSync(text);
  document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
}, css);

module.exports = { parseArgs, findPlaywrightCore, addPageStyle };
