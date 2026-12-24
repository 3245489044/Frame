/**
 * 实体内核 · Catmull-Clark 细分 `subdivideCC`：对三角化闭合实体做平滑细分（可带折痕角阈值）。
 *
 * - 每个三角面拆成围绕面点的 3 个四边形，每个四边形再拆 2 个三角；
 * - 面点 = 三角重心；边点 = 光滑时 `(v1+v2+f1+f2)/4`，边界边 / 折痕边（二面角 ≥ crease 度）取中点；
 * - 原顶点：光滑按 Catmull-Clark 公式 `(Q + 2R + (n-3)S)/n`；落在 2 条折痕边上按
 *   `(6S + n1 + n2)/8`；≥3 条折痕边为角点保持原位；
 * - 输出仍为水密 SolidMesh，UV 由 `SolidMeshBuilder` 重新做米制平面投影，顶点焊接不变。
 */

import { SOLID_WELD_STEP, SolidMeshBuilder } from "./mesh.js";
import type { SolidBuildOptions, SolidMesh, Vec3 } from "./types.js";

/**
 * 显式折痕权重表：键 = `${min}|${max}`（输入网格顶点下标），值 = 权重。
 * 写入后该边的折痕判定以权重为准（≥ 0.5 视为折痕、< 0.5 视为光滑），覆盖二面角阈值；
 * 折痕在每级细分向 `(原顶点, 边点)` 两条新边传播，未出现在表中的边沿用原二面角判定。
 */
export type SubdivideCreaseMap = ReadonlyMap<string, number>;

export interface SubdivideOptions extends SolidBuildOptions {
  /** 细分级数（默认 1；0 直接返回原网格的拷贝）。 */
  readonly levels?: number;
  /** 折痕二面角阈值（度，默认 30）：夹角 ≥ 阈值或边界边的边不参与跨面平滑。 */
  readonly crease?: number;
  /** 可选显式折痕权重表（来自 `crease` 边域属性）；缺省 = 纯二面角判定（历史行为不变）。 */
  readonly creaseEdges?: SubdivideCreaseMap;
}

interface EdgeInfo {
  readonly a: number;
  readonly b: number;
  readonly faces: number[];
}

const keyOf = (a: number, b: number): string => (a < b ? `${a}|${b}` : `${b}|${a}`);

function normalOf(p: Vec3, q: Vec3, r: Vec3): Vec3 {
  const ux = q[0] - p[0];
  const uy = q[1] - p[1];
  const uz = q[2] - p[2];
  const vx = r[0] - p[0];
  const vy = r[1] - p[1];
  const vz = r[2] - p[2];
  const nx = uy * vz - uz * vy;
  const ny = uz * vx - ux * vz;
  const nz = ux * vy - uy * vx;
  const l = Math.hypot(nx, ny, nz);
  return l > 1e-12 ? [nx / l, ny / l, nz / l] : [0, 1, 0];
}

interface SubdivideOnceResult {
  readonly mesh: SolidMesh;
  readonly nextCreaseEdges?: Map<string, number>;
}

const weldPosKey = (x: number, y: number, z: number): string =>
  `${Math.round(x / SOLID_WELD_STEP)},${Math.round(y / SOLID_WELD_STEP)},${Math.round(z / SOLID_WELD_STEP)}`;

function subdivideOnce(
  mesh: SolidMesh,
  creaseDeg: number,
  hardEdgeAngleDeg?: number,
  creaseEdges?: SubdivideCreaseMap,
): SubdivideOnceResult {
  const pos: Vec3[] = [];
  for (let i = 0; i + 2 < mesh.positions.length; i += 3) {
    pos.push([mesh.positions[i]!, mesh.positions[i + 1]!, mesh.positions[i + 2]!]);
  }
  const vCount = pos.length;
  const faces: [number, number, number][] = [];
  for (let i = 0; i + 2 < mesh.indices.length; i += 3) {
    faces.push([mesh.indices[i]!, mesh.indices[i + 1]!, mesh.indices[i + 2]!]);
  }
  if (faces.length === 0) return { mesh };

  const faceNormals = faces.map((f) => normalOf(pos[f[0]]!, pos[f[1]]!, pos[f[2]]!));
  const edgeMap = new Map<string, EdgeInfo>();
  const vertexEdges: Set<string>[] = Array.from({ length: vCount }, () => new Set());
  for (let fi = 0; fi < faces.length; fi++) {
    const f = faces[fi]!;
    for (let k = 0; k < 3; k++) {
      const a = f[k]!;
      const b = f[(k + 1) % 3]!;
      const key = keyOf(a, b);
      vertexEdges[a]!.add(key);
      vertexEdges[b]!.add(key);
      let e = edgeMap.get(key);
      if (!e) {
        e = { a: Math.min(a, b), b: Math.max(a, b), faces: [] };
        edgeMap.set(key, e);
      }
      e.faces.push(fi);
    }
  }

  // 折痕边判定：显式权重表优先（≥ 0.5 折痕 / < 0.5 光滑，覆盖二面角）；否则边界边或二面角 ≥ 阈值
  const cosCrease = Math.cos((Math.max(0, creaseDeg) * Math.PI) / 180);
  const creased = new Set<string>();
  for (const [key, e] of edgeMap) {
    const explicit = creaseEdges?.get(key);
    if (explicit !== undefined) {
      if (explicit >= 0.5 || e.faces.length !== 2) creased.add(key);
      continue;
    }
    if (e.faces.length !== 2) {
      creased.add(key);
      continue;
    }
    const n1 = faceNormals[e.faces[0]!]!;
    const n2 = faceNormals[e.faces[1]!]!;
    const d = n1[0] * n2[0] + n1[1] * n2[1] + n1[2] * n2[2];
    if (d <= cosCrease) creased.add(key);
  }

  const facePoints: Vec3[] = faces.map((f) => {
    const a = pos[f[0]]!;
    const b = pos[f[1]]!;
    const c = pos[f[2]]!;
    return [(a[0] + b[0] + c[0]) / 3, (a[1] + b[1] + c[1]) / 3, (a[2] + b[2] + c[2]) / 3];
  });

  const edgePoints = new Map<string, Vec3>();
  for (const [key, e] of edgeMap) {
    const a = pos[e.a]!;
    const b = pos[e.b]!;
    if (creased.has(key) || e.faces.length !== 2) {
      edgePoints.set(key, [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2, (a[2] + b[2]) / 2]);
    } else {
      const f1 = facePoints[e.faces[0]!]!;
      const f2 = facePoints[e.faces[1]!]!;
      edgePoints.set(key, [
        (a[0] + b[0] + f1[0] + f2[0]) / 4,
        (a[1] + b[1] + f1[1] + f2[1]) / 4,
        (a[2] + b[2] + f1[2] + f2[2]) / 4,
      ]);
    }
  }

  const newVertexPos: Vec3[] = [];
  for (let v = 0; v < vCount; v++) {
    const S = pos[v]!;
    const cEdges: { key: string; other: number }[] = [];
    const incidentFaces: number[] = [];
    const seenFace = new Set<number>();
    for (const key of vertexEdges[v]!) {
      const e = edgeMap.get(key)!;
      const other = e.a === v ? e.b : e.a;
      if (creased.has(key)) cEdges.push({ key, other });
      for (const fi of e.faces) {
        if (!seenFace.has(fi)) {
          seenFace.add(fi);
          incidentFaces.push(fi);
        }
      }
    }
    if (cEdges.length >= 3) {
      newVertexPos.push(S);
      continue;
    }
    if (cEdges.length === 2) {
      const n1 = pos[cEdges[0]!.other]!;
      const n2 = pos[cEdges[1]!.other]!;
      newVertexPos.push([
        (6 * S[0] + n1[0] + n2[0]) / 8,
        (6 * S[1] + n1[1] + n2[1]) / 8,
        (6 * S[2] + n1[2] + n2[2]) / 8,
      ]);
      continue;
    }
    const n = incidentFaces.length;
    if (n === 0) {
      newVertexPos.push(S);
      continue;
    }
    let qx = 0;
    let qy = 0;
    let qz = 0;
    for (const fi of incidentFaces) {
      const fp = facePoints[fi]!;
      qx += fp[0];
      qy += fp[1];
      qz += fp[2];
    }
    qx /= n;
    qy /= n;
    qz /= n;
    let rx = 0;
    let ry = 0;
    let rz = 0;
    for (const key of vertexEdges[v]!) {
      const e = edgeMap.get(key)!;
      const a = pos[e.a]!;
      const b = pos[e.b]!;
      rx += (a[0] + b[0]) / 2;
      ry += (a[1] + b[1]) / 2;
      rz += (a[2] + b[2]) / 2;
    }
    const deg = vertexEdges[v]!.size;
    rx /= deg;
    ry /= deg;
    rz /= deg;
    newVertexPos.push([
      (qx + 2 * rx + (n - 3) * S[0]) / n,
      (qy + 2 * ry + (n - 3) * S[1]) / n,
      (qz + 2 * rz + (n - 3) * S[2]) / n,
    ]);
  }

  const builder = new SolidMeshBuilder();
  const origIds = newVertexPos.map((p) => builder.vertex(p[0], p[1], p[2]));
  const faceIds = facePoints.map((p) => builder.vertex(p[0], p[1], p[2]));
  const edgeIds = new Map<string, number>();
  for (const [key, p] of edgePoints) edgeIds.set(key, builder.vertex(p[0], p[1], p[2]));

  for (let fi = 0; fi < faces.length; fi++) {
    const [a, b, c] = faces[fi]!;
    const F = faceIds[fi]!;
    const mab = edgeIds.get(keyOf(a, b))!;
    const mbc = edgeIds.get(keyOf(b, c))!;
    const mca = edgeIds.get(keyOf(c, a))!;
    // 每个角一个四边形，按原面朝向（逆时针）拆成两三角
    const quads: [number, number, number, number][] = [
      [origIds[a]!, mab, F, mca],
      [origIds[b]!, mbc, F, mab],
      [origIds[c]!, mca, F, mbc],
    ];
    for (const [p0, p1, p2, p3] of quads) {
      builder.triangle(p0, p1, p2);
      builder.triangle(p0, p2, p3);
    }
  }

  const out = builder.build({
    ...(hardEdgeAngleDeg !== undefined ? { hardEdgeAngleDeg } : {}),
    materialSlot: mesh.materialSlot,
  });

  // 折痕权重传播：显式权重的折痕边 → 两条新子边 (a, mid) (mid, b) 继承权重（输出顶点下标按位置回查）
  let nextCreaseEdges: Map<string, number> | undefined;
  if (creaseEdges && creaseEdges.size > 0) {
    nextCreaseEdges = new Map<string, number>();
    let idByPos: Map<string, number> | undefined;
    const idAt = (p: Vec3): number | undefined => {
      if (!idByPos) {
        idByPos = new Map<string, number>();
        for (let i = 0; i + 2 < out.positions.length; i += 3) {
          idByPos.set(weldPosKey(out.positions[i]!, out.positions[i + 1]!, out.positions[i + 2]!), i / 3);
        }
      }
      return idByPos.get(weldPosKey(p[0], p[1], p[2]));
    };
    for (const key of creased) {
      const w = creaseEdges.get(key);
      if (w === undefined) continue;
      const e = edgeMap.get(key)!;
      const mid = edgePoints.get(key)!;
      const midId = idAt(mid);
      const aId = idAt(newVertexPos[e.a]!);
      const bId = idAt(newVertexPos[e.b]!);
      if (midId === undefined || aId === undefined || bId === undefined) continue;
      if (aId !== midId) nextCreaseEdges.set(keyOf(aId, midId), w);
      if (bId !== midId) nextCreaseEdges.set(keyOf(bId, midId), w);
    }
    if (nextCreaseEdges.size === 0) nextCreaseEdges = undefined;
  }

  return nextCreaseEdges ? { mesh: out, nextCreaseEdges } : { mesh: out };
}

/** 对闭合实体做 levels 级 Catmull-Clark 细分；`crease` 为折痕二面角阈值（度）。 */
export function subdivideCC(mesh: SolidMesh, options: SubdivideOptions = {}): SolidMesh {
  const rawLevels = options.levels ?? 1;
  const levels = Number.isFinite(rawLevels) ? Math.max(0, Math.floor(rawLevels)) : 1;
  const crease = options.crease ?? 30;
  let out = mesh;
  let creaseEdges = options.creaseEdges;
  for (let i = 0; i < levels; i++) {
    const res = subdivideOnce(out, crease, options.hardEdgeAngleDeg, creaseEdges);
    out = res.mesh;
    creaseEdges = res.nextCreaseEdges;
  }
  if (options.materialSlot && options.materialSlot !== out.materialSlot) {
    return { ...out, materialSlot: options.materialSlot };
  }
  return out;
}