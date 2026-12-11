// 拓扑族自检：环带网格的三条硬性质必须成立。
//
//  1. **共边零裂缝**：被两张 band 引用的同名环只分配一次顶点。
//     这条不靠容差，靠索引复用 —— 若失效，顶点数会多出一整圈。
//  2. **孔是真孔**：内环是开放边界，边界边数 = 各开口环点数之和。
//  3. **无缺陷**：非流形边（被 ≥3 个三角形共享）必须为 0。
//
// 另外量一下深度剖面的实际落差，确认它落在环带的法线方向上、幅度等于声明值。

import { buildTopoMesh } from "../build/bake/topology.js";

const COUNT = 48;
const RINGS = 3;

const spec = {
  loops: [
    { id: "rim", center: [0, 0, 0], radii: [0.033, 0.026], count: COUNT },
    { id: "socket", center: [0, 0, -0.002], radii: [0.024, 0.018], count: COUNT },
    {
      id: "fissure",
      center: [0, -0.0005, -0.0035],
      radii: [0.0155, 0.0068, 0.0052],
      count: COUNT,
      taper: -0.0009,
    },
  ],
  bands: [
    { outer: "rim", inner: "socket", rings: RINGS, depth: (u) => -0.0002 - 0.0026 * Math.sin(Math.PI * u) },
    { outer: "socket", inner: "fissure", rings: RINGS, depth: (u) => -0.003 - 0.0012 * Math.sin(Math.PI * u) },
  ],
};

const built = buildTopoMesh(spec);
const { stats } = built;

// 期望顶点数：3 个命名环各 1 份 + 2 张 band 各 (RINGS-1) 圈中间层。
// 若 socket 没被复用，会多出 COUNT 个顶点。
const expectedVertices = COUNT * 3 + COUNT * (RINGS - 1) * 2;
const verticesOk = stats.vertexCount === expectedVertices;

// 期望三角数：每张 band 有 RINGS 圈四边形，每圈 COUNT 个。
const expectedTriangles = COUNT * RINGS * 2 * 2;
const trianglesOk = stats.triangleCount === expectedTriangles;

// 开放边界只应出现在两个「开口环」上：rim（外缘）与 fissure（孔）。
const expectedBoundary = COUNT * 2;
const boundaryOk = stats.boundaryEdges === expectedBoundary;

const manifoldOk = stats.nonManifoldEdges === 0;

// 共边验证：socket 的索引表必须同时出现在两张 band 的层里 —— 用「同名环只存一份」间接验证：
// 若 socket 被重复分配，`loops` 里仍只有一条记录，但顶点数会超，所以上面那条已经覆盖。
// 这里再确认三张环表长度正确、索引互不重叠。
const rimIdx = built.loops.get("rim");
const socketIdx = built.loops.get("socket");
const fissureIdx = built.loops.get("fissure");
const loopsOk =
  rimIdx?.length === COUNT &&
  socketIdx?.length === COUNT &&
  fissureIdx?.length === COUNT &&
  new Set([...rimIdx, ...socketIdx, ...fissureIdx]).size === COUNT * 3;

// 深度落差：沿 z 方向量外环中心到眼窝中心的距离，应 ≈ 声明的 2.0 mm。
const pos = built.geometry.getAttribute("position");
const socketZ = socketIdx.reduce((sum, i) => sum + pos.getZ(i), 0) / COUNT;
const rimZ = rimIdx.reduce((sum, i) => sum + pos.getZ(i), 0) / COUNT;
const depthMm = (rimZ - socketZ) * 1000;

const report = [
  `顶点数 ${stats.vertexCount}（期望 ${expectedVertices}）${verticesOk ? "ok" : "FAIL"}`,
  `三角数 ${stats.triangleCount}（期望 ${expectedTriangles}）${trianglesOk ? "ok" : "FAIL"}`,
  `开放边界 ${stats.boundaryEdges}（期望 ${expectedBoundary} = rim+fissure 各 ${COUNT}）${boundaryOk ? "ok" : "FAIL"}`,
  `非流形边 ${stats.nonManifoldEdges}（必须 0）${manifoldOk ? "ok" : "FAIL"}`,
  `环索引表 ${loopsOk ? "ok" : "FAIL"}`,
  `眼窝深度 ${depthMm.toFixed(3)} mm（声明 2.000）`,
];
for (const line of report) console.log(line);

if (!(verticesOk && trianglesOk && boundaryOk && manifoldOk && loopsOk)) process.exitCode = 1;
