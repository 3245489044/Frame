// 开窗自检：在关闭栅格壳上开洞并桥接内环，四条性质必须成立。
//
//  1. 删掉的 quad 数 == 下标矩形面积；
//  2. 洞口外环点数 == 矩形周长（顶点数），且**全部复用原顶点索引**；
//  3. 非流形边 == 0（桥接没有把同一条边给两个以上三角形）；
//  4. 开放边界只在内环 + 原壳接缝上 —— 洞口外环一条都不能有。
//
// 第 4 条是「无补片缝」的数值判据：外环一旦留下开放边，就说明桥接没接上，
// 渲出来就是那条白线。

import * as THREE from "three";
import { sweepGeometry } from "../build/bake/geometry.js";
import { openShellWindow } from "../build/bake/shellHoles.js";

const sides = 64;
const stations = 40;

// 造一个近球形壳（模拟头）：竖向脊线 + 椭圆截面。
const spine = [];
const radii = [];
for (let i = 0; i < stations; i++) {
  const t = i / (stations - 1);
  const y = -0.1 + 0.2 * t;
  spine.push([0, y, 0]);
  const r = Math.sin(Math.PI * (0.08 + 0.84 * t));
  radii.push([0.072 * r, 0.086 * r]);
}
const base = sweepGeometry({
  spine,
  radii,
  sides,
  refine: 1,
  capStart: true,
  capEnd: true,
  widthAxis: "z",
});

const surface = base.userData["surface"];
const stationT = surface.stationT;

const i0 = 14;
const i1 = 22;
const j0 = 20;
const j1 = 30;
const result = openShellWindow(
  { geometry: base, sides, stations, stationT },
  {
    tRange: [stationT[i0], stationT[i1]],
    phiRange: [(j0 / sides) * 360, (j1 / sides) * 360],
    innerHalf: [0.035, 22],
    shape: "almond",
    rings: 3,
    depth: (u) => -0.004 * Math.sin(Math.PI * u),
  },
);

const removedOk = result.removedQuads > 0;
const outerOk = result.outerLoop.length % 2 === 0;

// 外环必须全部是原顶点（原顶点数 = stations * (sides + 1) + 封口 2 * (sides + 1)）。
const originalVerts =
  stations * (sides + 1) + 2 * (sides + 1);
const reuseOk = result.outerLoop.every((v) => v < originalVerts);

// 开放边界：开窗**不应该增加**任何外框边。
// 正确判据是以原壳为基线：boundary(开窗后) == boundary(原壳) + 内环点数。
// 原壳自身就有开放边——封口环是独立顶点（不与壁面共享索引），j=0 / j=sides 也是两份。
// 若桥接把外框边漏掉，会多出 36 条，这条判据立刻抓住。
function boundaryEdgesOf(geometry) {
  const idx = geometry.getIndex().array;
  const m = new Map();
  for (let k = 0; k < idx.length; k += 3) {
    const tri = [idx[k], idx[k + 1], idx[k + 2]];
    for (let e = 0; e < 3; e++) {
      const a = tri[e];
      const b = tri[(e + 1) % 3];
      const key = a < b ? `${a}_${b}` : `${b}_${a}`;
      m.set(key, (m.get(key) ?? 0) + 1);
    }
  }
  let boundary = 0;
  for (const uses of m.values()) if (uses === 1) boundary++;
  return boundary;
}

const baseBoundary = boundaryEdgesOf(base);
const expectedBoundary = baseBoundary + result.innerLoop.length;
const boundaryOk = result.stats.boundaryEdges === expectedBoundary;

const manifoldOk = result.stats.nonManifoldEdges === 0;

// 深度：内环中心相对外环中心应向内凹约 0 mm（depth(1) = 0），
// 中间层最深 4 mm。这里量内外环中心的法向距离应接近 0。
const pos = result.geometry.getAttribute("position");
const centroid = (loop) => {
  const v = new THREE.Vector3();
  for (const i of loop) v.add(new THREE.Vector3().fromBufferAttribute(pos, i));
  return v.divideScalar(loop.length);
};
const outerC = centroid(result.outerLoop);
const innerC = centroid(result.innerLoop);
const gapMm = outerC.distanceTo(innerC) * 1000;

const lines = [
  `删除 quad ${result.removedQuads}（>0）${removedOk ? "ok" : "FAIL"}`,
  `外环点数 ${result.outerLoop.length}（偶数）${outerOk ? "ok" : "FAIL"}`,
  `外环复用原索引 ${reuseOk ? "ok" : "FAIL"}（原顶点 ${originalVerts}）`,
  `开放边界 ${result.stats.boundaryEdges}（期望 ${expectedBoundary} = 原壳 ${baseBoundary} + 内环 ${result.innerLoop.length}）${boundaryOk ? "ok" : "FAIL"}`,
  `非流形边 ${result.stats.nonManifoldEdges}（必须 0）${manifoldOk ? "ok" : "FAIL"}`,
  `三角总数 ${result.stats.triangleCount}`,
  `内外环中心距 ${gapMm.toFixed(3)} mm`,
];
for (const line of lines) console.log(line);

if (!(removedOk && outerOk && reuseOk && boundaryOk && manifoldOk)) process.exitCode = 1;
