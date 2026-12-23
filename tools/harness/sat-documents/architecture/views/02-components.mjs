// 元件圖：只畫程式之間的相依與介面實作，箭頭由使用方指向被使用方。起點或終點在一層外框上的線，代表整層的相依。
export const view = { title: '元件圖', w: 720, h: 541 };
export function draw(v) {
  const W = 136, H = 68, X = [48, 226, 404], C = X.map(x => x + W / 2), G = [205, 383], Y = [50, 178, 316, 440], top = i => Y[i] - 20, LH = 96, mid = i => Y[i] + H / 2;
  v.bound('boundary.host', 40, top(0), 330, LH); v.bound('boundary.presentation', 396, top(0), 324, LH); v.bound('boundary.application', 40, top(1), 508, LH); v.bound('boundary.domain', 40, top(2), 508, LH); v.bound('boundary.infrastructure', 40, top(3), 508, LH);
  v.node('composition-root', X[0], Y[0], W, H); v.node('host', X[1], Y[0], W, H); v.node('bridge', X[2], Y[0], W, H); v.node('frontend', 606, Y[0], 106, H);
  v.node('app-ports', X[1], Y[1], W, H); v.node('app', X[2], Y[1], W, H);
  v.node('data-ports', X[0], Y[2], W, H); v.node('domain', X[1], Y[2], W, H); v.node('auditcore', X[2], Y[2], W, H);
  v.node('diagnostics', X[0], Y[3], W, H); v.node('fileio', X[1], Y[3], W, H); v.node('persistence', X[2], Y[3], W, H);
  v.node('db', 624, Y[2], 96, H);
  v.link('host.uses.composition-root', ['host', 'l'], ['composition-root', 'r'], { label: { x: G[0], y: mid(0) - 14, a: 'middle' } });
  v.link('host.uses.bridge', ['host', 'r'], ['bridge', 'l'], { label: { x: G[1], y: mid(0) - 14, a: 'middle' } });
  v.link('frontend.requests.bridge', ['frontend', 'l'], ['bridge', 'r'], { label: { x: 573, y: mid(0) - 25, a: 'middle' } });
  v.link('host.implements.app-ports', ['host', 'b', 262], ['app-ports', 't', 262], { label: { x: 257, y: 135, a: 'end' } });
  v.link('bridge.implements.app-ports', ['bridge', 'b', 432], ['app-ports', 't', 330], { via: [[432, 149], [330, 149]], label: { x: 381, y: 135, a: 'middle' } });
  v.link('bridge.uses.app', ['bridge', 'b'], ['app', 't'], { label: { x: C[2] + 5, y: 130 } });
  v.link('app.uses.app-ports', ['app', 'l'], ['app-ports', 'r'], { label: { x: G[1], y: mid(1) - 14, a: 'middle' } });
  v.link('app.uses.data-ports', ['app', 'b', 420], ['data-ports', 't'], { via: [[420, 262], [C[0], 262]], label: { x: C[0] + 6, y: 277 } });
  v.link('app.uses.domain', ['app', 'b', 440], ['domain', 't'], { via: [[440, 272], [C[1], 272]], label: { x: C[1] + 6, y: 277 } });
  v.link('app.uses.auditcore', ['app', 'b'], ['auditcore', 't'], { label: { x: C[2] + 5, y: 266 } });
  v.link('auditcore.uses.domain', ['auditcore', 'l'], ['domain', 'r'], { label: { x: G[1], y: mid(2) - 14, a: 'middle' } });
  v.link('auditcore.names.schema', ['auditcore', 'r'], ['db', 'l'], { label: { x: 586, y: mid(2) - 14, a: 'middle' } });
  v.link('infrastructure.implements.data-ports', ['boundary.infrastructure', 't', C[0]], ['data-ports', 'b'], { label: { x: C[0] + 5, y: 399 } });
  v.link('infrastructure.uses.domain', ['boundary.infrastructure', 't', C[1]], ['domain', 'b'], { label: { x: C[1] + 5, y: 399 } });
  v.link('infrastructure.uses.auditcore', ['boundary.infrastructure', 't', C[2]], ['auditcore', 'b'], { label: { x: C[2] + 5, y: 399 } });
  v.link('persistence.reads.db', ['persistence', 'r'], ['db', 'b'], { via: [[672, mid(3)]], label: { x: 667, y: mid(3) - 14, a: 'end' } });
  v.link('bridge.uses.domain', ['bridge', 'r', 104], ['boundary.domain', 'r', 332], { via: [[558, 104], [558, 332]], label: { x: 564, y: 198 } });
  v.link('composition-root.assembles.bridge', ['composition-root', 't', 160], ['bridge', 't', 512], { via: [[160, 20], [512, 20]], label: { x: 336, y: 6, a: 'middle' } });
  const trunk = (id, to, y, label) => v.link(id, ['composition-root', 'l'], [to, 'l', y], { via: [[14, mid(0)], [14, y]], label, join: 'trunk' });
  trunk('composition-root.assembles.application', 'boundary.application', mid(1), { x: 20, y: 135 }); trunk('composition-root.assembles.domain', 'boundary.domain', mid(2), null); trunk('composition-root.assembles.infrastructure', 'boundary.infrastructure', mid(3), null);
  v.legend(40, 532, [[['component', 'JET 元件'], ['interface', '介面'], ['database', '資料庫'], ['depend', '相依'], ['realize', '實作介面'], ['couple', '透過 SQL']]], { gap: 18 });
}
