// 把元件圖與部署圖寫成 PlantUML 文字定義，內容和圖檔取自同一份模型。
// 哪個方塊放在哪個外框裡，由視圖上的位置算出來，所以文字和圖不會各走各的。
const SHAPE = {
  component: 'component', interface: 'interface', platform: 'node', process: 'node', database: 'database', file: 'artifact',
  layer: 'package', deployment: 'node', storage: 'folder'
};
const ARROW = { depend: '..>', realize: '..|>', couple: '..>', call: '-->', callBoth: '<-->', data: '-->', dataBoth: '<-->' };
export function plantUml(model, view) {
  const id = name => name.replace(/\W/g, '_');
  const text = value => [].concat(value ?? []).join('\\n').replace(/"/g, "'");
  const boxes = view.s.items.filter(item => item.type === 'box' && model.elements[item.id]);
  const holds = (a, b) => a !== b && a.role === 'boundary' && a.x <= b.x && a.y <= b.y && a.r >= b.r && a.b >= b.b;
  // 最小的那個外框就是直接放著它的外框。
  const parent = box => boxes.filter(other => holds(other, box)).sort((a, b) => a.w * a.h - b.w * b.h)[0] ?? null;
  const lines = ['@startuml', `title ${view.s.title}`, ''];
  const write = (box, indent) => {
    const kind = SHAPE[model.elements[box.id].kind] ?? 'rectangle';
    const inside = boxes.filter(other => parent(other) === box);
    // 圖上這個方塊實際寫了哪幾行，文字定義就寫哪幾行。
    const label = text(box.lines.map(line => line.t + (line.tail ? ' ' + line.tail.t : '')).filter(line => line !== '«interface»'));
    lines.push(`${indent}${kind} "${label}" as ${id(box.id)}${inside.length ? ' {' : ''}`);
    inside.forEach(child => write(child, indent + '  '));
    if (inside.length) lines.push(indent + '}');
  };
  boxes.filter(box => !parent(box)).forEach(box => write(box, ''));
  lines.push('');
  for (const name of view.used.relations) {
    const relation = model.relations[name];
    lines.push(`${id(relation.from)} ${ARROW[relation.kind]} ${id(relation.to)} : ${text(relation.label)}`);
  }
  lines.push('@enduml');
  return lines.join('\n') + '\n';
}
