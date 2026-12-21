/**
 * SurfaceMesh IR（B0-2）：几何 → 带拓扑信息的「曲面网格」读入层。
 *
 * 现有 builder 出的是三角化 BufferGeometry（position/normal/uv/index）。从 B0-2 起，任意几何都可
 * 额外携带一份**可选**的曲面声明（不改变老几何的任何行为）：
 *
 *   geometry.userData.surfaceMesh = {
 *     faces:  [[0,1,2,3], …],   // 多边形面：顶点号引用 position 属性下标，每面 ≥ 3 个且焊接后不重复
 *     crease: [[a,b], …],       // 折痕边（硬边）：按 position 属性下标对给出
 *     sharp:  [[a,b], …],       // 与 crease 同义（硬边）
 *     seam:   [[a,b], …],       // UV 接缝边：只记录，不参与 Catmull-Clark 硬边
 *   }
 *
 * 未声明 `faces` 时按「索引三角网格」读（B0-2 之前的老路径，顶点编号 / 顺序逐位不变）。
 * 读入后统一产出：
 *   - `positions`：按位置容差焊接、只保留被面引用顶点后的紧致坐标表；
 *   - `polys`：多边形面（三角 / 四边 / ngon）；CC 细分按**真多边形**走（quad 笼 L1 每面 4 quad，
 *     不再把每个三角切 3 个四边 ×6 与平面对角纹）；
 *   - `edges`：边 → 相邻面（邻接表的最小形态，bevel / bisect / normals 共用）；
 *   - `edgeTable`：输入边表（按 (minV,maxV) 数值序编号，`crease.edges` 的下标口径）；
 *   - `hardEdges`：硬边集合（crease ∪ sharp 映射到焊接后的边键 `min|max`）；
 *   - `seams`：接缝边集合；
 *   - `tags`：拓扑标签（是否全 quad 笼 / 是否闭合流形 / 边界边数 / 非流形边数 / 面型分布）。
 *
 * 三角数口径：三角笼 T0 个三角经 L 级 CC → T0 × 6 × 4^(L−1)（每三角 3 quad → 6 tri）；
 * quad 笼 Q 个四边面经 L 级 → Q × 2 × 4^L（每 quad 4 quad → 8 tri）。两种口径见 `subdivPolygonTriangles`。
 */

import type * as THREE from "three";
import { SceneBakeError } from "../../errors.js";

export type Vec2 = readonly [number, number];

export interface SurfacePoly {
  /** 焊接 + 紧致编号后的顶点号（首尾不重复）。 */
  verts: number[];
  /** 逐角 UV（与 verts 等长）；输入无 uv 时为 null。 */
  uvs: Vec2[] | null;
}

export interface SurfaceEdge {
  readonly a: number;
  readonly b: number;
  /** 共用该边的面下标（长度 1 = 边界边；>2 = 非流形边）。 */
  readonly faces: number[];
}

/** 几何 `userData.surfaceMesh` 的可选声明（见文件头注）。 */
export interface SurfaceMeshDecl {
  readonly faces?: readonly (readonly number[])[];
  readonly crease?: readonly (readonly [number, number])[];
  readonly sharp?: readonly (readonly [number, number])[];
  readonly seam?: readonly (readonly [number, number])[];
}

export interface SurfaceTopologyTags {
  /** 面的顶点数分布。 */
  readonly faces: { readonly tri: number; readonly quad: number; readonly ngon: number };
  /** 全部面都是四边面（quad 笼）。 */
  readonly quadCage: boolean;
  /** 每条边恰被 2 个面共用（闭合流形）。 */
  readonly closedManifold: boolean;
  readonly boundaryEdges: number;
  readonly nonManifoldEdges: number;
  readonly vertexCount: number;
  readonly edgeCount: number;
}

export interface SurfaceMesh {
  readonly positions: number[][];
  /** 每个紧致顶点取哪一个原始顶点（`position` 属性下标）作为属性代表；属性复制（uv/color/…）用。 */
  readonly sourceVertex: number[];
  readonly polys: SurfacePoly[];
  readonly edges: Map<string, SurfaceEdge>;
  readonly edgeTable: string[];
  readonly hardEdges: Set<string>;
  readonly seams: Set<string>;
  readonly tags: SurfaceTopologyTags;
  /** 面来源：`polygon-faces` = userData.surfaceMesh.faces；`triangles` = 索引三角网格（老路径）。 */
  readonly source: "polygon-faces" | "triangles";
}

export interface ReadSurfaceMeshOptions {
  /** 拓扑类错误的 `SceneBakeError.code`（默认 `ops/subdiv-topology`）。 */
  readonly errorCode?: string;
  /** 错误消息前缀（默认 `ops.subdiv`）。 */
  readonly prefix?: string;
  /** 非流形边（>2 面共用）直接拒绝（Catmull-Clark 要求；normals 等算子可不要求）。 */
  readonly requireManifold?: boolean;
}

export const edgeKey = (a: number, b: number): string => (a < b ? `${a}|${b}` : `${b}|${a}`);

const fail: (code: string, message: string, detail?: unknown) => never = (code, message, detail) => {
  throw new SceneBakeError(code, message, detail);
};

/** 边 → 相邻面 邻接表（不校验流形；调用方按需检查 tags）。 */
export function buildEdges(polys: readonly Pick<SurfacePoly, "verts">[]): Map<string, SurfaceEdge> {
  const edges = new Map<string, SurfaceEdge>();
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
  return edges;
}

/** 输入边表：按 (minV, maxV) 数值序（`crease.edges` 的下标口径，确定性）。 */
export function sortedEdgeTable(edges: ReadonlyMap<string, SurfaceEdge>): string[] {
  return [...edges.keys()].sort((x, y) => {
    const [xa, xb] = x.split("|").map(Number) as [number, number];
    const [ya, yb] = y.split("|").map(Number) as [number, number];
    return xa - ya || xb - yb;
  });
}

/**
 * 读入几何 → SurfaceMesh。三角路径与 B0-2 之前 `subdiv.readTriangleMesh` 的顶点编号 / 顺序逐位一致。
 * 拓扑不合格（退化三角 / 退化多边形 / 缺 position / 非流形边且 requireManifold）抛 `errorCode`。
 */
export function readSurfaceMesh(geometry: THREE.BufferGeometry, options: ReadSurfaceMeshOptions = {}): SurfaceMesh {
  const errorCode = options.errorCode ?? "ops/subdiv-topology";
  const prefix = options.prefix ?? "ops.subdiv";
  const position = geometry.getAttribute("position") as THREE.BufferAttribute | undefined;
  if (!position || position.count < 3) {
    fail(errorCode, `${prefix}: 几何缺少 position 或顶点不足（至少 3 个）`);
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
  const welded: number[][] = [];
  const rawOfWelded: number[] = [];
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
            const p = welded[candidate]!;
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
    const id = welded.length;
    welded.push([x!, y!, z!]);
    rawOfWelded.push(rawIndex);
    const cell = `${cx},${cy},${cz}`;
    const bucket = buckets.get(cell);
    if (bucket) bucket.push(id);
    else buckets.set(cell, [id]);
    weldIds[rawIndex] = id;
    return id;
  };

  const uvAttr = geometry.getAttribute("uv") as THREE.BufferAttribute | undefined;
  const hasUv = Boolean(uvAttr && uvAttr.itemSize >= 2);
  const rawUvOf = (rawIndex: number): Vec2 => [uvAttr!.getX(rawIndex), uvAttr!.getY(rawIndex)];

  const decl = (geometry.userData as { surfaceMesh?: SurfaceMeshDecl } | undefined)?.surfaceMesh;
  const polyInput = decl?.faces;
  const rawPolys: SurfacePoly[] = [];
  let source: SurfaceMesh["source"];

  if (Array.isArray(polyInput) && polyInput.length > 0) {
    source = "polygon-faces";
    polyInput.forEach((face, fi) => {
      if (!Array.isArray(face) || face.length < 3) {
        fail(errorCode, `${prefix}: 多边形面 faces[${fi}] 至少需要 3 个顶点号`, { face: fi });
      }
      const verts: number[] = [];
      for (const rawIndex of face) {
        if (!Number.isInteger(rawIndex) || rawIndex < 0 || rawIndex >= vertexCount) {
          fail(errorCode, `${prefix}: 多边形面 faces[${fi}] 的顶点号 ${String(rawIndex)} 越界（position 共 ${vertexCount} 个顶点）`, { face: fi });
        }
        verts.push(weldOf(rawIndex));
      }
      for (let i = 0; i < verts.length; i += 1) {
        for (let j = i + 1; j < verts.length; j += 1) {
          if (verts[i] === verts[j]) {
            fail(errorCode, `${prefix}: 多边形面 faces[${fi}] 焊接后含重复顶点（退化面）`, { face: fi });
          }
        }
      }
      rawPolys.push({ verts, uvs: hasUv ? face.map((rawIndex: number) => rawUvOf(rawIndex)) : null });
    });
  } else {
    source = "triangles";
    const index = geometry.getIndex();
    const cornerCount = index ? index.count : position.count;
    if (cornerCount % 3 !== 0) {
      fail(errorCode, `${prefix}: 索引数 ${cornerCount} 不是 3 的倍数（只接受三角网格，或提供 userData.surfaceMesh.faces）`);
    }
    const triangleCount = cornerCount / 3;
    for (let t = 0; t < triangleCount; t += 1) {
      const i0 = index ? index.getX(t * 3) : t * 3;
      const i1 = index ? index.getX(t * 3 + 1) : t * 3 + 1;
      const i2 = index ? index.getX(t * 3 + 2) : t * 3 + 2;
      const a = weldOf(i0);
      const b = weldOf(i1);
      const c = weldOf(i2);
      if (a === b || b === c || a === c) {
        fail(errorCode, `${prefix}: 输入含退化三角形（焊接后两个顶点位置重合）`, { triangle: t });
      }
      rawPolys.push({ verts: [a, b, c], uvs: hasUv ? [rawUvOf(i0), rawUvOf(i1), rawUvOf(i2)] : null });
    }
  }
  if (rawPolys.length === 0) {
    fail(errorCode, `${prefix}: 输入网格没有任何面（triangles / polygon-faces 均为空）`);
  }

  // 压实：只保留被面引用的顶点（孤立点不参与拓扑）；按面出现顺序编号（与老实现一致）。
  const used = new Int32Array(welded.length).fill(-1);
  const compact: number[][] = [];
  const compactRaw: number[] = [];
  const remap = (v: number): number => {
    if (used[v]! >= 0) return used[v]!;
    used[v] = compact.length;
    compact.push(welded[v]!);
    compactRaw.push(rawOfWelded[v]!);
    return used[v]!;
  };
  const polys: SurfacePoly[] = rawPolys.map((poly) => ({
    verts: poly.verts.map(remap),
    uvs: poly.uvs,
  }));

  const edges = buildEdges(polys);
  const edgeTable = sortedEdgeTable(edges);

  // 边属性：声明里按 position 属性下标对给出 → 焊接 → 紧致 → 边键。
  const resolveEdges = (pairs: readonly (readonly [number, number])[] | undefined, kind: string): Set<string> => {
    const out = new Set<string>();
    if (!pairs) return out;
    for (const pair of pairs) {
      if (!Array.isArray(pair) || pair.length !== 2 || !Number.isInteger(pair[0]) || !Number.isInteger(pair[1])) {
        fail(errorCode, `${prefix}: surfaceMesh.${kind} 的边必须是 [a,b] 顶点号对`, { kind, pair });
      }
      const [ra, rb] = pair;
      if (ra < 0 || ra >= vertexCount || rb < 0 || rb >= vertexCount) {
        fail(errorCode, `${prefix}: surfaceMesh.${kind} 的边 [${ra},${rb}] 顶点号越界（position 共 ${vertexCount} 个顶点）`, { kind, pair });
      }
      const a = used[weldOf(ra)]!;
      const b = used[weldOf(rb)]!;
      if (a < 0 || b < 0 || a === b) {
        fail(errorCode, `${prefix}: surfaceMesh.${kind} 的边 [${ra},${rb}] 焊接后不是有效边`, { kind, pair });
      }
      const key = edgeKey(a, b);
      if (!edges.has(key)) {
        fail(errorCode, `${prefix}: surfaceMesh.${kind} 的边 [${ra},${rb}] 不是网格上的边`, { kind, pair });
      }
      out.add(key);
    }
    return out;
  };

  const hardEdges = new Set<string>([
    ...resolveEdges(decl?.crease, "crease"),
    ...resolveEdges(decl?.sharp, "sharp"),
  ]);
  const seams = resolveEdges(decl?.seam, "seam");

  const faceKinds = { tri: 0, quad: 0, ngon: 0 };
  for (const poly of polys) {
    const n = poly.verts.length;
    if (n === 3) faceKinds.tri += 1;
    else if (n === 4) faceKinds.quad += 1;
    else faceKinds.ngon += 1;
  }
  let boundaryEdges = 0;
  let nonManifoldEdges = 0;
  for (const entry of edges.values()) {
    if (entry.faces.length === 1) boundaryEdges += 1;
    else if (entry.faces.length > 2) nonManifoldEdges += 1;
  }
  if (options.requireManifold && nonManifoldEdges > 0) {
    for (const [key, entry] of edges) {
      if (entry.faces.length > 2) {
        fail(errorCode, `${prefix}: 非流形边（被 ${entry.faces.length} 个面共用），Catmull-Clark 只接受流形网格`, { edge: key, faces: entry.faces.length });
      }
    }
  }

  const tags: SurfaceTopologyTags = {
    faces: faceKinds,
    quadCage: polys.length > 0 && faceKinds.quad === polys.length,
    closedManifold: boundaryEdges === 0 && nonManifoldEdges === 0,
    boundaryEdges,
    nonManifoldEdges,
    vertexCount: compact.length,
    edgeCount: edges.size,
  };

  return { positions: compact, sourceVertex: compactRaw, polys, edges, edgeTable, hardEdges, seams, tags, source };
}

/**
 * 多边形笼（quad / 任意 n 边面）经 L 级 Catmull-Clark 后的三角数：
 * 每面 n 条边 → L1 得 n 个四边面 → 三角数 = (Σn) × 2 × 4^(L−1)；三角笼 Σn = 3T0 → 3T0 × 2 × 4^(L−1) = 6T0 × 4^(L−1)（与 `subdivTrianglesOf` 同值）。
 */
export function subdivPolygonTriangles(polyCornerSum: number, levels: number): number {
  const l = Number.isInteger(levels) && levels >= 1 ? levels : 1;
  return polyCornerSum * 2 * 4 ** (l - 1);
}

/** 后处理算子收到 SurfaceMesh 统计（写入输出几何 `userData.surfaceStats`，供验收与审计读）。 */
export interface SurfaceStats {
  readonly source: SurfaceMesh["source"];
  readonly inputPolys: number;
  readonly inputQuads: number;
  readonly outPolys: number;
  readonly outQuads: number;
  readonly outTriangles: number;
}