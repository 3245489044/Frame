/**
 * 通用算子 `ops.bevel`（B1-1）：按二面角限定的圆角倒角（Blender Bevel Modifier，Angle Limit 口径）。
 *
 * 算法（吃 SurfaceMesh IR：`readSurfaceMesh` 焊接顶点 + 面/边邻接）：
 *   1. 三角化输入面 → 按「二面角 < angle」合并共面/软边区域为 **patch**（并查集）；
 *   2. 参与集闭包（迭代到不动点）：patch 的全部边界边都是「恰好两面共用」的内部边，且相邻 patch 也参与；
 *      顶点处 patch/边关联必须构成单一环（否则该顶点连带 patch 退出——开放壳、非流形边本轮不倒角）；
 *   3. 每个参与 patch 的边界顶点求 **内插角点** q_v：相邻两条边界边各自向内偏移 `width` 后的交点（斜接）；
 *      非参与顶点 / 内部顶点保持原位；patch 内三角按边界顶点→q_v 重映射（保留原三角化与绕向）；
 *   4. 每条倒角边生成 `segments` 段 **边条带**：两端站位的圆弧在偏移点之间以「归一化方向插值」过渡；
 *   5. 每个倒角顶点生成 **顶点帽**：把环绕该顶点的各条边条带端部圆弧按环序拼成多边形，质心扇形三角化；
 *   6. `clampOverlap`（缺省 true）：校验 patch 三角重映射后不翻面、边界边不反向；不满足则 width 折半重试
 *      （至多 14 次；仍不满足 → 不倒角，原几何返回）。
 *
 * 三角数：`T + 2·segments·E_h + Σ_v cap_v`（比 `OPS_CONTRACTS.bevel.triangleRule` 的估算上限小）。
 * UV：patch 面沿用原角 UV；条带在两侧角 UV 间线性插值；顶点帽按顶点切平面投影（1 米 = 1 UV）。
 */

import * as THREE from "three";
import {
  BEVEL_DEFAULT_ANGLE,
  BEVEL_DEFAULT_CLAMP_OVERLAP,
  BEVEL_DEFAULT_SEGMENTS,
  BEVEL_MAX_SEGMENTS,
} from "scene-framework";
import { SceneBakeError } from "../../errors.js";
import { edgeKey, readSurfaceMesh, type Vec2 } from "../topology/surfaceMesh.js";
import { newellNormal } from "./normals.js";

export interface BevelOpOptions {
  readonly width: number;
  readonly segments?: number;
  /** 二面角阈值（度）：二面角 ≥ angle 的内部边倒角。缺省 30。 */
  readonly angle?: number;
  /** 防重叠（缺省 true）：超限时自动收窄 width。 */
  readonly clampOverlap?: boolean;
}

export interface BevelStats {
  readonly requestedWidth: number;
  readonly width: number;
  readonly segments: number;
  readonly angle: number;
  readonly clampOverlap: boolean;
  readonly clamped: boolean;
  readonly patches: number;
  readonly patchesEligible: number;
  readonly edges: number;
  readonly vertices: number;
  readonly inTriangles: number;
  readonly outTriangles: number;
}

type P3 = [number, number, number];

const fail: (code: string, message: string, detail?: unknown) => never = (code, message, detail) => {
  throw new SceneBakeError(code, message, detail);
};

const sub = (a: P3, b: P3): P3 => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
const add = (a: P3, b: P3): P3 => [a[0] + b[0], a[1] + b[1], a[2] + b[2]];
const scale = (a: P3, s: number): P3 => [a[0] * s, a[1] * s, a[2] * s];
const dot = (a: P3, b: P3): number => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
const cross = (a: P3, b: P3): P3 => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
const len = (a: P3): number => Math.hypot(a[0], a[1], a[2]);
function norm(a: P3): P3 {
  const l = len(a);
  return l > 1e-15 ? [a[0] / l, a[1] / l, a[2] / l] : [0, 0, 0];
}
const p3 = (v: readonly number[]): P3 => [v[0]!, v[1]!, v[2]!];
const lerp3 = (a: P3, b: P3, t: number): P3 => [a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, a[2] + (b[2] - a[2]) * t];

interface Tri {
  v: [number, number, number];
  uv: [Vec2, Vec2, Vec2] | null;
  poly: number;
  patch: number;
}

interface BoundaryEdge {
  key: string;
  /** patch 绕向下的有向边界边 a→b。 */
  a: number;
  b: number;
  tri: number;
  uvA: Vec2;
  uvB: Vec2;
  /** 面内指向 patch 内部的单位法线。 */
  inward: P3;
}

interface Patch {
  tris: number[];
  boundary: BoundaryEdge[];
  normal: P3;
  eligible: boolean;
}

/** 求两条共面直线（点 p1 方向 d1；点 p2 方向 d2）交点。 */
function lineIntersect(p1: P3, d1: P3, p2: P3, d2: P3): P3 | null {
  const c = cross(d1, d2);
  const c2 = dot(c, c);
  if (c2 < 1e-18) return null;
  const r = sub(p2, p1);
  const t = dot(cross(r, d2), c) / c2;
  return add(p1, scale(d1, t));
}

/** 组合键：边键（顶点号 a<b）。 */
const keyOf = (a: number, b: number): string => edgeKey(a, b);

interface BuiltMesh {
  positions: number[];
  uvs: number[] | null;
  indices: number[];
  intern: (p: P3, uv: Vec2 | null) => number;
}

function createBuilder(hasUv: boolean): BuiltMesh {
  const positions: number[] = [];
  const uvs: number[] = hasUv ? [] : (null as unknown as number[]);
  const indices: number[] = [];
  const seen = new Map<string, number>();
  const intern = (p: P3, uv: Vec2 | null): number => {
    const key =
      `${Math.round(p[0] * 1e6)},${Math.round(p[1] * 1e6)},${Math.round(p[2] * 1e6)}` +
      (hasUv ? `|${Math.round((uv ? uv[0] : 0) * 1e5)},${Math.round((uv ? uv[1] : 0) * 1e5)}` : "");
    const existing = seen.get(key);
    if (existing !== undefined) return existing;
    const id = positions.length / 3;
    positions.push(p[0], p[1], p[2]);
    if (uvs) uvs.push(uv ? uv[0] : 0, uv ? uv[1] : 0);
    seen.set(key, id);
    return id;
  };
  return { positions, uvs: hasUv ? (uvs as number[]) : null, indices, intern };
}

/** 施加 `ops.bevel`：角度限定倒角；无可倒角边时原样返回。 */
export function applyBevel(geometry: THREE.BufferGeometry, options: BevelOpOptions): THREE.BufferGeometry {
  const width = options?.width;
  if (typeof width !== "number" || !Number.isFinite(width) || !(width > 0) || width > 10) {
    fail("ops/param-invalid", "ops.bevel.width 必须是 (0, 10] 的有限数（米）", { width });
  }
  const segments = options.segments ?? BEVEL_DEFAULT_SEGMENTS;
  if (!Number.isInteger(segments) || segments < 1 || segments > BEVEL_MAX_SEGMENTS) {
    fail("ops/param-invalid", `ops.bevel.segments 必须是 1..${BEVEL_MAX_SEGMENTS} 的整数`, { segments });
  }
  const angle = options.angle ?? BEVEL_DEFAULT_ANGLE;
  if (typeof angle !== "number" || !Number.isFinite(angle) || !(angle > 0) || angle > 180) {
    fail("ops/param-invalid", "ops.bevel.angle 必须是 (0, 180] 的角度（度）", { angle });
  }
  const clampOverlap = options.clampOverlap ?? BEVEL_DEFAULT_CLAMP_OVERLAP;
  if (typeof clampOverlap !== "boolean") fail("ops/param-invalid", "ops.bevel.clampOverlap 必须是布尔", { clampOverlap });

  const mesh = readSurfaceMesh(geometry, { errorCode: "ops/bevel-topology", prefix: "ops.bevel" });
  const positions = mesh.positions as P3[];
  const hasUv = mesh.polys.some((poly) => poly.uvs !== null);

  // ── ① 三角化输入面 ─────────────────────────────────────────────
  const tris: Tri[] = [];
  mesh.polys.forEach((poly, polyIndex) => {
    const n = poly.verts.length;
    for (let k = 1; k + 1 < n; k += 1) {
      const ids: [number, number, number] = [poly.verts[0]!, poly.verts[k]!, poly.verts[k + 1]!];
      tris.push({
        v: ids,
        uv: poly.uvs ? [poly.uvs[0]!, poly.uvs[k]!, poly.uvs[k + 1]!] : null,
        poly: polyIndex,
        patch: -1,
      });
    }
  });
  const triCount = tris.length;
  if (triCount === 0) return geometry;

  const triNormals: P3[] = tris.map((tri) => norm(p3(newellNormal(positions, tri.v))));
  const triAreas: number[] = tris.map((tri) => {
    const [a, b, c] = tri.v;
    return len(cross(sub(positions[b]!, positions[a]!), sub(positions[c]!, positions[a]!))) * 0.5;
  });

  // 三角邻接：边 → { tri, corner }（按有向角记录）。
  interface EdgeRef {
    tri: number;
    a: number;
    b: number;
    corner: number;
  }
  const edgeTris = new Map<string, EdgeRef[]>();
  for (let ti = 0; ti < triCount; ti += 1) {
    const verts = tris[ti]!.v;
    for (let c = 0; c < 3; c += 1) {
      const a = verts[c]!;
      const b = verts[(c + 1) % 3]!;
      const key = keyOf(a, b);
      const list = edgeTris.get(key);
      const ref: EdgeRef = { tri: ti, a, b, corner: c };
      if (list) list.push(ref);
      else edgeTris.set(key, [ref]);
    }
  }

  // ── ② patch 合并（二面角 < angle 的软边并查集）───────────────────
  const parent = Array.from({ length: triCount }, (_v, i) => i);
  const find = (x: number): number => {
    let r = x;
    while (parent[r] !== r) {
      parent[r] = parent[parent[r]!]!;
      r = parent[r]!;
    }
    return r;
  };
  const cosLimit = Math.cos((angle * Math.PI) / 180);
  for (const refs of edgeTris.values()) {
    if (refs.length !== 2) continue;
    const [r1, r2] = refs as [EdgeRef, EdgeRef];
    const n1 = triNormals[r1.tri]!;
    const n2 = triNormals[r2.tri]!;
    if (len(n1) < 0.5 || len(n2) < 0.5) continue;
    const cos = dot(n1, n2);
    if (cos >= cosLimit - 1e-12) {
      const a = find(r1.tri);
      const b = find(r2.tri);
      if (a !== b) parent[b] = a;
    }
  }
  // 分配 patch 号（按首次出现序，确定）。
  const rootToPatch = new Map<number, number>();
  const patches: Patch[] = [];
  for (let ti = 0; ti < triCount; ti += 1) {
    const root = find(ti);
    let pid = rootToPatch.get(root);
    if (pid === undefined) {
      pid = patches.length;
      rootToPatch.set(root, pid);
      patches.push({ tris: [], boundary: [], normal: [0, 0, 0], eligible: false });
    }
    tris[ti]!.patch = pid;
    patches[pid]!.tris.push(ti);
  }
  for (const patch of patches) {
    const sum: P3 = [0, 0, 0];
    for (const ti of patch.tris) {
      const n = triNormals[ti]!;
      const a = triAreas[ti]!;
      sum[0] += n[0] * a;
      sum[1] += n[1] * a;
      sum[2] += n[2] * a;
    }
    patch.normal = norm(sum);
  }

  // patch 边界：有向边界边（同一 patch 内没有反向孪生边）+ 向内法线 + 角 UV。
  for (const [key, refs] of edgeTris) {
    if (refs.length !== 2) continue;
    const [r1, r2] = refs as [EdgeRef, EdgeRef];
    const p1 = tris[r1.tri]!.patch;
    const p2 = tris[r2.tri]!.patch;
    if (p1 === p2) continue;
    for (const ref of [r1, r2]) {
      const patch = patches[tris[ref.tri]!.patch]!;
      const pa = positions[ref.a]!;
      const pb = positions[ref.b]!;
      const dir = norm(sub(pb, pa));
      const inward = norm(cross(patch.normal, dir));
      const tri = tris[ref.tri]!;
      const uvA: Vec2 = tri.uv ? tri.uv[ref.corner]! : [0, 0];
      const uvB: Vec2 = tri.uv ? tri.uv[(ref.corner + 1) % 3]! : [0, 0];
      patch.boundary.push({ key, a: ref.a, b: ref.b, tri: ref.tri, uvA, uvB, inward });
    }
  }

  let patchesEligible = 0;
  for (const patch of patches) {
    if (patch.boundary.length === 0) continue;
    patch.eligible = true;
    patchesEligible += 1;
  }

  // 顶点 → 该顶点的「patch 边界出/入边」（用于 2 边闭合校验 & 环构造）。
  const rebuildVertexIncidence = (): Map<number, Map<number, { incoming: BoundaryEdge[]; outgoing: BoundaryEdge[] }>> => {
    const map = new Map<number, Map<number, { incoming: BoundaryEdge[]; outgoing: BoundaryEdge[] }>>();
    const entryOf = (v: number, patch: number): { incoming: BoundaryEdge[]; outgoing: BoundaryEdge[] } => {
      let byPatch = map.get(v);
      if (!byPatch) {
        byPatch = new Map();
        map.set(v, byPatch);
      }
      let entry = byPatch.get(patch);
      if (!entry) {
        entry = { incoming: [], outgoing: [] };
        byPatch.set(patch, entry);
      }
      return entry;
    };
    for (const patch of patches) {
      if (!patch.eligible) continue;
      const pid = patches.indexOf(patch);
      for (const edge of patch.boundary) {
        entryOf(edge.a, pid).outgoing.push(edge);
        entryOf(edge.b, pid).incoming.push(edge);
      }
    }
    return map;
  };

  const otherPatchOfEdge = (key: string, patch: number): number | null => {
    const refs = edgeTris.get(key);
    if (!refs || refs.length !== 2) return null;
    const p1 = tris[refs[0]!.tri]!.patch;
    const p2 = tris[refs[1]!.tri]!.patch;
    if (p1 === patch) return p2;
    if (p2 === patch) return p1;
    return null;
  };

  // 闭包迭代：邻居退出 / 边界边非两面共用 / 顶点处不构成单一闭合环 → 退出。
  for (let round = 0; round < triCount + 2; round += 1) {
    let changed = false;
    // (a) 边界边必须是恰好两面共用的内部边，且邻居 patch 也参与。
    for (const patch of patches) {
      if (!patch.eligible) continue;
      const pid = patches.indexOf(patch);
      for (const edge of patch.boundary) {
        const refs = edgeTris.get(edge.key);
        if (!refs || refs.length !== 2) {
          patch.eligible = false;
          changed = true;
          break;
        }
        const other = otherPatchOfEdge(edge.key, pid);
        if (other === null || !patches[other]!.eligible) {
          patch.eligible = false;
          changed = true;
          break;
        }
      }
    }
    if (!patches.some((p) => p.eligible)) break;
    // (b) 顶点处：每个参与 patch 恰有 1 入 1 出；边/patch 关联连成单一环。
    const incidence = rebuildVertexIncidence();
    for (const [v, byPatch] of incidence) {
      let valid = true;
      for (const entry of byPatch.values()) {
        if (entry.incoming.length !== 1 || entry.outgoing.length !== 1) {
          valid = false;
          break;
        }
      }
      if (valid) {
        // 环遍历：从任一边出发，经 patch 切换，应回到起点且覆盖全部 incident 边。
        const edgeKeys = new Set<string>();
        for (const entry of byPatch.values()) {
          edgeKeys.add(entry.incoming[0]!.key);
          edgeKeys.add(entry.outgoing[0]!.key);
        }
        // 由「patch → 该 patch 的 in/out 边」建图：边 --patch--> 边。
        const first = [...edgeKeys][0]!;
        const visited = new Set<string>();
        let curEdge = first;
        let curPatch = -1;
        for (const [pid, entry] of byPatch) {
          if (entry.incoming[0]!.key === curEdge || entry.outgoing[0]!.key === curEdge) {
            curPatch = pid;
            break;
          }
        }
        let guard = 0;
        while (curPatch >= 0 && guard <= edgeKeys.size + 1) {
          guard += 1;
          if (visited.has(curEdge)) break;
          visited.add(curEdge);
          const entry = byPatch.get(curPatch)!;
          const nextEdge = entry.incoming[0]!.key === curEdge ? entry.outgoing[0]!.key : entry.incoming[0]!.key;
          let nextPatch = -1;
          for (const [pid, e2] of byPatch) {
            if (pid === curPatch) continue;
            if (e2.incoming[0]!.key === nextEdge || e2.outgoing[0]!.key === nextEdge) {
              nextPatch = pid;
              break;
            }
          }
          curEdge = nextEdge;
          curPatch = nextPatch;
          if (curEdge === first) break;
        }
        if (curEdge !== first || visited.size !== edgeKeys.size) valid = false;
      }
      if (!valid) {
        for (const pid of byPatch.keys()) {
          if (patches[pid]!.eligible) {
            patches[pid]!.eligible = false;
            changed = true;
          }
        }
        void v;
      }
    }
    if (!changed) break;
  }
  patchesEligible = patches.filter((p) => p.eligible).length;
  const eligiblePatchIds = new Set<number>();
  patches.forEach((patch, pid) => {
    if (patch.eligible) eligiblePatchIds.add(pid);
  });
  const bevelEdgeKeys = new Set<string>();
  for (const patch of patches) {
    if (!patch.eligible) continue;
    for (const edge of patch.boundary) bevelEdgeKeys.add(edge.key);
  }
  if (eligiblePatchIds.size === 0 || bevelEdgeKeys.size === 0) {
    const stats: BevelStats = {
      requestedWidth: width,
      width: 0,
      segments,
      angle,
      clampOverlap,
      clamped: false,
      patches: patches.length,
      patchesEligible: 0,
      edges: 0,
      vertices: positions.length,
      inTriangles: triCount,
      outTriangles: triCount,
    };
    geometry.userData = { ...geometry.userData, bevelStats: stats };
    return geometry;
  }

  // 顶点 → patch → 该 patch 在 v 处的边界 in/out（做内插角点用）。
  const boundaryAt = (pid: number, v: number): { incoming: BoundaryEdge; outgoing: BoundaryEdge } => {
    const patch = patches[pid]!;
    let incoming: BoundaryEdge | undefined;
    let outgoing: BoundaryEdge | undefined;
    for (const edge of patch.boundary) {
      if (edge.b === v) incoming = edge;
      if (edge.a === v) outgoing = edge;
    }
    if (!incoming || !outgoing) fail("ops/bevel-topology", "ops.bevel: patch 边界顶点缺入边或出边", { patch: pid, vertex: v });
    return { incoming, outgoing };
  };

  /** 给定 width 计算全部参与角点（patch, vertex）→ 内插位置。 */
  const computeInset = (w: number): Map<string, P3> | null => {
    const inset = new Map<string, P3>();
    for (const pid of eligiblePatchIds) {
      const patch = patches[pid]!;
      const boundaryVerts = new Set<number>();
      for (const edge of patch.boundary) {
        boundaryVerts.add(edge.a);
        boundaryVerts.add(edge.b);
      }
      for (const v of boundaryVerts) {
        const { incoming, outgoing } = boundaryAt(pid, v);
        const pv = positions[v]!;
        const u = positions[incoming.a]!;
        const wv = positions[outgoing.b]!;
        const d1 = norm(sub(pv, u));
        const d2 = norm(sub(wv, pv));
        const p1 = add(u, scale(incoming.inward, w));
        const p2 = add(pv, scale(outgoing.inward, w));
        const q = lineIntersect(p1, d1, p2, d2);
        let corner: P3;
        if (q) {
          corner = q;
        } else {
          // 共线（平角）边界顶点：两侧同向内法线，退化为沿线平移。
          const m = norm(add(incoming.inward, outgoing.inward));
          corner = add(pv, scale(len(m) > 0.5 ? m : outgoing.inward, w));
        }
        if (!Number.isFinite(corner[0]) || !Number.isFinite(corner[1]) || !Number.isFinite(corner[2])) return null;
        if (len(sub(corner, pv)) > 6 * w + 1e-9) return null; // 尖角斜接过长：视为重叠
        inset.set(`${pid}|${v}`, corner);
      }
    }
    return inset;
  };

  /** 校验 width 是否不翻面 / 不反向。 */
  const isValid = (w: number, inset: Map<string, P3>): boolean => {
    for (const pid of eligiblePatchIds) {
      const patch = patches[pid]!;
      for (const ti of patch.tris) {
        const tri = tris[ti]!;
        const oldN = triNormals[ti]!;
        const oldArea = triAreas[ti]!;
        if (!(oldArea > 1e-14)) continue;
        const pts: P3[] = tri.v.map((v) => inset.get(`${pid}|${v}`) ?? positions[v]!);
        const newN = cross(sub(pts[1]!, pts[0]!), sub(pts[2]!, pts[0]!));
        const nlen = len(newN);
        if (!(nlen > 1e-6 * oldArea)) return false;
        if (dot(newN, oldN) <= 0) return false;
      }
      for (const edge of patch.boundary) {
        const qa = inset.get(`${pid}|${edge.a}`);
        const qb = inset.get(`${pid}|${edge.b}`);
        if (!qa || !qb) return false;
        const dir = sub(positions[edge.b]!, positions[edge.a]!);
        if (dot(sub(qb, qa), dir) <= 0) return false;
      }
      void w;
    }
    return true;
  };

  let widthEff = width;
  let inset = computeInset(widthEff);
  let ok = inset !== null && isValid(widthEff, inset);
  if (!ok && clampOverlap) {
    for (let iter = 0; iter < 14 && !ok; iter += 1) {
      widthEff *= 0.5;
      inset = computeInset(widthEff);
      ok = inset !== null && isValid(widthEff, inset);
    }
  }
  if (!ok || inset === null) {
    const stats: BevelStats = {
      requestedWidth: width,
      width: 0,
      segments,
      angle,
      clampOverlap,
      clamped: false,
      patches: patches.length,
      patchesEligible,
      edges: 0,
      vertices: positions.length,
      inTriangles: triCount,
      outTriangles: triCount,
    };
    geometry.userData = { ...geometry.userData, bevelStats: stats };
    return geometry;
  }
  const insetMap = inset;

  // ── 条带 / 顶点帽几何准备 ────────────────────────────────────────
  const arc = (center: P3, pA: P3, pB: P3, segs: number): P3[] => {
    const va = sub(pA, center);
    const vb = sub(pB, center);
    const la = len(va);
    const lb = len(vb);
    const out: P3[] = [];
    for (let k = 0; k <= segs; k += 1) {
      const t = k / segs;
      if (la < 1e-12 || lb < 1e-12) {
        out.push(lerp3(pA, pB, t));
        continue;
      }
      const dir = norm(lerp3(norm(va), norm(vb), t));
      out.push(add(center, scale(dir, la + (lb - la) * t)));
    }
    out[0] = pA;
    out[segs] = pB;
    return out;
  };

  const builder = createBuilder(hasUv);

  // 非参与 patch：原样保留。
  for (let ti = 0; ti < triCount; ti += 1) {
    const tri = tris[ti]!;
    if (eligiblePatchIds.has(tri.patch)) continue;
    const ids = tri.v.map((v, c) => builder.intern(positions[v]!, tri.uv ? tri.uv[c]! : null));
    builder.indices.push(ids[0]!, ids[1]!, ids[2]!);
  }
  // 参与 patch：边界顶点 → 内插角点。
  for (const pid of eligiblePatchIds) {
    const patch = patches[pid]!;
    for (const ti of patch.tris) {
      const tri = tris[ti]!;
      const ids = tri.v.map((v, c) => {
        const q = insetMap.get(`${pid}|${v}`) ?? positions[v]!;
        return builder.intern(q, tri.uv ? tri.uv[c]! : null);
      });
      const p0 = insetMap.get(`${pid}|${tri.v[0]}`) ?? positions[tri.v[0]]!;
      const p1 = insetMap.get(`${pid}|${tri.v[1]}`) ?? positions[tri.v[1]]!;
      const p2 = insetMap.get(`${pid}|${tri.v[2]}`) ?? positions[tri.v[2]]!;
      if (len(cross(sub(p1, p0), sub(p2, p0))) < 1e-16) continue;
      builder.indices.push(ids[0]!, ids[1]!, ids[2]!);
    }
  }

  // 倒角边条带。
  const boundaryByKeyPatch = (pid: number, key: string): BoundaryEdge | undefined => patches[pid]!.boundary.find((e) => e.key === key);
  const bevelEdges: { key: string; a: number; b: number; patchA: number; patchB: number }[] = [];
  for (const [key, refs] of edgeTris) {
    if (refs.length !== 2) continue;
    const p1 = tris[refs[0]!.tri]!.patch;
    const p2 = tris[refs[1]!.tri]!.patch;
    if (p1 === p2 || !eligiblePatchIds.has(p1) || !eligiblePatchIds.has(p2)) continue;
    const entryA = boundaryByKeyPatch(p1, key);
    const entryB = boundaryByKeyPatch(p2, key);
    if (!entryA || !entryB) continue;
    if (!bevelEdgeKeys.has(key)) continue;
    const edge = mesh.edges.get(key);
    if (!edge) continue;
    bevelEdges.push({ key, a: edge.a, b: edge.b, patchA: p1, patchB: p2 });
  }
  bevelEdges.sort((x, y) => (x.key < y.key ? -1 : x.key > y.key ? 1 : 0));

  // 顶点 → 倒角边（构顶点帽用）。
  const bevelEdgesAtVertex = new Map<number, { key: string; patchA: number; patchB: number }[]>();
  for (const bevel of bevelEdges) {
    for (const v of [bevel.a, bevel.b]) {
      const list = bevelEdgesAtVertex.get(v);
      const entry = { key: bevel.key, patchA: bevel.patchA, patchB: bevel.patchB };
      if (list) list.push(entry);
      else bevelEdgesAtVertex.set(v, [entry]);
    }
  }

  /** 某倒角边在端点 v 处的条带弧（从 patchA 侧角点 → patchB 侧角点），含弧心与两侧角点。 */
  const stripArcAt = (
    bevel: { key: string; a: number; b: number; patchA: number; patchB: number },
    v: number,
  ): { pts: P3[]; qa: P3; qb: P3; center: P3 } => {
    const qa = insetMap.get(`${bevel.patchA}|${v}`)!;
    const qb = insetMap.get(`${bevel.patchB}|${v}`)!;
    const other = v === bevel.a ? bevel.b : bevel.a;
    // 沿边方向：指向本次倒角边的另一端点（站位移 sA/sB 用同一轴向即可，符号由方向一并带入）。
    const towardOther = norm(sub(positions[other]!, positions[v]!));
    const vPos = positions[v]!;
    const sA = dot(sub(qa, vPos), towardOther);
    const sB = dot(sub(qb, vPos), towardOther);
    const center = add(vPos, scale(towardOther, (sA + sB) / 2));
    return { pts: arc(center, qa, qb, segments), qa, qb, center };
  };

  for (const bevel of bevelEdges) {
    const entryA = boundaryByKeyPatch(bevel.patchA, bevel.key)!;
    const entryB = boundaryByKeyPatch(bevel.patchB, bevel.key)!;
    const arcA = stripArcAt(bevel, bevel.a);
    const arcB = stripArcAt(bevel, bevel.b);
    // UV：a/b 端各自从 patchA 角 → patchB 角线性插值；沿边按 0/1（站 a/站 b）。
    const uvAStart = entryA.a === bevel.a ? entryA.uvA : entryA.uvB;
    const uvBAtA = entryB.a === bevel.a ? entryB.uvA : entryB.uvB;
    const uvAEnd = entryA.a === bevel.b ? entryA.uvA : entryA.uvB;
    const uvBAtB = entryB.a === bevel.b ? entryB.uvA : entryB.uvB;

    const idsA: number[] = [];
    const idsB: number[] = [];
    for (let k = 0; k <= segments; k += 1) {
      const t = k / segments;
      const uvAtA: [number, number] = [uvAStart[0] + (uvBAtA[0] - uvAStart[0]) * t, uvAStart[1] + (uvBAtA[1] - uvAStart[1]) * t];
      const uvAtB: [number, number] = [uvAEnd[0] + (uvBAtB[0] - uvAEnd[0]) * t, uvAEnd[1] + (uvBAtB[1] - uvAEnd[1]) * t];
      idsA.push(builder.intern(arcA.pts[k]!, hasUv ? uvAtA : null));
      idsB.push(builder.intern(arcB.pts[k]!, hasUv ? uvAtB : null));
    }
    // 外向参考：两站弧中点相对各自弧心的方向之和（条带外翻方向）。
    const midK = Math.floor(segments / 2);
    const refDir = norm(add(sub(arcA.pts[midK]!, arcA.center), sub(arcB.pts[midK]!, arcB.center)));
    for (let k = 0; k < segments; k += 1) {
      const a0 = arcA.pts[k]!;
      const a1 = arcA.pts[k + 1]!;
      const b0 = arcB.pts[k]!;
      const b1 = arcB.pts[k + 1]!;
      const pushTri = (p: P3, q: P3, r: P3, i0: number, i1: number, i2: number): void => {
        const n = cross(sub(q, p), sub(r, p));
        if (dot(n, refDir) >= 0) builder.indices.push(i0, i1, i2);
        else builder.indices.push(i0, i2, i1);
      };
      pushTri(a0, a1, b1, idsA[k]!, idsA[k + 1]!, idsB[k + 1]!);
      pushTri(a0, b1, b0, idsA[k]!, idsB[k + 1]!, idsB[k]!);
    }
  }

  // 顶点帽：环绕顶点的条带弧端按环序拼接，质心扇形三角化。
  const tangentBasis = (n: P3): { u: P3; v: P3 } => {
    const helper: P3 = Math.abs(n[0]) <= Math.abs(n[1]) && Math.abs(n[0]) <= Math.abs(n[2]) ? [1, 0, 0] : Math.abs(n[1]) <= Math.abs(n[2]) ? [0, 1, 0] : [0, 0, 1];
    const u = norm(cross(helper, n));
    const v = norm(cross(n, u));
    return { u, v };
  };
  const capVertices = [...bevelEdgesAtVertex.keys()].sort((x, y) => x - y);
  for (const v of capVertices) {
    const edges = bevelEdgesAtVertex.get(v)!;
    if (edges.length < 2) continue;
    const startEdge = edges[0]!;
    let curEdge: { key: string; patchA: number; patchB: number } = startEdge;
    let side: "A" | "B" = "A";
    const ring: P3[] = [];
    const seen = new Set<string>();
    let guard = 0;
    while (guard <= edges.length + 1) {
      guard += 1;
      const dedupe = `${curEdge.key}|${side}`;
      if (seen.has(dedupe)) break;
      seen.add(dedupe);
      const bevelRef = bevelEdges.find((e) => e.key === curEdge.key)!;
      const arcPts = stripArcAt(bevelRef, v).pts;
      const ordered = side === "A" ? arcPts : [...arcPts].reverse();
      // 去掉末点（下一段弧的起点 == 本段末点）。
      for (let k = 0; k < ordered.length - 1; k += 1) ring.push(ordered[k]!);
      const nextPatch: number = side === "A" ? curEdge.patchB : curEdge.patchA;
      const nextEdge: { key: string; patchA: number; patchB: number } | undefined = edges.find((e) => e.key !== curEdge.key && (e.patchA === nextPatch || e.patchB === nextPatch));
      if (!nextEdge) break;
      const nextSide: "A" | "B" = nextEdge.patchA === nextPatch ? "A" : "B";
      const nextState = `${nextEdge.key}|${nextSide}`;
      if (nextState === `${startEdge.key}|A`) break;
      curEdge = nextEdge;
      side = nextSide;
    }
    if (ring.length < 3) continue;
    // 外向参考：该顶点相邻 patch 面法线之和。
    const outwardSum: P3 = [0, 0, 0];
    for (const e of edges) {
      for (const pid of [e.patchA, e.patchB]) {
        const n = patches[pid]!.normal;
        outwardSum[0] += n[0];
        outwardSum[1] += n[1];
        outwardSum[2] += n[2];
      }
    }
    const outward = norm(outwardSum);
    // 环向检查：Newell 法线与 outward 同向，否则反转。
    const ringNormal = p3(newellNormal(ring.map((p) => [p[0], p[1], p[2]]), ring.map((_p, i) => i)));
    if (dot(ringNormal, outward) < 0) ring.reverse();
    const center: P3 = [0, 0, 0];
    for (const p of ring) {
      center[0] += p[0];
      center[1] += p[1];
      center[2] += p[2];
    }
    center[0] /= ring.length;
    center[1] /= ring.length;
    center[2] /= ring.length;
    const { u, v: tv } = tangentBasis(outward);
    const uvOf = (p: P3): [number, number] => [dot(p, u), dot(p, tv)];
    const cId = builder.intern(center, hasUv ? uvOf(center) : null);
    const ringIds = ring.map((p) => builder.intern(p, hasUv ? uvOf(p) : null));
    for (let i = 0; i < ring.length; i += 1) {
      const j = (i + 1) % ring.length;
      builder.indices.push(cId, ringIds[i]!, ringIds[j]!);
    }
  }

  const out = new THREE.BufferGeometry();
  out.setAttribute("position", new THREE.BufferAttribute(new Float32Array(builder.positions), 3));
  if (builder.uvs) out.setAttribute("uv", new THREE.BufferAttribute(new Float32Array(builder.uvs), 2));
  out.setIndex(
    new THREE.BufferAttribute(
      builder.positions.length / 3 > 65535 ? new Uint32Array(builder.indices) : new Uint16Array(builder.indices),
      1,
    ),
  );
  out.computeVertexNormals();
  out.computeBoundingBox();
  out.computeBoundingSphere();

  const stats: BevelStats = {
    requestedWidth: width,
    width: widthEff,
    segments,
    angle,
    clampOverlap,
    clamped: widthEff < width,
    patches: patches.length,
    patchesEligible,
    edges: bevelEdges.length,
    vertices: builder.positions.length / 3,
    inTriangles: triCount,
    outTriangles: builder.indices.length / 3,
  };
  out.userData = { ...out.userData, bevelStats: stats };
  return out;
}