/**
 * 格矩形与生长：房间只以整数格为坐标，世界坐标在计划阶段统一换算。
 *
 * 生长规则：新房间必须与父房间共边（零间隙），因此任何两个相连房间都天然共享一段墙；
 * 允许横向错位，但错位必须保留至少 1 格重叠，否则开不出门。
 */

import type { Rng } from "scene-framework";

import type { NormalizedLayoutConfig } from "../config.js";
import type { LayoutGridRect, LayoutGridInfo } from "../plan.js";
import type { Vec2Tuple } from "../types.js";

export type Direction = "east" | "west" | "north" | "south";

export interface Rect {
  x: number;
  z: number;
  w: number;
  d: number;
}

/** 严格相交：共边/共点不算重叠。 */
export function intersects(a: Rect, b: Rect): boolean {
  return a.x < b.x + b.w && b.x < a.x + a.w && a.z < b.z + b.d && b.z < a.z + a.d;
}

export function insideGrid(rect: Rect, grid: LayoutGridInfo): boolean {
  return (
    rect.x >= grid.margin &&
    rect.z >= grid.margin &&
    rect.x + rect.w <= grid.width - grid.margin &&
    rect.z + rect.d <= grid.depth - grid.margin
  );
}

export function pickRoomSize(room: { min: Vec2Tuple; max: Vec2Tuple }, rng: Rng): { w: number; d: number } {
  return {
    w: rng.int(room.min[0], room.max[0]),
    d: rng.int(room.min[1], room.max[1]),
  };
}

/** 入口房间贴在留白处，纵向随机。 */
export function pickEntryRect(size: { w: number; d: number }, grid: LayoutGridInfo, rng: Rng): Rect {
  const zMax = grid.depth - grid.margin - size.d;
  const z = zMax > grid.margin ? rng.int(grid.margin, zMax) : grid.margin;
  return { x: grid.margin, z, w: size.w, d: size.d };
}

/** 方向偏好：65% 沿用上次方向，其余在剩余三个方向里均匀重排。 */
export function directionOrder(last: Direction | null, rng: Rng): Direction[] {
  const all: Direction[] = ["east", "south", "west", "north"];
  const order: Direction[] = [];
  if (last && rng.chance(0.65)) order.push(last);
  const rest = all.filter((dir) => dir !== last || order.length === 0);
  while (rest.length > 0) {
    const index = rng.int(0, rest.length - 1);
    order.push(rest.splice(index, 1)[0]);
  }
  return order;
}

/** 横向错位允许范围：保证与父房间至少 minOverlap 格重叠。 */
export function shiftRange(
  prev: Rect,
  dir: Direction,
  size: { w: number; d: number },
  minOverlap = 1,
): readonly [number, number] {
  const shared = dir === "east" || dir === "west" ? Math.min(prev.d, size.d) : Math.min(prev.w, size.w);
  const overlap = Math.max(1, Math.min(minOverlap, shared));
  if (dir === "east" || dir === "west") {
    return [-(size.d - overlap), prev.d - overlap];
  }
  return [-(size.w - overlap), prev.w - overlap];
}

/** 为了能开出一扇合规的门，相邻房间至少要重叠几格。 */
export function requiredOverlapCells(cell: number, minDoorWidth: number): number {
  if (!(cell > 0)) return 1;
  return Math.max(1, Math.ceil((minDoorWidth + 0.4) / cell - 1e-9));
}

export function candidateRect(prev: Rect, dir: Direction, size: { w: number; d: number }, shift: number): Rect {
  switch (dir) {
    case "east":
      return { x: prev.x + prev.w, z: prev.z + shift, w: size.w, d: size.d };
    case "west":
      return { x: prev.x - size.w, z: prev.z + shift, w: size.w, d: size.d };
    case "south":
      return { x: prev.x + shift, z: prev.z + prev.d, w: size.w, d: size.d };
    case "north":
      return { x: prev.x + shift, z: prev.z - size.d, w: size.w, d: size.d };
  }
}

export interface Growth {
  readonly rect: Rect;
  readonly dir: Direction;
}

/**
 * 从父房间生长一个新房间：每个方向先试对齐（shift 0），再试两次随机错位。
 * 全部失败返回 null，由调用方决定是“少一间并报警”还是终止。
 */
export function growFrom(
  rooms: readonly Rect[],
  prev: Rect,
  lastDir: Direction | null,
  size: { w: number; d: number },
  grid: LayoutGridInfo,
  rng: Rng,
  attemptsPerDir = 3,
  minOverlap = 1,
): Growth | null {
  for (const dir of directionOrder(lastDir, rng)) {
    const [shiftMin, shiftMax] = shiftRange(prev, dir, size, minOverlap);
    const fits = (shift: number): boolean => {
      const rect = candidateRect(prev, dir, size, shift);
      return insideGrid(rect, grid) && !rooms.some((room) => intersects(room, rect));
    };

    // 先试对齐（共享整面墙），再试随机错位。
    if (fits(0)) return { rect: candidateRect(prev, dir, size, 0), dir };
    for (let attempt = 1; attempt < attemptsPerDir; attempt++) {
      const shift = rng.int(shiftMin, shiftMax);
      if (fits(shift)) return { rect: candidateRect(prev, dir, size, shift), dir };
    }

    // 兜底：穷举该方向所有合法错位，避免随机连败把主线提前截断。
    for (let shift = shiftMin; shift <= shiftMax; shift++) {
      if (shift === 0) continue;
      if (fits(shift)) return { rect: candidateRect(prev, dir, size, shift), dir };
    }
  }
  return null;
}

export function toGridRect(rect: Rect): LayoutGridRect {
  return { x: rect.x, z: rect.z, w: rect.w, d: rect.d };
}

export function configGridInfo(config: NormalizedLayoutConfig): LayoutGridInfo {
  const { cell, width, depth, margin } = config.grid;
  return { cell, width, depth, margin, worldWidth: width * cell, worldDepth: depth * cell };
}

export function roomWorld(rect: Rect, cell: number): { min: { x: number; z: number }; max: { x: number; z: number } } {
  return {
    min: { x: rect.x * cell, z: rect.z * cell },
    max: { x: (rect.x + rect.w) * cell, z: (rect.z + rect.d) * cell },
  };
}

export function rectCenter(rect: Rect, cell: number): { x: number; y: number; z: number } {
  return {
    x: (rect.x + rect.w / 2) * cell,
    y: 0,
    z: (rect.z + rect.d / 2) * cell,
  };
}
