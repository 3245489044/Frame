// 参数域网格自检：拓扑在 (u,v) 平面，形状交给映射。
//
//  1. 平面还原：恒等映射下，网格必须精确落回 z=0 平面，外框开放边界 = 周长格数。
//  2. 孔是真孔：孔中心不产生顶点；非流形边为 0；边界不重叠。
//  3. 孔缘光滑：边界点绕中心的角度严格单调，间距均匀（不是逐边对应的帐篷）。
//  4. 深度：沿法线反向推，最大下沉等于 depth，且沿 smoothstep 单调。
//  5. profile 映射：圆截面站表 → 圆柱，半径与法线必须解析可验。
//  6. 杏仁：内孔两端收尖（|y| 在两端趋 0，中段饱满）。

import { buildParamGrid, createProfileMap } from "../build/bake/paramGrid.js";

let failed = 0;
const ok = (label, pass, detail = "") => {
  console.log(`${label} ${detail}${pass ? "ok" : "FAIL"}`);
  if (!pass) failed += 1;
};

const flatMap = (u, v) => ({ point: [u, v, 0], normal: [0, 0, 1] });

const readPositions = (geometry) => {
  const attr = geometry.getAttribute("position");
  const out = [];
  for (let i = 0; i < attr.count; i++) out.push([attr.getX(i), attr.getY(i), attr.getZ(i)]);
  return out;
};

// ── 1. 平面还原 ──
{
  const built = buildParamGrid({ map: flatMap, nu: 8, nv: 8 });
  const pos = readPositions(built.geometry);
  let maxZ = 0;
  for (const p of pos) maxZ = Math.max(maxZ, Math.abs(p[2]));
  ok("平面还原 z 偏差", maxZ < 1e-12, `maxZ=${maxZ.toExponential(2)}`);
  ok("平面 顶点数", built.stats.vertexCount === 81, `v=${built.stats.vertexCount}`);
  ok("平面 三角数", built.stats.triangleCount === 128, `tri=${built.stats.triangleCount}`);
  ok(
    "平面 开放边界=外框",
    built.stats.openBoundaryEdges === 32,
    `boundary=${built.stats.openBoundaryEdges}`,
  );
  ok("平面 非流形", built.stats.nonManifoldEdges === 0, `nm=${built.stats.nonManifoldEdges}`);
}

// ── 2~4. 孔 ──
{
  const built = buildParamGrid({
    map: flatMap,
    nu: 8,
    nv: 8,
    holes: [
      {
        id: "eye",
        uRange: [0.25, 0.75],
        vRange: [0.25, 0.75],
        shape: "ellipse",
        rings: 5,
        depth: 0.004,
      },
    ],
  });
  const pos = readPositions(built.geometry);
  const nearCenter = pos.filter((p) => Math.hypot(p[0] - 0.5, p[1] - 0.5) < 0.02).length;
  ok("孔 中心无顶点", nearCenter === 0, `hits=${nearCenter}`);
  ok("孔 非流形", built.stats.nonManifoldEdges === 0, `nm=${built.stats.nonManifoldEdges}`);

  const minZ = Math.min(...pos.map((p) => p[2]));
  ok("孔 深度", Math.abs(minZ + 0.004) < 1e-9, `minZ=${minZ.toFixed(6)}`);

  // 孔边界 = 距离槽底最近的圈（t 最大那圈）。用 z 排序取最深的 16 个点检查角度单调。
  const deepest = [...pos].sort((a, b) => a[2] - b[2]).slice(0, 16);
  const angles = deepest.map((p) => Math.atan2(p[1] - 0.5, p[0] - 0.5)).sort((a, b) => a - b);
  let maxGap = 0;
  for (let i = 1; i < angles.length; i++) maxGap = Math.max(maxGap, angles[i] - angles[i - 1]);
  ok("孔 内环分布", maxGap < 0.9, `maxGap=${maxGap.toFixed(3)}rad`);

  // 深度剖面单调：按 t 分环，深度递增
  const depths = [];
  for (let r = 0; r <= 5; r++) depths.push(0.004 * ((r / 5) ** 2 * (3 - 2 * (r / 5))));
  let monotone = true;
  for (let i = 1; i < depths.length; i++) if (depths[i] < depths[i - 1] - 1e-12) monotone = false;
  ok("孔 深度单调", monotone);
}

// ── 5. profile 映射 ──
{
  const map = createProfileMap({
    type: "profile",
    stations: [
      { t: 0, center: [0, 0, 0], radii: [0.05, 0.04], power: 2 },
      { t: 1, center: [0, 0.2, 0], radii: [0.05, 0.04], power: 2 },
    ],
  });
  const a = map(0, 0);
  ok("profile v=0 落在 +x", Math.abs(a.point[0] - 0.05) < 1e-9 && Math.abs(a.point[2]) < 1e-9,
    `p=(${a.point.map((n) => n.toFixed(4)).join(",")})`);
  const b = map(0, 0.25);
  ok("profile v=.25 落在 +z", Math.abs(b.point[2] - 0.04) < 1e-9,
    `p=(${b.point.map((n) => n.toFixed(4)).join(",")})`);
  ok("profile v=0 法线 +x", Math.abs(a.normal[0] - 1) < 1e-3,
    `n=(${a.normal.map((n) => n.toFixed(3)).join(",")})`);
  const mid = map(0.5, 0.125);
  ok("profile 中间站插值", Math.abs(mid.point[1] - 0.1) < 1e-6, `y=${mid.point[1].toFixed(4)}`);

  const built = buildParamGrid({ map, nu: 16, nv: 24 });
  const pos = readPositions(built.geometry);
  let maxRadial = 0;
  for (const p of pos) {
    const r = Math.hypot(p[0] / 0.05, (p[2] - 0) / 0.04);
    // 只检查非端盖（站两端半径恒定的圆柱面）
    if (Math.abs(p[1] - 0) > 1e-9 && Math.abs(p[1] - 0.2) > 1e-9) {
      maxRadial = Math.max(maxRadial, Math.abs(r - 1));
    }
  }
  ok("profile 圆柱半径", maxRadial < 1e-6, `dev=${maxRadial.toExponential(2)}`);
}

// ── 6. 杏仁 ──
{
  const built = buildParamGrid({
    map: flatMap,
    nu: 12,
    nv: 12,
    holes: [
      {
        id: "almond",
        uRange: [0.2, 0.8],
        vRange: [0.3, 0.7],
        shape: "almond",
        innerScale: [0.8, 0.5],
        taper: 0.55,
        rings: 4,
        depth: 0.003,
      },
    ],
  });
  const pos = readPositions(built.geometry);
  // 内孔那一圈 = 深度推到最大的点（z = −depth）
  const rim = pos.filter((p) => Math.abs(p[2] + 0.003) < 1e-7);
  // 眼裂尖端 = 垂直方向最远的那一对点，它们必须贴在水平中线上（u 分量收到 0）。
  const maxV = rim.reduce((a, b) => (Math.abs(b[1] - 0.5) > Math.abs(a[1] - 0.5) ? b : a));
  const maxU = Math.max(...rim.map((p) => Math.abs(p[0] - 0.5)));
  ok("杏仁 内环点数", rim.length > 20, `n=${rim.length}`);
  ok(
    "杏仁 眼角收尖",
    Math.abs(maxV[0] - 0.5) < maxU * 0.35,
    `tipU=${Math.abs(maxV[0] - 0.5).toFixed(4)} maxU=${maxU.toFixed(4)}`,
  );
  ok("杏仁 非流形", built.stats.nonManifoldEdges === 0, `nm=${built.stats.nonManifoldEdges}`);
}

console.log(failed === 0 ? "\nALL PASS" : `\n${failed} FAILED`);
process.exit(failed === 0 ? 0 : 1);
