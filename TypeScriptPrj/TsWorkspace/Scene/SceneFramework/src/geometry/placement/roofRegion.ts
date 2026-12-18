/**
 * 几何内核 · 屋面区域（屋顶框架 R1：在哪铺）。
 *
 * 屋面区域 = 一块宿主（体量 / 楼板 / 层塔）给出的矩形集 + 檐口基准标高。
 * 规则：
 * - 上层体量投影（`cutouts`）从宿主矩形集中扣除——下层屋面永不在上层 footprint 内铺板；
 * - 矩形集归一为互不重叠的分解集（`decomposeRects`），扣洞后为空则整区丢弃；
 * - 平屋顶与露台分离由调用方决定是否传区域（terrace 不归屋顶区域）。
 *
 * 纯函数、零 THREE、零随机。
 */

import { decomposeRects, rectsOverlap, subtractRects, type Rect2 } from './rect.js';

export type RoofRegionKind = 'rect' | 'plate' | 'storey-kit';

export interface RoofRegion {
  readonly id: string;
  readonly kind: RoofRegionKind;
  /** 互不重叠的有效矩形集（已扣上层体量投影）。 */
  readonly rects: readonly Rect2[];
  /** 檐口基准标高（米）：来自宿主墙顶 / 额枋顶 / 层塔顶面。 */
  readonly eaveY: number;
  /** 所在楼层（顶层 = 最上层序号）；缺省 0。 */
  readonly level?: number;
  /** 宿主引用（体量 id / 楼板 id / 层塔 id），写诊断与 supportRef 前缀。 */
  readonly hostRef: string;
}

export interface RoofRegionRequest {
  readonly id: string;
  readonly kind?: RoofRegionKind;
  readonly rects: readonly Rect2[];
  readonly eaveY: number;
  readonly level?: number;
  readonly hostRef?: string;
  /** 上层体量 / 杂物的平面投影矩形：从本区矩形集中扣除。 */
  readonly cutouts?: readonly Rect2[];
}

/** R1：请求集 → 有效屋面区域（扣洞 → 归一 → 丢弃空区）。 */
export function solveRoofRegions(requests: readonly RoofRegionRequest[]): RoofRegion[] {
  const out: RoofRegion[] = [];
  for (const req of requests) {
    const cutouts = req.cutouts ?? [];
    const remaining = decomposeRects(cutouts.length > 0 ? subtractRects(req.rects, cutouts) : req.rects);
    if (remaining.length === 0) continue;
    out.push({
      id: req.id,
      kind: req.kind ?? 'rect',
      rects: remaining,
      eaveY: req.eaveY,
      ...(req.level !== undefined ? { level: req.level } : {}),
      hostRef: req.hostRef ?? req.id,
    });
  }
  return out;
}

/** 两两区域矩形投影是否相交（用于 `region-overlap` 致命审计）。 */
export function roofRegionOverlaps(regions: readonly RoofRegion[]): readonly { readonly a: string; readonly b: string }[] {
  const pairs: { a: string; b: string }[] = [];
  for (let i = 0; i < regions.length; i += 1) {
    for (let j = i + 1; j < regions.length; j += 1) {
      const a = regions[i]!;
      const b = regions[j]!;
      const hit = a.rects.some((ra) => b.rects.some((rb) => rectsOverlap(ra, rb)));
      if (hit) pairs.push({ a: a.id, b: b.id });
    }
  }
  return pairs;
}