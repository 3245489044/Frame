/**
 * 共面分组（coplanar groups）—— 网格「三角面 → 平面簇」纯计算，零依赖、确定性。
 *
 * 两处消费共用同一实现（单一真源）：
 * - 切角内核（`framework/geometry/bevelCut`）：平面簇 = 倒角的外/内边界单元；
 * - 平面融并简化（`geometry/planarSimplify`，LOD 档位 `mode: 'planar'`）：簇内消去内部 / 共线顶点并重三角化。
 *
 * 语义：相邻三角形二面角 < angleTolDeg 才并组；`canMergeAcross` 可再叠加材质槽 / 硬边 / UV 缝等分隔约束。
 * 分组编号按「三角形下标升序首次出现」确定；并查集合并顺序 = 半边表插入序 → 结果确定性可复现。
 */

/** 三维向量。 */
export type CoplanarVec3 = [number, number, number];

/** 三角网格半边拓扑（三角法向 / 双面积 / 半边表 / 对偶半边）。 */
export interface CoplanarTriTopology {
  readonly triCount: number;
  /** 三角单位法向（长度 triCount × 3；零面积三角为零向量）。 */
  readonly normals: Float64Array;
  /** 三角双面积（= |cross|，长度 triCount）。 */
  readonly doubleArea: Float64Array;
  /** 无向边 → 两条有向半边 id（h = t*3 + k，起点 = indices[h]，终点 = indices[nextHalfEdge(h)]）；缺 = undefined。 */
  readonly edgeH0: Map<string, number>;
  readonly edgeH1: Map<string, number>;
  /** 半边 → 对偶半边（-1 = 开放边 / 非流形边）。 */
  readonly halfEdgeTwin: Int32Array;
  /** 半边 → 无向边序号（按半边首次出现顺序，0..edgeCount-1）。 */
  readonly halfEdgeEdge: Int32Array;
  readonly edgeCount: number;
  /** 非流形多出的半边数 + 开放边数（切角内核的「非水密」判据）。 */
  readonly badEdges: number;
  /** 只被 1 个三角引用的边数（开放边界）。 */
  readonly openEdges: number;
  /** 被 > 2 个三角引用的边数（非流形）。 */
  readonly nonManifoldEdges: number;
}

const EPS = 1e-12;

/** 半边 h 的下一角半边（同三角形内逆时针下一条）。 */
export function nextHalfEdge(h: number): number {
  const k = h % 3;
  return h - k + ((k + 1) % 3);
}

/** 构建三角网格半边拓扑（与 Saltline `deriveEdgeTopology` 同口径：边序号按半边首次出现顺序）。 */
export function buildTriTopology(positions: readonly number[], indices: readonly number[]): CoplanarTriTopology {
  const triCount = Math.floor(indices.length / 3);
  const normals = new Float64Array(triCount * 3);
  const doubleArea = new Float64Array(triCount);
  for (let t = 0; t < triCount; t++) {
    const a = indices[t * 3] as number;
    const b = indices[t * 3 + 1] as number;
    const c = indices[t * 3 + 2] as number;
    const ax = positions[a * 3] as number;
    const ay = positions[a * 3 + 1] as number;
    const az = positions[a * 3 + 2] as number;
    const ux = (positions[b * 3] as number) - ax;
    const uy = (positions[b * 3 + 1] as number) - ay;
    const uz = (positions[b * 3 + 2] as number) - az;
    const vx = (positions[c * 3] as number) - ax;
    const vy = (positions[c * 3 + 1] as number) - ay;
    const vz = (positions[c * 3 + 2] as number) - az;
    const nx = uy * vz - uz * vy;
    const ny = uz * vx - ux * vz;
    const nz = ux * vy - uy * vx;
    const l = Math.hypot(nx, ny, nz);
    doubleArea[t] = l;
    if (l > EPS) {
      normals[t * 3] = nx / l;
      normals[t * 3 + 1] = ny / l;
      normals[t * 3 + 2] = nz / l;
    }
  }
  const edgeH0 = new Map<string, number>();
  const edgeH1 = new Map<string, number>();
  const edgeIds = new Map<string, number>();
  const extra = new Map<string, number>();
  const halfEdgeTwin = new Int32Array(triCount * 3).fill(-1);
  const halfEdgeEdge = new Int32Array(triCount * 3).fill(-1);
  let badEdges = 0;
  let edgeCount = 0;
  for (let h = 0; h < triCount * 3; h++) {
    const a = indices[h] as number;
    const b = indices[nextHalfEdge(h)] as number;
    const key = a < b ? `${a}_${b}` : `${b}_${a}`;
    let eid = edgeIds.get(key);
    if (eid === undefined) {
      eid = edgeCount;
      edgeCount += 1;
      edgeIds.set(key, eid);
    }
    halfEdgeEdge[h] = eid;
    if (!edgeH0.has(key)) {
      edgeH0.set(key, h);
    } else if (!edgeH1.has(key)) {
      edgeH1.set(key, h);
      const first = edgeH0.get(key) as number;
      halfEdgeTwin[first] = h;
      halfEdgeTwin[h] = first;
    } else {
      badEdges += 1;
      extra.set(key, (extra.get(key) ?? 0) + 1);
      halfEdgeTwin[edgeH0.get(key) as number] = -1;
      halfEdgeTwin[edgeH1.get(key) as number] = -1;
      halfEdgeTwin[h] = -1;
    }
  }
  let openEdges = 0;
  for (const key of edgeH0.keys()) {
    if (!edgeH1.has(key)) {
      badEdges += 1;
      openEdges += 1;
    }
  }
  return {
    triCount,
    normals,
    doubleArea,
    edgeH0,
    edgeH1,
    halfEdgeTwin,
    halfEdgeEdge,
    edgeCount,
    badEdges,
    openEdges,
    nonManifoldEdges: extra.size,
  };
}

/** 取第 t 个三角形的单位法向。 */
export function triNormalOf(normals: Float64Array, t: number): CoplanarVec3 {
  return [normals[t * 3] as number, normals[t * 3 + 1] as number, normals[t * 3 + 2] as number];
}

/** 半边 h0 / h1 所在三角面的二面角（度，0..180；法向为零时按 90° 记）。 */
export function dihedralDegOf(topo: CoplanarTriTopology, h0: number, h1: number): number {
  const t0 = Math.floor(h0 / 3);
  const t1 = Math.floor(h1 / 3);
  const d =
    (topo.normals[t0 * 3] as number) * (topo.normals[t1 * 3] as number) +
    (topo.normals[t0 * 3 + 1] as number) * (topo.normals[t1 * 3 + 1] as number) +
    (topo.normals[t0 * 3 + 2] as number) * (topo.normals[t1 * 3 + 2] as number);
  const c = Math.max(-1, Math.min(1, d));
  return (Math.acos(c) * 180) / Math.PI;
}

/** 未并组边的原因：二面角超容差 / 被分隔约束拒绝 / 开放边界。 */
export type CoplanarCrossReason = "angle" | "delimit" | "boundary";

/** 跨组边（平面簇之间的边界边）。 */
export interface CoplanarCrossEdge {
  readonly key: string;
  readonly h0: number;
  /** 对偶半边；-1 = 开放边（只有 h0）。 */
  readonly h1: number;
  readonly dihedralDeg: number;
  readonly reason: CoplanarCrossReason;
}

export interface CoplanarGroupOptions {
  /** 共面角容差（度）：相邻二面角 < 它才并组；缺省 1e-3。 */
  readonly angleTolDeg?: number;
  /** 额外并组约束：返回 false 则不跨该边并组（材质槽 / 硬边 / UV 缝等分隔）。 */
  readonly canMergeAcross?: (h0: number, h1: number, edgeKey: string) => boolean;
}

export interface CoplanarGroupsResult {
  readonly topology: CoplanarTriTopology;
  readonly groupCount: number;
  /** 逐三角组号（0..groupCount-1；按三角形下标首次出现顺序编号）。 */
  readonly triGroup: Int32Array;
  /** 每组三角形下标（升序）。 */
  readonly groupTriangles: readonly (readonly number[])[];
  /** 每组法向（= 该组首个三角形的单位法向）。 */
  readonly groupNormals: readonly CoplanarVec3[];
  /** 未并组的边（按半边表插入序）。 */
  readonly crossEdges: readonly CoplanarCrossEdge[];
}

/** 共面分组：并查集按半边表插入序合并二面角 < angleTolDeg 的相邻三角。 */
export function coplanarGroups(
  positions: readonly number[],
  indices: readonly number[],
  options: CoplanarGroupOptions = {},
  topology?: CoplanarTriTopology,
): CoplanarGroupsResult {
  const angleTolDeg = options.angleTolDeg ?? 1e-3;
  const topo = topology ?? buildTriTopology(positions, indices);
  const triCount = topo.triCount;
  const parent = new Int32Array(triCount);
  for (let t = 0; t < triCount; t++) parent[t] = t;
  const find = (x: number): number => {
    let r = x;
    while ((parent[r] as number) !== r) r = parent[r] as number;
    let c = x;
    while ((parent[c] as number) !== r) {
      const nx = parent[c] as number;
      parent[c] = r;
      c = nx;
    }
    return r;
  };
  const crossEdges: CoplanarCrossEdge[] = [];
  for (const key of topo.edgeH0.keys()) {
    const h0 = topo.edgeH0.get(key) as number;
    const h1 = topo.edgeH1.get(key);
    if (h1 === undefined) {
      crossEdges.push({ key, h0, h1: -1, dihedralDeg: 180, reason: "boundary" });
      continue;
    }
    const deg = dihedralDegOf(topo, h0, h1);
    if (deg < angleTolDeg) {
      if (options.canMergeAcross !== undefined && !options.canMergeAcross(h0, h1, key)) {
        crossEdges.push({ key, h0, h1, dihedralDeg: deg, reason: "delimit" });
        continue;
      }
      const ra = find(Math.floor(h0 / 3));
      const rb = find(Math.floor(h1 / 3));
      if (ra !== rb) parent[ra] = rb;
    } else {
      crossEdges.push({ key, h0, h1, dihedralDeg: deg, reason: "angle" });
    }
  }
  const rootToGroup = new Map<number, number>();
  const triGroup = new Int32Array(triCount);
  const groupNormals: CoplanarVec3[] = [];
  const groupTriangles: number[][] = [];
  for (let t = 0; t < triCount; t++) {
    const r = find(t);
    let g = rootToGroup.get(r);
    if (g === undefined) {
      g = groupNormals.length;
      rootToGroup.set(r, g);
      groupNormals.push(triNormalOf(topo.normals, t));
      groupTriangles.push([]);
    }
    triGroup[t] = g;
    (groupTriangles[g] as number[]).push(t);
  }
  return { topology: topo, groupCount: groupNormals.length, triGroup, groupTriangles, groupNormals, crossEdges };
}