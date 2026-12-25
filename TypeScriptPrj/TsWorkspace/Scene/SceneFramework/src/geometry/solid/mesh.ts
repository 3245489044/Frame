/**
 * 实体内核 · 网格装配器与度量闸门（纯函数、零 THREE）。
 *
 * SolidMeshBuilder 负责：顶点按位置量化焊接、凸多边形/三角形按给定法线自动校正绕序、
 * 米制平面投影 uv（1 uv = 1 m）、逐顶点硬边标签（sharpTags）。
 * 度量侧提供 solidMetrics / validateSolidMesh：水密（边界边 0 / 非流形边 0 / 翻折边 0）、
 * 退化三角 0、有符号体积（外法线为正）。
 */

import type {
  SolidBounds,
  SolidBuildOptions,
  SolidIssue,
  SolidMesh,
  SolidMetrics,
  SolidValidation,
  Vec3,
} from "./types.js";

/** 位置焊接量化步长（米）：1e-5 m = 0.01 mm。 */
export const SOLID_WELD_STEP = 1e-5;
/** 退化三角面积阈值（m²）。 */
export const SOLID_DEGENERATE_AREA = 1e-10;
/** 默认硬边夹角（度）。 */
export const SOLID_HARD_EDGE_DEG = 30;

const weldKey = (x: number, y: number, z: number): string =>
  `${Math.round(x / SOLID_WELD_STEP)},${Math.round(y / SOLID_WELD_STEP)},${Math.round(z / SOLID_WELD_STEP)}`;

const sub = (a: Vec3, b: Vec3): Vec3 => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
const cross = (a: Vec3, b: Vec3): Vec3 => [
  a[1] * b[2] - a[2] * b[1],
  a[2] * b[0] - a[0] * b[2],
  a[0] * b[1] - a[1] * b[0],
];
const dot = (a: Vec3, b: Vec3): number => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
const len = (a: Vec3): number => Math.hypot(a[0], a[1], a[2]);

function normalize(a: Vec3): Vec3 {
  const l = len(a);
  if (!(l > 1e-12)) return [0, 0, 0];
  return [a[0] / l, a[1] / l, a[2] / l];
}

/**
 * 平面多边形法线（Newell 法，对略不共面的多边形也稳健）；面积退化为零时返回 [0, 0, 0]。
 */
function newellNormal(points: readonly Vec3[]): { normal: Vec3; doubleArea: number } {
  let nx = 0;
  let ny = 0;
  let nz = 0;
  const n = points.length;
  for (let i = 0; i < n; i++) {
    const a = points[i] as Vec3;
    const b = points[(i + 1) % n] as Vec3;
    nx += (a[1] - b[1]) * (a[2] + b[2]);
    ny += (a[2] - b[2]) * (a[0] + b[0]);
    nz += (a[0] - b[0]) * (a[1] + b[1]);
  }
  const l = Math.hypot(nx, ny, nz);
  return { normal: l > 1e-14 ? [nx / l, ny / l, nz / l] : [0, 0, 0], doubleArea: l };
}

/** 面的米制平面投影基准（t, b, n 右手系）：保证 1 uv = 1 m。 */
function planeFrame(normal: Vec3): { t: Vec3; b: Vec3 } {
  const up: Vec3 = Math.abs(normal[1]) > 0.99 ? [1, 0, 0] : [0, 1, 0];
  const n = normalize(normal);
  const t = normalize(cross(up, n));
  const b = normalize(cross(n, t));
  return { t, b };
}

/**
 * 实体网格装配器（可变 → build() 产出冻结只读 SolidMesh）。
 *
 * 约定：顶点用 `vertex(x, y, z)` 写入并按位置焊接；面用 `polygon(ids, normal)` / `triangle(a, b, c, normal)`
 * 写入，给定 `normal` 时自动把绕序校正为「法线朝外（CCW）」。
 */
export class SolidMeshBuilder {
  private readonly positions: number[] = [];
  private readonly vertexMap = new Map<string, number>();
  private readonly tris: number[] = [];
  private readonly triUvs: number[] = [];

  /** 写入（或复用）一个顶点，返回顶点编号。 */
  vertex(x: number, y: number, z: number): number {
    const key = weldKey(x, y, z);
    const existing = this.vertexMap.get(key);
    if (existing !== undefined) return existing;
    const index = this.positions.length / 3;
    this.positions.push(x, y, z);
    this.vertexMap.set(key, index);
    return index;
  }

  private pointOf(index: number): Vec3 {
    const o = index * 3;
    return [this.positions[o] as number, this.positions[o + 1] as number, this.positions[o + 2] as number];
  }

  /**
   * 写入一个三角形（按给定法线校正绕序；退化三角形直接丢弃）。
   * `uv`：可选的逐角 uv（6 个数：u0,v0,u1,v1,u2,v2，与传入的 (a,b,c) 同序）；缺省 = 米制平面投影。
   * 绕序被法线校正时 uv 同步交换。
   */
  triangle(a: number, b: number, c: number, normal?: Vec3, uv?: readonly number[]): void {
    if (a === b || b === c || a === c) return;
    const pa = this.pointOf(a);
    const pb = this.pointOf(b);
    const pc = this.pointOf(c);
    const geo = cross(sub(pb, pa), sub(pc, pa));
    const geoLen = len(geo);
    if (geoLen <= 1e-14) return;
    let id0 = a;
    let id1 = b;
    let id2 = c;
    let faceNormal: Vec3 = [geo[0] / geoLen, geo[1] / geoLen, geo[2] / geoLen];
    let uv0 = uv ? (uv[0] as number) : 0;
    let uv1 = uv ? (uv[1] as number) : 0;
    let uv2 = uv ? (uv[2] as number) : 0;
    let uv3 = uv ? (uv[3] as number) : 0;
    let uv4 = uv ? (uv[4] as number) : 0;
    let uv5 = uv ? (uv[5] as number) : 0;
    if (normal && dot(faceNormal, normal) < 0) {
      id1 = c;
      id2 = b;
      faceNormal = [-faceNormal[0], -faceNormal[1], -faceNormal[2]];
      if (uv) {
        // 交换角 1 与角 2 的 uv（保持 uv 与顶点一一对应）
        const bu = uv2;
        const bv = uv3;
        uv2 = uv4;
        uv3 = uv5;
        uv4 = bu;
        uv5 = bv;
      }
    }
    // 二次面积检查（极扁三角形视为退化，不写出）
    if (geoLen * 0.5 < SOLID_DEGENERATE_AREA) return;
    this.tris.push(id0, id1, id2);
    if (uv) {
      this.triUvs.push(uv0, uv1, uv2, uv3, uv4, uv5);
    } else {
      const { t, b: bit } = planeFrame(faceNormal);
      for (const p of [pa, pb, pc]) {
        this.triUvs.push(dot(p, t), dot(p, bit));
      }
    }
  }

  /** 写入一个平面凸多边形（扇三角化）；`normal` 缺省时以顶点绕序为准。 */
  polygon(ids: readonly number[], normal?: Vec3): void {
    if (ids.length < 3) return;
    let pts = ids.map((id) => this.pointOf(id));
    let ordered = [...ids];
    let faceNormal = normal;
    if (!faceNormal) {
      const nn = newellNormal(pts);
      if (nn.doubleArea <= 1e-14) return;
      faceNormal = nn.normal;
    } else {
      const nn = newellNormal(pts);
      if (nn.doubleArea <= 1e-14) return;
      if (dot(nn.normal, faceNormal) < 0) {
        ordered = [...ids].reverse();
        pts = ordered.map((id) => this.pointOf(id));
      }
    }
    for (let i = 1; i + 1 < ordered.length; i++) {
      this.triangle(ordered[0] as number, ordered[i] as number, ordered[i + 1] as number, faceNormal);
    }
  }

  /** 写入一个四边形（a→b→c→d 环绕）。 */
  quad(a: number, b: number, c: number, d: number, normal?: Vec3): void {
    this.polygon([a, b, c, d], normal);
  }

  /** 产出最终实体网格（计算 sharpTags，冻结数组）。 */
  build(options: SolidBuildOptions = {}): SolidMesh {
    const base: SolidMesh = {
      positions: [...this.positions],
      indices: [...this.tris],
      uvs: [...this.triUvs],
      sharpTags: [],
      materialSlot: options.materialSlot ?? "default",
    };
    const tags = computeSharpTags(base, options.hardEdgeAngleDeg ?? SOLID_HARD_EDGE_DEG);
    return { ...base, sharpTags: tags };
  }
}

/**
 * 逐顶点硬边标签：相邻两面夹角 ≥ angleDeg（或顶点落在边界/非流形边上）记 1。
 */
export function computeSharpTags(mesh: SolidMesh, angleDeg = SOLID_HARD_EDGE_DEG): number[] {
  const vertexCount = mesh.positions.length / 3;
  const tags = new Array<number>(vertexCount).fill(0);
  const triCount = mesh.indices.length / 3;
  const normals: Vec3[] = new Array<Vec3>(triCount);
  for (let t = 0; t < triCount; t++) {
    const a = mesh.indices[t * 3] as number;
    const b = mesh.indices[t * 3 + 1] as number;
    const c = mesh.indices[t * 3 + 2] as number;
    const pa: Vec3 = [mesh.positions[a * 3] as number, mesh.positions[a * 3 + 1] as number, mesh.positions[a * 3 + 2] as number];
    const pb: Vec3 = [mesh.positions[b * 3] as number, mesh.positions[b * 3 + 1] as number, mesh.positions[b * 3 + 2] as number];
    const pc: Vec3 = [mesh.positions[c * 3] as number, mesh.positions[c * 3 + 1] as number, mesh.positions[c * 3 + 2] as number];
    normals[t] = normalize(cross(sub(pb, pa), sub(pc, pa)));
  }
  const cosLimit = Math.cos((Math.max(0, angleDeg) * Math.PI) / 180);
  const edges = new Map<string, { a: number; b: number; faces: number[] }>();
  for (let t = 0; t < triCount; t++) {
    const ids = [mesh.indices[t * 3] as number, mesh.indices[t * 3 + 1] as number, mesh.indices[t * 3 + 2] as number];
    for (let e = 0; e < 3; e++) {
      const a = ids[e] as number;
      const b = ids[(e + 1) % 3] as number;
      const key = a < b ? `${a}|${b}` : `${b}|${a}`;
      const rec = edges.get(key);
      if (rec) rec.faces.push(t);
      else edges.set(key, { a, b, faces: [t] });
    }
  }
  for (const rec of edges.values()) {
    if (rec.faces.length !== 2) {
      tags[rec.a] = 1;
      tags[rec.b] = 1;
      continue;
    }
    const n0 = normals[rec.faces[0] as number] as Vec3;
    const n1 = normals[rec.faces[1] as number] as Vec3;
    if (dot(n0, n1) <= cosLimit) {
      tags[rec.a] = 1;
      tags[rec.b] = 1;
    }
  }
  return tags;
}

/**
 * 刚体变换：绕 Y 轴偏航（弧度）+ 平移（米）。uv / sharpTags / 绕序均保持不变（刚体不改变距离与朝向）。
 */
export interface SolidRigidTransform {
  /** 绕 Y 轴偏航角（弧度，右手系：+yaw 把 +Z 转向 +X）。 */
  readonly yawRad?: number;
  /** 平移量（米）。 */
  readonly translate?: Vec3;
}

/** 对实体网格做刚体变换（返回新网格，不改入参）。 */
export function transformSolidMesh(mesh: SolidMesh, transform: SolidRigidTransform): SolidMesh {
  const yaw = transform.yawRad ?? 0;
  const t = transform.translate ?? [0, 0, 0];
  const cos = Math.cos(yaw);
  const sin = Math.sin(yaw);
  const src = mesh.positions;
  const out = new Array<number>(src.length);
  for (let i = 0; i + 2 < src.length; i += 3) {
    const x = src[i] as number;
    const y = src[i + 1] as number;
    const z = src[i + 2] as number;
    out[i] = x * cos + z * sin + t[0];
    out[i + 1] = y + t[1];
    out[i + 2] = -x * sin + z * cos + t[2];
  }
  return {
    positions: out,
    indices: [...mesh.indices],
    uvs: [...mesh.uvs],
    sharpTags: [...mesh.sharpTags],
    materialSlot: mesh.materialSlot,
  };
}

/**
 * 合并多个**同一材质槽**实体网格为一个 SolidMesh（各闭合壳原样并置：索引偏移，uv / sharpTags 拼接）。
 * 槽不一致时抛错（跨槽合并应先按槽分桶）。
 */
export function mergeSolidMeshes(meshes: readonly SolidMesh[], materialSlot?: string): SolidMesh {
  const slot = materialSlot ?? meshes[0]?.materialSlot ?? "default";
  const positions: number[] = [];
  const indices: number[] = [];
  const uvs: number[] = [];
  const sharpTags: number[] = [];
  for (const mesh of meshes) {
    if (mesh.materialSlot !== slot) {
      throw new Error(`mergeSolidMeshes: 材质槽不一致（目标 "${slot}" 遇到 "${mesh.materialSlot}"），请先按槽分桶`);
    }
    const vertexOffset = positions.length / 3;
    for (const v of mesh.positions) positions.push(v);
    for (const i of mesh.indices) indices.push(i + vertexOffset);
    for (const u of mesh.uvs) uvs.push(u);
    for (const tag of mesh.sharpTags) sharpTags.push(tag);
  }
  return { positions, indices, uvs, sharpTags, materialSlot: slot };
}

/** 包围盒（无顶点时全零）。 */
export function solidBounds(mesh: SolidMesh): SolidBounds {
  const p = mesh.positions;
  if (p.length === 0) {
    return { min: [0, 0, 0], max: [0, 0, 0], size: [0, 0, 0] };
  }
  let minX = Infinity;
  let minY = Infinity;
  let minZ = Infinity;
  let maxX = -Infinity;
  let maxY = -Infinity;
  let maxZ = -Infinity;
  for (let i = 0; i + 2 < p.length; i += 3) {
    const x = p[i] as number;
    const y = p[i + 1] as number;
    const z = p[i + 2] as number;
    if (x < minX) minX = x;
    if (y < minY) minY = y;
    if (z < minZ) minZ = z;
    if (x > maxX) maxX = x;
    if (y > maxY) maxY = y;
    if (z > maxZ) maxZ = z;
  }
  return {
    min: [minX, minY, minZ],
    max: [maxX, maxY, maxZ],
    size: [maxX - minX, maxY - minY, maxZ - minZ],
  };
}

/**
 * 拓扑 / 几何度量：水密性、退化、体积、面积、包围盒。
 *
 * 性能口径（B2）：热循环全标量展开、不分配 Vec3 / 数组 / 字符串键。
 * 面积 / 体积取与旧实现完全相同的算式与运算顺序（sub → cross → Math.hypot / dot），
 * 边表值把「方向符号 + 计数 + 是否同向」编码进一个 number（bit0 = 首方向，bit1 = 至今同向，
 * bit2+ = 计数），分类结果与旧的 `number[]` 数组逐项一致。
 */
export function solidMetrics(mesh: SolidMesh): SolidMetrics {
  const positions = mesh.positions;
  const indices = mesh.indices;
  const vertexCount = positions.length / 3;
  const triangleCount = Math.floor(indices.length / 3);
  let degenerate = 0;
  let volume = 0;
  let area = 0;
  /** 无向边（lo * keyBase + hi）→ 编码值：bit0 首方向（1 = +1），bit1 至今同向，bit2+ 计数。 */
  const edges = new Map<number, number>();
  const keyBase = vertexCount + 1;
  for (let t = 0; t < triangleCount; t++) {
    const o = t * 3;
    const ia = indices[o] as number;
    const ib = indices[o + 1] as number;
    const ic = indices[o + 2] as number;
    const oa = ia * 3;
    const ob = ib * 3;
    const oc = ic * 3;
    const ax = positions[oa] as number;
    const ay = positions[oa + 1] as number;
    const az = positions[oa + 2] as number;
    const bx = positions[ob] as number;
    const by = positions[ob + 1] as number;
    const bz = positions[ob + 2] as number;
    const cx = positions[oc] as number;
    const cy = positions[oc + 1] as number;
    const cz = positions[oc + 2] as number;
    // cross(sub(pb, pa), sub(pc, pa))
    const e1x = bx - ax;
    const e1y = by - ay;
    const e1z = bz - az;
    const e2x = cx - ax;
    const e2y = cy - ay;
    const e2z = cz - az;
    const nx = e1y * e2z - e1z * e2y;
    const ny = e1z * e2x - e1x * e2z;
    const nz = e1x * e2y - e1y * e2x;
    const triArea = Math.hypot(nx, ny, nz) * 0.5;
    if (triArea < SOLID_DEGENERATE_AREA) degenerate += 1;
    area += triArea;
    // dot(pa, cross(pb, pc)) / 6
    const cx2 = by * cz - bz * cy;
    const cy2 = bz * cx - bx * cz;
    const cz2 = bx * cy - by * cx;
    volume += (ax * cx2 + ay * cy2 + az * cz2) / 6;
    // 三条边：计数 / 同向 / 首方向编码进 number，与旧 string 键 + 方向数组的分类等价。
    for (let e = 0; e < 3; e += 1) {
      const a = e === 0 ? ia : e === 1 ? ib : ic;
      const b = e === 0 ? ib : e === 1 ? ic : ia;
      const forward = a < b;
      const lo = forward ? a : b;
      const hi = forward ? b : a;
      const key = lo * keyBase + hi;
      const bit = forward ? 1 : 0;
      const prev = edges.get(key);
      if (prev === undefined) {
        edges.set(key, (1 << 2) | (1 << 1) | bit);
      } else {
        const count = (prev >> 2) + 1;
        const same = ((prev >> 1) & 1) === 1 && (prev & 1) === bit ? 1 : 0;
        edges.set(key, (count << 2) | (same << 1) | (prev & 1));
      }
    }
  }
  let boundaryEdges = 0;
  let nonManifoldEdges = 0;
  let foldedEdges = 0;
  for (const encoded of edges.values()) {
    const count = encoded >> 2;
    if (count === 1) boundaryEdges += 1;
    else if (count > 2) nonManifoldEdges += 1;
    else if (((encoded >> 1) & 1) === 1) foldedEdges += 1;
  }
  const watertight = boundaryEdges === 0 && nonManifoldEdges === 0 && foldedEdges === 0 && degenerate === 0;
  return {
    vertexCount,
    triangleCount,
    degenerateTriangles: degenerate,
    boundaryEdges,
    nonManifoldEdges,
    foldedEdges,
    volume,
    area,
    bounds: solidBounds(mesh),
    watertight,
  };
}

/** 机检校验：水密 + 无退化 + 体积为正（外法线）+ 非空。 */
export function validateSolidMesh(mesh: SolidMesh): SolidValidation {
  const metrics = solidMetrics(mesh);
  const issues: SolidIssue[] = [];
  if (metrics.triangleCount === 0) {
    issues.push({ severity: "error", code: "empty-solid", message: "实体网格为空（0 三角面）" });
  }
  if (metrics.degenerateTriangles > 0) {
    issues.push({
      severity: "error",
      code: "degenerate-triangle",
      message: `退化三角 ${metrics.degenerateTriangles} 个（面积 < ${SOLID_DEGENERATE_AREA} m²）`,
    });
  }
  if (metrics.boundaryEdges > 0) {
    issues.push({ severity: "error", code: "boundary-edge", message: `边界边 ${metrics.boundaryEdges} 条（不水密）` });
  }
  if (metrics.nonManifoldEdges > 0) {
    issues.push({ severity: "error", code: "non-manifold-edge", message: `非流形边 ${metrics.nonManifoldEdges} 条（共边三角 > 2）` });
  }
  if (metrics.foldedEdges > 0) {
    issues.push({ severity: "error", code: "folded-edge", message: `翻折边 ${metrics.foldedEdges} 条（相邻三角朝向不一致）` });
  }
  if (metrics.triangleCount > 0 && metrics.volume <= 0) {
    issues.push({ severity: "error", code: "inverted-volume", message: `有符号体积 ${metrics.volume.toFixed(6)} m³ ≤ 0（外法线反了）` });
  }
  return { ok: issues.every((issue) => issue.severity !== "error"), issues, metrics };
}