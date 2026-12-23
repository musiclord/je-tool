// 架構圖的繪圖基礎。同一份圖元同時輸出 SVG（原生文字）與可編輯的 draw.io 檔，並檢查版面。
// 座標單位是點，畫布就是印出來的大小，所以字級等於列印後的字級。
export const C = { ink: '#25303B', sub: '#45515D', line: '#34475A', jet: '#3C5C7C', jetFill: '#E6EEF6', sysFill: '#F5F8FB', plat: '#747E88', platFill: '#D6DADF', store: '#5C7A6E', storeFill: '#EDF3F0', paper: '#FFFFFF' };
export const FONT = { css: "'Segoe UI','Microsoft JhengHei',sans-serif", drawio: 'Segoe UI,Microsoft JhengHei' };
export const SIZE = { title: 15, name: 10.5, body: 9, label: 9, min: 8 };
const esc = s => String(s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
const n2 = v => +(+v).toFixed(2);
// 文字行：{ t, size, bold, color, lh }。
export const L = (t, o = {}) => ({ t, size: SIZE.body, bold: false, color: C.ink, lh: Math.round((o.size ?? SIZE.body) * 1.32 * 2) / 2, ...o });
export class Scene {
  constructor(o) { Object.assign(this, { m: 6, ...o }); this.items = []; this.W = this.w + 2 * this.m; this.H = this.h + 2 * this.m; }
  // 外框或節點。role：boundary、node、mark（圖例與裝飾，不做碰撞檢查）。
  box(id, o) { const b = { type: 'box', id, role: 'node', shape: 'rect', fill: C.paper, stroke: C.line, sw: 0.9, lines: [], align: 'middle', valign: 'middle', padX: 6, padY: 5, ...o }; b.r = b.x + b.w; b.b = b.y + b.h; b.cx = b.x + b.w / 2; b.cy = b.y + b.h / 2; this.items.push(b); return b; }
  // 線。pts 是實際轉折點，source 與 target 是兩端的節點。end/start：block、open、hollow、dot、none。
  line(id, o) { const l = { type: 'line', id, role: 'link', stroke: C.line, sw: 1.1, end: 'block', start: 'none', ...o }; this.items.push(l); if (l.label) this.text(id + '.label', { role: 'label', of: id, ...l.label }); return l; }
  // 獨立文字。a：start、middle、end；y 是第一行的上緣。
  text(id, o) { const t = { type: 'text', id, role: 'text', a: 'start', ...o }; t.lines = [].concat(t.lines).map(q => typeof q === 'string' ? L(q) : q); this.items.push(t); return t; }
  get texts() { return this.items.flatMap(i => (i.lines ?? []).flatMap(l => l.tail ? [l, l.tail] : [l])); }
  // 標題後面的技術說明用 tail 接在同一行，寬度一起算。
  measure(widths) { const T = this.texts; T.forEach((l, i) => { l.w = widths[i]; }); for (const l of T) if (l.tail) { l.own = l.w; l.w += 4 + l.tail.w; } }
  // 每個文字區塊的範圍。
  area(i) {
    const h = i.lines.reduce((s, l) => s + l.lh, 0), w = Math.max(0, ...i.lines.map(l => l.w ?? 0));
    if (i.type === 'text') { const x = i.a === 'start' ? i.x : i.a === 'end' ? i.x - w : i.x - w / 2; return { x, y: i.y, r: x + w, b: i.y + h, w, h }; }
    const top = i.shape === 'cylinder' ? 7 : 0, under = i.shape === 'actor', y = under ? i.b + 2 : i.valign === 'top' ? i.y + i.padY : i.valign === 'bottom' ? i.b - i.padY - h : i.y + top + (i.h - top - h) / 2;
    const x = i.align === 'start' ? i.x + i.padX : i.align === 'end' ? i.r - i.padX - w : i.cx - w / 2; return { x, y, r: x + w, b: y + h, w, h };
  }
  svg() {
    const out = [], txt = i => { const a = this.area(i), anchor = i.type === 'text' ? i.a : i.align, ax = i.type === 'text' ? i.x : anchor === 'start' ? i.x + i.padX : anchor === 'end' ? i.r - i.padX : i.cx; let y = a.y; return i.lines.map(l => { const base = y + l.lh / 2 + l.size * 0.35; y += l.lh; return `<text x="${n2(ax)}" y="${n2(base)}" text-anchor="${anchor}" font-size="${l.size}"${l.bold ? ' font-weight="700"' : ''} fill="${l.color}">${esc(l.t)}${l.tail ? `<tspan dx="4" font-size="${l.tail.size}" font-weight="400" fill="${l.tail.color}">${esc(l.tail.t)}</tspan>` : ''}</text>`; }).join(''); };
    const stroke = (i, f) => `fill="${f ?? i.fill}" stroke="${i.stroke}" stroke-width="${i.sw}"${i.dash ? ` stroke-dasharray="${i.dash}"` : ''}`;
    const shape = i => {
      const { x, y, w, h } = i, r = x + w, b = y + h;
      if (i.shape === 'none') return '';
      if (i.shape === 'cylinder') { const k = 4; return `<path d="M${x} ${y + k}A${w / 2} ${k} 0 0 1 ${r} ${y + k}V${b - k}A${w / 2} ${k} 0 0 1 ${x} ${b - k}Z" ${stroke(i)}/><path d="M${x} ${y + k}A${w / 2} ${k} 0 0 0 ${r} ${y + k}" ${stroke(i, 'none')}/>`; }
      if (i.shape === 'file') { const k = 7; return `<path d="M${x} ${y}H${r - k}L${r} ${y + k}V${b}H${x}Z" ${stroke(i)}/><path d="M${r - k} ${y}V${y + k}H${r}" ${stroke(i, 'none')}/>`; }
      if (i.shape === 'actor') { const c = x + w / 2; return `<g fill="none" stroke="${i.stroke}" stroke-width="${i.sw}"><ellipse cx="${c}" cy="${n2(y + h / 8)}" rx="${n2(w / 4)}" ry="${n2(h / 8)}" fill="${i.fill}"/><path d="M${c} ${n2(y + h / 4)}V${n2(y + h * 2 / 3)}M${x} ${n2(y + h / 3)}H${r}M${c} ${n2(y + h * 2 / 3)}L${x} ${b}M${c} ${n2(y + h * 2 / 3)}L${r} ${b}"/></g>`; }
      return `<rect x="${x}" y="${y}" width="${w}" height="${h}" ${stroke(i)}/>`;
    };
    const head = (p, q, kind, l) => { // p 是端點，q 是前一點
      const d = Math.hypot(p[0] - q[0], p[1] - q[1]) || 1, ux = (p[0] - q[0]) / d, uy = (p[1] - q[1]) / d, at = (back, side) => `${n2(p[0] - ux * back - uy * side)},${n2(p[1] - uy * back + ux * side)}`;
      const big = l.sw > 1.4; if (kind === 'block') return `<polygon points="${at(0, 0)} ${at(big ? 8 : 7, big ? 3.6 : 3)} ${at(big ? 8 : 7, big ? -3.6 : -3)}" fill="${l.stroke}"/>`;
      if (kind === 'hollow') return `<polygon points="${at(0, 0)} ${at(9, 4.2)} ${at(9, -4.2)}" fill="#FFFFFF" stroke="${l.stroke}" stroke-width="${l.sw}"/>`;
      if (kind === 'open') return `<polyline points="${at(6.5, 3.2)} ${at(0, 0)} ${at(6.5, -3.2)}" fill="none" stroke="${l.stroke}" stroke-width="${l.sw}"/>`;
      if (kind === 'dot') return `<circle cx="${n2(p[0] - ux * -0)}" cy="${n2(p[1])}" r="2.3" fill="${l.stroke}"/>`;
      return '';
    };
    const cut = { block: 6, hollow: 9, open: 0.5, dot: 0, none: 0 };
    for (const i of this.items) {
      if (i.type === 'box') out.push(`<g id="${esc(i.id)}">${shape(i)}${txt(i)}</g>`);
      else if (i.type === 'text') { const a = this.area(i); out.push(`<g id="${esc(i.id)}">${i.bg ? `<rect x="${n2(a.x - 1)}" y="${n2(a.y)}" width="${n2(a.w + 2)}" height="${n2(a.h - 1.5)}" fill="#FFFFFF"/>` : ''}${txt(i)}</g>`); }
      else {
        const p = i.pts.map(q => [...q]), pull = (e, f, k) => { const d = Math.hypot(e[0] - f[0], e[1] - f[1]) || 1; e[0] -= (e[0] - f[0]) / d * k; e[1] -= (e[1] - f[1]) / d * k; };
        const a = i.pts[0], b = i.pts.at(-1); pull(p.at(-1), i.pts.at(-2), cut[i.end]); pull(p[0], i.pts[1], cut[i.start]);
        out.push(`<g id="${esc(i.id)}"><polyline points="${p.map(q => q.map(n2).join(',')).join(' ')}" fill="none" stroke="${i.stroke}" stroke-width="${i.sw}"${i.dash ? ` stroke-dasharray="${i.dash}"` : ''}/>${head(b, i.pts.at(-2), i.end, i)}${head(a, i.pts[1], i.start, i)}</g>`);
      }
    }
    return `<svg xmlns="http://www.w3.org/2000/svg" width="${this.W}pt" height="${this.H}pt" viewBox="${-this.m} ${-this.m} ${this.W} ${this.H}" font-family="${FONT.css}"><title>${esc(this.title)}</title><rect x="${-this.m}" y="${-this.m}" width="${this.W}" height="${this.H}" fill="#FFFFFF"/>${out.join('\n')}</svg>`;
  }
  // draw.io：線接在節點上，移動節點時線會跟著走。id 就是模型裡的代號。
  drawio() {
    const M = this.m, st = o => Object.entries(o).filter(([, v]) => v !== undefined && v !== null).map(([k, v]) => `${k}=${v}`).join(';') + ';', boxes = new Map(this.items.filter(i => i.type === 'box').map(i => [i.id, i]));
    const html = ls => ls.map(l => `<div style="font-size:${l.size}px;line-height:${l.lh}px;color:${l.color};white-space:nowrap">${l.bold ? `<b>${esc(l.t)}</b>` : esc(l.t)}${l.tail ? `<span style="font-size:${l.tail.size}px;color:${l.tail.color};margin-left:4px">${esc(l.tail.t)}</span>` : ''}</div>`).join('');
    const al = { start: 'left', middle: 'center', end: 'right' }, cells = [];
    for (const i of this.items) {
      if (i.type === 'box') {
        const sh = { rect: {}, none: { strokeColor: 'none', fillColor: 'none' }, cylinder: { shape: 'cylinder3', size: 4, boundedLbl: 1, backgroundOutline: 1 }, file: { shape: 'note', size: 7, backgroundOutline: 1, darkOpacity: 0 }, actor: { shape: 'umlActor', verticalLabelPosition: 'bottom', verticalAlign: 'top', spacingTop: -3 } }[i.shape];
        cells.push(`<mxCell id="${esc(i.id)}" value="${esc(html(i.lines))}" style="${esc(st({ html: 1, rounded: 0, whiteSpace: 'nowrap', fillColor: i.fill, strokeColor: i.stroke, strokeWidth: i.sw, dashed: i.dash ? 1 : 0, dashPattern: i.dash ? i.dash.replace(/,/g, ' ') : null, fixDash: i.dash ? 1 : null, fontFamily: FONT.drawio, align: al[i.align], verticalAlign: i.valign, spacing: 0, spacingLeft: i.align === 'start' ? i.padX : null, spacingRight: i.align === 'end' ? i.padX : null, spacingTop: i.valign === 'top' ? i.padY - 5 : i.shape === 'cylinder' ? -1 : null, spacingBottom: i.valign === 'bottom' ? i.padY - 1 : null, ...sh }))}" vertex="1" parent="1"><mxGeometry x="${i.x + M}" y="${i.y + M}" width="${i.w}" height="${i.h}" as="geometry"/></mxCell>`);
      } else if (i.type === 'text') {
        const a = this.area(i); cells.push(`<mxCell id="${esc(i.id)}" value="${esc(html(i.lines))}" style="${esc(st({ html: 1, fillColor: i.bg ? '#FFFFFF' : 'none', strokeColor: 'none', fontFamily: FONT.drawio, align: al[i.a], verticalAlign: 'top', spacing: 0, spacingTop: -5, whiteSpace: 'nowrap' }))}" vertex="1" parent="1"><mxGeometry x="${n2(a.x + M)}" y="${n2(a.y + M)}" width="${n2(a.w)}" height="${n2(i.bg ? a.h - 1.5 : a.h)}" as="geometry"/></mxCell>`);
      } else {
        const arrow = k => ({ block: ['block', 1, 5], hollow: ['block', 0, 7], open: ['open', 0, 5], dot: ['oval', 1, 3.5], none: ['none', 0, 0] })[k], thin = i.sw > 1.4 ? 1.4 : 0, [ea, ef, es] = arrow(i.end), [sa, sf, ss] = arrow(i.start), S = boxes.get(i.source), T = boxes.get(i.target);
        const port = (b, q, k) => b ? { [k + 'X']: +((q[0] - b.x) / b.w).toFixed(5), [k + 'Y']: +((q[1] - b.y) / b.h).toFixed(5), [k + 'Dx']: 0, [k + 'Dy']: 0, [k + 'Perimeter']: 0 } : {};
        const a = i.pts[0], b = i.pts.at(-1), mid = i.pts.slice(1, -1);
        cells.push(`<mxCell id="${esc(i.id)}" value="" style="${esc(st({ html: 1, edgeStyle: S && T && !i.plain ? 'orthogonalEdgeStyle' : 'none', rounded: 0, strokeColor: i.stroke, strokeWidth: i.sw, dashed: i.dash ? 1 : 0, dashPattern: i.dash ? i.dash.replace(/,/g, ' ') : null, fixDash: i.dash ? 1 : null, endArrow: ea, endFill: ef, endSize: es - thin, startArrow: sa, startFill: sf, startSize: ss - thin, ...port(S, a, 'exit'), ...port(T, b, 'entry') }))}" edge="1" parent="1"${S ? ` source="${esc(S.id)}"` : ''}${T ? ` target="${esc(T.id)}"` : ''}><mxGeometry relative="1" as="geometry">${S ? '' : `<mxPoint x="${a[0] + M}" y="${a[1] + M}" as="sourcePoint"/>`}${T ? '' : `<mxPoint x="${b[0] + M}" y="${b[1] + M}" as="targetPoint"/>`}${mid.length ? `<Array as="points">${mid.map(q => `<mxPoint x="${q[0] + M}" y="${q[1] + M}"/>`).join('')}</Array>` : ''}</mxGeometry></mxCell>`);
      }
    }
    return `<diagram id="${esc(this.id)}" name="${esc(this.title)}"><mxGraphModel grid="1" gridSize="2" page="1" pageScale="1" pageWidth="${this.W}" pageHeight="${this.H}" background="#ffffff" math="0" shadow="0"><root><mxCell id="0"/><mxCell id="1" parent="0"/>${cells.join('')}</root></mxGraphModel></diagram>`;
  }
  // 版面檢查。回傳問題清單，沒有問題時是空的。
  check() {
    const bad = [], box = this.items.filter(i => i.type === 'box'), nodes = box.filter(i => i.role === 'node'), bounds = box.filter(i => i.role === 'boundary'), lines = this.items.filter(i => i.type === 'line' && i.role === 'link'), free = this.items.filter(i => i.type === 'text' && i.role !== 'mark');
    const hit = (a, b, g = 0) => a.x < b.r + g && b.x < a.r + g && a.y < b.b + g && b.y < a.b + g, segs = l => l.pts.slice(1).map((q, i) => ({ l, x: Math.min(q[0], l.pts[i][0]), r: Math.max(q[0], l.pts[i][0]), y: Math.min(q[1], l.pts[i][1]), b: Math.max(q[1], l.pts[i][1]), v: q[0] === l.pts[i][0], first: i === 0, last: i === l.pts.length - 2 }));
    for (const i of this.items) for (const l of i.lines ?? []) if (l.size < SIZE.min) bad.push(`字太小 ${l.size} ${l.t}`);
    for (const i of box) if (i.lines.length && i.shape !== 'actor') { const a = this.area(i), m = i.role === 'mark' ? 0 : 4; if (a.w > i.w - 2 * m || a.h > i.h - (i.role === 'boundary' ? 0 : i.role === 'mark' ? 2 : 6)) bad.push(`文字超出方塊 ${i.id} 寬 ${a.w.toFixed(1)}/${i.w} 高 ${a.h}/${i.h}`); }
    for (const [k, a] of nodes.entries()) for (const b of nodes.slice(k + 1)) if (hit(a, b, 6)) bad.push(`方塊太近或重疊 ${a.id} ${b.id}`);
    for (const a of nodes) for (const b of bounds) { const inside = a.x >= b.x && a.r <= b.r && a.y >= b.y && a.b <= b.b; if (inside ? a.x < b.x + 6 || a.r > b.r - 6 || a.b > b.b - 6 : hit(a, b, 4)) bad.push(`方塊與邊界太近或跨界 ${a.id} ${b.id}`); }
    const T = [...free.map(i => ({ id: i.id, of: i.of, ...this.area(i) })), ...bounds.filter(i => i.lines.length).map(i => ({ id: i.id + ' 標題', ...this.area(i) })), ...nodes.filter(i => i.shape === 'actor').map(i => ({ id: i.id + ' 名稱', ...this.area(i) }))];
    for (const [k, a] of T.entries()) { if (a.x < 0 || a.r > this.w || a.y < 0 || a.b > this.h) bad.push(`文字超出畫布 ${a.id}`); for (const b of T.slice(k + 1)) if (hit(a, b, 1)) bad.push(`文字重疊 ${a.id} | ${b.id}`); for (const b of nodes) if (hit(a, b, 1.5) && !a.id.startsWith(b.id + ' ')) bad.push(`文字碰到方塊 ${a.id} | ${b.id}`);
      for (const b of bounds) if (!a.id.startsWith(b.id + ' ')) for (const e of [{ x: b.x, r: b.r, y: b.y, b: b.y }, { x: b.x, r: b.r, y: b.b, b: b.b }, { x: b.x, r: b.x, y: b.y, b: b.b }, { x: b.r, r: b.r, y: b.y, b: b.b }]) if (hit(a, e, 1)) bad.push(`文字壓到邊界線 ${a.id} | ${b.id}`); }
    for (const f of box.filter(i => /^frame\.\w+$/.test(i.id))) for (const a of T) for (const e of [{ x: f.x, r: f.r, y: f.y, b: f.y }, { x: f.x, r: f.r, y: f.b, b: f.b }, { x: f.x, r: f.x, y: f.y, b: f.b }, { x: f.r, r: f.r, y: f.y, b: f.b }]) if (hit(a, e, 0.5)) bad.push(`文字壓到範圍框 ${a.id} | ${f.id}`);
    const all = lines.flatMap(segs); let cross = 0;
    for (const s of all) {
      if (s.x !== s.r && s.y !== s.b) bad.push(`不是直角走線 ${s.l.id}`);
      for (const a of T) if (hit(s, a, 1.6)) bad.push(`線壓到文字 ${s.l.id} | ${a.id}`);
      for (const n of nodes) { const own = (s.first && n.id === s.l.source) || (s.last && n.id === s.l.target); if (own ? s.x < n.r - 0.1 && s.r > n.x + 0.1 && s.y < n.b - 0.1 && s.b > n.y + 0.1 : hit(s, n, 3)) bad.push(`線穿過或太靠近方塊 ${s.l.id} | ${n.id}`); }
      if (s.last && Math.max(s.r - s.x, s.b - s.y) < 10) bad.push(`箭頭前的線段太短 ${s.l.id}`);
      for (const t of all) if (t.l.id > s.l.id && !(s.l.join && s.l.join === t.l.join)) { if (s.v !== t.v) { if (hit(s, t)) { cross++; bad.push(`線交叉 ${s.l.id} | ${t.l.id}`); } } else if (s.v ? Math.abs(s.x - t.x) < 4 && s.y < t.b && t.y < s.b : Math.abs(s.y - t.y) < 4 && s.x < t.r && t.x < s.r) bad.push(`線重疊或太近 ${s.l.id} | ${t.l.id}`); }
    }
    for (const i of this.items) if (i.role === 'mark' && i.type !== 'line') { const a = i.type === 'text' ? this.area(i) : i; if (a.x < 0 || a.r > this.w || a.b > this.h) bad.push(`圖例或標題超出畫布 ${i.id}`); }
    for (const i of box) if (i.role !== 'mark' && [i.x, i.y, i.w, i.h].some(v => v % 2)) bad.push(`沒有對齊格線 ${i.id} ${[i.x, i.y, i.w, i.h]}`);
    return { bad: [...new Set(bad)], cross, nodes: nodes.length, links: lines.length };
  }
}
