// Builds the system architecture, component and deployment diagrams and the validation sequence diagram.
// All four come from one model, source/diagrams/architecture.json. The views in architecture/views only
// place the boxes and route the lines. Every element, relation and step names a source file and a string
// that must occur exactly once in it, so a stale diagram stops the build. The component diagram is checked
// the other way round as well: a reference between two parts of the C# source that the diagram neither
// draws nor lists under "references" stops the build.
// The layout is checked too: text outside its box, overlapping boxes or labels, lines through a box or a
// label, crossing lines, and type smaller than 8 points, also after the picture is scaled to the page.
// Usage: node Build-ArchitectureDiagrams.mjs [repo root] [--output <folder>]
//   --output  writes everything to this folder instead of the places in PLACES.
import fs from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { sharp, open, viewerFolder } from './architecture/browser.mjs';
import { FONT } from './architecture/scene.mjs';
import { View } from './architecture/kit.mjs';
import { plantUml } from './architecture/plantuml.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const args = process.argv.slice(2);
const outputAt = args.indexOf('--output');
const output = outputAt < 0 ? null : path.resolve(args.splice(outputAt, 2)[1] ?? '');
const repo = path.resolve(args[0] ?? path.join(here, '../../..'));
// The technical document embeds framework.png, and Build-Documents.py copies it to the attachments.
const PLACES = {
  '01-overview': { png: 'tools/harness/sat-documents/source/diagrams/framework.png', svg: 'docs/architecture/system-architecture.svg' },
  '02-components': { png: 'docs/SAT/Diagrams/Structure Diagrams/Component Diagram.png', txt: 'docs/SAT/Diagrams/Structure Diagrams/Component Diagram.txt', svg: 'docs/architecture/component.svg' },
  '03-deployment': { png: 'docs/SAT/Diagrams/Structure Diagrams/Deployment Diagram.png', txt: 'docs/SAT/Diagrams/Structure Diagrams/Deployment Diagram.txt', svg: 'docs/architecture/deployment.svg' },
  '04-sequence': { png: 'docs/architecture/validation-sequence.png', svg: 'docs/architecture/validation-sequence.svg' }
};
const EDITABLE = 'docs/architecture/architecture.drawio';
const place = file => output ? path.join(output, path.basename(file)) : path.join(repo, file);

const problems = [];
const report = text => { problems.push(text); console.log('  ✗ ' + text); };
const model = JSON.parse(await fs.readFile(path.join(here, 'source/diagrams/architecture.json'), 'utf8'));
const root = path.join(repo, model.sourceRoot);

// ---------------------------------------------------------------- The model against the source
async function checkEvidence() {
  const cache = new Map();
  const read = async file => {
    if (!cache.has(file)) cache.set(file, await fs.readFile(path.join(root, file), 'utf8').catch(() => null));
    return cache.get(file);
  };
  const sets = [['元件', model.elements], ['關係', model.relations], ...Object.entries(model.sequences).map(([name, steps]) => [name + ' 步驟', steps])];
  for (const [kind, set] of sets) for (const [id, item] of Object.entries(set)) {
    if (!item.evidence?.length && !item.basis) report(`${kind} ${id} 沒有依據`);
    for (const [file, text] of item.evidence ?? []) {
      const source = await read(file);
      const count = source === null ? -1 : source.split(text).length - 1;
      if (count !== 1) report(count < 0 ? `${kind} ${id} 的檔案不存在：${file}` : `${kind} ${id} 的依據在 ${file} 出現 ${count} 次：${text}`);
    }
    if (set !== model.elements) for (const end of [item.from, item.to]) if (!model.elements[end]) report(`${kind} ${id} 的 ${end} 不在模型裡`);
  }
}

async function sourceFiles(folder, top = true) {
  const found = [];
  for (const entry of await fs.readdir(folder, { withFileTypes: true })) {
    const full = path.join(folder, entry.name);
    if (entry.isDirectory()) { if (!(top && ['bin', 'obj'].includes(entry.name))) found.push(...await sourceFiles(full, false)); }
    else if (entry.name.endsWith('.cs')) found.push(full);
  }
  return found;
}

// A reference is a using directive for a namespace that another part declares. Parts that share a namespace
// are told apart by the type names that only one of them declares. "stands" says which parts a box or a layer
// of the diagram stands for, so a line to a layer covers every part of that layer.
async function checkReferences(drawnRelations) {
  const { owners, stands, undrawn } = model.references;
  const code = new Map(), declares = new Map(), typeOwners = new Map();
  const add = (map, key, owner) => map.set(key, (map.get(key) ?? new Set()).add(owner));
  for (const file of await sourceFiles(root)) {
    const relative = path.relative(root, file).split(path.sep).join('/');
    // Files outside every folder, such as runtime helpers at the top level, belong to the host.
    const owner = Object.keys(owners).find(id => owners[id].some(item => relative.startsWith(item + '/'))) ?? 'host';
    const text = (await fs.readFile(file, 'utf8')).replace(/\/\*[\s\S]*?\*\//g, '').replace(/\/\/.*$/gm, '');
    if (!code.has(owner)) code.set(owner, []);
    code.get(owner).push({ relative, text });
    for (const [, name] of text.matchAll(/^\s*namespace\s+([\w.]+)/gm)) add(declares, name, owner);
    for (const [, name] of text.matchAll(/\b(?:class|record\s+struct|record|struct|interface|enum)\s+([A-Z]\w*)/g)) add(typeOwners, name, owner);
  }
  const typesOf = new Map([...code.keys()].map(id => {
    const names = [...typeOwners].filter(([, by]) => by.size === 1 && by.has(id)).map(([name]) => name);
    return [id, names.length ? new RegExp('\\b(?:' + names.join('|') + ')\\b') : null];
  }));
  const found = new Map();
  for (const [from, files] of code) {
    const sharing = [...declares.values()].filter(by => by.has(from)).flatMap(by => [...by]).filter(id => id !== from);
    for (const { relative, text } of files) {
      const see = (to, what) => { if (!found.has(from + ' -> ' + to)) found.set(from + ' -> ' + to, `${relative}（${what}）`); };
      const byType = to => { const type = typesOf.get(to)?.exec(text); if (type) see(to, type[0]); };
      for (const [, name] of text.matchAll(/^\s*(?:global\s+)?using\s+(?:static\s+)?(?:\w+\s*=\s*)?(JET(?:\.\w+)*)\s*;/gm)) {
        const namespace = [...declares.keys()].filter(known => name === known || name.startsWith(known + '.')).sort((a, b) => b.length - a.length)[0];
        const targets = namespace ? [...declares.get(namespace)].filter(id => id !== from) : [];
        if (targets.length === 1) see(targets[0], 'using ' + name); else targets.forEach(byType);
      }
      sharing.forEach(byType);
    }
  }
  const parts = id => stands[id] ?? (owners[id] ? [id] : []);
  const drawn = new Set([...drawnRelations].map(id => model.relations[id]).flatMap(r => parts(r.from).flatMap(from => parts(r.to).map(to => from + ' -> ' + to))));
  const listed = new Set();
  for (const { from, to, reason } of undrawn) {
    const key = from + ' -> ' + to;
    if (!reason) report(`沒有畫的引用要寫原因：${key}`);
    if (!found.has(key)) report(`references 列了程式裡已經沒有的引用：${key}`);
    if (drawn.has(key) || listed.has(key)) report(`references 重複列出：${key}`);
    listed.add(key);
  }
  for (const [key, where] of found) if (!drawn.has(key) && !listed.has(key)) report(`元件圖沒有畫也沒有說明這個引用：${key}，出處 ${where}`);
  console.log(`引用：程式裡 ${found.size} 組，圖上沒有畫而列出原因 ${listed.size} 組`);
}

// ---------------------------------------------------------------- The pictures
async function measure(page, scene) {
  const texts = scene.texts.map(({ t, size, bold }) => ({ t, size, bold }));
  scene.measure(await page.evaluate(({ texts, font }) => {
    const context = document.createElement('canvas').getContext('2d');
    return texts.map(t => { context.font = `${t.bold ? 700 : 400} ${t.size * 10}px ${font}`; return context.measureText(t.t).width / 10; });
  }, { texts, font: FONT.css }));
}

function checkView(view) {
  const scene = view.s, result = scene.check();
  console.log(`${scene.title}：方塊 ${result.nodes}，線 ${result.links}，交叉 ${result.cross}`);
  result.bad.forEach(report);
  if (view.o.fit) {
    const scale = Math.min(1, view.o.fit / scene.W), least = Math.min(...scene.texts.map(t => t.size)) * scale;
    if (least < 8) report(`放進技術文件後最小字級只有 ${least.toFixed(1)} 點`);
    // Build-Documents.py shrinks a picture that is higher than 20 cm.
    const height = scene.H * scale / 72 * 2.54;
    if (height > 20) report(`放進技術文件後高 ${height.toFixed(1)} 公分，超過 20 公分會再縮小`);
  }
  for (const id of view.used.relations) {
    const meant = model.relations[id], shown = scene.items.find(item => item.id === id);
    if (shown.source !== meant.from || shown.target !== meant.to) report(`關係 ${id} 在圖上的兩端和模型不同：${shown.source} → ${shown.target}`);
  }
}

async function writePicture(page, scene, file) {
  const width = Math.ceil(scene.W), height = Math.ceil(scene.H);
  await page.setViewportSize({ width, height });
  await page.setContent(`<!doctype html><meta charset="utf-8"><style>body{margin:0}svg{display:block;width:${scene.W}px;height:${scene.H}px}</style>${scene.svg()}`);
  const shot = await page.screenshot({ clip: { x: 0, y: 0, width: scene.W, height: scene.H } });
  await fs.mkdir(path.dirname(file), { recursive: true });
  await sharp(shot).withMetadata({ density: 360 }).toFile(file);
}

function checkUnused(views) {
  const used = kind => new Set(views.flatMap(view => [...(view.used[kind] ?? [])]));
  for (const kind of ['elements', 'relations']) for (const id of Object.keys(model[kind])) if (!used(kind).has(id)) report(`模型的 ${id} 沒有畫在任何一張圖`);
  for (const steps of Object.values(model.sequences)) for (const id of Object.keys(steps)) if (!used('steps').has(id)) report(`模型的步驟 ${id} 沒有畫出來`);
}

// Opens the editable file with the draw.io viewer and compares the lines and the text with the picture.
async function checkEditable(views, xml) {
  const viewer = path.join(viewerFolder, 'viewer-static.min.js');
  if (!await fs.access(viewer).then(() => true, () => false)) return console.log('沒有 draw.io 檢視器，略過可編輯檔的核對');
  const escape = text => text.replace(/&/g, '&amp;').replace(/"/g, '&quot;').replace(/</g, '&lt;');
  for (const [index, view] of views.entries()) {
    const scene = view.s, margin = scene.m;
    const config = escape(JSON.stringify({ xml, page: index, nav: false, toolbar: null, border: 0, zoom: 1, 'auto-fit': false, resize: true }));
    const globals = ['DRAWIO_BASE_URL', 'PROXY_URL', 'STENCIL_PATH', 'mxBasePath', 'DRAW_MATH_URL'].map(name => `window.${name}='/x';`).join('');
    const { page, close } = await open(`<!doctype html><meta charset="utf-8"><script>${globals}</script><body style="margin:0"><div class="mxgraph" id="g" style="max-width:none" data-mxgraph="${config}"></div><script src="/d/viewer-static.min.js"></script></body>`, { '/d/': viewerFolder });
    try {
      await page.waitForFunction(() => window.GraphViewer && document.querySelector('#g svg'), null, { timeout: 20000 });
      const got = await page.evaluate(() => new Promise(done => {
        const host = document.getElementById('g');
        host.innerHTML = '';
        window.GraphViewer.createViewerForElement(host, viewer => setTimeout(() => {
          const graph = viewer.graph, lines = {}, texts = {};
          graph.view.scaleAndTranslate(1, 0, 0);
          const frame = graph.container.getBoundingClientRect();
          for (const cell of Object.values(graph.model.cells)) {
            const state = graph.view.getState(cell);
            if (cell.edge) lines[cell.id] = state && state.absolutePoints.map(p => [p.x, p.y]);
            const node = state?.text?.node;
            if (!node) continue;
            const walker = document.createTreeWalker(node, NodeFilter.SHOW_TEXT), rows = [];
            while (walker.nextNode()) {
              if (!walker.currentNode.data.trim()) continue;
              const range = document.createRange();
              range.selectNodeContents(walker.currentNode);
              const box = range.getBoundingClientRect();
              rows.push([box.left - frame.left, (box.top + box.bottom) / 2 - frame.top]);
            }
            texts[cell.id] = rows;
          }
          done({ lines, texts });
        }, 300));
      }));
      const far = (a, b) => Math.hypot(a[0] - b[0], a[1] - b[1]);
      // Corner points on a straight run and repeated points do not change the line.
      const simple = points => points
        .filter((p, i) => !i || i === points.length - 1 || !([0, 1].some(k => points[i - 1][k] === p[k] && p[k] === points[i + 1][k])))
        .filter((p, i, all) => !i || far(p, all[i - 1]) > 0.6);
      for (const line of scene.items.filter(item => item.type === 'line')) {
        const shown = simple(got.lines[line.id] ?? []), meant = simple(line.pts.map(p => [p[0] + margin, p[1] + margin]));
        if (shown.length !== meant.length || shown.some((p, i) => far(p, meant[i]) >= 1.6)) report(`draw.io 的走線不同：${line.id}`);
      }
      for (const item of scene.items.filter(each => each.lines?.length)) {
        const area = scene.area(item), rows = got.texts[item.id] ?? [], align = item.type === 'text' ? item.a : item.align;
        item.lines.forEach((line, i) => { if (line.tail) rows.splice(i + 1, 1); });
        if (rows.length !== item.lines.length) { report(`draw.io 的文字行數不同：${item.id}`); continue; }
        let y = area.y + margin;
        item.lines.forEach((line, i) => {
          const x = margin + (align === 'start' ? area.x : align === 'end' ? area.r - line.w : area.x + (area.w - line.w) / 2);
          if (Math.abs(rows[i][0] - x) > 1.5 || Math.abs(rows[i][1] - (y + line.lh / 2)) > 1.3) report(`draw.io 的文字位置不同：${item.id}「${line.t}」`);
          y += line.lh;
        });
      }
    } finally { await close(); }
  }
  console.log('draw.io 檢視器開啟後，線與文字的位置都核對過');
}

await checkEvidence();
const views = [];
for (const name of Object.keys(PLACES)) {
  const module = await import(pathToFileURL(path.join(here, 'architecture/views', name + '.mjs')));
  const view = new View(model, { id: name, ...module.view });
  module.draw(view);
  views.push(view);
}
await checkReferences(views.find(view => view.s.id === '02-components').used.relations);
checkUnused(views);
const { page, close } = await open('<!doctype html><meta charset="utf-8"><body></body>', {}, 5);
try {
  for (const view of views) { await measure(page, view.s); checkView(view); }
  const editable = `<mxfile host="drawio" version="33.0.7">${views.map(view => view.s.drawio()).join('')}</mxfile>\n`;
  await checkEditable(views, editable);
  // Nothing is written until every check has passed, so a failed run leaves the current pictures alone.
  if (problems.length) throw new Error(`共 ${problems.length} 個問題，沒有寫出任何檔案`);
  for (const view of views) {
    const target = PLACES[view.s.id];
    await writePicture(page, view.s, place(target.png));
    await fs.writeFile(place(target.svg), view.s.svg() + '\n', 'utf8');
    if (target.txt) await fs.writeFile(place(target.txt), plantUml(model, view), 'utf8');
  }
  await fs.writeFile(place(EDITABLE), editable, 'utf8');
  console.log('四張圖都已寫出');
} finally { await close(); }
