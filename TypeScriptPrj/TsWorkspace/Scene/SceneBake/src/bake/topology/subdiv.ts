/**
 * Catmull-Clark 细分曲面内核（通用算子 `ops.subdiv`，P1-2）。
 *
 * 作用对象：**三角化后的索引网格**（GLB 只存三角，所有 kind 的产出都是三角网格）。
 * 语义等价于 Blender 的 Subdivision Surface 作用在一个已三角化的笼上：
 *   每个三角面 → 3 个四边形（3 条边中点各 1 个 + 面心 1 个）；以后每级每个四边形 → 4 个四边形。
 * 因此三角数公式（`SceneFramework/assembly/archetypeRuntime.ts::triOf` 同式，改一处必须同改另一处）：
 *   T(L) = T0 × 6 × 4^(L−1)   （T0 = 输入三角数；L=1 → 6·T0，L=2 → 24·T0，L=3 → 96·T0）
 *
 * 规则（与 Blender 同口径，权重为整数 1 = 锐）：
 * - 面点 = 面顶点均值；
 * - 边点：内部光滑边 = (a + b + F1 + F2)/4；边界边 / 尖边（crease）= 中点 (a + b)/2；
 * - 顶点：
 *   · 尖边数（含边界边）≥ 3 → 角点，原地不动；
 *   · 尖边数 = 2 → 折痕规则 (e1 + e2 + 6v)/8；
 *   · 否则光滑规则 (F + 2R + (n−3)v)/n；
 *   · `boundary: "corner"` 时所有边界顶点原地不动（Blender Keep Corners）；`"edge"` 时边界按折痕规则（Keep Edges）。
 * - 尖边在下一级分裂成两条子尖边（权重保持 1）；边界边由拓扑自动识别。
 *
 * 接受条件（不满足显式抛错，不静默降级）：
 * - 输入必须是非空三角网格；网格须是**流形**（每条边最多被 2 个三角共用，> 2 抛 `ops/subdiv-topology`）；
 * - 焊接（按位置容差，1e-6 × 包围盒最大边）后若同一边被 >2 面共用同样拒绝 —— 贴合叠放的多壳
 *   合并网格会被并成「一条边 4 个面」；壳的边界由**构造**给出，不由内核猜：solidSet 的零件级 / 节点级
 *   ops 都在按桶合并之前逐零件施加（P2-0b，零件各自是独立流形壳），内核只接受单壳流形输入；
 * - 输入含退化三角（焊接后两点重合）→ 抛错（退化面会把边点/面点算成重合点，细分后全是零面积三角）。
 *
 * 法线：按光滑组重算 —— 顶点法线 = 该顶点周围不跨尖边连通的三角面法线面积加权和；
 * 跨尖边（或 UV 缝）的输出顶点按组拆分（位置焊接后仍水密，只是索引不同）。
 */

import * as THREE from "three";
import { SceneBakeError } from "../../errors.js";

export type SubdivBoundary = "edge" | "corner";

export interface SubdivOptions {
  /** 细分级数 1–3（缺省 1）。 */
  readonly levels?: number;
  /** 边界规则：`edge` = 边界按折痕（缺省）；`corner` = 边界顶点原地不动。 */
  readonly boundary?: SubdivBoundary;
  /** 尖边：`angle` = 二面角 ≥ 该角度（度）的内部边；`edges` = 输入边表下标（按 (minV,maxV) 数值序，见 edgeTable）。 */
  readonly crease?: {
    readonly angle?: number;
    readonly edges?: readonly number[];
  };
}

export const SUBDIV_MAX_LEVELS = 3;
export const SUBDIV_DEFAULT_LEVELS = 1;
export const SUBDIV_DEFAULT_BOUNDARY: SubdivBoundary = "edge";

/** 三角数公式：输入 T0 个三角，L 级 CC 后 T0 × 6 × 4^(L−1)。 */
export function subdivTriangles(baseTriangles: number, levels: number): number {
  if (!(levels >= 1)) return baseTriangles;
  return baseTriangles * 6 * 4 ** (levels - 1);
}

type Vec2 = readonly [number, number];

interface Poly {
  readonly verts: number[];
  /** 逐角 UV（与 verts 等长）；输入无 uv 时为 null。 */
  uvs: Vec2[] | null;
}

interface State {
  positions: number[][];
  polys: Poly[];
  /** 尖边集合（内部边，key = "min|max"）：折痕权重 1（锐）。 */
  sharp: Set<string>;
}

const edgeKey = (a: number, b: number): string => (a < b ? `${a}|${b}` : `${b}|${a}`);

function fail(code: string, message: string, detail?: unknown): never {
  throw new SceneBakeError(code, message, detail);
}

function newellNormal(positions: readonly number[][], verts: readonly number[]): number[] {
  let nx = 0;
  let ny = 0;
  let nz = 0;
  const n = verts.length;
  for (let i = 0; i < n; i += 1) {
    const p = positions[verts[i]!]!;
    const q = positions[verts[(i + 1) % n]!]!;
    nx += (p[1]! - q[1]!) * (p[2]! + q[2]!);
    ny += (p[2]! - q[2]!) * (p[0]! + q[0]!);
    nz += (p[0]! - q[0]!) * (p[1]! + q[1]!);
  }
  return [nx, ny, nz];
}

interface TriangleCorners {
  readonly verts: [number, number, number];
  readonly uvs: [Vec2, Vec2, Vec2] | null;
}

/** 读入几何 → 焊接（按位置容差）→ 三角列表。 */
function readTriangleMesh(geometry: THREE.BufferGeometry): { positions: number[][]; tris: TriangleCorners[] } {
  const position = geometry.getAttribute("position") as THREE.BufferAttribute | undefined;
  if (!position || position.count < 3) {
    fail("ops/subdiv-topology", "ops.subdiv: 几何缺少 position 或顶点不足（至少 3 个）");
  }
  const index = geometry.getIndex();
  const cornerCount = index ? index.count : position.count;
  if (cornerCount % 3 !== 0) {
    fail("ops/subdiv-topology", `ops.subdiv: 索引数 ${cornerCount} 不是 3 的倍数（只接受三角网格）`);
  }

  const vertexCount = position.count;
  let minX = Infinity;
  let minY = Infinity;
  let minZ = Infinity;
  let maxX = -Infinity;
  let maxY = -Infinity;
  let maxZ = -Infinity;
  const rawPos = new Array<number[]>(vertexCount);
  for (let i = 0; i < vertexCount; i += 1) {
    const x = position.getX(i);
    const y = position.getY(i);
    const z = position.getZ(i);
    rawPos[i] = [x, y, z];
    minX = Math.min(minX, x);
    maxX = Math.max(maxX, x);
    minY = Math.min(minY, y);
    maxY = Math.max(maxY, y);
    minZ = Math.min(minZ, z);
    maxZ = Math.max(maxZ, z);
  }
  const extent = Math.max(maxX - minX, maxY - minY, maxZ - minZ, 1e-9);
  const eps = extent * 1e-6;
  const eps2 = eps * eps;
  const buckets = new Map<string, number[]>();
  const positions: number[][] = [];
  const weldIds = new Int32Array(vertexCount).fill(-1);
  const weldOf = (rawIndex: number): number => {
    const cached = weldIds[rawIndex]!;
    if (cached >= 0) return cached;
    const [x, y, z] = rawPos[rawIndex]!;
    const cx = Math.floor(x! / eps);
    const cy = Math.floor(y! / eps);
    const cz = Math.floor(z! / eps);
    for (let dx = -1; dx <= 1; dx += 1) {
      for (let dy = -1; dy <= 1; dy += 1) {
        for (let dz = -1; dz <= 1; dz += 1) {
          const list = buckets.get(`${cx + dx},${cy + dy},${cz + dz}`);
          if (!list) continue;
          for (const candidate of list) {
            const p = positions[candidate]!;
            const ddx = p[0]! - x!;
            const ddy = p[1]! - y!;
            const ddz = p[2]! - z!;
            if (ddx * ddx + ddy * ddy + ddz * ddz <= eps2) {
              weldIds[rawIndex] = candidate;
              return candidate;
            }
          }
        }
      }
    }
    const id = positions.length;
    positions.push([x!, y!, z!]);
    const cell = `${cx},${cy},${cz}`;
    const bucket = buckets.get(cell);
    if (bucket) bucket.push(id);
    else buckets.set(cell, [id]);
    weldIds[rawIndex] = id;
    return id;
  };

  const uvAttr = geometry.getAttribute("uv") as THREE.BufferAttribute | undefined;
  const rawUv: Vec2[] | null = uvAttr && uvAttr.itemSize >= 2
    ? Array.from({ length: uvAttr.count }, (_unused, i): Vec2 => [uvAttr.getX(i), uvAttr.getY(i)])
    : null;

  const tris: TriangleCorners[] = [];
  const triangleCount = cornerCount / 3;
  for (let t = 0; t < triangleCount; t += 1) {
    const i0 = index ? index.getX(t * 3) : t * 3;
    const i1 = index ? index.getX(t * 3 + 1) : t * 3 + 1;
    const i2 = index ? index.getX(t * 3 + 2) : t * 3 + 2;
    const a = weldOf(i0);
    const b = weldOf(i1);
    const c = weldOf(i2);
    if (a === b || b === c || a === c) {
      fail("ops/subdiv-topology", "ops.subdiv: 输入含退化三角形（焊接后两个顶点位置重合）", { triangle: t });
    }
    tris.push({
      verts: [a, b, c],
      uvs: rawUv ? [rawUv[i0]!, rawUv[i1]!, rawUv[i2]!] : null,
    });
  }
  if (tris.length === 0) fail("ops/subdiv-topology", "ops.subdiv: 输入网格没有任何三角面");

  // 压实：只保留被面引用的顶点（孤立点不参与拓扑）。
  const used = new Int32Array(positions.length).fill(-1);
  const compact: number[][] = [];
  const remap = (v: number): number => {
    if (used[v]! >= 0) return used[v]!;
    used[v] = compact.length;
    compact.push(positions[v]!);
    return used[v]!;
  };
  const remappedTris: TriangleCorners[] = tris.map((tri) => ({
    verts: [remap(tri.verts[0]), remap(tri.verts[1]), remap(tri.verts[2])],
    uvs: tri.uvs,
  }));
  return { positions: compact, tris: remappedTris };
}

interface EdgeInfo {
  readonly a: number;
  readonly b: number;
  readonly faces: number[];
}

function collectEdges(polys: readonly Poly[], positions: readonly number[][]): Map<string, EdgeInfo> {
  const edges = new Map<string, EdgeInfo>();
  polys.forEach((poly, fi) => {
    const n = poly.verts.length;
    for (let i = 0; i < n; i += 1) {
      const a = poly.verts[i]!;
      const b = poly.verts[(i + 1) % n]!;
      const key = edgeKey(a, b);
      const entry = edges.get(key);
      if (entry) entry.faces.push(fi);
      else edges.set(key, { a, b, faces: [fi] });
    }
  });
  for (const [key, entry] of edges) {
    if (entry.faces.length > 2) {
      fail("ops/subdiv-topology", `ops.subdiv: 非流形边（被 ${entry.faces.length} 个面共用），Catmull-Clark 只接受流形网格`, { edge: key, faces: entry.faces.length });
    }
  }
  void positions;
  return edges;
}

function initialState(positions: number[][], tris: readonly TriangleCorners[], options: SubdivOptions): { state: State; edgeTable: string[] } {
  const polys: Poly[] = tris.map((tri) => ({ verts: [...tri.verts], uvs: tri.uvs ? [...tri.uvs] : null }));
  const edges = collectEdges(polys, positions);
  // 输入边表：按 (minV, maxV) 数值序编号（`crease.edges` 的下标口径，确定性）。
  const edgeTable = [...edges.keys()].sort((x, y) => {
    const [xa, xb] = x.split("|").map(Number) as [number, number];
    const [ya, yb] = y.split("|").map(Number) as [number, number];
    return xa - ya || xb - yb;
  });
  const sharp = new Set<string>();
  const crease = options.crease;
  if (crease?.angle !== undefined) {
    const threshold = crease.angle;
    const normals = polys.map((poly) => newellNormal(positions, poly.verts));
    for (const [key, entry] of edges) {
      if (entry.faces.length !== 2) continue;
      const n1 = normals[entry.faces[0]!]!;
      const n2 = normals[entry.faces[1]!]!;
      const l1 = Math.hypot(n1[0]!, n1[1]!, n1[2]!);
      const l2 = Math.hypot(n2[0]!, n2[1]!, n2[2]!);
      if (l1 <= 1e-12 || l2 <= 1e-12) continue;
      const cos = (n1[0]! * n2[0]! + n1[1]! * n2[1]! + n1[2]! * n2[2]!) / (l1 * l2);
      const angle = (Math.acos(Math.max(-1, Math.min(1, cos))) * 180) / Math.PI;
      if (angle >= threshold - 1e-9) sharp.add(key);
    }
  }
  if (crease?.edges !== undefined) {
    for (const index of crease.edges) {
      const key = edgeTable[index];
      if (key === undefined) {
        fail("ops/param-invalid", `ops.subdiv.crease.edges: 边下标 ${index} 越界（输入边表共 ${edgeTable.length} 条）`, { index, edges: edgeTable.length });
      }
      if (edges.get(key)!.faces.length === 2) sharp.add(key);
    }
  }
  return { state: { positions: positions.map((p) => [...p]), polys, sharp }, edgeTable };
}

function subdivideOnce(state: State, boundary: SubdivBoundary): State {
  const { positions, polys, sharp } = state;
  const V = positions.length;
  const edges = collectEdges(polys, positions);
  const edgeList = [...edges.entries()].map(([key, info]) => ({ key, ...info }));
  const edgeIndex = new Map<string, number>();
  edgeList.forEach((edge, i) => edgeIndex.set(edge.key, i));
  const E = edgeList.length;
  const F = polys.length;

  // 面点
  const facePoints: number[][] = polys.map((poly) => {
    const sum = [0, 0, 0];
    for (const v of poly.verts) {
      const p = positions[v]!;
      sum[0]! += p[0]!;
      sum[1]! += p[1]!;
      sum[2]! += p[2]!;
    }
    const n = poly.verts.length;
    return [sum[0]! / n, sum[1]! / n, sum[2]! / n];
  });

  // 边点
  const edgePoints: number[][] = edgeList.map((edge) => {
    const pa = positions[edge.a]!;
    const pb = positions[edge.b]!;
    const mid = [(pa[0]! + pb[0]!) / 2, (pa[1]! + pb[1]!) / 2, (pa[2]! + pb[2]!) / 2];
    if (edge.faces.length === 1 || sharp.has(edge.key)) return mid;
    const f1 = facePoints[edge.faces[0]!]!;
    const f2 = facePoints[edge.faces[1]!]!;
    return [
      (pa[0]! + pb[0]! + f1[0]! + f2[0]!) / 4,
      (pa[1]! + pb[1]! + f1[1]! + f2[1]!) / 4,
      (pa[2]! + pb[2]! + f1[2]! + f2[2]!) / 4,
    ];
  });

  // 顶点新位置
  const incidentEdges: number[][] = Array.from({ length: V }, () => []);
  edgeList.forEach((edge, ei) => {
    incidentEdges[edge.a]!.push(ei);
    incidentEdges[edge.b]!.push(ei);
  });
  const incidentFaces: number[][] = Array.from({ length: V }, () => []);
  polys.forEach((poly, fi) => {
    for (const v of poly.verts) incidentFaces[v]!.push(fi);
  });
  const newVerts: number[][] = [];
  for (let v = 0; v < V; v += 1) {
    const p = positions[v]!;
    const ies = incidentEdges[v]!;
    const ifs = incidentFaces[v]!;
    const boundaryEdges = ies.filter((ei) => edgeList[ei]!.faces.length === 1);
    if (boundaryEdges.length > 0 && boundary === "corner") {
      newVerts.push([p[0]!, p[1]!, p[2]!]);
      continue;
    }
    const creaseEdges = ies.filter((ei) => edgeList[ei]!.faces.length === 1 || sharp.has(edgeList[ei]!.key));
    if (creaseEdges.length >= 3) {
      newVerts.push([p[0]!, p[1]!, p[2]!]);
      continue;
    }
    if (creaseEdges.length === 2) {
      const others = creaseEdges.map((ei) => {
        const edge = edgeList[ei]!;
        return positions[edge.a === v ? edge.b : edge.a]!;
      });
      const o1 = others[0]!;
      const o2 = others[1]!;
      newVerts.push([
        (o1[0]! + 6 * p[0]! + o2[0]!) / 8,
        (o1[1]! + 6 * p[1]! + o2[1]!) / 8,
        (o1[2]! + 6 * p[2]! + o2[2]!) / 8,
      ]);
      continue;
    }
    const n = ies.length;
    if (n === 0) {
      newVerts.push([p[0]!, p[1]!, p[2]!]);
      continue;
    }
    const fAvg = [0, 0, 0];
    for (const fi of ifs) {
      const fp = facePoints[fi]!;
      fAvg[0]! += fp[0]!;
      fAvg[1]! += fp[1]!;
      fAvg[2]! += fp[2]!;
    }
    if (ifs.length > 0) {
      fAvg[0]! /= ifs.length;
      fAvg[1]! /= ifs.length;
      fAvg[2]! /= ifs.length;
    }
    const rAvg = [0, 0, 0];
    for (const ei of ies) {
      const edge = edgeList[ei]!;
      const pa = positions[edge.a]!;
      const pb = positions[edge.b]!;
      rAvg[0]! += (pa[0]! + pb[0]!) / 2;
      rAvg[1]! += (pa[1]! + pb[1]!) / 2;
      rAvg[2]! += (pa[2]! + pb[2]!) / 2;
    }
    rAvg[0]! /= n;
    rAvg[1]! /= n;
    rAvg[2]! /= n;
    newVerts.push([
      (fAvg[0]! + 2 * rAvg[0]! + (n - 3) * p[0]!) / n,
      (fAvg[1]! + 2 * rAvg[1]! + (n - 3) * p[1]!) / n,
      (fAvg[2]! + 2 * rAvg[2]! + (n - 3) * p[2]!) / n,
    ]);
  }

  // 组装新面（四边形：[旧顶点, 下一条边点, 面点, 上一条边点]）
  const avgUv = (a: Vec2, b: Vec2): Vec2 => [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2];
  const newPolys: Poly[] = [];
  polys.forEach((poly, fi) => {
    const n = poly.verts.length;
    const uvs = poly.uvs;
    let faceUv: Vec2 | null = null;
    if (uvs) {
      let su = 0;
      let sv = 0;
      for (const uv of uvs) {
        su += uv[0];
        sv += uv[1];
      }
      faceUv = [su / n, sv / n];
    }
    for (let i = 0; i < n; i += 1) {
      const a = poly.verts[i]!;
      const b = poly.verts[(i + 1) % n]!;
      const prev = poly.verts[(i + n - 1) % n]!;
      const eNext = V + edgeIndex.get(edgeKey(a, b))!;
      const ePrev = V + edgeIndex.get(edgeKey(prev, a))!;
      const fp = V + E + fi;
      const quadUvs = uvs
        ? [uvs[i]!, avgUv(uvs[i]!, uvs[(i + 1) % n]!), faceUv!, avgUv(uvs[(i + n - 1) % n]!, uvs[i]!)]
        : null;
      newPolys.push({ verts: [a, eNext, fp, ePrev], uvs: quadUvs });
    }
  });

  // 尖边传播：一条尖边 → 两条子尖边
  const newSharp = new Set<string>();
  for (const key of sharp) {
    const edge = edges.get(key);
    if (!edge || edge.faces.length !== 2) continue;
    const ep = V + edgeIndex.get(key)!;
    newSharp.add(edgeKey(edge.a, ep));
    newSharp.add(edgeKey(ep, edge.b));
  }

  const newPositions = [
    ...newVerts,
    ...edgePoints,
    ...facePoints,
  ];
  return { positions: newPositions, polys: newPolys, sharp: newSharp };
}

function buildOutput(state: State): THREE.BufferGeometry {
  const { positions, polys, sharp } = state;
  interface OutTri {
    readonly v: [number, number, number];
    readonly uv: [Vec2, Vec2, Vec2] | null;
    readonly poly: number;
  }
  const outTris: OutTri[] = [];
  polys.forEach((poly, pi) => {
    const n = poly.verts.length;
    const uvs = poly.uvs;
    for (let k = 1; k < n - 1; k += 1) {
      outTris.push({
        v: [poly.verts[0]!, poly.verts[k]!, poly.verts[k + 1]!],
        uv: uvs ? [uvs[0]!, uvs[k]!, uvs[k + 1]!] : null,
        poly: pi,
      });
    }
  });

  // 面积加权面法线（未归一化 = 2×面积×单位法线）
  const faceNormals: number[][] = outTris.map((tri) => {
    const p0 = positions[tri.v[0]]!;
    const p1 = positions[tri.v[1]]!;
    const p2 = positions[tri.v[2]]!;
    const ax = p1[0]! - p0[0]!;
    const ay = p1[1]! - p0[1]!;
    const az = p1[2]! - p0[2]!;
    const bx = p2[0]! - p0[0]!;
    const by = p2[1]! - p0[1]!;
    const bz = p2[2]! - p0[2]!;
    return [ay * bz - az * by, az * bx - ax * bz, ax * by - ay * bx];
  });

  // 边 → 相邻三角
  const triEdges = new Map<string, number[]>();
  outTris.forEach((tri, ti) => {
    for (let e = 0; e < 3; e += 1) {
      const key = edgeKey(tri.v[e]!, tri.v[(e + 1) % 3]!);
      const list = triEdges.get(key);
      if (list) list.push(ti);
      else triEdges.set(key, [ti]);
    }
  });

  // 顶点 → 围绕它的边相邻三角对（非尖边 / 同一四边形的对角线 = 连通）
  const incident: number[][] = Array.from({ length: positions.length }, () => []);
  outTris.forEach((tri, ti) => {
    for (const v of tri.v) incident[v]!.push(ti);
  });
  const vertexLinks: Map<string, [number, number]>[] = Array.from({ length: positions.length }, () => new Map());
  for (const [key, list] of triEdges) {
    if (list.length !== 2) continue;
    const [a, b] = key.split("|").map(Number) as [number, number];
    const t1 = list[0]!;
    const t2 = list[1]!;
    const smooth = outTris[t1]!.poly === outTris[t2]!.poly || !sharp.has(key);
    if (!smooth) continue;
    vertexLinks[a]!.set(`${t1}|${t2}`, [t1, t2]);
    vertexLinks[b]!.set(`${t1}|${t2}`, [t1, t2]);
  }

  // 逐顶点并查集 → (顶点, 三角) → 组根 + 组法线
  const cornerRoot = new Map<string, number>();
  const groupNormal = new Map<string, number[]>();
  for (let v = 0; v < positions.length; v += 1) {
    const trisAtV = incident[v]!;
    if (trisAtV.length === 0) continue;
    const local = new Map<number, number>();
    trisAtV.forEach((ti, k) => local.set(ti, k));
    const parent = trisAtV.map((_ti, k) => k);
    const find = (k: number): number => {
      let x = k;
      while (parent[x] !== x) {
        parent[x] = parent[parent[x]!]!;
        x = parent[x]!;
      }
      return x;
    };
    for (const pair of vertexLinks[v]!.values()) {
      const k1 = local.get(pair[0]);
      const k2 = local.get(pair[1]);
      if (k1 === undefined || k2 === undefined) continue;
      const r1 = find(k1);
      const r2 = find(k2);
      if (r1 !== r2) parent[r2] = r1;
    }
    const sums = new Map<number, number[]>();
    trisAtV.forEach((ti, k) => {
      const root = find(k);
      const n = faceNormals[ti]!;
      const sum = sums.get(root);
      if (sum) {
        sum[0]! += n[0]!;
        sum[1]! += n[1]!;
        sum[2]! += n[2]!;
      } else {
        sums.set(root, [n[0]!, n[1]!, n[2]!]);
      }
    });
    for (const [root, sum] of sums) {
      const len = Math.hypot(sum[0]!, sum[1]!, sum[2]!);
      const normal = len > 1e-20 ? [sum[0]! / len, sum[1]! / len, sum[2]! / len] : [0, 1, 0];
      groupNormal.set(`${v}|${root}`, normal);
    }
    trisAtV.forEach((ti, k) => cornerRoot.set(`${v}|${ti}`, find(k)));
  }

  const outPos: number[] = [];
  const outNrm: number[] = [];
  const outUv: number[] = [];
  const outIdx: number[] = [];
  const seen = new Map<string, number>();
  const hasUv = outTris.some((tri) => tri.uv !== null);
  outTris.forEach((tri, ti) => {
    for (let c = 0; c < 3; c += 1) {
      const v = tri.v[c]!;
      const root = cornerRoot.get(`${v}|${ti}`)!;
      const normal = groupNormal.get(`${v}|${root}`)!;
      const uv = tri.uv ? tri.uv[c]! : null;
      const key = `${v}|${root}` + (uv ? `|${Math.round(uv[0] * 1e5)}|${Math.round(uv[1] * 1e5)}` : "");
      let id = seen.get(key);
      if (id === undefined) {
        id = outPos.length / 3;
        seen.set(key, id);
        const p = positions[v]!;
        outPos.push(p[0]!, p[1]!, p[2]!);
        outNrm.push(normal[0]!, normal[1]!, normal[2]!);
        if (hasUv) outUv.push(uv ? uv[0]! : 0, uv ? uv[1]! : 0);
      }
      outIdx.push(id);
    }
  });

  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.BufferAttribute(new Float32Array(outPos), 3));
  geometry.setAttribute("normal", new THREE.BufferAttribute(new Float32Array(outNrm), 3));
  if (hasUv) geometry.setAttribute("uv", new THREE.BufferAttribute(new Float32Array(outUv), 2));
  geometry.setIndex(new THREE.BufferAttribute(outPos.length / 3 > 65535 ? new Uint32Array(outIdx) : new Uint16Array(outIdx), 1));
  geometry.computeBoundingBox();
  geometry.computeBoundingSphere();
  return geometry;
}

/**
 * Catmull-Clark 细分：输入三角网格 → 输出索引网格（position / normal / uv(可选) / index）。
 * 参数非法抛 `ops/param-invalid`；拓扑不合格抛 `ops/subdiv-topology`。
 */
export function subdivideGeometry(geometry: THREE.BufferGeometry, options: SubdivOptions = {}): THREE.BufferGeometry {
  const levels = options.levels ?? SUBDIV_DEFAULT_LEVELS;
  if (!Number.isInteger(levels) || levels < 1 || levels > SUBDIV_MAX_LEVELS) {
    fail("ops/param-invalid", `ops.subdiv.levels 必须是 1–${SUBDIV_MAX_LEVELS} 的整数`, { levels });
  }
  const boundary = options.boundary ?? SUBDIV_DEFAULT_BOUNDARY;
  if (boundary !== "edge" && boundary !== "corner") {
    fail("ops/param-invalid", `ops.subdiv.boundary 只能是 "edge" / "corner"`, { boundary });
  }
  const { positions, tris } = readTriangleMesh(geometry);
  let state = initialState(positions, tris, { ...options, levels, boundary }).state;
  for (let level = 0; level < levels; level += 1) {
    state = subdivideOnce(state, boundary);
  }
  return buildOutput(state);
}