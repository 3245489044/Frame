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
  readonly triangleCount: number;
  readonly vertexCount: number;
}

const EPS = 1e-9;

/**
 * 几何门禁口径（单点定义，供 quality 检查与简化 / UV 等算子共用同一阈值）。
 *
 * 修改此处即同时改变检查与规则的阈值，避免两处口径漂移。
 */
export const QUALITY_GATE = {
  /** 退化三角面积阈值（㎡）：低于视为零面积。 */
  degenerateArea: 1e-9,
  /** 硬边法线夹角阈值（度）。 */
  hardEdgeDegrees: 22,
  /** UV 拉伸判定比值：面积比落在 [1/ratio, ratio] 视为可接受。 */
  uvStretchRatio: 3,
} as const;

/** UV 拉伸判定阈值：面积比落在 [1/3, 3] 视为可接受。 */
const UV_STRETCH_RATIO = QUALITY_GATE.uvStretchRatio;
/** 硬边法线夹角阈值（度）。 */
const HARD_EDGE_DEG = QUALITY_GATE.hardEdgeDegrees;

function triArea3d(p: ArrayLike<number>, a: number, b: number, c: number): number {
  const ax = p[a * 3];
  const ay = p[a * 3 + 1];
  const az = p[a * 3 + 2];
  const bx = p[b * 3] - ax;
  const by = p[b * 3 + 1] - ay;
  const bz = p[b * 3 + 2] - az;
  const cx = p[c * 3] - ax;
  const cy = p[c * 3 + 1] - ay;
  const cz = p[c * 3 + 2] - az;
  const nx = by * cz - bz * cy;
  const ny = bz * cx - bx * cz;
  const nz = bx * cy - by * cx;
  return 0.5 * Math.hypot(nx, ny, nz);
}

function triArea2d(uv: ArrayLike<number>, a: number, b: number, c: number): number {
  const ax = uv[a * 2];
  const ay = uv[a * 2 + 1];
  const bx = uv[b * 2] - ax;
  const by = uv[b * 2 + 1] - ay;
  const cx = uv[c * 2] - ax;
  const cy = uv[c * 2 + 1] - ay;
  return 0.5 * Math.abs(bx * cy - by * cx);
}

function faceNormal(p: ArrayLike<number>, a: number, b: number, c: number): [number, number, number] {
  const ax = p[a * 3];
  const ay = p[a * 3 + 1];
  const az = p[a * 3 + 2];
  const bx = p[b * 3] - ax;
  const by = p[b * 3 + 1] - ay;
  const bz = p[b * 3 + 2] - az;
  const cx = p[c * 3] - ax;
  const cy = p[c * 3 + 1] - ay;
  const cz = p[c * 3 + 2] - az;
  const nx = by * cz - bz * cy;
  const ny = bz * cx - bx * cz;
  const nz = bx * cy - by * cx;
  const length = Math.hypot(nx, ny, nz);
  if (length < EPS) return [0, 0, 0];
  return [nx / length, ny / length, nz / length];
}

/** 边键：两个顶点编号升序拼接，避免 (a,b)/(b,a) 被当成两条边。 */
function edgeKey(a: number, b: number): string {
  return a < b ? `${a}|${b}` : `${b}|${a}`;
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
    if (area3d < EPS) degenerate++;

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
    if (source.uvs && source.uvs.length === vertexCount * 2 && area3d > EPS) {
      const area2d = triArea2d(source.uvs, a, b, c);
      if (area2d > EPS) {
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

  // 硬边：遍历每条边，取共享它的两个三角形的面法线夹角。
  let hardEdges = 0;
  const edgeTriangles = new Map<string, number[]>();
  for (let tri = 0; tri < triangleCount; tri++) {
    const a = indices[tri * 3];
    const b = indices[tri * 3 + 1];
    const c = indices[tri * 3 + 2];
    for (const [x, y] of [[a, b], [b, c], [c, a]] as const) {
      edgeTriangles.set(edgeKey(x, y), [...(edgeTriangles.get(edgeKey(x, y)) ?? []), tri]);
    }
  }
  const hardEdgeCos = Math.cos((HARD_EDGE_DEG * Math.PI) / 180);
  for (const list of edgeTriangles.values()) {
    if (list.length !== 2) continue;
    const [t0, t1] = list;
    const n0 = faceNormal(positions, indices[t0 * 3], indices[t0 * 3 + 1], indices[t0 * 3 + 2]);
    const n1 = faceNormal(positions, indices[t1 * 3], indices[t1 * 3 + 1], indices[t1 * 3 + 2]);
    const dot = n0[0] * n1[0] + n0[1] * n1[1] + n0[2] * n1[2];
    if (dot < hardEdgeCos) hardEdges++;
  }

  return {
    degenerateTriangles: degenerate,
    nonManifoldEdges: nonManifold,
    duplicateTriangles: duplicate,
    isolatedVertices: isolated,
    uvStretchAverage: stretchSamples > 0 ? stretchSum / stretchSamples : null,
    uvStretchedTriangles: stretched,
    hardEdges,
    triangleCount,
    vertexCount,
  };
}
