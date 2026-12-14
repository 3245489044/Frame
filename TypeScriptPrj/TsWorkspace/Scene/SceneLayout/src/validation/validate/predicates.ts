/**
 * 校验层纯几何 / 网格谓词：组占地关系、整数格判定、点在房内、共享墙区间。
 * 不接触诊断包、不随机、零 THREE。
 */

import { axisGapWithOverlap } from "../../geo/rect.js";

/** 网格格矩形（WH 口径，单位格）。 */
export interface GridRect {
  readonly x: number;
  readonly z: number;
  readonly w: number;
  readonly d: number;
}

/** 两组占地的关系：是否重叠、最近间距（格）。 */
export function rectSetRelation(
  a: readonly GridRect[],
  b: readonly GridRect[],
): { overlap: boolean; gap: number } {
  let gap = Number.POSITIVE_INFINITY;
  let overlap = false;
  for (const left of a) {
    for (const right of b) {
      const dx = axisGapWithOverlap(left.x, left.x + left.w, right.x, right.x + right.w);
      const dz = axisGapWithOverlap(left.z, left.z + left.d, right.z, right.z + right.d);
      if (dx.overlap && dz.overlap) overlap = true;
      const distance = dx.value === 0 ? dz.value : dz.value === 0 ? dx.value : Math.hypot(dx.value, dz.value);
      gap = Math.min(gap, distance);
    }
  }
  return { overlap, gap };
}

/** 值是否落在整数格上。 */
export function isGridValue(value: number, eps: number): boolean {
  return Math.abs(value - Math.round(value)) < eps;
}

/** 米制值是否对齐格边界（按 cell 换算）。 */
export function isGridMeters(value: number, cell: number, eps: number): boolean {
  return isGridValue(value / cell, eps);
}

/** 点是否在矩形内（带 0.05 容差）。 */
export function inside(
  point: { x: number; z: number },
  min: { x: number; z: number },
  max: { x: number; z: number },
): boolean {
  return point.x >= min.x - 0.05 && point.x <= max.x + 0.05 && point.z >= min.z - 0.05 && point.z <= max.z + 0.05;
}

/** 两个房间在给定墙线方向上的共享区间（格）与墙线所在的格坐标。 */
export function sharedOverlap(
  a: GridRect,
  b: GridRect,
  axis: "x" | "z",
): { from: number; to: number; coordCell: number } | null {
  if (axis === "z") {
    const coordCell = a.x + a.w === b.x ? b.x : b.x + b.w === a.x ? a.x : null;
    if (coordCell === null) return null;
    const from = Math.max(a.z, b.z);
    const to = Math.min(a.z + a.d, b.z + b.d);
    return to > from ? { from, to, coordCell } : null;
  }
  const coordCell = a.z + a.d === b.z ? b.z : b.z + b.d === a.z ? a.z : null;
  if (coordCell === null) return null;
  const from = Math.max(a.x, b.x);
  const to = Math.min(a.x + a.w, b.x + b.w);
  return to > from ? { from, to, coordCell } : null;
}
