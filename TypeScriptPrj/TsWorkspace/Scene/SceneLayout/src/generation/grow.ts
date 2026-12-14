/**
 * 网格生长：从已有房间沿邻接方向长出新房间（主线 / 走廊 / 支线）。
 * 纯网格几何 + 受控抽样，不组装门墙、不生成物件。
 */
import { Rng } from "scene-framework";
import {
  candidateRect,
  directionOrder,
  growFrom,
  insideGrid,
  intersects,
  shiftRange,
  type Direction,
  type Growth,
  type Rect,
} from "../geo/rooms.js";
import type { NormalizedLayoutConfig } from "../config.js";
import type { LayoutGridInfo, LayoutRoom } from "../plan.js";

export interface RoomSeed {
  readonly rect: Rect;
  readonly role: LayoutRoom["role"];
  /** 挂在哪个已有房间上；入口为 -1。 */
  readonly parentIndex: number;
}

interface AnyGrowth extends Growth {
  readonly parentIndex: number;
}

export function roomSizeFor(config: NormalizedLayoutConfig, role: LayoutRoom["role"]) {
  return config.roomByRole[role] ?? config.room;
}

/**
 * 从任意已有房间生长：优先接上一次生长的房间，再试少量随机房间，最后兜底遍历全部。
 * 大网格里只沿“上一间”生长会退化成一条蛇，这条路径让主干摊开成簇。
 */
export function growFromAny(
  seeds: readonly RoomSeed[],
  prevIndex: number,
  lastDir: Direction | null,
  size: { w: number; d: number },
  grid: LayoutGridInfo,
  rng: Rng,
  attemptsPerDir: number,
  minOverlap: number,
): AnyGrowth | null {
  const rects = seeds.map((item) => item.rect);
  const childCount = new Map<number, number>();
  for (const item of seeds) {
    if (item.parentIndex >= 0) childCount.set(item.parentIndex, (childCount.get(item.parentIndex) ?? 0) + 1);
  }
  const leaves = seeds
    .map((_, index) => index)
    .filter((index) => (childCount.get(index) ?? 0) === 0);
  const pool = leaves.length > 0 ? leaves : seeds.map((_, index) => index);
  const candidates: number[] = [prevIndex];
  for (let index = 0; index < 3; index++) {
    const picked = pool[rng.int(0, pool.length - 1)];
    if (!candidates.includes(picked)) candidates.push(picked);
  }
  const tryParents = (parents: readonly number[]): AnyGrowth | null => {
    for (const parentIndex of parents) {
      const grown = growFrom(
        rects,
        rects[parentIndex],
        parentIndex === prevIndex ? lastDir : null,
        size,
        grid,
        rng,
        attemptsPerDir,
        minOverlap,
      );
      if (grown) return { ...grown, parentIndex };
    }
    return null;
  };

  const direct = tryParents(candidates);
  if (direct) return direct;
  const rest = shuffle(allIndexes(seeds.length), rng).filter((index) => !candidates.includes(index));
  return tryParents(rest);
}

/** 走廊：先定宽度与长度，再沿某个方向贴到已有房间的墙上；方向决定长边朝向。 */
export function growCorridor(
  seeds: readonly RoomSeed[],
  spec: NonNullable<NormalizedLayoutConfig["corridors"]>,
  grid: LayoutGridInfo,
  rng: Rng,
  minOverlap: number,
): AnyGrowth | null {
  const width = rng.int(spec.width.min, spec.width.max);
  const length = rng.int(spec.length.min, spec.length.max);
  const rects = seeds.map((item) => item.rect);
  const parents = shuffle(allIndexes(seeds.length), rng);
  for (const parentIndex of parents) {
    for (const dir of directionOrder(null, rng)) {
      const size = dir === "east" || dir === "west" ? { w: length, d: width } : { w: width, d: length };
      const [shiftMin, shiftMax] = shiftRange(rects[parentIndex], dir, size, minOverlap);
      const fits = (shift: number): boolean => {
        const rect = candidateRect(rects[parentIndex], dir, size, shift);
        return insideGrid(rect, grid) && !rects.some((room) => intersects(room, rect));
      };
      if (fits(0)) return { rect: candidateRect(rects[parentIndex], dir, size, 0), dir, parentIndex };
      for (let attempt = 0; attempt < 5; attempt++) {
        const shift = rng.int(shiftMin, shiftMax);
        if (shift !== 0 && fits(shift)) {
          return { rect: candidateRect(rects[parentIndex], dir, size, shift), dir, parentIndex };
        }
      }
      for (let shift = shiftMin; shift <= shiftMax; shift++) {
        if (shift !== 0 && fits(shift)) {
          return { rect: candidateRect(rects[parentIndex], dir, size, shift), dir, parentIndex };
        }
      }
    }
  }
  return null;
}

function allIndexes(count: number): number[] {
  return Array.from({ length: count }, (_, index) => index);
}

function shuffle(values: readonly number[], rng: Rng): number[] {
  const result = [...values];
  for (let index = result.length - 1; index > 0; index--) {
    const other = rng.int(0, index);
    [result[index], result[other]] = [result[other], result[index]];
  }
  return result;
}
