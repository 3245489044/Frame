// 定位参数域网格里的退化三角（零面积）：打印顶点坐标与索引，便于回溯到孔参数。
import fs from "node:fs";
import { buildParamGrid, createProfileMap } from "../build/bake/paramGrid.js";

const recipe = JSON.parse(
  fs.readFileSync(
    "D:/Project/Main/Product/CharacterLab/recipes/_diag_param_face.json",
    "utf8",
  ),
);
const params = recipe.decl.nodes[0].params;
const built = buildParamGrid({
  map: createProfileMap(params.map),
  nu: params.nu,
  nv: params.nv,
  holes: params.holes,
});

const pos = built.geometry.getAttribute("position");
const index = built.geometry.getIndex();
const p = (i) => [pos.getX(i), pos.getY(i), pos.getZ(i)];
const sub = (a, b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
const cross = (a, b) => [
  a[1] * b[2] - a[2] * b[1],
  a[2] * b[0] - a[0] * b[2],
  a[0] * b[1] - a[1] * b[0],
];

let degenerate = 0;
const areas = [];
for (let t = 0; t < index.count; t += 3) {
  const ia = index.getX(t);
  const ib = index.getX(t + 1);
  const ic = index.getX(t + 2);
  const a = p(ia);
  const b = p(ib);
  const c = p(ic);
  const n = cross(sub(b, a), sub(c, a));
  const area = 0.5 * Math.hypot(n[0], n[1], n[2]);
  areas.push({ tri: t / 3, idx: [ia, ib, ic], area, a });
  if (area < 1e-12) degenerate++;
}
areas.sort((x, y) => x.area - y.area);
for (const row of areas.slice(0, 4)) {
  console.log(`tri#${row.tri} area=${row.area.toExponential(2)}`);
  for (const idx of row.idx) {
    console.log(
      `  v${idx} p=(${pos.getX(idx).toFixed(7)},${pos.getY(idx).toFixed(7)},${pos.getZ(idx).toFixed(7)})` +
        ` uv=(${built.geometry.getAttribute("uv").getX(idx).toFixed(6)},${built.geometry.getAttribute("uv").getY(idx).toFixed(6)})`,
    );
  }
}
console.log(`degenerate=${degenerate} total=${index.count / 3} stats=${JSON.stringify(built.stats)}`);
