/**
 * 实体内核 · 长方体 `boxSolid`：轴对齐盒（6 面焊接闭合），供框料 / 棂条 / 玻璃薄盒等小实体复用。
 */

import { SolidMeshBuilder } from "./mesh.js";
import type { SolidBuildOptions, SolidMesh, Vec3 } from "./types.js";

/** 轴对齐长方体（min < max 逐轴成立）。 */
export function boxSolid(min: Vec3, max: Vec3, options: SolidBuildOptions = {}): SolidMesh {
  const [x0, y0, z0] = min;
  const [x1, y1, z1] = max;
  for (const [label, a, b] of [
    ["x", x0, x1],
    ["y", y0, y1],
    ["z", z0, z1],
  ] as const) {
    if (!(Number.isFinite(a) && Number.isFinite(b) && b > a)) {
      throw new Error(`boxSolid: 轴 ${label} 区间非法（${String(a)} → ${String(b)}）`);
    }
  }
  const b = new SolidMeshBuilder();
  const v = (x: number, y: number, z: number): number => b.vertex(x, y, z);
  // 6 面 × 4 顶点（顶点由 builder 按位置焊接，共 8 个唯一顶点）
  const p000 = v(x0, y0, z0);
  const p100 = v(x1, y0, z0);
  const p110 = v(x1, y1, z0);
  const p010 = v(x0, y1, z0);
  const p001 = v(x0, y0, z1);
  const p101 = v(x1, y0, z1);
  const p111 = v(x1, y1, z1);
  const p011 = v(x0, y1, z1);
  b.polygon([p000, p100, p110, p010], [0, 0, -1]);
  b.polygon([p001, p101, p111, p011], [0, 0, 1]);
  b.polygon([p000, p100, p101, p001], [0, -1, 0]);
  b.polygon([p010, p110, p111, p011], [0, 1, 0]);
  b.polygon([p000, p010, p011, p001], [-1, 0, 0]);
  b.polygon([p100, p110, p111, p101], [1, 0, 0]);
  return b.build(options);
}