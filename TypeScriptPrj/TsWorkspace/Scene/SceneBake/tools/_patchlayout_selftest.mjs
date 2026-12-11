// 面片布局自检：Coons + 共享曲线必须满足四条硬性质。
//
//  1. **平面还原**：四条直边围出的片，内部点必须精确落在同一平面上。
//     Coons 的减项写错（少减一项/多项）时中心会鼓起来或塌下去，这条立刻抓到。
//  2. **共享边零缝**：两片共用一条曲线时，顶点数 = 各自独立之和 − 共享点数，
//     且共享边上不产生 boundaryEdges。
//  3. **无缺陷**：非流形边为 0。
//  4. **错装配必报**：角点不一致要抛，而不是悄悄给出一个拧着的面。

import { buildPatchLayout } from "../build/bake/patchLayout.js";
import { sampleCoonsGrid } from "../build/bake/coons.js";

let failed = 0;
const ok = (label, pass, detail = "") => {
  console.log(`${label} ${detail}${pass ? "ok" : "FAIL"}`);
  if (!pass) failed += 1;
};

const seg = (a, b, n) =>
  Array.from({ length: n + 1 }, (_, i) => [
    a[0] + ((b[0] - a[0]) * i) / n,
    a[1] + ((b[1] - a[1]) * i) / n,
    a[2] + ((b[2] - a[2]) * i) / n,
  ]);

// ── 1. 平面还原 ──
{
  const nu = 6;
  const nv = 5;
  const c0 = seg([0, 0, 0], [0.1, 0, 0], nu);
  const c1 = seg([0, 0.08, 0], [0.1, 0.08, 0], nu);
  const d0 = seg([0, 0, 0], [0, 0.08, 0], nv);
  const d1 = seg([0.1, 0, 0], [0.1, 0.08, 0], nv);
  const grid = sampleCoonsGrid({ c0, c1, d0, d1 });
  let maxZ = 0;
  let maxDev = 0;
  for (let j = 0; j <= nv; j++) {
    for (let i = 0; i <= nu; i++) {
      const p = grid[j * (nu + 1) + i];
      maxZ = Math.max(maxZ, Math.abs(p[2]));
      maxDev = Math.max(maxDev, Math.hypot(p[0] - (0.1 * i) / nu, p[1] - (0.08 * j) / nv));
    }
  }
  ok("平面还原 z 偏差", maxZ < 1e-12, `maxZ=${maxZ.toExponential(2)}`);
  ok("平面还原 双线性位置", maxDev < 1e-12, `maxDev=${maxDev.toExponential(2)}`);
}

// ── 2/3. 方框切成上下两片，共用水平中线 ──
{
  const NU = 6;
  const NV = 4;
  const curves = [
    { id: "bottom", points: seg([0, 0, 0], [0.1, 0, 0], NU) },
    { id: "mid", points: seg([0, 0.05, 0], [0.1, 0.05, 0], NU) },
    { id: "top", points: seg([0, 0.1, 0], [0.1, 0.1, 0], NU) },
    { id: "leftLow", points: seg([0, 0, 0], [0, 0.05, 0], NV) },
    { id: "leftHigh", points: seg([0, 0.05, 0], [0, 0.1, 0], NV) },
    { id: "rightLow", points: seg([0.1, 0, 0], [0.1, 0.05, 0], NV) },
    { id: "rightHigh", points: seg([0.1, 0.05, 0], [0.1, 0.1, 0], NV) },
  ];
  const patches = [
    { id: "low", c0: { curve: "bottom" }, c1: { curve: "mid" }, d0: { curve: "leftLow" }, d1: { curve: "rightLow" } },
    { id: "high", c0: { curve: "mid" }, c1: { curve: "top" }, d0: { curve: "leftHigh" }, d1: { curve: "rightHigh" } },
  ];
  const s = buildPatchLayout({ curves, patches }).stats;
  // 独立两片 = (NU+1)(NV+1)×2 = 7×5×2 = 70；共用 mid 的 7 点后应为 63。
  ok("共享边 顶点数", s.vertexCount === 63, `vertexCount=${s.vertexCount}（期望 63）`);
  ok("共享曲线计数", s.sharedCurves === 1, `sharedCurves=${s.sharedCurves}`);
  ok("非流形边", s.nonManifoldEdges === 0, `nonManifold=${s.nonManifoldEdges}`);
  // 外轮廓：bottom 6 + top 6 + 左(low 4 + high 4) + 右(low 4 + high 4) = 28 段。
  // 左右被中线切成两段，所以是 28 而不是 2×(NU+NV)=20 —— 这是「边即拓扑」的直接后果，
  // 不是漏洞：mid 被两片各用一次，不计入 boundary。
  ok("开放边界", s.boundaryEdges === 28, `boundaryEdges=${s.boundaryEdges}（期望 28）`);
  ok("三角数", s.triangleCount === 2 * NU * NV * 2, `tri=${s.triangleCount}`);
}

// ── 4. 错装配必报 ──
{
  let threw = false;
  try {
    buildPatchLayout({
      curves: [
        { id: "a", points: [[0, 0, 0], [0.1, 0, 0]] },
        { id: "b", points: [[0, 0, 0], [0.1, 0.001, 0]] },
        { id: "c", points: [[0, 0, 0], [0, 0.1, 0]] },
        { id: "d", points: [[0.1, 0, 0], [0.1, 0.1, 0]] },
      ],
      patches: [{ id: "p", c0: { curve: "a" }, c1: { curve: "b" }, d0: { curve: "c" }, d1: { curve: "d" } }],
    });
  } catch {
    threw = true;
  }
  ok("角点不一致必报", threw, threw ? "" : "没抛错");
}

// ── 5. 环带：闭环之间铺同心环，内环即孔 ──
{
  const ring = (r, n, z = 0) =>
    Array.from({ length: n }, (_, i) => {
      const a = (i / n) * Math.PI * 2;
      return [Math.cos(a) * r, Math.sin(a) * r, z];
    });
  const N = 16;
  const curves = [
    { id: "rim", points: ring(0.04, N), closed: true },
    { id: "hole", points: ring(0.012, N), closed: true },
  ];
  const bands = [{ id: "lid", outer: "rim", inner: "hole", rings: 2, depth: [0, -0.004] }];
  const r = buildPatchLayout({ curves, bands });
  const s = r.stats;
  // rings=2 = 两条带 → 三圈（rim + 1 中间环 + hole），各 16 点。
  ok("环带 顶点数", s.vertexCount === N * 3, `vertexCount=${s.vertexCount}（期望 ${N * 3}）`);
  ok("环带 三角数", s.triangleCount === N * 2 * 2, `tri=${s.triangleCount}（期望 ${N * 2 * 2}）`);
  ok("环带 非流形", s.nonManifoldEdges === 0, `nonManifold=${s.nonManifoldEdges}`);
  // 只有 rim 和 hole 两圈是开放边界：16 + 16 = 32。
  ok("环带 开放边界", s.boundaryEdges === 32, `boundaryEdges=${s.boundaryEdges}（期望 32）`);
  ok("环带 计数", s.bandCount === 1, `bandCount=${s.bandCount}`);
  // 深度必须真的把中间环推进去（−z 方向），否则「孔」只是个平环。
  const pos = r.geometry.getAttribute("position");
  let minZ = Infinity;
  for (let i = 0; i < pos.count; i++) minZ = Math.min(minZ, pos.getZ(i));
  ok("环带 深度推进", minZ < -0.0039, `minZ=${minZ.toFixed(5)}（期望 ≈ −0.004）`);
}

// ── 6. 闭环切段：range 让闭环的一段当片的边，和整环共用同一批顶点 ──
{
  const ring = (r, n) =>
    Array.from({ length: n }, (_, i) => {
      const a = (i / n) * Math.PI * 2;
      return [Math.cos(a) * r, Math.sin(a) * r, 0];
    });
  const arc = (r, a0, a1, n) =>
    Array.from({ length: n + 1 }, (_, i) => {
      const a = a0 + ((a1 - a0) * i) / n;
      return [Math.cos(a) * r, Math.sin(a) * r, 0];
    });
  const N = 16;
  const rim = ring(0.04, N);
  // rim 的索引 0..8 正好是角度 0→π 的 9 个点；外面套一条同角度的 9 点弧，
  // 两条径向直边把它们连起来 → 一个几何上完全闭合的环形扇区。
  const outerArc = arc(0.06, 0, Math.PI, 8);
  const curves = [
    { id: "rim", points: rim, closed: true },
    { id: "hole", points: ring(0.012, N), closed: true },
    { id: "fan", points: outerArc },
    { id: "radialA", points: seg(rim[0], outerArc[0], 8) },
    { id: "radialB", points: seg(rim[8], outerArc[8], 8) },
  ];
  const bands = [{ id: "lid", outer: "rim", inner: "hole", rings: 1 }];
  const patches = [
    {
      id: "sector",
      c0: { curve: "rim", range: [0, 8] },
      c1: { curve: "fan" },
      d0: { curve: "radialA" },
      d1: { curve: "radialB" },
    },
  ];
  let threw = null;
  let res = null;
  try {
    res = buildPatchLayout({ curves, bands, patches });
  } catch (e) {
    threw = e;
  }
  ok("闭环切段 可装配", threw === null, threw ? String(threw.message).slice(0, 80) : "");
  if (res) {
    ok(
      "闭环切段 共享曲线",
      res.stats.sharedCurves === 1,
      `sharedCurves=${res.stats.sharedCurves}（rim 被 band + 片共用）`,
    );
    ok("闭环切段 非流形", res.stats.nonManifoldEdges === 0, `nonManifold=${res.stats.nonManifoldEdges}`);
    // rim(16) + hole(16) + 片内部：扇区 9×9 减去与 rim 共用的 9 点 = 72。
    ok("闭环切段 顶点数", res.stats.vertexCount === N * 2 + 72, `vertexCount=${res.stats.vertexCount}`);
  } else {
    ok("闭环切段 共享曲线", false, "未产出");
    ok("闭环切段 非流形", false, "未产出");
    ok("闭环切段 顶点数", false, "未产出");
  }
}

console.log(failed === 0 ? "\n全部通过" : `\n${failed} 项失败`);
process.exit(failed === 0 ? 0 : 1);
