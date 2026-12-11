#!/usr/bin/env node
// 自验 —— 框架可信度的前提：测量器对「已知答案」的形状必须给出预期的读数。
//
// 三个已知形状，各自有一个必须成立的性质：
//   球面   邻域法线朝各方向散开 → structure 低、crease=0、flat≈0（无平区）
//   立方体 每个角都是 90° 折角 → crease 高（>0.9）
//   平面   所有法线相同       → flat≈1、structure=0、bend=0
//   正弦波 单向弯曲、无折边    → crease=0、structure 中、flat 低
//
// 任何一项不符合预期，说明测量器本身写错了，此时所有 spec 判定都不可信。
// 这是「先验证尺子，再量东西」。

import { measureCurvature } from "./src/curvature.mjs";
import { measureGeometry } from "./src/geometry.mjs";
import { measureTopology } from "./src/topology.mjs";
import { weldVertices } from "./src/weld.mjs";
import { rasterize, iou } from "./src/silhouette.mjs";

const pack = (positions, indices) => ({
  positions: new Float64Array(positions),
  indices: new Uint32Array(indices),
  vertexCount: positions.length / 3,
  triangleCount: indices.length / 3,
  meshes: [{ name: "selftest", firstIndex: 0, indexCount: indices.length, triangleCount: indices.length / 3, material: null }],
});

function uvSphere(seg = 48, ring = 32, r = 1) {
  const pos = [];
  const idx = [];
  for (let j = 0; j <= ring; j++) {
    const phi = (j / ring) * Math.PI;
    for (let i = 0; i <= seg; i++) {
      const th = (i / seg) * Math.PI * 2;
      pos.push(r * Math.sin(phi) * Math.cos(th), r * Math.cos(phi), r * Math.sin(phi) * Math.sin(th));
    }
  }
  for (let j = 0; j < ring; j++)
    for (let i = 0; i < seg; i++) {
      const a = j * (seg + 1) + i, b = a + seg + 1;
      idx.push(a, b, a + 1, b, b + 1, a + 1);
    }
  return pack(pos, idx);
}

function cube(s = 1) {
  const f = [
    [[-1, -1, 1], [1, -1, 1], [1, 1, 1], [-1, 1, 1]],
    [[1, -1, -1], [-1, -1, -1], [-1, 1, -1], [1, 1, -1]],
    [[-1, -1, -1], [-1, -1, 1], [-1, 1, 1], [-1, 1, -1]],
    [[1, -1, 1], [1, -1, -1], [1, 1, -1], [1, 1, 1]],
    [[-1, 1, 1], [1, 1, 1], [1, 1, -1], [-1, 1, -1]],
    [[-1, -1, -1], [1, -1, -1], [1, -1, 1], [-1, -1, 1]],
  ];
  const pos = [];
  const idx = [];
  for (const quad of f) {
    const base = pos.length / 3;
    for (const v of quad) pos.push(v[0] * s, v[1] * s, v[2] * s);
    idx.push(base, base + 1, base + 2, base, base + 2, base + 3);
  }
  return pack(pos, idx);
}

function planeGrid(n = 24, size = 1) {
  const pos = [];
  const idx = [];
  for (let j = 0; j <= n; j++)
    for (let i = 0; i <= n; i++) pos.push((i / n - 0.5) * size, 0, (j / n - 0.5) * size);
  for (let j = 0; j < n; j++)
    for (let i = 0; i < n; i++) {
      const a = j * (n + 1) + i, b = a + n + 1;
      idx.push(a, b, a + 1, b, b + 1, a + 1);
    }
  return pack(pos, idx);
}

function sineWave(n = 40, size = 1, amp = 0.08, k = 3) {
  const pos = [];
  const idx = [];
  for (let j = 0; j <= n; j++)
    for (let i = 0; i <= n; i++) {
      const x = (i / n - 0.5) * size;
      const z = (j / n - 0.5) * size;
      pos.push(x, amp * Math.sin(k * Math.PI * x * 2), z);
    }
  for (let j = 0; j < n; j++)
    for (let i = 0; i < n; i++) {
      const a = j * (n + 1) + i, b = a + n + 1;
      idx.push(a, b, a + 1, b, b + 1, a + 1);
    }
  return pack(pos, idx);
}

const cases = [
  { name: "球面", glb: uvSphere(), expect: (c) => c.creaseVertexRatio < 0.02 && c.structureVertexRatio < 0.05, why: "光滑球面不应有折边" },
  { name: "立方体", glb: cube(), expect: (c) => c.creaseVertexRatio > 0.9, why: "八个角都是 90° 硬边" },
  { name: "平面", glb: planeGrid(), expect: (c) => c.flatVertexRatio > 0.99 && c.structureVertexRatio < 1e-6, why: "完全平坦，structure 必须为 0" },
  { name: "正弦波", glb: sineWave(), expect: (c) => c.creaseVertexRatio < 0.05 && c.structureVertexRatio > 0.2, why: "单向弯曲，有结构但无折边" },
];

let bad = 0;
console.log("SceneJudge · 自验（先验尺子，再量东西）\n");
for (const c of cases) {
  const cv = measureCurvature(weldVertices(c.glb));
  const ok = c.expect(cv);
  if (!ok) bad++;
  console.log(
    `${ok ? "ok  " : "FAIL"}  ${c.name.padEnd(5)} crease ${cv.creaseVertexRatio.toFixed(3)}  structure ${cv.structureVertexRatio
      .toFixed(3)}  flat ${cv.flatVertexRatio.toFixed(3)}  bendMed ${cv.bend.median.toFixed(2)}   ← ${c.why}`
  );
}

const cubeW = weldVertices(cube());
const t = measureTopology(cubeW);
const g = measureGeometry(cubeW);
const topoOk = t.nonManifold === 0 && t.degenerate === 0 && t.sameMeshSelfIntersect === 0 && t.boundaryEdges === 0;
const geoOk = Math.abs(g.bbox.size[0] - 2) < 1e-9 && g.symmetryDeviation.median < 1e-4 && Math.abs(g.volumeAbs - 8) < 1e-6;
if (!topoOk) bad++;
if (!geoOk) bad++;
console.log(
  `${topoOk ? "ok  " : "FAIL"}  立方体 拓扑 nonManifold ${t.nonManifold} degenerate ${t.degenerate} selfIntersect ${t.sameMeshSelfIntersect} boundary ${t.boundaryEdges}`
);
console.log(
  `${geoOk ? "ok  " : "FAIL"}  立方体 几何 bbox ${g.bbox.size.map((v) => v.toFixed(3)).join("×")}  体积 ${g.volumeAbs.toFixed(4)}  对称偏差 ${g.symmetryDeviation.median.toExponential(2)}`
);

// ── 剪影 ──
// 球的正交投影是圆，立方体是正方形；圆内接于正方形时 IoU 恒等于 π/4。
// 这是一个可以手算的解析值，任何偏离都说明投影、归一化或填充三者之一写错了。
const S = 320;
const silSphere = rasterize(weldVertices(uvSphere()), { size: S });
const silSphere2 = rasterize(weldVertices(uvSphere()), { size: S });
const silCube = rasterize(weldVertices(cube()), { size: S });
const same = iou(silSphere, silSphere2);
const diffShape = iou(silSphere, silCube);
const THEORY = Math.PI / 4;

const selfOk = Math.abs(same.iou - 1) < 1e-9;
const shapeOk = Math.abs(diffShape.iou - THEORY) < 0.012;
if (!selfOk) bad++;
if (!shapeOk) bad++;
console.log(
  `${selfOk ? "ok  " : "FAIL"}  剪影    球 vs 球 IoU ${same.iou.toFixed(6)}（应为 1）`
);
console.log(
  `${shapeOk ? "ok  " : "FAIL"}  剪影    球 vs 立方体 IoU ${diffShape.iou.toFixed(4)}（理论 π/4 = ${THEORY.toFixed(4)}，容差 0.012）`
);

console.log(`\n${bad === 0 ? "自验通过：4 个形状 + 3 项基础量 + 2 项剪影全部符合预期" : `自验失败：${bad} 项不符预期，测量器不可信`}`);
process.exit(bad === 0 ? 0 : 1);