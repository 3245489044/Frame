/**
 * 层间楼梯：上层房挑与下层重叠最大的一间配对，并在重叠区居中取一段楼梯井。
 * 纯几何计算，不接触随机流。
 */

import type { LayoutGridInfo, LayoutRoom, LayoutStair } from "../../plan.js";
import type { Rect } from "../../geo/rooms.js";

interface OverlapPair {
  top: LayoutRoom;
  bottom: LayoutRoom;
  overlap: Rect;
}

/** 上层每间房与下层重叠的最大面积；取全组最大的一对。 */
export function bestOverlapPair(
  upper: readonly LayoutRoom[],
  lower: readonly LayoutRoom[],
  rectByRoom: ReadonlyMap<string, Rect>,
): OverlapPair | null {
  let best: OverlapPair | null = null;
  let bestArea = 0;
  for (const top of upper) {
    const a = rectByRoom.get(top.id);
    if (!a) continue;
    for (const bottom of lower) {
      const b = rectByRoom.get(bottom.id);
      if (!b) continue;
      const x0 = Math.max(a.x, b.x);
      const z0 = Math.max(a.z, b.z);
      const x1 = Math.min(a.x + a.w, b.x + b.w);
      const z1 = Math.min(a.z + a.d, b.z + b.d);
      const w = x1 - x0;
      const d = z1 - z0;
      if (w < 2 || d < 2) continue;
      const area = w * d;
      if (area > bestArea) {
        bestArea = area;
        best = { top, bottom, overlap: { x: x0, z: z0, w, d } };
      }
    }
  }
  return best;
}

/** 楼梯井：重叠区里居中取一段，长边 = 走向，净宽不超过 1.8m。 */
export function makeStair(
  pair: OverlapPair,
  level: number,
  grid: LayoutGridInfo,
  floorHeight: number,
  index: number,
): LayoutStair {
  const { overlap } = pair;
  const cell = grid.cell;
  const widthWorld = overlap.w * cell;
  const depthWorld = overlap.d * cell;
  const axis: "x" | "z" = widthWorld >= depthWorld ? "x" : "z";
  const longWorld = Math.max(widthWorld, depthWorld);
  const run = Math.round(Math.min(longWorld - 0.6, Math.max(3.6, floorHeight * 1.4)) * 1000) / 1000;
  const width = Math.min(1.8, Math.max(1.2, Math.min(widthWorld, depthWorld) - 0.6));
  const cx = (overlap.x + overlap.w / 2) * cell;
  const cz = (overlap.z + overlap.d / 2) * cell;
  const rect =
    axis === "x"
      ? { min: { x: cx - run / 2, z: cz - width / 2 }, max: { x: cx + run / 2, z: cz + width / 2 } }
      : { min: { x: cx - width / 2, z: cz - run / 2 }, max: { x: cx + width / 2, z: cz + run / 2 } };
  return {
    id: `stair.${level}.${index}`,
    index,
    a: pair.bottom.id,
    b: pair.top.id,
    fromLevel: level - 1,
    toLevel: level,
    rect,
    width,
    baseY: (level - 1) * floorHeight,
    topY: level * floorHeight,
    axis,
    profileKey: "stair.steel",
  };
}
