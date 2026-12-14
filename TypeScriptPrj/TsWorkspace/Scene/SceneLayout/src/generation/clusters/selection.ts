/**
 * 簇群选边 / 选组 / 选房纯谓词：不生长、不落位、不持有状态。
 * 纯几何比选，零随机（选边的 rng 仅用于等概率抽一侧）。
 */

import type { Rng } from "scene-framework";

import type { GateSide, LayoutGridInfo, LayoutRoom } from "../../plan.js";
import type { Rect } from "../../geo/rooms.js";
import type { GroupEnvelope } from "../groups.js";

/** 从候选侧别中等概率抽一侧。 */
export function pickSide(sides: readonly GateSide[], rng: Rng): GateSide {
  return sides[rng.int(0, sides.length - 1)];
}

/** 矩形到指定侧边界的距离（越贴边越近）。 */
export function sideDistance(rect: Rect, side: GateSide, grid: LayoutGridInfo): number {
  switch (side) {
    case "west":
      return rect.x - grid.margin;
    case "east":
      return grid.width - grid.margin - (rect.x + rect.w);
    case "north":
      return rect.z - grid.margin;
    case "south":
      return grid.depth - grid.margin - (rect.z + rect.d);
  }
}

/** 组内贴指定侧最近的一间房（返回网格矩形）。 */
export function nearestRoom(
  rects: readonly Rect[],
  side: GateSide,
  grid: LayoutGridInfo,
): Rect | undefined {
  let best: Rect | undefined;
  let bestScore = Number.POSITIVE_INFINITY;
  for (const rect of rects) {
    const score = sideDistance(rect, side, grid);
    if (score < bestScore) {
      bestScore = score;
      best = rect;
    }
  }
  return best;
}

/**
 * 在首层组里挑贴指定侧最近/最远的一组；`except` 排除给定组（撤离组不与入口组重合）。
 */
export function pickExtremeGroup(
  groups: readonly { envelope: GroupEnvelope; rects: readonly Rect[] }[],
  side: GateSide,
  grid: LayoutGridInfo,
  mode: "near" | "far",
  except?: string,
): { envelope: GroupEnvelope; rects: readonly Rect[] } | undefined {
  let best: { envelope: GroupEnvelope; rects: readonly Rect[] } | undefined;
  let bestScore = mode === "near" ? Number.POSITIVE_INFINITY : Number.NEGATIVE_INFINITY;
  for (const group of groups) {
    if (except && group.envelope.id === except) continue;
    const score = sideDistance(group.envelope.rect, side, grid);
    if (mode === "near" ? score < bestScore : score > bestScore) {
      bestScore = score;
      best = group;
    }
  }
  return best;
}

/** 与入口房直线距离最远的房（撤离兜底）。 */
export function farthestRoom(
  rooms: readonly LayoutRoom[],
  entryRect: Rect,
  rectByRoom: ReadonlyMap<string, Rect>,
): Rect | undefined {
  let best: Rect | undefined;
  let bestDistance = -1;
  for (const room of rooms) {
    const rect = rectByRoom.get(room.id);
    if (!rect || rect === entryRect) continue;
    const distance = Math.hypot(rect.x - entryRect.x, rect.z - entryRect.z);
    if (distance > bestDistance) {
      bestDistance = distance;
      best = rect;
    }
  }
  return best;
}

/** 按网格矩形在首层房间里反查房 id。 */
export function roomIdOf(
  rect: Rect,
  rooms: readonly LayoutRoom[],
): string | undefined {
  return rooms.find(
    (room) => room.grid.x === rect.x && room.grid.z === rect.z && room.grid.w === rect.w && room.grid.d === rect.d,
  )?.id;
}

/**
 * 某层是否允许开洞：未限定 `levels` 时全部层允许；限定后只开放列出的层。
 * 不允许开洞的层既不出开口对象，也不切墙（切了就是无框通高洞）。
 */
export function openingAllowed(levels: readonly number[] | undefined, level: number): boolean {
  return !levels || levels.includes(level);
}
