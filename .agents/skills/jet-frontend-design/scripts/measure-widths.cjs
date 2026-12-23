'use strict';
// 在真正的瀏覽器裡量兩件事：表格看得到的寬度有沒有小於第一欄需要的寬度，文字看得到的寬度有沒有小於兩個字。
// 函式沒有引用外面的變數，可以原樣交給 page.evaluate 或 WebView2 執行。兩份清單都是空的，就代表沒有找到問題。
module.exports = function measureWidths() {
  const tables = [], texts = [], narrowTables = new Set();
  const shown = element => element.checkVisibility({ checkOpacity: true, checkVisibilityCSS: true });
  const nameOf = element => element.tagName.toLowerCase() + [...element.classList].slice(0, 2).map(name => '.' + name).join('');

  // 從元素往外找會裁掉內容的祖先，算出最後看得到多寬。能左右捲動的容器捲一下就看得到其他內容，所以只受容器本身的寬度限制。
  // 高度是 0 或 1 像素的祖先是收合的區塊，或只給螢幕報讀念的字，回傳 null 表示不必量。
  function visibleWidth(element, left, right) {
    for (let e = element; e && e !== document.body; e = e.parentElement) {
      const style = getComputedStyle(e);
      if (style.overflowX === 'visible' || style.display === 'inline' || style.display === 'contents') continue;
      if (e.clientHeight <= 1) return null;
      const start = e.getBoundingClientRect().left + e.clientLeft, end = start + e.clientWidth;
      const scrolls = /auto|scroll/.test(style.overflowX) && e.scrollWidth > e.clientWidth;
      [left, right] = scrolls ? [start, Math.min(end, start + right - left)] : [Math.max(left, start), Math.min(right, end)];
    }
    return Math.max(0, right - left);
  }

  for (const table of document.querySelectorAll('table')) {
    // 佔滿整列的分組標題不是第一欄，跳過它找第一個只佔一欄的格子。
    const first = [...table.rows].map(row => row.cells[0]).find(cell => cell && cell.colSpan === 1);
    if (!first || !shown(table)) continue;
    // 表格被寫死成很窄時第一欄也跟著變窄，所以欄名另外看文字實際需要的寬度。資料格的長文字本來就會用省略號收尾，不這樣算。
    const needed = Math.max(first.offsetWidth, first.tagName === 'TH' ? first.scrollWidth : 0);
    const box = table.getBoundingClientRect(), visible = visibleWidth(table, box.left, box.right);
    if (visible !== null && visible + 1 < needed) {
      narrowTables.add(table);
      tables.push({ where: `${nameOf(table.parentElement)} ${nameOf(table)}`, text: first.textContent.trim(), visible: Math.round(visible), needed });
    }
  }

  const range = document.createRange(), walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
  while (walker.nextNode()) {
    const element = walker.currentNode.parentElement, text = walker.currentNode.nodeValue.trim();
    // 整張表都被擠扁時只列表格，不再把裡面的字逐格列一次。
    if (text.length < 2 || !shown(element) || narrowTables.has(element.closest('table'))) continue;
    const style = getComputedStyle(element);
    if (style.writingMode !== 'horizontal-tb') continue;
    range.selectNodeContents(walker.currentNode);
    const twoCharacters = 2 * parseFloat(style.fontSize);
    // 每一行各有一個方框，寬度加起來就是整段字排成一行的寬度。本來就不到兩個字寬的短字，例如「12」，不算被擠扁。
    const oneLine = [...range.getClientRects()].reduce((sum, line) => sum + line.width, 0);
    if (oneLine < twoCharacters) continue;
    const box = range.getBoundingClientRect(), visible = visibleWidth(element, box.left, box.right);
    if (visible !== null && visible + 0.5 < twoCharacters) {
      texts.push({ where: nameOf(element), text: text.slice(0, 20), visible: Math.round(visible), needed: Math.round(twoCharacters) });
    }
  }
  return { tables, texts };
};
