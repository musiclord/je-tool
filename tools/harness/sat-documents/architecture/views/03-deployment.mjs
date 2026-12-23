// 部署圖：畫執行時的程序、檔案和位置。每個方塊寫名稱和一行最關鍵的資訊，其餘細節留在系統架構圖和技術文件。
// one 寫職責或內容，tech 寫格式或技術，取代模型裡的那幾行。
export const view = { title: '部署圖', w: 684, h: 380 };
export function draw(v) {
  const one = line => ({ tech: null, desc: line }), tech = line => ({ tech: line, desc: null }), P = 206, PW = 152, Q = 434, W = 238, I = 171, M = 396, F = 38;
  const folder = { align: 'middle', valign: 'middle', second: 'desc' };
  v.bound('boundary.computer', 0, 30, 684, 320);
  v.node('sources', 12, 54, 124, F, tech('.xlsx、.csv、.accdb 等')); v.node('ace', 12, 102, 124, F, one('讀取 Access 檔'));
  v.bound('boundary.install', 12, 152, 124, 178); v.node('file.exe', 20, 174, 108, F, one('內含 .NET 與 SQLite')); v.node('file.templates', 20, 228, 108, F, one('報告與底稿等範本')); v.node('file.web', 20, 282, 108, F, tech('HTML、CSS、JavaScript'));
  v.node('boundary.exe', P, 54, PW, 206, { desc: '匯入、驗證、篩選與匯出' }); v.node('webview2', P, 292, PW, 46, { tech: 'Browser process、Renderer process', desc: '顯示操作畫面' });
  v.bound('boundary.case', Q, 54, W, 128, { tailText: [v.el('boundary.case').tech, v.el('boundary.case').at].join('，') }); v.node('db', Q + 8, 76, 106, 50); v.node('outputs', Q + 124, 76, 106, 50, tech('.xlsx')); v.node('file.settings', Q + 8, 134, 106, 40, one('案件設定')); v.node('file.records', Q + 124, 134, 106, 40, one('處理經過'));
  v.bound('boundary.temp', Q, 200, W, F, folder); v.bound('boundary.local', Q, 292, W, 46, folder);
  v.link('sources.flow.exe', ['sources', 'r'], ['boundary.exe', 'l', 73], { label: { x: I, y: 59, a: 'middle' } });
  v.link('exe.opens.ace', ['boundary.exe', 'l', 121], ['ace', 'r'], { label: { x: I, y: 107, a: 'middle' } });
  v.link('exe-file.starts.exe', ['file.exe', 'r'], ['boundary.exe', 'l', 193], { label: { x: I, y: 179, a: 'middle' } });
  v.link('templates.flow.exe', ['file.templates', 'r'], ['boundary.exe', 'l', 247], { label: { x: I, y: 233, a: 'middle' } });
  v.link('web.flow.webview2', ['file.web', 'r', 306], ['webview2', 'l', 306], { label: { x: I, y: 292, a: 'middle' } });
  v.link('exe.starts.webview2', ['boundary.exe', 'b', P + 36], ['webview2', 't', P + 36], { label: { x: P + 31, y: 270, a: 'end' } });
  v.link('webview2.exchanges.exe', ['webview2', 't', P + 68], ['boundary.exe', 'b', P + 68], { label: { x: P + 73, y: 270 } });
  v.link('exe.stores.case', ['boundary.exe', 'r', 114], ['boundary.case', 'l', 114], { label: { x: M, y: 100, a: 'middle' } });
  v.link('exe.spools.temp', ['boundary.exe', 'r', 219], ['boundary.temp', 'l', 219], { label: { x: M, y: 205, a: 'middle' } });
  v.link('exe.writes.logs', ['boundary.exe', 'r', 248], ['boundary.local', 't', 554], { via: [[554, 248]], label: { x: 559, y: 264 } });
  v.link('webview2.stores.data', ['webview2', 'r', 311], ['boundary.local', 'l', 311], { label: { x: M, y: 297, a: 'middle' } });
  v.legend(0, 372, [[['component', 'JET 元件'], ['platform', '外部軟體'], ['file', '檔案'], ['database', '資料庫'], ['storage', '資料夾'], ['call', '呼叫或訊息'], ['data', '資料流向']]], { gap: 16 });
}
