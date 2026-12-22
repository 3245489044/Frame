/**
 * 实体内核 · 轮廓挤出 `extrude`：XY 平面带孔轮廓沿 +Z 挤出为闭合实体棱柱。
 *
 * 盖面用 `triangulatePolygon`（耳切 + 可见桥接）；侧壁按环绕序取外法线；
 * 全部顶点经 `SolidMeshBuilder` 焊接，水密闭合（边界边 0 / 非流形边 0 / 翻折边 0）。
 */

import type { Contour } from "../contour.js";
import { SolidMeshBuilder } from "./mesh.js";
import type { SolidBuildOptions, SolidMesh, SolidVec2, Vec3 } from "./types.js";
import { signedArea, triangulatePolygon } from "./triangulate2d.js";

export interface ExtrudeOptions extends SolidBuildOptions {
  /** 挤出深度（米），沿 +Z 从 z=0 到 z=depth。 */
  readonly depth: number;
}

/** 把 XY 带孔轮廓挤出为闭合实体（z ∈ [0, depth]）。 */
export function extrude(contour: Contour, options: ExtrudeOptions): SolidMesh {
  const depth = options.depth;
  if (!(typeof depth === "number") || !Number.isFinite(depth) || depth <= 0) {
    throw new Error(`extrude: depth 必须为正有限数，当前 ${String(depth)}`);
  }
  const outer = contour.outer.points.map((p) => [p[0], p[1]] as SolidVec2);
  const holes = (contour.holes ?? []).map((ring) => ring.points.map((p) => [p[0], p[1]] as SolidVec2));
  const tri = triangulatePolygon(outer, holes);
  const builder = new SolidMeshBuilder();

  const bottom: number[] = [];
  const top: number[] = [];
  for (const p of tri.points) {
    bottom.push(builder.vertex(p[0], p[1], 0));
    top.push(builder.vertex(p[0], p[1], depth));
  }
  const normalTop: Vec3 = [0, 0, 1];
  const normalBottom: Vec3 = [0, 0, -1];
  for (let t = 0; t < tri.triangles.length; t += 3) {
    const a = tri.triangles[t] as number;
    const b = tri.triangles[t + 1] as number;
    const c = tri.triangles[t + 2] as number;
    builder.triangle(top[a] as number, top[b] as number, top[c] as number, normalTop);
    builder.triangle(bottom[a] as number, bottom[b] as number, bottom[c] as number, normalBottom);
  }

  // 侧壁：统一按「实体在左」遍历（外环逆时针 / 孔环顺时针），外法线 = 右法线 (ey, -ex)
  const rings: SolidVec2[][] = [outer, ...holes];
  for (let ri = 0; ri < rings.length; ri++) {
    const wantCcw = ri === 0;
    const src = rings[ri] as SolidVec2[];
    const pts = signedArea(src) >= 0 === wantCcw ? src : [...src].reverse();
    const n = pts.length;
    for (let i = 0; i < n; i++) {
      const a = pts[i] as SolidVec2;
      const b = pts[(i + 1) % n] as SolidVec2;
      const ex = b[0] - a[0];
      const ey = b[1] - a[1];
      const l = Math.hypot(ex, ey);
      if (l <= 1e-12) continue;
      const normal: Vec3 = [ey / l, -ex / l, 0];
      const a0 = builder.vertex(a[0], a[1], 0);
      const b0 = builder.vertex(b[0], b[1], 0);
      const b1 = builder.vertex(b[0], b[1], depth);
      const a1 = builder.vertex(a[0], a[1], depth);
      builder.polygon([a0, b0, b1, a1], normal);
    }
  }
  return builder.build(options);
}