/**
 * 实体内核 · 平板 `slab`：平面轮廓（[x, z] 点列，可带孔）按厚度生长为闭合实体。
 *
 * 覆盖楼板 / 台基 / 勒脚 / 压顶；楼层循环 `for level in 0..levels-1` 直接调用。
 * 局部坐标：轮廓在 XZ 平面，顶面 y = topY（默认 0），板体向下生长 thickness。
 */

import { SolidMeshBuilder } from "./mesh.js";
import type { SolidBuildOptions, SolidMesh, SolidVec2, Vec3 } from "./types.js";
import { signedArea, triangulatePolygon } from "./triangulate2d.js";

export interface SlabOptions extends SolidBuildOptions {
  /** 顶面高度（米），默认 0；板体向下生长 thickness。 */
  readonly topY?: number;
  /** 板内孔洞（[x, z] 点列）。 */
  readonly holes?: readonly (readonly SolidVec2[])[];
}

/** 平面轮廓 [x, z] → 闭合平板实体（y ∈ [topY - thickness, topY]）。 */
export function slab(points: readonly SolidVec2[], thickness: number, options: SlabOptions = {}): SolidMesh {
  if (!(typeof thickness === "number") || !Number.isFinite(thickness) || thickness <= 0) {
    throw new Error(`slab: thickness 必须为正有限数，当前 ${String(thickness)}`);
  }
  const topY = options.topY ?? 0;
  if (!Number.isFinite(topY)) throw new Error(`slab: topY 非法 ${String(topY)}`);
  const bottomY = topY - thickness;
  const holes = (options.holes ?? []).map((ring) => ring.map((p) => [p[0], p[1]] as SolidVec2));
  const tri = triangulatePolygon(points, holes);
  const builder = new SolidMeshBuilder();
  const top: number[] = [];
  const bottom: number[] = [];
  for (const p of tri.points) {
    bottom.push(builder.vertex(p[0], bottomY, p[1]));
    top.push(builder.vertex(p[0], topY, p[1]));
  }
  const normalTop: Vec3 = [0, 1, 0];
  const normalBottom: Vec3 = [0, -1, 0];
  for (let t = 0; t < tri.triangles.length; t += 3) {
    const a = tri.triangles[t] as number;
    const b = tri.triangles[t + 1] as number;
    const c = tri.triangles[t + 2] as number;
    builder.triangle(top[a] as number, top[b] as number, top[c] as number, normalTop);
    builder.triangle(bottom[a] as number, bottom[b] as number, bottom[c] as number, normalBottom);
  }
  // 侧壁：统一「实体在左」遍历（外环逆时针 / 孔环顺时针），外法线 = (ez, 0, -ex)
  const rings: SolidVec2[][] = [points as SolidVec2[], ...holes];
  for (let ri = 0; ri < rings.length; ri++) {
    const wantCcw = ri === 0;
    const src = rings[ri] as SolidVec2[];
    const pts = signedArea(src) >= 0 === wantCcw ? src : [...src].reverse();
    const n = pts.length;
    for (let i = 0; i < n; i++) {
      const a = pts[i] as SolidVec2;
      const b = pts[(i + 1) % n] as SolidVec2;
      const ex = b[0] - a[0];
      const ez = b[1] - a[1];
      const l = Math.hypot(ex, ez);
      if (l <= 1e-12) continue;
      const normal: Vec3 = [ez / l, 0, -ex / l];
      const a0 = builder.vertex(a[0], bottomY, a[1]);
      const b0 = builder.vertex(b[0], bottomY, b[1]);
      const b1 = builder.vertex(b[0], topY, b[1]);
      const a1 = builder.vertex(a[0], topY, a[1]);
      builder.polygon([a0, b0, b1, a1], normal);
    }
  }
  return builder.build(options);
}