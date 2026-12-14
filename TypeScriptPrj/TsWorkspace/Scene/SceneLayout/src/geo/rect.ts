/**
 * 平面矩形几何：布局包内唯一一份 AABB 运算。
 *
 * 坐标口径：世界轴角点 `{ minX, minZ, maxX, maxZ }`。网格格矩形（`x/z/w/d`，单位格）
 * 不属于这里，由各网格模块自行换算后再调用本模块。
 *
 * 纪律：纯函数、零 THREE、零 DOM、零随机；同输入逐位一致。
 */

import { LAYOUT_EPS } from "../util/num.js";

/** 轴对齐矩形（世界平面，角点口径）。 */
export interface Rect2D {
  readonly minX: number;
  readonly minZ: number;
  readonly maxX: number;
  readonly maxZ: number;
}

/** 一维区间间隙：重叠时返回 0，否则返回两区间之间的最短距离。 */
export function axisGap1D(a0: number, a1: number, b0: number, b1: number): number {
  if (a1 <= b0) return b0 - a1;
  if (b1 <= a0) return a0 - b1;
  return 0;
}

/** 一维区间间隙 + 是否重叠（供校验端需要区分“贴着重叠”与“有净距”的场景）。 */
export function axisGapWithOverlap(
  a0: number,
  a1: number,
  b0: number,
  b1: number,
): { value: number; overlap: boolean } {
  if (a1 <= b0) return { value: b0 - a1, overlap: false };
  if (b1 <= a0) return { value: a0 - b1, overlap: false };
  return { value: 0, overlap: true };
}

/** 两矩形是否重叠；gap 为要求的最小净距（米）。 */
export function rectsOverlap(a: Rect2D, b: Rect2D, gap = 0): boolean {
  return a.minX < b.maxX + gap && a.maxX > b.minX - gap && a.minZ < b.maxZ + gap && a.maxZ > b.minZ - gap;
}

/** outer 是否完整包含 inner。 */
export function rectContains(outer: Rect2D, inner: Rect2D): boolean {
  return (
    inner.minX >= outer.minX && inner.maxX <= outer.maxX && inner.minZ >= outer.minZ && inner.maxZ <= outer.maxZ
  );
}

/** 点是否在矩形内；inset > 0 收缩边界，inset < 0 外扩边界。 */
export function rectContainsPoint(box: Rect2D, x: number, z: number, inset = 0): boolean {
  return x > box.minX + inset && x < box.maxX - inset && z > box.minZ + inset && z < box.maxZ - inset;
}

/** 四边外扩 margin（负值即内收）。 */
export function rectExpanded(box: Rect2D, margin: number): Rect2D {
  return {
    minX: box.minX - margin,
    maxX: box.maxX + margin,
    minZ: box.minZ - margin,
    maxZ: box.maxZ + margin,
  };
}

/** 两个矩形的外接矩形。 */
export function rectUnion(a: Rect2D, b: Rect2D): Rect2D {
  return {
    minX: Math.min(a.minX, b.minX),
    minZ: Math.min(a.minZ, b.minZ),
    maxX: Math.max(a.maxX, b.maxX),
    maxZ: Math.max(a.maxZ, b.maxZ),
  };
}

/** 两矩形的交集；不相交时返回 null。 */
export function rectIntersection(a: Rect2D, b: Rect2D): Rect2D | null {
  const minX = Math.max(a.minX, b.minX);
  const minZ = Math.max(a.minZ, b.minZ);
  const maxX = Math.min(a.maxX, b.maxX);
  const maxZ = Math.min(a.maxZ, b.maxZ);
  if (maxX < minX - LAYOUT_EPS || maxZ < minZ - LAYOUT_EPS) return null;
  return { minX, minZ, maxX, maxZ };
}

/** 矩形中心。 */
export function rectCenter(rect: Rect2D): { x: number; z: number } {
  return { x: (rect.minX + rect.maxX) / 2, z: (rect.minZ + rect.maxZ) / 2 };
}
