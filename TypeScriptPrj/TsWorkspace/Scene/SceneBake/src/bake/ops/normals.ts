/**
 * 通用算子 `ops.normals`（B0-3）：Auto Smooth（按二面角切硬边）+ 加权法线（Weighted Normal）。
 *
 * 语义（Blender 蓝本）：
 *   - `autoSmooth`：`false` = 不按角度新增硬边（只沿用输入自带的边属性 `crease / sharp`）；
 *     数字 ∈ (0,180] = 二面角 ≥ 该值的内部边视为硬边；缺省 30°。
 *   - `weighted`：`true`（缺省）= 面法线按「面积 × 该角内角」加权（Blender Weighted Normal 的 100 权重语义）；
 *     `false` = 只按面积加权。
 *
 * 实现走 SurfaceMesh IR（`bake/topology/surfaceMesh.ts`）：邻接表给二面角，边属性给硬边；
 * 逐顶点并查集把「经非硬边相邻的面」连成一个光滑组 → 组法线 = 组内面法线加权和归一；
 * 输出时按 (顶点, 光滑组, uv) 拆角点并复制 position / normal / uv 及其余逐顶点属性。
 * 三角数不变（`OPS_CONTRACTS.normals.triangleRule === "none"`）。
 */

import * as THREE from "three";
import { NORMALS_DEFAULT_AUTO_SMOOTH } from "scene-framework";
import { SceneBakeError } from "../../errors.js";
import { edgeKey, readSurfaceMesh, type SurfacePoly, type Vec2 } from "../topology/surfaceMesh.js";

export interface NormalsOpOptions {
  /** 自动平滑角度（度）；`false` = 不按角度切硬边。缺省 30。 */
  readonly autoSmooth?: number | false;
  /** 加权法线：true（缺省）= 面积 × 角加权；false = 面积加权。 */
  readonly weighted?: boolean;
}

export interface NormalsStats {
  readonly autoSmooth: number | false;
  readonly weighted: boolean;
  /** 生效的硬边数（显式边属性 ∪ 二面角 ≥ autoSmooth 的内部边）。 */
  readonly sharpEdges: number;
  /** 光滑组总数（(顶点, 组根) 对的数量）。 */
  readonly groups: number;
  readonly inVertices: number;
  readonly outVertices: number;
}

const fail: (code: string, message: string, detail?: unknown) => never = (code, message, detail) => {
  throw new SceneBakeError(code, message, detail);
};

/** Newell 面法线（未归一化：模长 = 2 × 面积；方向 = 多边形绕向右手定则）。 */
export function newellNormal(positions: readonly number[][], verts: readonly number[]): number[] {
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

/** 多边形在顶点 `i` 处的内角（弧度）。 */
function cornerAngle(positions: readonly number[][], verts: readonly number[], i: number): number {
  const n = verts.length;
  const cur = positions[verts[i]!]!;
  const prev = positions[verts[(i + n - 1) % n]!]!;
  const next = positions[verts[(i + 1) % n]!]!;
  const ax = prev[0]! - cur[0]!;
  const ay = prev[1]! - cur[1]!;
  const az = prev[2]! - cur[2]!;
  const bx = next[0]! - cur[0]!;
  const by = next[1]! - cur[1]!;
  const bz = next[2]! - cur[2]!;
  const la = Math.hypot(ax, ay, az);
  const lb = Math.hypot(bx, by, bz);
  if (la <= 1e-15 || lb <= 1e-15) return 0;
  const cos = Math.max(-1, Math.min(1, (ax * bx + ay * by + az * bz) / (la * lb)));
  return Math.acos(cos);
}

function attrComponent(attr: THREE.BufferAttribute | THREE.InterleavedBufferAttribute, index: number, c: number): number {
  switch (c) {
    case 0:
      return attr.getX(index);
    case 1:
      return attr.getY(index);
    case 2:
      return attr.getZ(index);
    case 3:
      return attr.getW(index);
    default: {
      const arr = (attr as { array?: ArrayLike<number> }).array;
      if (!arr) fail("ops/normals-topology", `ops.normals: 不支持的属性布局（itemSize=${attr.itemSize}，缺少可索引数组）`);
      return arr[index * attr.itemSize + c]!;
    }
  }
}

/**
 * 施加 `ops.normals`：输出新的索引网格（position / normal / uv(可选) / 其余逐顶点属性 / index）。
 * 输入非法（缺 position / 退化面 / 非法角度）抛 `ops/param-invalid` 或 `ops/normals-topology`。
 */
export function applyNormals(geometry: THREE.BufferGeometry, options: NormalsOpOptions = {}): THREE.BufferGeometry {
  const autoSmooth = options.autoSmooth === undefined ? NORMALS_DEFAULT_AUTO_SMOOTH : options.autoSmooth;
  if (autoSmooth !== false && (typeof autoSmooth !== "number" || !Number.isFinite(autoSmooth) || autoSmooth <= 0 || autoSmooth > 180)) {
    fail("ops/param-invalid", "ops.normals.autoSmooth 必须是 false 或 (0, 180] 的角度（度）", { autoSmooth });
  }
  const weighted = options.weighted ?? true;

  const mesh = readSurfaceMesh(geometry, { errorCode: "ops/normals-topology", prefix: "ops.normals" });
  const { positions, polys, edges } = mesh;
  const V = positions.length;
  const F = polys.length;

  const polyNormals = polys.map((poly) => newellNormal(positions, poly.verts));

  // ① 硬边：显式边属性（crease ∪ sharp）∪ 二面角 ≥ autoSmooth 的内部边。
  const sharp = new Set<string>(mesh.hardEdges);
  if (autoSmooth !== false) {
    const cosLimit = Math.cos((autoSmooth * Math.PI) / 180);
    for (const [key, entry] of edges) {
      if (entry.faces.length !== 2) continue;
      const n1 = polyNormals[entry.faces[0]!]!;
      const n2 = polyNormals[entry.faces[1]!]!;
      const l1 = Math.hypot(n1[0]!, n1[1]!, n1[2]!);
      const l2 = Math.hypot(n2[0]!, n2[1]!, n2[2]!);
      if (l1 <= 1e-20 || l2 <= 1e-20) continue;
      const cos = (n1[0]! * n2[0]! + n1[1]! * n2[1]! + n1[2]! * n2[2]!) / (l1 * l2);
      if (cos <= cosLimit + 1e-12) sharp.add(key);
    }
  }

  // ② 顶点邻接：每个顶点周围的面（局部号）与相接的边键。
  const incident: number[][] = Array.from({ length: V }, () => []);
  polys.forEach((poly, fi) => {
    for (const v of poly.verts) incident[v]!.push(fi);
  });
  const edgesAtVertex: string[][] = Array.from({ length: V }, () => []);
  for (const [key, entry] of edges) {
    edgesAtVertex[entry.a]!.push(key);
    edgesAtVertex[entry.b]!.push(key);
  }

  // ③ 逐顶点并查集：经「非硬边」相邻的两个面并入同一光滑组。
  const cornerRoot = new Map<string, number>(); // `${v}|${fi}` → 组根（局部号）
  const groupNormal = new Map<string, number[]>(); // `${v}|${root}` → 单位法线
  let groups = 0;
  for (let v = 0; v < V; v += 1) {
    const facesAtV = incident[v]!;
    if (facesAtV.length === 0) continue;
    const local = new Map<number, number>();
    facesAtV.forEach((fi, k) => local.set(fi, k));
    const parent = facesAtV.map((_fi, k) => k);
    const find = (k: number): number => {
      let x = k;
      while (parent[x] !== x) {
        parent[x] = parent[parent[x]!]!;
        x = parent[x]!;
      }
      return x;
    };
    // 与顶点 v 相接的每条边：若两面共享且不是硬边 → 两面在 v 处同组。
    for (const key of edgesAtVertex[v]!) {
      const entry = edges.get(key)!;
      if (entry.faces.length !== 2 || sharp.has(key)) continue;
      const k1 = local.get(entry.faces[0]!);
      const k2 = local.get(entry.faces[1]!);
      if (k1 === undefined || k2 === undefined) continue;
      const r1 = find(k1);
      const r2 = find(k2);
      if (r1 !== r2) parent[r2] = r1;
    }
    // 组法线：面法线加权和。权重 = 面积(∝ |Newell|) ×（weighted ? 该角内角 : 1）。
    const sums = new Map<number, [number, number, number]>();
    facesAtV.forEach((fi, k) => {
      const root = find(k);
      const poly = polys[fi]!;
      const n = polyNormals[fi]!;
      let w = 1;
      if (weighted) {
        const vi = poly.verts.indexOf(v);
        w = vi >= 0 ? cornerAngle(positions, poly.verts, vi) : 0;
      }
      const sum = sums.get(root);
      if (sum) {
        sum[0] += n[0]! * w;
        sum[1] += n[1]! * w;
        sum[2] += n[2]! * w;
      } else {
        sums.set(root, [n[0]! * w, n[1]! * w, n[2]! * w]);
      }
    });
    for (const [root, sum] of sums) {
      const len = Math.hypot(sum[0], sum[1], sum[2]);
      groupNormal.set(`${v}|${root}`, len > 1e-20 ? [sum[0] / len, sum[1] / len, sum[2] / len] : [0, 1, 0]);
      groups += 1;
    }
    facesAtV.forEach((fi, k) => cornerRoot.set(`${v}|${fi}`, find(k)));
  }

  // ④ 输出：按 (顶点, 组根, uv) 拆角点；扇出三角化；复制其余逐顶点属性。
  const extraNames = Object.keys(geometry.attributes).filter((name) => name !== "position" && name !== "normal" && name !== "uv");
  const extraAttrs = extraNames.map((name) => ({ name, attr: geometry.getAttribute(name) as THREE.BufferAttribute | THREE.InterleavedBufferAttribute }));
  const hasUv = polys.some((poly) => poly.uvs !== null);

  const outPos: number[] = [];
  const outNrm: number[] = [];
  const outUv: number[] = [];
  const outExtra = new Map<string, number[]>();
  for (const { name } of extraAttrs) outExtra.set(name, []);
  const outIdx: number[] = [];
  const seen = new Map<string, number>();

  const cornerId = (v: number, fi: number, vi: number, poly: SurfacePoly): number => {
    const root = cornerRoot.get(`${v}|${fi}`)!;
    const normal = groupNormal.get(`${v}|${root}`)!;
    const uv: Vec2 | null = poly.uvs ? poly.uvs[vi]! : null;
    const key = `${v}|${root}` + (uv ? `|${Math.round(uv[0] * 1e5)}|${Math.round(uv[1] * 1e5)}` : "");
    let id = seen.get(key);
    if (id !== undefined) return id;
    id = outPos.length / 3;
    seen.set(key, id);
    const p = positions[v]!;
    outPos.push(p[0]!, p[1]!, p[2]!);
    outNrm.push(normal[0]!, normal[1]!, normal[2]!);
    if (hasUv) outUv.push(uv ? uv[0]! : 0, uv ? uv[1]! : 0);
    const raw = mesh.sourceVertex[v]!;
    for (const { name, attr } of extraAttrs) {
      const target = outExtra.get(name)!;
      for (let c = 0; c < attr.itemSize; c += 1) target.push(attrComponent(attr, raw, c));
    }
    return id;
  };

  polys.forEach((poly, fi) => {
    const n = poly.verts.length;
    const ids: number[] = [];
    for (let i = 0; i < n; i += 1) ids.push(cornerId(poly.verts[i]!, fi, i, poly));
    for (let k = 1; k < n - 1; k += 1) outIdx.push(ids[0]!, ids[k]!, ids[k + 1]!);
  });

  const out = new THREE.BufferGeometry();
  out.setAttribute("position", new THREE.BufferAttribute(new Float32Array(outPos), 3));
  out.setAttribute("normal", new THREE.BufferAttribute(new Float32Array(outNrm), 3));
  if (hasUv) out.setAttribute("uv", new THREE.BufferAttribute(new Float32Array(outUv), 2));
  for (const { name, attr } of extraAttrs) {
    const values = outExtra.get(name)!;
    const Ctor = (attr as THREE.BufferAttribute).array.constructor as new (length: number) => THREE.TypedArray;
    const packed = new Ctor(values.length);
    packed.set(values);
    out.setAttribute(name, new THREE.BufferAttribute(packed, attr.itemSize, (attr as THREE.BufferAttribute).normalized ?? false));
  }
  out.setIndex(new THREE.BufferAttribute(outPos.length / 3 > 65535 ? new Uint32Array(outIdx) : new Uint16Array(outIdx), 1));
  out.computeBoundingBox();
  out.computeBoundingSphere();

  const stats: NormalsStats = {
    autoSmooth,
    weighted,
    sharpEdges: sharp.size,
    groups,
    inVertices: V,
    outVertices: outPos.length / 3,
  };
  out.userData = { ...out.userData, normalsStats: stats };
  return out;
}

/** 供单测 / 诊断：hard 边判定阈值常量（度）。 */
export { NORMALS_DEFAULT_AUTO_SMOOTH };
/** 重新导出以便测试引用同一份边键算法。 */
export { edgeKey as normalsEdgeKey };