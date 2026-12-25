/**
 * 实体内核 · Catmull-Clark / 线性细分 `subdivideCC`：对三角化闭合实体做平滑细分（可带折痕角阈值 / 分数折痕）。
 *
 * - 每个三角面拆成围绕面点的 3 个四边形，每个四边形再拆 2 个三角；
 * - 面点 = 三角重心；边点：光滑时 `(v1+v2+f1+f2)/4`，折痕边取中点；分数折痕 `w ∈ (0,1)` 按 `lerp(光滑点, 中点, w)` 混合；
 * - 原顶点：光滑按 Catmull-Clark 公式 `(Q + 2R + (n-3)S)/n`；落在 2 条折痕边上按 `(6S + n1 + n2)/8`；
 *   ≥3 条折痕边为角点保持原位；分数折痕按 incident 折痕边平均权重 `t` 在光滑规则与折痕规则间线性混合
 *   （`t = 1` 精确取折痕规则，逐位等于历史行为）；
 * - `creaseEdges`（显式折痕权重，0..1）：`0` = 强制光滑；`(0,1)` = 半锐（按 w 混合，下一级衰减为光滑）；
 *   `1` = 完整折痕（跨级保持）；缺省 = 按二面角阈值 / 边界判定；
 * - `mode: 'linear'`（Blender Simple / 线性细分语义）：同拓扑（3 四边形 → 6 三角）但不鼓形：
 *   原顶点不动、边点取中点、面点取重心，只加密度；
 * - `uvSmooth: 'preserveBoundaries'`：角域 uv 在每个原三角内按重心坐标线性插值（每面独立 → 缝 / 边界保持）；
 *   缺省 `'none'` = 装配器重做米制平面投影（历史行为）；
 * - 输出仍为水密 SolidMesh，顶点焊接不变。
 */

import { SOLID_WELD_STEP, SolidMeshBuilder } from "./mesh.js";
import type { SolidBuildOptions, SolidMesh, Vec3 } from "./types.js";

/**
 * 显式折痕权重表：键 = `${min}|${max}`（输入网格顶点下标），值 = 权重 0..1。
 * - `0`：强制光滑（覆盖二面角判定；下一级子边同样显式光滑）；
 * - `(0, 1)`：半锐（边点 / 顶点规则按权重线性混合，下一级子边衰减为光滑）；
 * - `1`（≥1）：完整折痕（覆盖二面角判定；跨级保持）。
 * 未出现在表中的边沿用二面角阈值 / 边界判定。
 */
export type SubdivideCreaseMap = ReadonlyMap<string, number>;

/** 细分模式：`catmull-clark`（缺省，平滑鼓形）；`linear`（简单 / 线性：保位置，只加密度）。 */
export type SubdivideMode = "catmull-clark" | "linear";

/** 细分 UV 平滑：`none`（缺省，重做米制平面投影）；`preserveBoundaries`（原角域 uv 线性插值，缝 / 边界保持）。 */
export type SubdivideUvSmooth = "none" | "preserveBoundaries";

export interface SubdivideOptions extends SolidBuildOptions {
  /** 细分级数（默认 1；0 直接返回原网格的拷贝）。 */
  readonly levels?: number;
  /** 折痕二面角阈值（度，默认 30）：夹角 ≥ 阈值或边界边的边不参与跨面平滑。 */
  readonly crease?: number;
  /** 可选显式折痕权重表（来自 `crease` 边域属性）；缺省 = 纯二面角判定（历史行为不变）。 */
  readonly creaseEdges?: SubdivideCreaseMap;
  /** 细分模式（缺省 `catmull-clark` = 历史行为）。 */
  readonly mode?: SubdivideMode;
  /** 角域 UV 平滑（缺省 `none` = 历史行为：装配器重做米制平面投影）。 */
  readonly uvSmooth?: SubdivideUvSmooth;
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

/** 角域 uv（每三角 3 个角，6 个数）→ 逐角 uv 数组。 */
type CornerUv = readonly [number, number];

function subdivideOnce(
  mesh: SolidMesh,
  creaseDeg: number,
  hardEdgeAngleDeg: number | undefined,
  creaseEdges: SubdivideCreaseMap | undefined,
  mode: SubdivideMode,
  uvSmooth: SubdivideUvSmooth,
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

  // 折痕权重（> 0 的边才参与折痕规则）：显式权重优先（1 = 完整折痕 / (0,1) = 半锐 / 0 = 强制光滑）；
  // 否则边界 / 非流形边恒为折痕，流形内边按二面角 ≥ creaseDeg 判折痕（权重 1）。
  const cosCrease = Math.cos((Math.max(0, creaseDeg) * Math.PI) / 180);
  const sharpen = new Map<string, number>();
  for (const [key, e] of edgeMap) {
    const explicit = creaseEdges?.get(key);
    if (explicit !== undefined) {
      if (e.faces.length !== 2) {
        sharpen.set(key, 1);
        continue;
      }
      const w = Math.max(0, Math.min(1, explicit));
      if (w > 0) sharpen.set(key, w);
      continue;
    }
    if (e.faces.length !== 2) {
      sharpen.set(key, 1);
      continue;
    }
    const n1 = faceNormals[e.faces[0]!]!;
    const n2 = faceNormals[e.faces[1]!]!;
    const d = n1[0] * n2[0] + n1[1] * n2[1] + n1[2] * n2[2];
    if (d <= cosCrease) sharpen.set(key, 1);
  }

  const facePoints: Vec3[] = faces.map((f) => {
    const a = pos[f[0]]!;
    const b = pos[f[1]]!;
    const c = pos[f[2]]!;
    return [(a[0] + b[0] + c[0]) / 3, (a[1] + b[1] + c[1]) / 3, (a[2] + b[2] + c[2]) / 3];
  });

  // 边点：linear / 折痕 w=1 / 边界 → 中点；w∈(0,1) → lerp(光滑点, 中点, w)；否则光滑点。
  const edgePoints = new Map<string, Vec3>();
  for (const [key, e] of edgeMap) {
    const a = pos[e.a]!;
    const b = pos[e.b]!;
    const mid: Vec3 = [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2, (a[2] + b[2]) / 2];
    if (mode === "linear" || e.faces.length !== 2) {
      edgePoints.set(key, mid);
      continue;
    }
    const w = sharpen.get(key) ?? 0;
    if (w >= 1) {
      edgePoints.set(key, mid);
      continue;
    }
    const f1 = facePoints[e.faces[0]!]!;
    const f2 = facePoints[e.faces[1]!]!;
    const smooth: Vec3 = [
      (a[0] + b[0] + f1[0] + f2[0]) / 4,
      (a[1] + b[1] + f1[1] + f2[1]) / 4,
      (a[2] + b[2] + f1[2] + f2[2]) / 4,
    ];
    if (w > 0) {
      edgePoints.set(key, [
        smooth[0] + (mid[0] - smooth[0]) * w,
        smooth[1] + (mid[1] - smooth[1]) * w,
        smooth[2] + (mid[2] - smooth[2]) * w,
      ]);
    } else {
      edgePoints.set(key, smooth);
    }
  }

  const newVertexPos: Vec3[] = [];
  for (let v = 0; v < vCount; v++) {
    const S = pos[v]!;
    if (mode === "linear") {
      newVertexPos.push(S);
      continue;
    }
    const cEdges: { key: string; other: number; w: number }[] = [];
    const incidentFaces: number[] = [];
    const seenFace = new Set<number>();
    for (const key of vertexEdges[v]!) {
      const e = edgeMap.get(key)!;
      const other = e.a === v ? e.b : e.a;
      const w = sharpen.get(key);
      if (w !== undefined) cEdges.push({ key, other, w });
      for (const fi of e.faces) {
        if (!seenFace.has(fi)) {
          seenFace.add(fi);
          incidentFaces.push(fi);
        }
      }
    }
    const n = incidentFaces.length;
    let smoothPos: Vec3 = S;
    if (n > 0) {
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
      smoothPos = [
        (qx + 2 * rx + (n - 3) * S[0]) / n,
        (qy + 2 * ry + (n - 3) * S[1]) / n,
        (qz + 2 * rz + (n - 3) * S[2]) / n,
      ];
    }
    if (cEdges.length >= 2) {
      let creasePos: Vec3;
      if (cEdges.length >= 3) {
        creasePos = S;
      } else {
        const n1 = pos[cEdges[0]!.other]!;
        const n2 = pos[cEdges[1]!.other]!;
        creasePos = [
          (6 * S[0] + n1[0] + n2[0]) / 8,
          (6 * S[1] + n1[1] + n2[1]) / 8,
          (6 * S[2] + n1[2] + n2[2]) / 8,
        ];
      }
      let wSum = 0;
      for (const c of cEdges) wSum += c.w;
      const t = wSum / cEdges.length;
      if (t >= 1) {
        newVertexPos.push(creasePos);
      } else {
        newVertexPos.push([
          smoothPos[0] + (creasePos[0] - smoothPos[0]) * t,
          smoothPos[1] + (creasePos[1] - smoothPos[1]) * t,
          smoothPos[2] + (creasePos[2] - smoothPos[2]) * t,
        ]);
      }
      continue;
    }
    newVertexPos.push(smoothPos);
  }

  // UV 平滑：每面独立按重心坐标线性插值原三角的角域 uv（缝 / 边界不串面）。
  const cornerUvMode = uvSmooth === "preserveBoundaries" && mesh.uvs.length >= faces.length * 6;
  const cornerUvAt = (fi: number, k: number): CornerUv => {
    const o = fi * 6 + k * 2;
    return [mesh.uvs[o] as number, mesh.uvs[o + 1] as number];
  };
  const uvLerp2 = (p: CornerUv, q: CornerUv): CornerUv => [(p[0] + q[0]) / 2, (p[1] + q[1]) / 2];
  const uvTriple = (p: CornerUv, q: CornerUv, r: CornerUv): readonly number[] => [
    p[0],
    p[1],
    q[0],
    q[1],
    r[0],
    r[1],
  ];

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
    if (!cornerUvMode) {
      for (const [p0, p1, p2, p3] of quads) {
        builder.triangle(p0, p1, p2);
        builder.triangle(p0, p2, p3);
      }
      continue;
    }
    const ua = cornerUvAt(fi, 0);
    const ub = cornerUvAt(fi, 1);
    const uc = cornerUvAt(fi, 2);
    const uab = uvLerp2(ua, ub);
    const ubc = uvLerp2(ub, uc);
    const uca = uvLerp2(uc, ua);
    const ucen: CornerUv = [(ua[0] + ub[0] + uc[0]) / 3, (ua[1] + ub[1] + uc[1]) / 3];
    const quadUvs: readonly [CornerUv, CornerUv, CornerUv, CornerUv][] = [
      [ua, uab, ucen, uca],
      [ub, ubc, ucen, uab],
      [uc, uca, ucen, ubc],
    ];
    for (let qi = 0; qi < quads.length; qi++) {
      const [p0, p1, p2, p3] = quads[qi]!;
      const [q0, q1, q2, q3] = quadUvs[qi]!;
      builder.triangle(p0, p1, p2, undefined, uvTriple(q0, q1, q2));
      builder.triangle(p0, p2, p3, undefined, uvTriple(q0, q2, q3));
    }
  }

  const out = builder.build({
    ...(hardEdgeAngleDeg !== undefined ? { hardEdgeAngleDeg } : {}),
    materialSlot: mesh.materialSlot,
  });

  // 折痕权重传播：显式权重边的两条子边 (a, mid) (mid, b) 继承；w≥1 保持 1，分数 / 0 衰减为 0（显式光滑）。
  let nextCreaseEdges: Map<string, number> | undefined;
  if (mode === "catmull-clark" && creaseEdges && creaseEdges.size > 0) {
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
    for (const [key, rawW] of creaseEdges) {
      const e = edgeMap.get(key);
      if (!e) continue;
      const w = Math.max(0, Math.min(1, rawW));
      const childW = w >= 1 ? 1 : 0;
      const mid = edgePoints.get(key)!;
      const midId = idAt(mid);
      const aId = idAt(newVertexPos[e.a]!);
      const bId = idAt(newVertexPos[e.b]!);
      if (midId === undefined || aId === undefined || bId === undefined) continue;
      if (aId !== midId) nextCreaseEdges.set(keyOf(aId, midId), childW);
      if (bId !== midId) nextCreaseEdges.set(keyOf(bId, midId), childW);
    }
    if (nextCreaseEdges.size === 0) nextCreaseEdges = undefined;
  }

  return nextCreaseEdges ? { mesh: out, nextCreaseEdges } : { mesh: out };
}

/** 对闭合实体做 levels 级细分；`crease` 为折痕二面角阈值（度）；`mode` 缺省 Catmull-Clark，`uvSmooth` 缺省重投影。 */
export function subdivideCC(mesh: SolidMesh, options: SubdivideOptions = {}): SolidMesh {
  const rawLevels = options.levels ?? 1;
  const levels = Number.isFinite(rawLevels) ? Math.max(0, Math.floor(rawLevels)) : 1;
  const crease = options.crease ?? 30;
  const mode: SubdivideMode = options.mode ?? "catmull-clark";
  const uvSmooth: SubdivideUvSmooth = options.uvSmooth ?? "none";
  let out = mesh;
  let creaseEdges = options.creaseEdges;
  for (let i = 0; i < levels; i++) {
    const res = subdivideOnce(out, crease, options.hardEdgeAngleDeg, creaseEdges, mode, uvSmooth);
    out = res.mesh;
    creaseEdges = res.nextCreaseEdges;
  }
  if (options.materialSlot && options.materialSlot !== out.materialSlot) {
    return { ...out, materialSlot: options.materialSlot };
  }
  return out;
}