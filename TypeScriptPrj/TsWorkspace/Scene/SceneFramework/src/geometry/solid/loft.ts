/**
 * 实体内核 · 放样 `loft`：同一顶点数的多边形截面沿 Y 轴逐段放样成闭合实体。
 *
 * - 截面写成 `{ points: [x, z][], y }`，至少 2 层、每层顶点数相同且 ≥ 3；y 严格递增；
 * - 自动把每层环统一为 (x,z) 逆时针；侧壁逐边四边面，端盖走 `triangulatePolygon`（支持凹多边形）；
 * - `cap: false` 时只出侧壁（开放管，不水密，按需使用）；
 * - 纯函数、零 THREE；顶点经 `SolidMeshBuilder` 焊接，UV 为米制平面投影。
 */

import { SolidMeshBuilder } from "./mesh.js";
import type { SolidBuildOptions, SolidMesh, SolidVec2, Vec3 } from "./types.js";
import { signedArea, triangulatePolygon } from "./triangulate2d.js";

export interface LoftSection {
  /** 该层的水平截面点列 `[x, z]`（米）；绕序任意，函数内部统一为逆时针。 */
  readonly points: readonly SolidVec2[];
  /** 该层高度 y（米）。 */
  readonly y: number;
}

export interface LoftOptions extends SolidBuildOptions {
  /** 是否封端盖，默认 true（两端都封）。 */
  readonly cap?: boolean;
}

const EPS = 1e-9;

function normalizeRing(points: readonly SolidVec2[]): SolidVec2[] {
  return signedArea(points) >= 0 ? [...points] : [...points].reverse();
}

/** 多边形截面放样为闭合实体（cap 默认 true：上下两端封闭）。 */
export function loft(sections: readonly LoftSection[], options: LoftOptions = {}): SolidMesh {
  if (!Array.isArray(sections) || sections.length < 2) {
    throw new Error(`loft: 至少需要 2 层截面，当前 ${Array.isArray(sections) ? sections.length : String(sections)}`);
  }
  const count = sections[0]!.points.length;
  if (count < 3) throw new Error(`loft: 截面至少需要 3 个顶点，当前 ${count}`);
  const rings: SolidVec2[][] = [];
  for (let s = 0; s < sections.length; s++) {
    const sec = sections[s]!;
    if (!Number.isFinite(sec.y)) throw new Error(`loft: 第 ${s} 层 y 非有限数`);
    if (sec.points.length !== count) {
      throw new Error(`loft: 第 ${s} 层顶点数 ${sec.points.length} 与首层 ${count} 不一致`);
    }
    for (const p of sec.points) {
      if (!Number.isFinite(p[0]) || !Number.isFinite(p[1])) throw new Error(`loft: 第 ${s} 层存在非有限坐标`);
    }
    if (s > 0 && !(sec.y > sections[s - 1]!.y + EPS)) {
      throw new Error(`loft: 截面 y 必须严格递增（第 ${s} 层 ${sec.y} ≤ 上一层 ${sections[s - 1]!.y}）`);
    }
    rings.push(normalizeRing(sec.points));
  }

  const builder = new SolidMeshBuilder();
  // 每层顶点编号（统一逆时针）
  const ids: number[][] = rings.map((ring, s) =>
    ring.map((p) => builder.vertex(p[0], sections[s]!.y, p[1])),
  );

  // 侧壁：环在 (x,z) 逆时针，边 a→b 的外法线 = (dz, 0, -dx) 方向，附带收分斜率
  for (let s = 0; s + 1 < sections.length; s++) {
    const y0 = sections[s]!.y;
    const y1 = sections[s + 1]!.y;
    const ring0 = rings[s]!;
    const ring1 = rings[s + 1]!;
    for (let i = 0; i < count; i++) {
      const j = (i + 1) % count;
      const ax = ring0[i]![0];
      const az = ring0[i]![1];
      const bx = ring0[j]![0];
      const bz = ring0[j]![1];
      const dx = bx - ax;
      const dz = bz - az;
      const len = Math.hypot(dx, dz);
      if (len <= 1e-12) continue;
      // 边向量 e1 = (dx, 0, dz)，向上侧向量 e2 = (sx, dy, sz)；
      // 外法线 = e2 × e1（无收分时退化为水平外法线 (dz, 0, -dx)）
      const sx = ring1[i]![0] - ax;
      const sz = ring1[i]![1] - az;
      const dy = y1 - y0;
      const nx = dy * dz;
      const ny = sz * dx - sx * dz;
      const nz = -dy * dx;
      const nLen = Math.hypot(nx, ny, nz);
      const n: Vec3 = nLen > 1e-12 ? [nx / nLen, ny / nLen, nz / nLen] : [dz / len, 0, -dx / len];
      builder.polygon(
        [ids[s]![i]!, ids[s]![j]!, ids[s + 1]![j]!, ids[s + 1]![i]!],
        n,
      );
    }
  }

  // 端盖：三角化首层 / 末层截面（凹多边形也可用）
  if (options.cap !== false) {
    const bottom = sections[0]!;
    const top = sections[sections.length - 1]!;
    const triBottom = triangulatePolygon(rings[0]!, []);
    const triTop = triangulatePolygon(rings[rings.length - 1]!, []);
    const bottomIds = triBottom.points.map((p) => builder.vertex(p[0], bottom.y, p[1]));
    const topIds = triTop.points.map((p) => builder.vertex(p[0], top.y, p[1]));
    for (let t = 0; t < triBottom.triangles.length; t += 3) {
      builder.triangle(
        bottomIds[triBottom.triangles[t]!]!,
        bottomIds[triBottom.triangles[t + 1]!]!,
        bottomIds[triBottom.triangles[t + 2]!]!,
        [0, -1, 0],
      );
      builder.triangle(
        topIds[triTop.triangles[t]!]!,
        topIds[triTop.triangles[t + 1]!]!,
        topIds[triTop.triangles[t + 2]!]!,
        [0, 1, 0],
      );
    }
  }

  return builder.build(options);
}