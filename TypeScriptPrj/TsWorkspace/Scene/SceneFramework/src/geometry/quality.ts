/**
 * 几何质量分析 —— 引擎无关纯计算。
 *
 * 输入是一个网格的 position / normal / uv / index（与 GLB 读回结构对齐），
 * 输出一组可门禁的质量指标。不创建 THREE 对象、不依赖 DOM，可在 Node 单测里直接断言。
 *
 * 检查项：
 * - 退化三角：零面积（三点共线或重合）。
 * - 非流形边：一条边被 ≥3 个三角形共享（闭合流形应每条边恰好 2 个三角）。
 * - 重复三角：同一组顶点（排序后）出现多次。
 * - 孤立顶点：未被任何三角形引用。
 * - UV 拉伸：三角形在 UV 平面与 3D 平面的面积比偏离 1（仅在有 UV 时计算）。
 * - 硬边统计：相邻两面法线夹角超过阈值的边数（只记账，不判失败）。
 */

export interface QualitySource {
  readonly positions: ArrayLike<number>;
  readonly normals?: ArrayLike<number> | null;
  readonly uvs?: ArrayLike<number> | null;
  readonly indices: ArrayLike<number>;
}

export interface QualityReport {
  /** 退化三角数（error 级候选）。 */
  readonly degenerateTriangles: number;
  /** 非流形边数（error 级候选）。 */
  readonly nonManifoldEdges: number;
  /** 重复三角组数（warning 级候选）。 */
  readonly duplicateTriangles: number;
  /** 未被引用的顶点数（warning 级候选）。 */
  readonly isolatedVertices: number;
  /** 平均 UV 拉伸比（无 UV 时为 null）；1 = 无拉伸。 */
  readonly uvStretchAverage: number | null;
  /** UV 拉伸比超过阈值的三角数。 */
  readonly uvStretchedTriangles: number;
  /** 硬边数（相邻面法线夹角 > 阈值）。 */
  readonly hardEdges: number;
  /**
   * 硬边未拆分计数：几何上是硬边（二面角 ≥ `hardEdgeDegrees`），但两侧三角在该边两端的光滑法线仍相同
   * （着色跨过硬边 → 读起来像「圆角被抹平 / 破面」）。`null` = 输入无 normals，无法判定。
   * 判据：`hardEdgeUnsplit === 0` 即 `geo.hardedge_sanity` 通过（B0-3）。
   */
  readonly hardEdgeUnsplit: number | null;
  readonly triangleCount: number;
  readonly vertexCount: number;
}

import { GEOM_EPS } from "../math/num.js";
import { faceNormal3d, triArea3d } from "../math/vec3.js";
import { NORMALS_DEFAULT_AUTO_SMOOTH } from "../ir/contract/opsContracts.js";
import { edgeKey } from "./topology.js";

/**
 * 几何门禁口径（单点定义，供 quality 检查与简化 / UV 等算子共用同一阈值）。
 *
 * 修改此处即同时改变检查与规则的阈值，避免两处口径漂移。
 * `hardEdgeDegrees` 引用 ops 契约的 `NORMALS_DEFAULT_AUTO_SMOOTH`：
 * ops.normals 缺省拆点角度与门禁硬边判定必须同值，否则会出现「门禁判硬边、算子按光滑不拆」。
 */
export const QUALITY_GATE = {
  /** 退化三角面积阈值（㎡）：低于视为零面积。 */
  degenerateArea: 1e-9,
  /** 硬边法线夹角阈值（度）——与 ops.normals 缺省 autoSmooth 同源。 */
  hardEdgeDegrees: NORMALS_DEFAULT_AUTO_SMOOTH,
  /**
   * 硬边判定容差（度）：只有二面角严格超过 `hardEdgeDegrees + hardEdgeToleranceDeg` 才记硬边。
   * 回读的 GLB 顶点走 KHR_mesh_quantization 量化，正好等于阈值的边（如 12 段柱相邻侧面 30°）
   * 量化后读到 30.0056°；不留容差会把本应光滑的边界边误判为「硬边未拆」。
   */
  hardEdgeToleranceDeg: 0.05,
  /** UV 拉伸判定比值：面积比落在 [1/ratio, ratio] 视为可接受。 */
  uvStretchRatio: 3,
  /** 顶点焊接位置量化步长（坐标差小于该值视为同一顶点）。 */
  weldEpsilon: 1e-5,
  /** UV 接缝量化步长（UV 差小于该值视为同缝）。 */
  uvSeamEpsilon: 1e-4,
  /** 量化回退步长：用户未给焊接容差时的兜底精度。 */
  quantFallback: 1e-9,
} as const;

/** UV 拉伸判定阈值：面积比落在 [1/3, 3] 视为可接受。 */
const UV_STRETCH_RATIO = QUALITY_GATE.uvStretchRatio;
/** 硬边法线夹角阈值（度，含量化回读容差）。 */
const HARD_EDGE_DEG = QUALITY_GATE.hardEdgeDegrees + QUALITY_GATE.hardEdgeToleranceDeg;

function triArea2d(uv: ArrayLike<number>, a: number, b: number, c: number): number {
  const ax = uv[a * 2];
  const ay = uv[a * 2 + 1];
  const bx = uv[b * 2] - ax;
  const by = uv[b * 2 + 1] - ay;
  const cx = uv[c * 2] - ax;
  const cy = uv[c * 2 + 1] - ay;
  return 0.5 * Math.abs(bx * cy - by * cx);
}

export function analyzeGeometry(source: QualitySource): QualityReport {
  const positions = source.positions;
  const indices = source.indices;
  const vertexCount = positions.length / 3;
  const triangleCount = Math.floor(indices.length / 3);

  let degenerate = 0;
  let duplicate = 0;
  let isolated = 0;
  // 第一遍只收集逐三角密度比；归一与判定在收集完成后做（需要中位数）。
  const stretchRatios: number[] = [];
  const stretchIndex: number[] = [];

  const edgeCount = new Map<string, number>();
  const referenced = new Uint8Array(vertexCount);
  const triangleSet = new Set<string>();

  for (let tri = 0; tri < triangleCount; tri++) {
    const a = indices[tri * 3];
    const b = indices[tri * 3 + 1];
    const c = indices[tri * 3 + 2];

    referenced[a] = 1;
    referenced[b] = 1;
    referenced[c] = 1;

    const area3d = triArea3d(positions, a, b, c);
    if (area3d < GEOM_EPS) degenerate++;

    // 重复三角：顶点集合排序后作为键。
    const sorted = [a, b, c].sort((x, y) => x - y).join(",");
    if (triangleSet.has(sorted)) duplicate++;
    else triangleSet.add(sorted);

    // 边共享计数。
    for (const [x, y] of [[a, b], [b, c], [c, a]] as const) {
      const key = edgeKey(x, y);
      edgeCount.set(key, (edgeCount.get(key) ?? 0) + 1);
    }

    // UV 拉伸：先记下每个三角的「UV 面积 / 3D 面积」，最后按本网格的中位数归一。
    // 直接拿比值与常数比是尺度相关的：参数域 UV（0..1 铺满整件）比值在 1e-4 量级，
    // 米制 UV（1 单位 = 固定米数）比值在 4 量级，同一份几何会因为 UV 口径不同被判成
    // 「全件拉伸」。真正的拉伸是**同一网格内**纹素密度忽大忽小，所以判据必须是
    // 相对本网格中位密度的偏差。
    if (source.uvs && source.uvs.length === vertexCount * 2 && area3d > GEOM_EPS) {
      const area2d = triArea2d(source.uvs, a, b, c);
      if (area2d > GEOM_EPS) {
        stretchRatios.push(area2d / area3d);
        stretchIndex.push(stretchRatios.length - 1);
      } else {
        stretchIndex.push(-1);
      }
    } else {
      stretchIndex.push(-1);
    }
  }

  // UV 拉伸（第二遍）：以本网格中位密度为基准，偏离超过阈值才算拉伸。
  let stretchSum = 0;
  let stretchSamples = 0;
  let stretched = 0;
  if (stretchRatios.length > 0) {
    const sortedRatios = [...stretchRatios].sort((x, y) => x - y);
    const median = sortedRatios[Math.floor(sortedRatios.length / 2)] ?? 1;
    for (const index of stretchIndex) {
      if (index < 0) continue;
      const ratio = stretchRatios[index] / median;
      stretchSum += ratio;
      stretchSamples++;
      if (ratio > UV_STRETCH_RATIO || ratio < 1 / UV_STRETCH_RATIO) stretched++;
    }
  }

  let nonManifold = 0;
  for (const count of edgeCount.values()) {
    if (count > 2) nonManifold++;
  }

  for (let vertex = 0; vertex < vertexCount; vertex++) {
    if (referenced[vertex] === 0) isolated++;
  }

  // 硬边：遍历每条边，取共享它的两个三角形的面法线夹角；同时检查硬边两侧的「光滑法线」是否已拆分
  // （硬边两侧若仍共享同一个顶点法线，着色会在硬边上被抹平——`hardEdgeUnsplit`）。
  let hardEdges = 0;
  let hardEdgeUnsplit = 0;
  const normals = source.normals && source.normals.length === vertexCount * 3 ? source.normals : null;
  const edgeTriangles = new Map<string, number[]>();
  for (let tri = 0; tri < triangleCount; tri++) {
    const a = indices[tri * 3];
    const b = indices[tri * 3 + 1];
    const c = indices[tri * 3 + 2];
    for (const [x, y] of [[a, b], [b, c], [c, a]] as const) {
      const key = edgeKey(x, y);
      const bucket = edgeTriangles.get(key);
      if (bucket) bucket.push(tri);
      else edgeTriangles.set(key, [tri]);
    }
  }
  const hardEdgeCos = Math.cos((HARD_EDGE_DEG * Math.PI) / 180);
  for (const list of edgeTriangles.values()) {
    if (list.length !== 2) continue;
    const [t0, t1] = list;
    const n0 = faceNormal3d(positions, indices[t0 * 3], indices[t0 * 3 + 1], indices[t0 * 3 + 2]);
    const n1 = faceNormal3d(positions, indices[t1 * 3], indices[t1 * 3 + 1], indices[t1 * 3 + 2]);
    const dot = n0[0] * n1[0] + n0[1] * n1[1] + n0[2] * n1[2];
    if (dot < hardEdgeCos) {
      hardEdges++;
      if (normals) {
        let split = false;
        for (let c = 0; c < 3 && !split; c += 1) {
          const v = indices[t0 * 3 + c]!;
          // 该顶点同时属于 t1 时才有可比的角法线（同一顶点索引 = 硬边两端之一）。
          for (let d = 0; d < 3; d += 1) {
            if (indices[t1 * 3 + d] !== v) continue;
            const a = (t0 * 3 + c) * 3;
            const b = (t1 * 3 + d) * 3;
            const dn = normals[a]! * normals[b]! + normals[a + 1]! * normals[b + 1]! + normals[a + 2]! * normals[b + 2]!;
            if (dn < 0.999) split = true;
          }
        }
        if (!split) hardEdgeUnsplit++;
      }
    }
  }

  return {
    degenerateTriangles: degenerate,
    nonManifoldEdges: nonManifold,
    duplicateTriangles: duplicate,
    isolatedVertices: isolated,
    uvStretchAverage: stretchSamples > 0 ? stretchSum / stretchSamples : null,
    uvStretchedTriangles: stretched,
    hardEdges,
    hardEdgeUnsplit: normals ? hardEdgeUnsplit : null,
    triangleCount,
    vertexCount,
  };
}

/** 纹素密度度量（B0-4）：与 `analyzeGeometry` 同源同输入，单列纯函数，不增加主审计循环负担。 */
export interface UvDensityReport {
  /**
   * 每米几何对应的 UV 单位（面积加权均值：Σ√(a2d/a3d)·a3d / Σa3d）。
   * 乘参考贴图边长即得 px/m；无 UV 或无可统计三角 → `null`。
   */
  readonly uvPerMeter: number | null;
  /** 每米 UV 单位、按面积加权的中位（抗离群薄片）；无 → `null`。 */
  readonly medianUvPerMeter: number | null;
  /** 参与统计的三角数（a3d > EPS 且 a2d > EPS）。 */
  readonly sampledTriangles: number;
  /** 参与统计三角的 3D 面积和（㎡），供多网格汇总按面积加权。 */
  readonly sampledArea: number;
}

const EMPTY_UV_DENSITY: UvDensityReport = {
  uvPerMeter: null,
  medianUvPerMeter: null,
  sampledTriangles: 0,
  sampledArea: 0,
};

/**
 * 纹素密度（UV 单位 / 米）：面积加权均值 + 面积加权中位。
 *
 * 口径：逐三角取密度 √(UV 面积 / 3D 面积)（√ 使 u/v 两轴缩放一致时线性），
 * `uvPerMeter × 贴图边长(px)` 即 px/m；与 `uvStretchAverage`（相对本网格中位的比值）不同，
 * 这是绝对尺度度量，可跨件比档位。
 */
export function measureUvDensity(source: QualitySource): UvDensityReport {
  const uvs = source.uvs;
  const positions = source.positions;
  const indices = source.indices;
  const vertexCount = positions.length / 3;
  if (!uvs || uvs.length !== vertexCount * 2) return EMPTY_UV_DENSITY;
  const triangleCount = Math.floor(indices.length / 3);
  const samples: { density: number; area: number }[] = [];
  let areaSum = 0;
  let densityAreaSum = 0;
  for (let tri = 0; tri < triangleCount; tri++) {
    const a = indices[tri * 3];
    const b = indices[tri * 3 + 1];
    const c = indices[tri * 3 + 2];
    const area3d = triArea3d(positions, a, b, c);
    if (!(area3d > GEOM_EPS)) continue;
    const area2d = triArea2d(uvs, a, b, c);
    if (!(area2d > GEOM_EPS)) continue;
    const density = Math.sqrt(area2d / area3d);
    samples.push({ density, area: area3d });
    areaSum += area3d;
    densityAreaSum += density * area3d;
  }
  if (samples.length === 0 || !(areaSum > 0)) return EMPTY_UV_DENSITY;
  samples.sort((x, y) => x.density - y.density);
  let median = samples[samples.length - 1].density;
  let acc = 0;
  for (const s of samples) {
    acc += s.area;
    if (acc >= areaSum / 2) { median = s.density; break; }
  }
  return {
    uvPerMeter: densityAreaSum / areaSum,
    medianUvPerMeter: median,
    sampledTriangles: samples.length,
    sampledArea: areaSum,
  };
}
