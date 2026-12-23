// 循序圖：只畫按下「執行驗證」後的一個請求。交易框只涵蓋 jet.db，框裡的步驟全部成功才會存進資料庫。
export const view = { title: '資料驗證循序圖', w: 804, h: 533 };
export function draw(v) {
  // 步驟之間留得比標籤到線的距離寬，才看得出標籤屬於哪一條線。
  const Y = y => Math.round((88 + (y - 82) * 1.2) * 2) / 2, H = (y, h) => Y(y + h) - Y(y), app = 352, near = { x: app + 90 };
  v.sequence('validate', [['user', 17], ['frontend', 100, 112], ['bridge', 226, 112], ['app', app, 112], ['auditcore', 492, 112], ['persistence', 620, 124], ['boundary.case', 748, 112]], 24, {
    bottom: Y(436),
    active: [['frontend', 82, 430], ['bridge', 94, 430], ['app', 126, 394], ['persistence', 142, 150], ['auditcore', 158, 166], ['persistence', 174, 346], ['auditcore', 214, 222], ['boundary.case', 230, 246], ['app', 270, 302, 4], ['auditcore', 286, 294], ['boundary.case', 318, 323], ['persistence', 362, 382], ['boundary.case', 378, 384], ['persistence', 410, 418]].map(([id, a, b, dx]) => [id, Y(a), Y(b), dx]),
    frames: [['tx', 'transaction', '失敗時 jet.db 全部復原', app - 62, 181, 514, 147, 56, 14], ['loop', 'loop', '各項查詢', app + 14, 197, 430, 55, 30, 6]].map(([id, tag, cond, x, y, w, h, tw, gap]) => [id, tag, cond, x, Y(y), w, H(y, h), tw, gap]),
    rows: [['press', 82, { edgeA: 0, x: 58 }], ['request', 94], ['lock', 100], ['dispatch', 126], ['read-state', 142, near], ['plan', 158], ['execute', 174, { x: 423 }], ['get-sql', 214], ['run-sql', 230], ['rows', 246], ['judge-request', 270, { ...near, edgeB: 7 / 3 }], ['judge', 286, { edgeA: 7 / 3 }], ['record', 302, { x: 422, edgeA: 7 / 3 }], ['commit', 318], ['saved', 346, near], ['advance', 362, near], ['write-settings', 378], ['done', 394], ['checkpoint', 410, { x: 322 }], ['response', 430]].map(([id, y, m]) => [id, Y(y), m]),
  });
  v.legend(0, Y(436) + 13, [[['component', 'JET 元件'], ['storage', '資料夾'], ['sync', '呼叫並等待'], ['async', '非同步訊息'], ['reply', '回覆']]]);
}
