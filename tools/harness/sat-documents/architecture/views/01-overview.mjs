// 系統架構圖：上方是使用者與前端，中間是 JET.exe，右側是案件資料夾，下方是其他外部軟體與來源檔。
// 這張圖會放進直式的技術文件，fit 是內文寬度（點），畫布依這個寬度排版。
export const view = { title: '系統架構圖', w: 482, h: 588, fit: 451 };
export function draw(v) {
  const o = { sub: 8.9 }, N = 120, A = 30, B = 192, S = 360, R1 = 246, H1 = 52, R2 = 344, H2 = 88, R3 = 488, H3 = 64, G = 340;
  v.bound('boundary.computer', 0, 60, 482, 502); v.bound('boundary.jet', 8, 78, 320, 370); v.bound('boundary.webview', 16, 96, 304, 76); v.bound('boundary.exe', 16, 212, 304, 228, { tail: 'tech', align: 'end', ...o }); v.bound('boundary.case', 352, 212, 122, 228, { tail: 'tech', second: 'at', ...o });
  v.node('user', 150, 2, 20, 38); v.node('frontend', A, 116, 282, 48, o); v.node('webview2', 356, 116, 118, 48, o);
  v.node('shell', A, R1, N, H1, o); v.node('app', B, R1, N, H1, o); v.node('rules', A, R2, N, H2, o); v.node('infra', B, R2, N, H2, o); v.node('outputs', S, R1, 106, H1, o); v.node('db', S, R2, 106, H2, o);
  v.node('windows', 16, R3, N, H3, o); v.node('sources', 176, R3, N, H3, o); v.node('ace', 348, R3, 126, H3, o);
  v.link('user.operates.frontend', ['user', 'r', 21], ['frontend', 't', 210], { via: [[210, 21]], label: { x: 190, y: 7, a: 'middle' } });
  v.link('webview2.runs.frontend', ['webview2', 'l'], ['frontend', 'r'], { label: { x: G, y: 126, a: 'middle' } });
  v.link('frontend.requests.shell', ['frontend', 'b', 80], ['shell', 't', 80], { label: { x: 75, y: 181, a: 'end' } });
  v.link('shell.replies.frontend', ['shell', 't', 104], ['frontend', 'b', 104], { label: { x: 109, y: 181 } });
  v.link('shell.dispatches.app', ['shell', 'r'], ['app', 'l'], { label: { x: 171, y: 258, a: 'middle' } });
  v.link('app.applies.rules', ['app', 'b', 212], ['rules', 't'], { via: [[212, 318], [90, 318]], label: { x: 96, y: 322 } });
  v.link('app.uses.infra', ['app', 'b', 262], ['infra', 't', 262], { label: { x: 267, y: 315 } });
  v.link('infra.gets-sql.rules', ['infra', 'l'], ['rules', 'r'], { label: { x: 171, y: 374, a: 'middle' } });
  v.link('infra.writes.outputs', ['infra', 'r', 358], ['outputs', 'l'], { via: [[G, 358], [G, 272]], label: { x: G, y: 258, a: 'middle' } });
  v.link('infra.stores.db', ['infra', 'r', 408], ['db', 'l', 408], { label: { x: G, y: 394, a: 'middle' } });
  v.link('shell.asks.windows', ['shell', 'l'], ['windows', 't'], { via: [[23, 272], [23, 462], [76, 462]], label: { x: 82, y: 463 } });
  v.link('sources.flow.infra', ['sources', 't', 236], ['infra', 'b', 236], { label: { x: 242, y: 463 } });
  v.link('infra.opens.ace', ['infra', 'b', 288], ['ace', 't'], { via: [[288, 469], [411, 469]], label: { x: 350, y: 455, a: 'middle' } });
  v.legend(0, 580, [[['component', 'JET 元件'], ['platform', '外部軟體'], ['file', '檔案'], ['database', '資料庫'], ['call', '呼叫或訊息'], ['data', '資料流向']]], { gap: 13 });
}
