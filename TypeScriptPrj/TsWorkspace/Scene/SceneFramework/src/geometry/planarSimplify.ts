/**
 * 平面融并简化（planar dissolve；对标 Blender Decimate `Planar` / Edit-Mode `Limited Dissolve`）—— 纯计算、确定性。
 *
 * 与 QEM 塌边（`geometry/simplifyExecute`）的分工：
 * - 塌边会移动顶点、改变轮廓；平面融并**不动任何保留顶点**，只在共面簇内消去「可去顶点」并用原有边界顶点重三角化：
 *   1) 内部顶点（全部关联三角都在同一共面簇、且星形链接边成单环）：消去后对邻居环耳切重三角化；
 *   2) 共线边界顶点（星形链接边成单一路径、两侧边界边夹角 < angleLimitDeg）：消去后同上；
 * - 簇间共享顶点（材质槽边界 / 硬边 / 簇间边界）永远不动 → 轮廓、硬边、材质分界逐点保持；
 * - `delimit.material / sharp / uvSeam` 决定共面簇是否跨边并组（分别读 `faceSlot` / `sharpTags`+`sharpEdge` / 角点 uv）；
 * - `targetTriangles`：按「组内最大法向偏角 errorDeg 升序 → 折减量降序」挑簇（贪心二分口径），未给 = 全部可融并组都融并；
 * - 新三角的 uv 取该簇内按顶点的角点 uv 表（簇内 uv 冲突 → 整组不动，如实计入 skippedGroups）；`faceSlot` 按簇首三角继承。
 *
 * 输入非流形（> 2 个三角共享一条边）时不做任何改动，`stats.skippedReason = 'non-manifold'`。
 */

import {
  buildTriTopology,
  coplanarGroups,
  nextHalfEdge,
  type CoplanarTriTopology,
  type CoplanarVec3,
} from "./coplanarGroups.js";

const EPS = 1e-12;
const UV_EPS = 1e-6;

type V3 = [number, number, number];
type V2 = [number, number];

function sub(a: V3, b: V3): V3 {
  return [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
}
function dot(a: V3, b: V3): number {
  return a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
}
function cross(a: V3, b: V3): V3 {
  return [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
}
function len(a: V3): number {
  return Math.hypot(a[0], a[1], a[2]);
}
function normalize(a: V3): V3 {
  const l = len(a);
  return l > EPS ? [a[0] / l, a[1] / l, a[2] / l] : [0, 0, 0];
}
function pAt(positions: ArrayLike<number>, v: number): V3 {
  return [positions[v * 3] as number, positions[v * 3 + 1] as number, positions[v * 3 + 2] as number];
}

/** 平面融并的分隔约束（对应 Blender Decimate Planar 的 delimit：Normal/Material/Seam/Sharp）。 */
export interface PlanarSimplifyDelimit {
  /** 跨材质槽不并组（读 `faceSlot`）；缺省 true。 */
  readonly material?: boolean;
  /** 跨硬边不并组（读 `sharpEdge` 边属性与 `sharpTags` 顶点标记）；缺省 true。 */
  readonly sharp?: boolean;
  /** 跨 UV 缝不并组（读角点 uv 在公共边两侧是否连续）；缺省 false。 */
  readonly uvSeam?: boolean;
}

/** 待简化的原始网格（与 SimplifyMeshSource 同口径：裸数组 + 可选属性）。 */
export interface PlanarSimplifySource {
  readonly positions: ArrayLike<number>;
  readonly indices: ArrayLike<number>;
  /** 逐角 uv（长度 = indices.length × 2）。 */
  readonly uvs?: ArrayLike<number> | null;
  /** 逐三角槽序号（材质槽分隔 + 输出继承）。 */
  readonly faceSlot?: ArrayLike<number> | null;
  /** 逐顶点硬边标记（1 = 落在硬边上）。 */
  readonly sharpTags?: ArrayLike<number> | null;
  /** 边域 sharpEdge（0..1；按半边首次出现顺序，与 `buildTriTopology` 的 halfEdgeEdge 同序）。 */
  readonly sharpEdge?: ArrayLike<number> | null;
}

export interface PlanarSimplifyOptions {
  /** 目标三角数（上限）；不给 = 所有可融并组全部融并。 */
  readonly targetTriangles?: number;
  /** 共面角容差（度），缺省 2：相邻面二面角 < 它的才同簇；共线边界点也按它判直。 */
  readonly angleLimitDeg?: number;
  readonly delimit?: PlanarSimplifyDelimit;
}

export interface PlanarSimplifyGroupStat {
  readonly group: number;
  readonly trianglesBefore: number;
  readonly trianglesAfter: number;
  readonly removedVertices: number;
  readonly errorDeg: number;
  readonly applied: boolean;
}

export interface PlanarSimplifyStats {
  readonly groups: number;
  readonly groupsDissolved: number;
  /** 因簇内 uv 冲突等无法安全融并而保持原样的组数。 */
  readonly skippedGroups: number;
  readonly verticesBefore: number;
  readonly verticesAfter: number;
  readonly trianglesBefore: number;
  readonly trianglesAfter: number;
  readonly removedVertices: number;
  readonly reachedTarget: boolean;
  readonly skippedReason: "empty" | "non-manifold" | null;
}

export interface PlanarSimplifyResult {
  readonly positions: Float32Array;
  /** 面积加权顶点法线（平滑；供 LOD 链层读数使用）。 */
  readonly normals: Float32Array;
  readonly indices: Uint32Array;
  readonly uvs: Float32Array | null;
  readonly faceSlot: Uint8Array | null;
  readonly sharpTags: Float32Array | null;
  /** 新顶点下标 → 旧顶点下标（属性映射用）。 */
  readonly vertexSource: Int32Array;
  readonly stats: PlanarSimplifyStats;
  readonly groupStats: readonly PlanarSimplifyGroupStat[];
}

interface Basis {
  readonly normal: V3;
  readonly u: V3;
  readonly v: V3;
  readonly origin: V3;
}

function basisOf(normal: CoplanarVec3, origin: V3): Basis {
  const ax = Math.abs(normal[0]);
  const ay = Math.abs(normal[1]);
  const az = Math.abs(normal[2]);
  const helper: V3 = ax <= ay && ax <= az ? [1, 0, 0] : ay <= az ? [0, 1, 0] : [0, 0, 1];
  const u = normalize(cross(helper, normal));
  const v = normalize(cross(normal, u));
  return { normal: [normal[0], normal[1], normal[2]], u, v, origin };
}

function to2d(b: Basis, p: V3): V2 {
  const d = sub(p, b.origin);
  return [dot(d, b.u), dot(d, b.v)];
}

function orient2(a: V2, b: V2, c: V2): number {
  return (b[0] - a[0]) * (c[1] - a[1]) - (b[1] - a[1]) * (c[0] - a[0]);
}

function onSegment(a: V2, b: V2, p: V2): boolean {
  return (
    p[0] >= Math.min(a[0], b[0]) - 1e-12 &&
    p[0] <= Math.max(a[0], b[0]) + 1e-12 &&
    p[1] >= Math.min(a[1], b[1]) - 1e-12 &&
    p[1] <= Math.max(a[1], b[1]) + 1e-12
  );
}

/** 闭线段是否相交（含端点接触 / 共线重叠）。 */
function segmentsIntersect(a: V2, b: V2, c: V2, d: V2): boolean {
  const o1 = orient2(a, b, c);
  const o2 = orient2(a, b, d);
  const o3 = orient2(c, d, a);
  const o4 = orient2(c, d, b);
  if (((o1 > 0 && o2 < 0) || (o1 < 0 && o2 > 0)) && ((o3 > 0 && o4 < 0) || (o3 < 0 && o4 > 0))) return true;
  if (Math.abs(o1) <= 1e-13 && onSegment(a, b, c)) return true;
  if (Math.abs(o2) <= 1e-13 && onSegment(a, b, d)) return true;
  if (Math.abs(o3) <= 1e-13 && onSegment(c, d, a)) return true;
  if (Math.abs(o4) <= 1e-13 && onSegment(c, d, b)) return true;
  return false;
}

function pointInTriangle(p: V2, a: V2, b: V2, c: V2): boolean {
  const d1 = orient2(a, b, p);
  const d2 = orient2(b, c, p);
  const d3 = orient2(c, a, p);
  return d1 >= -1e-15 && d2 >= -1e-15 && d3 >= -1e-15;
}

/** 简单多边形耳切（CCW；找不到耳朵 / 退化 → null，调用方放弃该组）。 */
function earClip(pts: readonly V2[]): [number, number, number][] | null {
  const n = pts.length;
  if (n < 3) return null;
  const idx: number[] = [];
  for (let i = 0; i < n; i++) idx.push(i);
  const out: [number, number, number][] = [];
  let guard = 0;
  while (idx.length > 3 && guard < n * n + 4) {
    guard += 1;
    let clipped = false;
    const m = idx.length;
    for (let i = 0; i < m; i++) {
      const ia = idx[(i + m - 1) % m] as number;
      const ib = idx[i] as number;
      const ic = idx[(i + 1) % m] as number;
      const a = pts[ia] as V2;
      const b = pts[ib] as V2;
      const c = pts[ic] as V2;
      if (orient2(a, b, c) <= 1e-14) continue;
      let contains = false;
      for (const k of idx) {
        if (k === ia || k === ib || k === ic) continue;
        if (pointInTriangle(pts[k] as V2, a, b, c)) {
          contains = true;
          break;
        }
      }
      if (contains) continue;
      out.push([ia, ib, ic]);
      idx.splice(i, 1);
      clipped = true;
      break;
    }
    if (!clipped) return null;
  }
  if (idx.length === 3) {
    if (orient2(pts[idx[0] as number] as V2, pts[idx[1] as number] as V2, pts[idx[2] as number] as V2) <= 1e-14) return null;
    out.push([idx[0] as number, idx[1] as number, idx[2] as number]);
  }
  return out;
}

interface Attempt {
  readonly triangles: [number, number, number][];
  readonly errorDeg: number;
}

/** 尝试消去顶点 v（星形三角全部在同一共面簇内）：重三角化其邻居环。失败返回 null（保持原样）。 */
function tryDissolveVertex(
  v: number,
  star: ReadonlySet<number>,
  triA: readonly number[],
  triB: readonly number[],
  triC: readonly number[],
  positions: ArrayLike<number>,
  basis: Basis,
  groupNormal: CoplanarVec3,
  angleLimitDeg: number,
  errorTolDeg: number,
): Attempt | null {
  // 1) 星形链接边：除去含 v 的边后有向边相消
  const edges = new Map<string, [number, number]>();
  for (const ti of star) {
    const a = triA[ti] as number;
    const b = triB[ti] as number;
    const c = triC[ti] as number;
    let x: number;
    let y: number;
    if (a === v) {
      x = b;
      y = c;
    } else if (b === v) {
      x = c;
      y = a;
    } else if (c === v) {
      x = a;
      y = b;
    } else {
      return null;
    }
    const key = `${x},${y}`;
    const rev = `${y},${x}`;
    if (edges.has(rev)) edges.delete(rev);
    else if (edges.has(key)) return null;
    else edges.set(key, [x, y]);
  }
  // 2 条链接边（2 个三角的边界点，四边形退化为三角形的共线情形）也可尝试；1 条（单三角星形）直接拒绝
  if (edges.size < 2) return null;

  // 2) 串成单一环（内部点）或单一路径（边界点）
  const outNext = new Map<number, number>();
  const indeg = new Map<number, number>();
  for (const pair of edges.values()) {
    const x = pair[0];
    const y = pair[1];
    if (outNext.has(x)) return null;
    outNext.set(x, y);
    indeg.set(y, (indeg.get(y) ?? 0) + 1);
    if (!indeg.has(x)) indeg.set(x, 0);
  }
  const starts: number[] = [];
  for (const entry of indeg) {
    if (entry[1] === 0) starts.push(entry[0]);
  }
  let ring: number[] = [];
  let boundary = false;
  if (starts.length === 0) {
    const start = outNext.keys().next().value as number;
    const seq: number[] = [start];
    const seen = new Set<number>([start]);
    let cur = start;
    for (let guard = 0; guard <= edges.size; guard++) {
      const nxt = outNext.get(cur);
      if (nxt === undefined) return null;
      if (nxt === start) break;
      if (seen.has(nxt)) return null;
      seen.add(nxt);
      seq.push(nxt);
      cur = nxt;
    }
    if (seq.length !== edges.size) return null;
    ring = seq;
  } else if (starts.length === 1) {
    boundary = true;
    const start = starts[0] as number;
    const seq: number[] = [start];
    const seen = new Set<number>([start]);
    let cur = start;
    for (let guard = 0; guard <= edges.size + 1; guard++) {
      const nxt = outNext.get(cur);
      if (nxt === undefined) break;
      if (seen.has(nxt)) return null;
      seen.add(nxt);
      seq.push(nxt);
      cur = nxt;
    }
    if (seq.length !== edges.size + 1) return null;
    ring = seq;
  } else {
    return null;
  }
  const k = ring.length;
  if (k < 3) return null;

  // 3) 边界点：两条簇边界边在 v 处必须共线（夹角 < angleLimitDeg）
  if (boundary) {
    const pPrev = pAt(positions, ring[k - 1] as number);
    const pNext = pAt(positions, ring[0] as number);
    const pv = pAt(positions, v);
    const d1 = sub(pv, pPrev);
    const d2 = sub(pNext, pv);
    const l1 = len(d1);
    const l2 = len(d2);
    if (l1 <= EPS || l2 <= EPS) return null;
    const cos = dot(d1, d2) / (l1 * l2);
    if (cos < Math.cos((angleLimitDeg * Math.PI) / 180)) return null;
  }

  // 4) 环多边形（二维投影）：无重合点、CCW 正面积、简单多边形
  const pts2: V2[] = [];
  const pts3: V3[] = [];
  for (const rv of ring) {
    const p = pAt(positions, rv);
    pts3.push(p);
    pts2.push(to2d(basis, p));
  }
  for (let i = 0; i < k; i++) {
    const pi = pts2[i] as V2;
    for (let j = i + 1; j < k; j++) {
      const pj = pts2[j] as V2;
      if (Math.abs(pi[0] - pj[0]) <= 1e-11 && Math.abs(pi[1] - pj[1]) <= 1e-11) return null;
    }
  }
  let area2 = 0;
  for (let i = 0; i < k; i++) {
    const a = pts2[i] as V2;
    const b = pts2[(i + 1) % k] as V2;
    area2 += a[0] * b[1] - b[0] * a[1];
  }
  if (area2 <= 1e-12) return null;
  for (let i = 0; i < k; i++) {
    const a = pts2[i] as V2;
    const b = pts2[(i + 1) % k] as V2;
    for (let j = i + 2; j < k; j++) {
      if (i === 0 && j === k - 1) continue;
      const c = pts2[j] as V2;
      const d = pts2[(j + 1) % k] as V2;
      if (segmentsIntersect(a, b, c, d)) return null;
    }
  }

  // 5) 耳切 + 逐新三角校验（不翻面、法向偏角 ≤ errorTolDeg）
  const ears = earClip(pts2);
  if (ears === null) return null;
  const triangles: [number, number, number][] = [];
  let worstDeg = 0;
  for (const ear of ears) {
    const A = pts3[ear[0]] as V3;
    const B = pts3[ear[1]] as V3;
    const C = pts3[ear[2]] as V3;
    const n = cross(sub(B, A), sub(C, A));
    const l = len(n);
    if (l <= 1e-14) return null;
    const cs = Math.max(-1, Math.min(1, dot(n, groupNormal) / l));
    if (cs <= 0) return null;
    const deg = (Math.acos(cs) * 180) / Math.PI;
    if (deg > errorTolDeg) return null;
    if (deg > worstDeg) worstDeg = deg;
    triangles.push([ring[ear[0]] as number, ring[ear[1]] as number, ring[ear[2]] as number]);
  }
  return { triangles, errorDeg: worstDeg };
}

interface GroupWork {
  /** 融并后的三角（扁平顶点 id）；null = 未改动。 */
  readonly triangles: number[] | null;
  readonly removedVertices: number;
  readonly errorDeg: number;
}

/** 单组融并：反复消去本组纯顶点（内部点 + 共线边界点）直到稳定。 */
function dissolveGroup(
  positions: ArrayLike<number>,
  indices: ArrayLike<number>,
  pureGroup: Int32Array,
  group: number,
  groupTris: readonly number[],
  groupNormal: CoplanarVec3,
  angleLimitDeg: number,
): GroupWork {
  const first = groupTris[0] as number;
  const basis = basisOf(groupNormal, pAt(positions, indices[first * 3] as number));
  const errorTolDeg = Math.max(angleLimitDeg * 2, 1e-3);

  const triA: number[] = [];
  const triB: number[] = [];
  const triC: number[] = [];
  const live: boolean[] = [];
  const incident = new Map<number, Set<number>>();
  const attach = (ti: number): void => {
    for (const v of [triA[ti] as number, triB[ti] as number, triC[ti] as number]) {
      let set = incident.get(v);
      if (set === undefined) {
        set = new Set<number>();
        incident.set(v, set);
      }
      set.add(ti);
    }
  };
  for (const t of groupTris) {
    const ti = triA.length;
    triA.push(indices[t * 3] as number);
    triB.push(indices[t * 3 + 1] as number);
    triC.push(indices[t * 3 + 2] as number);
    live.push(true);
    attach(ti);
  }

  // 候选：本组纯顶点（全部关联三角都在本组）升序
  const candidates: number[] = [];
  const seenV = new Set<number>();
  for (const t of groupTris) {
    for (let k = 0; k < 3; k++) {
      const v = indices[t * 3 + k] as number;
      if (v < 0 || v >= pureGroup.length || pureGroup[v] !== group || seenV.has(v)) continue;
      seenV.add(v);
      candidates.push(v);
    }
  }
  candidates.sort((a, b) => a - b);

  const removed = new Set<number>();
  let removedCount = 0;
  let errorDeg = 0;
  let changed = true;
  let passes = 0;
  while (changed && passes < 64) {
    changed = false;
    passes += 1;
    for (const v of candidates) {
      if (removed.has(v)) continue;
      const star = incident.get(v);
      // 2 个三角的边界共线点（四边退化成三角）也可消去；单三角星形（1 个）链接边不足 3 条会被 tryDissolveVertex 拒绝
      if (star === undefined || star.size < 2) continue;
      const attempt = tryDissolveVertex(v, star, triA, triB, triC, positions, basis, groupNormal, angleLimitDeg, errorTolDeg);
      if (attempt === null) continue;
      for (const ti of [...star]) {
        live[ti] = false;
        for (const w of [triA[ti] as number, triB[ti] as number, triC[ti] as number]) {
          incident.get(w)?.delete(ti);
        }
      }
      for (const tri of attempt.triangles) {
        const ti = triA.length;
        triA.push(tri[0]);
        triB.push(tri[1]);
        triC.push(tri[2]);
        live.push(true);
        attach(ti);
      }
      removed.add(v);
      removedCount += 1;
      if (attempt.errorDeg > errorDeg) errorDeg = attempt.errorDeg;
      changed = true;
    }
  }
  if (removedCount === 0) return { triangles: null, removedVertices: 0, errorDeg: 0 };
  const triangles: number[] = [];
  for (let ti = 0; ti < triA.length; ti++) {
    if (live[ti]) triangles.push(triA[ti] as number, triB[ti] as number, triC[ti] as number);
  }
  return { triangles, removedVertices: removedCount, errorDeg };
}

interface GroupPlan {
  readonly group: number;
  readonly original: readonly number[];
  readonly uvTable: Map<number, V2> | null;
  readonly triangles: number[] | null;
  readonly removedVertices: number;
  readonly errorDeg: number;
  readonly reduction: number;
  applied: boolean;
}

function computeVertexNormals(positions: Float32Array, indices: Uint32Array): Float32Array {
  const vertexCount = Math.floor(positions.length / 3);
  const normals = new Float32Array(vertexCount * 3);
  for (let i = 0; i < indices.length; i += 3) {
    const ia = indices[i] as number;
    const ib = indices[i + 1] as number;
    const ic = indices[i + 2] as number;
    const A = pAt(positions, ia);
    const B = pAt(positions, ib);
    const C = pAt(positions, ic);
    const n = cross(sub(B, A), sub(C, A));
    for (const v of [ia, ib, ic]) {
      normals[v * 3] += n[0];
      normals[v * 3 + 1] += n[1];
      normals[v * 3 + 2] += n[2];
    }
  }
  for (let v = 0; v < vertexCount; v++) {
    const nx = normals[v * 3] as number;
    const ny = normals[v * 3 + 1] as number;
    const nz = normals[v * 3 + 2] as number;
    const l = Math.hypot(nx, ny, nz);
    if (l > EPS) {
      normals[v * 3] = nx / l;
      normals[v * 3 + 1] = ny / l;
      normals[v * 3 + 2] = nz / l;
    }
  }
  return normals;
}

/** 平面融并简化入口。 */
export function planarSimplify(source: PlanarSimplifySource, options: PlanarSimplifyOptions = {}): PlanarSimplifyResult {
  const positions: readonly number[] = Array.isArray(source.positions) ? source.positions : Array.from(source.positions);
  const indices: readonly number[] = Array.isArray(source.indices) ? source.indices : Array.from(source.indices);
  const triCount = Math.floor(indices.length / 3);
  const vertexCount = Math.floor(positions.length / 3);
  const uvs = source.uvs ?? null;
  const faceSlot = source.faceSlot ?? null;
  const sharpTags = source.sharpTags ?? null;
  const sharpEdge = source.sharpEdge ?? null;

  const angleLimitDeg = options.angleLimitDeg ?? 2;
  if (!Number.isFinite(angleLimitDeg) || angleLimitDeg <= 0 || angleLimitDeg > 90) {
    throw new Error(`planarSimplify: angleLimitDeg 必须落在 (0, 90]，实际 ${String(angleLimitDeg)}`);
  }
  const target = options.targetTriangles;
  if (target !== undefined && (!Number.isFinite(target) || target < 0 || !Number.isInteger(target))) {
    throw new Error(`planarSimplify: targetTriangles 必须是非负整数: ${String(target)}`);
  }
  const delimit = {
    material: options.delimit?.material ?? true,
    sharp: options.delimit?.sharp ?? true,
    uvSeam: options.delimit?.uvSeam ?? false,
  };

  const passthrough = (
    skippedReason: PlanarSimplifyStats["skippedReason"],
    groupStats: readonly PlanarSimplifyGroupStat[],
    groupsTotal: number,
    skippedGroups: number,
  ): PlanarSimplifyResult => {
    const outPos = Float32Array.from(positions);
    const outIdx = Uint32Array.from(indices);
    const vertexSource = new Int32Array(vertexCount);
    for (let v = 0; v < vertexCount; v++) vertexSource[v] = v;
    return {
      positions: outPos,
      normals: computeVertexNormals(outPos, outIdx),
      indices: outIdx,
      uvs: uvs !== null ? Float32Array.from(uvs) : null,
      faceSlot: faceSlot !== null ? Uint8Array.from(faceSlot) : null,
      sharpTags: sharpTags !== null ? Float32Array.from(sharpTags) : null,
      vertexSource,
      stats: {
        groups: groupsTotal,
        groupsDissolved: 0,
        skippedGroups,
        verticesBefore: vertexCount,
        verticesAfter: vertexCount,
        trianglesBefore: triCount,
        trianglesAfter: triCount,
        removedVertices: 0,
        reachedTarget: target === undefined ? true : triCount <= target,
        skippedReason,
      },
      groupStats,
    };
  };

  if (triCount === 0) return passthrough("empty", [], 0, 0);

  const topo: CoplanarTriTopology = buildTriTopology(positions, indices);
  if (topo.nonManifoldEdges > 0) return passthrough("non-manifold", [], 0, 0);

  const canMergeAcross = (h0: number, h1: number, _edgeKey: string): boolean => {
    const t0 = Math.floor(h0 / 3);
    const t1 = Math.floor(h1 / 3);
    if (delimit.material && faceSlot !== null && (faceSlot[t0] ?? 0) !== (faceSlot[t1] ?? 0)) return false;
    if (delimit.sharp) {
      if (sharpEdge !== null) {
        if ((sharpEdge[topo.halfEdgeEdge[h0] as number] ?? 0) >= 0.5) return false;
        if ((sharpEdge[topo.halfEdgeEdge[h1] as number] ?? 0) >= 0.5) return false;
      }
      if (sharpTags !== null) {
        const a = indices[h0] as number;
        const b = indices[nextHalfEdge(h0)] as number;
        if ((sharpTags[a] ?? 0) >= 0.5 && (sharpTags[b] ?? 0) >= 0.5) return false;
      }
    }
    if (delimit.uvSeam && uvs !== null) {
      const hb = nextHalfEdge(h0);
      const gb = nextHalfEdge(h1);
      const duA = Math.abs((uvs[h0 * 2] as number) - (uvs[gb * 2] as number));
      const dvA = Math.abs((uvs[h0 * 2 + 1] as number) - (uvs[gb * 2 + 1] as number));
      const duB = Math.abs((uvs[hb * 2] as number) - (uvs[h1 * 2] as number));
      const dvB = Math.abs((uvs[hb * 2 + 1] as number) - (uvs[h1 * 2 + 1] as number));
      if (duA > UV_EPS || dvA > UV_EPS || duB > UV_EPS || dvB > UV_EPS) return false;
    }
    return true;
  };

  const groups = coplanarGroups(positions, indices, { angleTolDeg: angleLimitDeg, canMergeAcross }, topo);

  // 逐顶点纯组：-1 = 未定，-2 = 跨多组（不可动）
  const pureGroup = new Int32Array(vertexCount).fill(-1);
  for (let t = 0; t < triCount; t++) {
    const g = groups.triGroup[t] as number;
    for (let k = 0; k < 3; k++) {
      const v = indices[t * 3 + k] as number;
      if (v < 0 || v >= vertexCount) continue;
      const cur = pureGroup[v] as number;
      if (cur === -1) pureGroup[v] = g;
      else if (cur !== g) pureGroup[v] = -2;
    }
  }

  const plans: GroupPlan[] = [];
  let skippedGroups = 0;
  for (let g = 0; g < groups.groupCount; g++) {
    const tris = groups.groupTriangles[g] as readonly number[];
    let uvTable: Map<number, V2> | null = null;
    let uvConflict = false;
    if (uvs !== null) {
      uvTable = new Map<number, V2>();
      for (const t of tris) {
        for (let k = 0; k < 3; k++) {
          const c = t * 3 + k;
          const v = indices[c] as number;
          const u = uvs[c * 2] as number;
          const w = uvs[c * 2 + 1] as number;
          const prev = uvTable.get(v);
          if (prev === undefined) uvTable.set(v, [u, w]);
          else if (Math.abs(prev[0] - u) > UV_EPS || Math.abs(prev[1] - w) > UV_EPS) uvConflict = true;
        }
      }
    }
    if (uvConflict) {
      skippedGroups += 1;
      plans.push({ group: g, original: tris, uvTable: null, triangles: null, removedVertices: 0, errorDeg: 0, reduction: 0, applied: false });
      continue;
    }
    const work: GroupWork =
      tris.length < 3
        ? { triangles: null, removedVertices: 0, errorDeg: 0 }
        : dissolveGroup(positions, indices, pureGroup, g, tris, groups.groupNormals[g] as CoplanarVec3, angleLimitDeg);
    const reduction = work.triangles !== null ? tris.length - work.triangles.length / 3 : 0;
    plans.push({
      group: g,
      original: tris,
      uvTable,
      triangles: work.triangles,
      removedVertices: work.removedVertices,
      errorDeg: work.errorDeg,
      reduction,
      applied: work.triangles !== null && reduction > 0,
    });
  }

  // 目标挑选：errorDeg 升序 → reduction 降序 → group 升序，贪心累加到目标
  const candidates = plans.filter((p) => p.applied);
  let totalReduction = 0;
  for (const p of candidates) totalReduction += p.reduction;
  if (target !== undefined && triCount - totalReduction <= target) {
    const needed = triCount - target;
    candidates.sort((a, b) => a.errorDeg - b.errorDeg || b.reduction - a.reduction || a.group - b.group);
    let acc = 0;
    for (const p of candidates) {
      if (acc >= needed) {
        p.applied = false;
        continue;
      }
      acc += p.reduction;
    }
  }

  // 组装输出
  const outIdx: number[] = [];
  const outUv: number[] = [];
  const outSlot: number[] = [];
  let dissolvedCount = 0;
  let removedVertices = 0;
  const groupStats: PlanarSimplifyGroupStat[] = [];
  for (const p of plans) {
    const slot = faceSlot !== null ? (faceSlot[p.original[0] as number] ?? 0) : 0;
    const tris = p.applied ? (p.triangles as number[]) : null;
    if (tris !== null) {
      dissolvedCount += 1;
      removedVertices += p.removedVertices;
      for (let i = 0; i < tris.length; i += 3) {
        outIdx.push(tris[i] as number, tris[i + 1] as number, tris[i + 2] as number);
        if (p.uvTable !== null) {
          for (let k = 0; k < 3; k++) {
            const uv = p.uvTable.get(tris[i + k] as number) as V2;
            outUv.push(uv[0], uv[1]);
          }
        }
        outSlot.push(slot);
      }
    } else {
      for (const t of p.original) {
        outIdx.push(indices[t * 3] as number, indices[t * 3 + 1] as number, indices[t * 3 + 2] as number);
        if (uvs !== null) {
          outUv.push(
            uvs[t * 6] as number,
            uvs[t * 6 + 1] as number,
            uvs[t * 6 + 2] as number,
            uvs[t * 6 + 3] as number,
            uvs[t * 6 + 4] as number,
            uvs[t * 6 + 5] as number,
          );
        }
        outSlot.push(faceSlot !== null ? (faceSlot[t] ?? 0) : 0);
      }
    }
    groupStats.push({
      group: p.group,
      trianglesBefore: p.original.length,
      trianglesAfter: tris !== null ? tris.length / 3 : p.original.length,
      removedVertices: tris !== null ? p.removedVertices : 0,
      errorDeg: tris !== null ? p.errorDeg : 0,
      applied: tris !== null,
    });
  }

  // 顶点压缩（旧顶点升序 → 新下标）
  const usedFlag = new Uint8Array(vertexCount);
  for (const v of outIdx) usedFlag[v] = 1;
  const remap = new Int32Array(vertexCount).fill(-1);
  let newV = 0;
  for (let v = 0; v < vertexCount; v++) {
    if (usedFlag[v] === 1) {
      remap[v] = newV;
      newV += 1;
    }
  }
  const outPos = new Float32Array(newV * 3);
  const vertexSource = new Int32Array(newV);
  for (let v = 0; v < vertexCount; v++) {
    const nv = remap[v] as number;
    if (nv < 0) continue;
    vertexSource[nv] = v;
    outPos[nv * 3] = positions[v * 3] as number;
    outPos[nv * 3 + 1] = positions[v * 3 + 1] as number;
    outPos[nv * 3 + 2] = positions[v * 3 + 2] as number;
  }
  const outIndices = new Uint32Array(outIdx.length);
  for (let i = 0; i < outIdx.length; i++) outIndices[i] = remap[outIdx[i] as number] as number;
  const triAfter = outIdx.length / 3;

  return {
    positions: outPos,
    normals: computeVertexNormals(outPos, outIndices),
    indices: outIndices,
    uvs: uvs !== null ? Float32Array.from(outUv) : null,
    faceSlot: faceSlot !== null ? Uint8Array.from(outSlot) : null,
    sharpTags: sharpTags !== null ? Float32Array.from(vertexSource, (v) => sharpTags[v] ?? 0) : null,
    vertexSource,
    stats: {
      groups: groups.groupCount,
      groupsDissolved: dissolvedCount,
      skippedGroups,
      verticesBefore: vertexCount,
      verticesAfter: newV,
      trianglesBefore: triCount,
      trianglesAfter: triAfter,
      removedVertices,
      reachedTarget: target === undefined ? true : triAfter <= target,
      skippedReason: null,
    },
    groupStats,
  };
}