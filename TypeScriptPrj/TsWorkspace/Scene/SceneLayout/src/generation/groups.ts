/**
 * 围合组：把房间按簇分开摆放。
 *
 * 这里只做两件事——放“组包络”（带间距的拒采样）与在包络内生长空间。
 * 组间不共边是硬约束：包络之间至少留 gapCells 格，生长又限定在包络内，
 * 于是任意两组的空间占地都不可能相贴。
 */

import type { Rng } from "scene-framework";

import type { NormalizedGroupSpec, NormalizedLayoutConfig } from "../config.js";
import type { LayoutGridInfo } from "../plan.js";
import { growFrom, pickRoomSize, type Rect } from "../geo/rooms.js";
import { axisGap1D } from "../geo/rect.js";

export interface GroupEnvelope {
  readonly id: string;
  readonly index: number;
  readonly rect: Rect;
  /** 本组要长出的空间数。 */
  readonly targetSpaces: number;
}

const PLACEMENT_ATTEMPTS = 240;
const GROWTH_ATTEMPTS = 12;

/** 放 count 个组包络；放不下时返回已放置的部分，由调用方诊断。 */
export function placeGroupEnvelopes(
  grid: LayoutGridInfo,
  spec: NormalizedGroupSpec,
  rng: Rng,
): GroupEnvelope[] {
  const placed: GroupEnvelope[] = [];
  const target = rng.int(spec.count.min, spec.count.max);
  const gap = rng.int(spec.gapCells.min, spec.gapCells.max);
  const availableWidth = grid.width - 2 * grid.margin;
  const availableDepth = grid.depth - 2 * grid.margin;
  const maxWidth = Math.min(spec.envelope.width.max, availableWidth);
  const maxDepth = Math.min(spec.envelope.depth.max, availableDepth);

  for (let index = 0; index < target; index++) {
    let accepted: Rect | null = null;
    for (let attempt = 0; attempt < PLACEMENT_ATTEMPTS; attempt++) {
      const width = rng.int(Math.min(spec.envelope.width.min, maxWidth), maxWidth);
      const depth = rng.int(Math.min(spec.envelope.depth.min, maxDepth), maxDepth);
      const x = rng.int(grid.margin, grid.width - grid.margin - width);
      const z = rng.int(grid.margin, grid.depth - grid.margin - depth);
      const rect: Rect = { x, z, w: width, d: depth };
      if (placed.every((other) => rectGap(other.rect, rect) >= gap)) {
        accepted = rect;
        break;
      }
    }
    if (!accepted) break;
    placed.push({
      id: `group.${index}`,
      index,
      rect: accepted,
      targetSpaces: rng.int(spec.spaces.min, spec.spaces.max),
    });
  }
  return placed;
}

/** 在一个包络内生长 1..target 个共边空间；放不下就按实际数量返回。 */
export function growGroupSpaces(
  envelope: GroupEnvelope,
  config: NormalizedLayoutConfig,
  grid: LayoutGridInfo,
  rng: Rng,
  minOverlap: number,
): Rect[] {
  const space = envelope.rect;
  const size = pickRoomSize(config.room, rng);
  const first: Rect = {
    x: rng.int(space.x, space.x + Math.max(0, space.w - size.w)),
    z: rng.int(space.z, space.z + Math.max(0, space.d - size.d)),
    w: Math.min(size.w, space.w),
    d: Math.min(size.d, space.d),
  };
  return growWithin(space, first, envelope.targetSpaces, config, grid, rng, minOverlap);
}

/**
 * 上层楼层：在下一层的房间并集里重新生长。
 *
 * 第一间房直接**落在下层最大的那间房里**（取交集），所以上下层必然重叠，
 * 层间楼梯一定找得到落点；其余房间照旧共边生长，但被夹进逐层内收的包络里，
 * 于是上层比下层小一圈（退台），看起来是"楼"而不是"同一层复制一遍"。
 */
export function growLevelSpaces(
  envelope: GroupEnvelope,
  level: number,
  lowerRects: readonly Rect[],
  config: NormalizedLayoutConfig,
  grid: LayoutGridInfo,
  rng: Rng,
  minOverlap: number,
  targetSpaces: number,
): Rect[] {
  const inset = Math.min(level, Math.max(0, Math.floor(Math.min(envelope.rect.w, envelope.rect.d) / 4)));
  const space: Rect = {
    x: envelope.rect.x + inset,
    z: envelope.rect.z + inset,
    w: Math.max(2, envelope.rect.w - inset * 2),
    d: Math.max(2, envelope.rect.d - inset * 2),
  };
  const anchor = pickStairAnchor(lowerRects, space);
  if (!anchor) return [];
  return growWithin(space, anchor, targetSpaces, config, grid, rng, minOverlap);
}

/** 下层里最大的一间，裁进上层包络；裁完小于 1 格就没有可用的锚点。 */
function pickStairAnchor(lowerRects: readonly Rect[], space: Rect): Rect | null {
  let best: Rect | null = null;
  let bestArea = 0;
  for (const rect of lowerRects) {
    const x0 = Math.max(rect.x, space.x);
    const z0 = Math.max(rect.z, space.z);
    const x1 = Math.min(rect.x + rect.w, space.x + space.w);
    const z1 = Math.min(rect.z + rect.d, space.z + space.d);
    const w = x1 - x0;
    const d = z1 - z0;
    if (w < 2 || d < 2) continue;
    const area = w * d;
    if (area > bestArea) {
      bestArea = area;
      best = { x: x0, z: z0, w, d };
    }
  }
  return best;
}

function growWithin(
  space: Rect,
  first: Rect,
  targetSpaces: number,
  config: NormalizedLayoutConfig,
  grid: LayoutGridInfo,
  rng: Rng,
  minOverlap: number,
): Rect[] {
  const rects: Rect[] = [first];

  for (let index = 1; index < targetSpaces; index++) {
    const wanted = pickRoomSize(config.room, rng);
    let grown: Rect | null = null;
    for (let attempt = 0; attempt < GROWTH_ATTEMPTS; attempt++) {
      const parentIndex = rng.int(0, rects.length - 1);
      const growth = growFrom(rects, rects[parentIndex], null, wanted, grid, rng, 2, minOverlap);
      if (!growth) continue;
      if (!insideEnvelope(growth.rect, space)) continue;
      grown = growth.rect;
      break;
    }
    if (!grown) break;
    rects.push(grown);
  }
  return rects;
}

/** 两矩形的最近间距（格）：重叠时为 0。 */
export function rectGap(a: Rect, b: Rect): number {
  const dx = axisGap(a.x, a.x + a.w, b.x, b.x + b.w);
  const dz = axisGap(a.z, a.z + a.d, b.z, b.z + b.d);
  return dx === 0 ? dz : dz === 0 ? dx : Math.hypot(dx, dz);
}

function axisGap(a0: number, a1: number, b0: number, b1: number): number {
  return axisGap1D(a0, a1, b0, b1);
}

function insideEnvelope(rect: Rect, envelope: Rect): boolean {
  return (
    rect.x >= envelope.x &&
    rect.z >= envelope.z &&
    rect.x + rect.w <= envelope.x + envelope.w &&
    rect.z + rect.d <= envelope.z + envelope.d
  );
}
