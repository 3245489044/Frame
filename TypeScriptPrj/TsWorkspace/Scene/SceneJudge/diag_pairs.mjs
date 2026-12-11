#!/usr/bin/env node
/**
 * diag_pairs.mjs —— 把「某一网格自相交」掰开看几何。
 *
 * 自交计数只能说明「有」，不能说明「是什么样的」。两条完全不同的缺陷会给出
 * 同一个数字：
 *   A. 真正的折叠：面与面近乎垂直地穿过彼此 → 看得见
 *   B. 双层薄壳互穿：内外两层相距小于网格步长，曲面一弯就互相捅穿 → 看不见几何，
 *      只表现为接缝发黑 / z-fighting
 * 判据是「两面的二面角」和「两面的中心距」：A 的二面角大，B 的二面角接近 0
 * 且中心距远小于边长。
 *
 * 用法：
 *   node diag_pairs.mjs <model.glb> --mesh <index|material> [--limit 40]
 */
import fs from "node:fs";
import path from "node:path";
import { loadGlb } from "./src/glb.mjs";
import { weldVertices } from "./src/weld.mjs";
import { triTriIntersect } from "./src/topology.mjs";
import { renderHeatmap } from "./src/heatmap.mjs";
import { encodePng } from "./src/png.mjs";

const args = process.argv.slice(2);
const glbPath = args[0];
const meshArg = args[args.indexOf("--mesh") + 1];
const limit = args.includes("--limit") ? +args[args.indexOf("--limit") + 1] : 40;

const glb0 = loadGlb(glbPath, fs);
const glb = weldVertices(glb0);
const pos = glb.positions;
const idx = glb.indices;

const sub = (a, b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
const cross = (a, b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
const dot = (a, b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
const len = (a) => Math.sqrt(dot(a, a));
const norm = (a) => {
  const l = len(a) || 1;
  return [a[0] / l, a[1] / l, a[2] / l];
};
const centroid = (t) => [(t[0][0] + t[1][0] + t[2][0]) / 3, (t[0][1] + t[1][1] + t[2][1]) / 3, (t[0][2] + t[1][2] + t[2][2]) / 3];

// 选中网格：支持序号或材质名（材质名取该材质下三角数最多的网格）
const tris = []; // {mesh, mat, a:[3 idx]}
glb.meshes.forEach((m, mi) => {
  for (let k = 0; k < m.triangleCount; k++) {
    const o = m.firstIndex + k * 3;
    tris.push({ mesh: mi, mat: m.material, a: [idx[o], idx[o + 1], idx[o + 2]] });
  }
});
let meshIndex = null;
if (/^\d+$/.test(meshArg)) meshIndex = +meshArg;
else {
  const cands = glb.meshes.map((m, mi) => ({ mi, m })).filter((c) => c.m.material === meshArg);
  cands.sort((x, y) => y.m.triangleCount - x.m.triangleCount);
  meshIndex = cands[0]?.mi;
}
if (meshIndex == null) {
  console.error(`找不到网格 ${meshArg}`);
  process.exit(1);
}

const mine = tris.filter((t) => t.mesh === meshIndex);
const nm = glb.meshes[meshIndex];
console.log(`网格 #${meshIndex}  材质 ${nm.material}  ${mine.length} 三角`);

// AABB + 格
const box = mine.map((t) => {
  const v = t.a.map((i) => [pos[i * 3], pos[i * 3 + 1], pos[i * 3 + 2]]);
  const mn = [Math.min(...v.map((p) => p[0])), Math.min(...v.map((p) => p[1])), Math.min(...v.map((p) => p[2]))];
  const mx = [Math.max(...v.map((p) => p[0])), Math.max(...v.map((p) => p[1])), Math.max(...v.map((p) => p[2]))];
  return { mn, mx, v };
});
let e = 0;
for (let k = 0; k < mine.length; k++) {
  for (let q = 0; q < 3; q++) e += len(sub(box[k].v[(q + 1) % 3], box[k].v[q]));
}
const avgEdge = e / (mine.length * 3);
const cell = Math.max(avgEdge * 2, 1e-6);
console.log(`平均边长 ${(avgEdge * 1000).toFixed(2)} mm   格宽 ${(cell * 1000).toFixed(2)} mm`);

const buckets = new Map();
for (let k = 0; k < mine.length; k++) {
  const b = box[k];
  for (let x = Math.floor(b.mn[0] / cell); x <= Math.floor(b.mx[0] / cell); x++)
    for (let y = Math.floor(b.mn[1] / cell); y <= Math.floor(b.mx[1] / cell); y++)
      for (let z = Math.floor(b.mn[2] / cell); z <= Math.floor(b.mx[2] / cell); z++) {
        const key = `${x},${y},${z}`;
        const arr = buckets.get(key) ?? [];
        arr.push(k);
        buckets.set(key, arr);
      }
}

const found = new Map();
for (const [key, arr] of buckets) {
  if (arr.length < 2) continue;
  const [kx, ky, kz] = key.split(",").map(Number);
  for (let i = 0; i < arr.length; i++)
    for (let j = i + 1; j < arr.length; j++) {
      const a = arr[i], b = arr[j];
      if (Math.max(a, b) in found) continue;
      const A = box[a], B = box[b];
      const first = [
        Math.max(Math.floor(A.mn[0] / cell), Math.floor(B.mn[0] / cell)),
        Math.max(Math.floor(A.mn[1] / cell), Math.floor(B.mn[1] / cell)),
        Math.max(Math.floor(A.mn[2] / cell), Math.floor(B.mn[2] / cell)),
      ];
      if (first[0] !== kx || first[1] !== ky || first[2] !== kz) continue;
      const shared = mine[a].a.filter((v) => mine[b].a.includes(v)).length;
      if (shared) continue;
      if (!triTriIntersect(A.v, B.v)) continue;
      found.set(Math.max(a, b), [a, b]);
      if (found.size >= limit) break;
    }
  if (found.size >= limit) break;
}

console.log(`采集 ${found.size} 对（上限 ${limit}）\n`);

// 二面角 + 中心距 + 法线夹角，按二面角排序输出
const rows = [];
for (const [a, b] of found.values()) {
  const na = norm(cross(sub(box[a].v[1], box[a].v[0]), sub(box[a].v[2], box[a].v[0])));
  const nb = norm(cross(sub(box[b].v[1], box[b].v[0]), sub(box[b].v[2], box[b].v[0])));
  const ca = centroid(box[a].v), cb = centroid(box[b].v);
  const nAngle = (Math.acos(Math.min(1, Math.abs(dot(na, nb)))) * 180) / Math.PI;
  const sep = len(sub(ca, cb));
  // 沿面法线方向的间距：判断「两层平行错开」还是「真的穿过」
  const nSep = Math.abs(dot(sub(cb, ca), na));
  rows.push({ nAngle, sep, nSep, a, b, ca, cb });
}
rows.sort((x, y) => y.nAngle - x.nAngle);
const show = (r) =>
  `法线夹角 ${r.nAngle.toFixed(1).padStart(6)}°  中心距 ${(r.sep * 1000).toFixed(2).padStart(7)} mm  法向分距 ${(r.nSep * 1000).toFixed(2).padStart(6)} mm  边长/中心距 ${(avgEdge / Math.max(r.sep, 1e-9)).toFixed(2)}`;

for (const r of rows.slice(0, 8)) console.log("最陡 ", show(r));
console.log("");
for (const r of rows.slice(-8)) console.log("最平 ", show(r));

if (args.includes("--dump")) {
  const mm = (p) => `(${p.map((q) => (q * 1000).toFixed(2)).join(", ")})`;
  for (const r of rows.slice(0, 2)) {
    console.log("\n── 剖面 ──");
    console.log("A:", box[r.a].v.map(mm).join(" "));
    console.log("B:", box[r.b].v.map(mm).join(" "));
    const na = norm(cross(sub(box[r.a].v[1], box[r.a].v[0]), sub(box[r.a].v[2], box[r.a].v[0])));
    const nb = norm(cross(sub(box[r.b].v[1], box[r.b].v[0]), sub(box[r.b].v[2], box[r.b].v[0])));
    console.log("nA:", mm(na), " nB:", mm(nb), " dot:", dot(na, nb).toFixed(4));
  }
}

const steep = rows.filter((r) => r.nAngle > 30).length;
const flat = rows.filter((r) => r.nAngle <= 10).length;
const near = rows.filter((r) => r.sep < avgEdge).length;
console.log(`\n汇总：法线夹角 >30°（真折叠）${steep}/${rows.length} = ${((steep / rows.length) * 100).toFixed(0)}%`);
console.log(`      法线夹角 ≤10°（近似平行双层）${flat}/${rows.length} = ${((flat / rows.length) * 100).toFixed(0)}%`);
console.log(`      中心距 < 平均边长 ${near}/${rows.length} = ${((near / rows.length) * 100).toFixed(0)}%`);
const med = (arr) => {
  const s = [...arr].sort((x, y) => x - y);
  return s[Math.floor(s.length / 2)];
};
console.log(`      中位：夹角 ${med(rows.map((r) => r.nAngle)).toFixed(1)}°  中心距 ${(med(rows.map((r) => r.sep)) * 1000).toFixed(2)} mm`);

// ── 单独出图：把这一件从整模里摘出来看 ──
// 数字说不清「这是什么」，一张隔离图立刻说清：是裙摆、是袖片，还是一张折回来的布。
const outDir = args.includes("--out") ? args[args.indexOf("--out") + 1] : null;
if (outDir) {
  fs.mkdirSync(outDir, { recursive: true });
  const subIdx = [];
  for (const m of glb.meshes) {
    if (m !== nm) continue;
    for (let k = 0; k < m.indexCount; k++) subIdx.push(idx[m.firstIndex + k]);
  }
  // 必须把顶点表也压紧：否则构图仍按整模包围盒算，单件会缩在角落里
  const remap = new Map();
  const subPos = [];
  const compact = subIdx.map((vi) => {
    let n = remap.get(vi);
    if (n === undefined) {
      n = remap.size;
      remap.set(vi, n);
      subPos.push(glb.positions[vi * 3], glb.positions[vi * 3 + 1], glb.positions[vi * 3 + 2]);
    }
    return n;
  });
  const sub = {
    positions: Float32Array.from(subPos),
    indices: Uint32Array.from(compact),
    vertexCount: remap.size,
    triangleCount: compact.length / 3,
    meshes: [],
  };
  for (const view of ["front", "side", "top"]) {
    const img = renderHeatmap(sub, 0, { size: 700, view, margin: 0.06 });
    fs.writeFileSync(path.join(outDir, `_iso_${view}.png`), encodePng(img));
  }
  console.log(`\n隔离图 → ${outDir}\\_iso_front|side|top.png`);
}
