/**
 * 围合组：把房间按簇分开摆放。
 *
 * 这里只做两件事——放“组包络”（带间距的拒采样）与在包络内生长空间。
 * 组间不共边是硬约束：包络之间至少留 gapCells 格，生长又限定在包络内，
 * 于是任意两组的空间占地都不可能相贴。
 */

import type { Rng } from "scene-framework";

import type { NormalizedGroupSpec, NormalizedLayoutConfig } from "./config.js";
import type { LayoutGridInfo } from "./plan.js";
import { growFrom, pickRoomSize, type Rect } from "./rooms.js";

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
  const rects: Rect[] = [first];

  for (let index = 1; index < envelope.targetSpaces; index++) {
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
  if (a1 <= b0) return b0 - a1;
  if (b1 <= a0) return a0 - b1;
  return 0;
}

function insideEnvelope(rect: Rect, envelope: Rect): boolean {
  return (
    rect.x >= envelope.x &&
    rect.z >= envelope.z &&
    rect.x + rect.w <= envelope.x + envelope.w &&
    rect.z + rect.d <= envelope.z + envelope.d
  );
}
