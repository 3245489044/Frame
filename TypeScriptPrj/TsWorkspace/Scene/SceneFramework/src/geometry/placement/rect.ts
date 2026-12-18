/**
 * 几何内核 · 正交平面几何（P0 通用算法原语）。
 *
 * `Rect2` 采用 (u0, v0, w, d) 口径（与 MassingRect / FacadeBox 一致）。
 * `Footprint2D` 是**互不重叠的矩形分解集**；任何正交多边形（L 形、凹口）都先经
 * `decomposeRects` 归一，后续轮廓边、面积、收缩、扣除统一消费同一表示。
 *
 * 纯函数、零 THREE、零随机。
 */

import type { RoofEdge, Vec2 } from './frame.js';

export interface Rect2 {
  readonly u0: number;
  readonly v0: number;
  readonly w: number;
  readonly d: number;
}

export type Footprint2D = readonly Rect2[];

const EPS = 1e-9;

export function rectFromBounds(u0: number, v0: number, u1: number, v1: number): Rect2 {
  return { u0, v0, w: Math.max(0, u1 - u0), d: Math.max(0, v1 - v0) };
}

export function rectFromCenter(cu: number, cv: number, w: number, d: number): Rect2 {
  return { u0: cu - w / 2, v0: cv - d / 2, w, d };
}

export function rectU1(r: Rect2): number {
  return r.u0 + r.w;
}

export function rectV1(r: Rect2): number {
  return r.v0 + r.d;
}

export function rectCenter(r: Rect2): Vec2 {
  return { u: r.u0 + r.w / 2, v: r.v0 + r.d / 2 };
}

export function rectArea(r: Rect2): number {
  return Math.max(0, r.w) * Math.max(0, r.d);
}

export function rectIsValid(r: Rect2): boolean {
  return r.w > EPS && r.d > EPS;
}

export function rectsOverlap(a: Rect2, b: Rect2): boolean {
  return a.u0 < rectU1(b) - EPS && b.u0 < rectU1(a) - EPS && a.v0 < rectV1(b) - EPS && b.v0 < rectV1(a) - EPS;
}

export function rectIntersection(a: Rect2, b: Rect2): Rect2 | null {
  const u0 = Math.max(a.u0, b.u0);
  const v0 = Math.max(a.v0, b.v0);
  const u1 = Math.min(rectU1(a), rectU1(b));
  const v1 = Math.min(rectV1(a), rectV1(b));
  const r = rectFromBounds(u0, v0, u1, v1);
  return rectIsValid(r) ? r : null;
}

/** a 扣掉 b，返回 0–4 块互不重叠的矩形（十字分解）。 */
export function subtractRect(a: Rect2, b: Rect2): Rect2[] {
  const cut = rectIntersection(a, b);
  if (!cut) return [a];
  const pieces: Rect2[] = [
    rectFromBounds(a.u0, a.v0, rectU1(a), cut.v0),
    rectFromBounds(a.u0, rectV1(cut), rectU1(a), rectV1(a)),
    rectFromBounds(a.u0, cut.v0, cut.u0, rectV1(cut)),
    rectFromBounds(rectU1(cut), cut.v0, rectU1(a), rectV1(cut)),
  ];
  return pieces.filter(rectIsValid);
}

/** 一组矩形扣除另一组矩形。 */
export function subtractRects(base: readonly Rect2[], cuts: readonly Rect2[]): Rect2[] {
  let current = base.filter(rectIsValid);
  for (const cut of cuts) {
    const next: Rect2[] = [];
    for (const r of current) next.push(...subtractRect(r, cut));
    current = next;
  }
  return current;
}

export function footprintArea(rects: readonly Rect2[]): number {
  return rects.reduce((sum, r) => sum + rectArea(r), 0);
}

export function footprintBounds(rects: readonly Rect2[]): Rect2 | null {
  if (rects.length === 0) return null;
  let u0 = Infinity;
  let v0 = Infinity;
  let u1 = -Infinity;
  let v1 = -Infinity;
  for (const r of rects) {
    u0 = Math.min(u0, r.u0);
    v0 = Math.min(v0, r.v0);
    u1 = Math.max(u1, rectU1(r));
    v1 = Math.max(v1, rectV1(r));
  }
  return rectFromBounds(u0, v0, u1, v1);
}

/** 面积加权形心；多块时不是包围盒中心。 */
export function footprintCentroid(rects: readonly Rect2[]): Vec2 {
  let area = 0;
  let su = 0;
  let sv = 0;
  for (const r of rects) {
    const a = rectArea(r);
    const c = rectCenter(r);
    area += a;
    su += c.u * a;
    sv += c.v * a;
  }
  if (area <= EPS) {
    const b = footprintBounds(rects);
    return b ? rectCenter(b) : { u: 0, v: 0 };
  }
  return { u: su / area, v: sv / area };
}

export type ShrinkAnchor = 'centroid' | 'front' | 'corner';

export interface ShrinkSpec {
  readonly insetU?: number;
  readonly insetV?: number;
  /** 等比缩放（与 inset 二选一，优先 scale）。 */
  readonly scale?: number;
  readonly anchor?: ShrinkAnchor;
}

/**
 * 轮廓收缩：默认以包围盒形心为锚点同心内缩；
 * `front` 以前沿（-v 边）为锚点、`corner` 以左下角为锚点。
 * 结果尺寸非正时返回 null（由调用方截断层段并记诊断）。
 */
export function shrinkFootprint(rects: readonly Rect2[], spec: ShrinkSpec): Rect2[] | null {
  const b = footprintBounds(rects);
  if (!b) return null;
  let w: number;
  let d: number;
  if (spec.scale !== undefined) {
    w = b.w * spec.scale;
    d = b.d * spec.scale;
  } else {
    w = b.w - 2 * (spec.insetU ?? 0);
    d = b.d - 2 * (spec.insetV ?? 0);
  }
  if (w <= EPS || d <= EPS) return null;
  const anchor = spec.anchor ?? 'centroid';
  let u0: number;
  if (anchor === 'corner') u0 = b.u0;
  else u0 = b.u0 + (b.w - w) / 2; // centroid 水平居中
  let v0: number;
  if (anchor === 'front' || anchor === 'corner') v0 = b.v0;
  else v0 = b.v0 + (b.d - d) / 2;
  const clipped = rectFromBounds(u0, v0, u0 + w, v0 + d);
  const result: Rect2[] = [];
  for (const r of rects) {
    const inter = rectIntersection(r, clipped);
    if (inter) result.push(inter);
  }
  return result.length > 0 ? result : null;
}

/**
 * 矩形集 → 互不重叠的最大矩形分解（坐标压缩 + 行/列贪心合并）。
 * 保证输出并集与输入完全相同，且块间零重叠。
 */
export function decomposeRects(rects: readonly Rect2[]): Rect2[] {
  const valid = rects.filter(rectIsValid);
  if (valid.length <= 1) return valid.map((r) => ({ ...r }));
  const us = [...new Set(valid.flatMap((r) => [r.u0, rectU1(r)]))].sort((a, b) => a - b);
  const vs = [...new Set(valid.flatMap((r) => [r.v0, rectV1(r)]))].sort((a, b) => a - b);
  const nu = us.length - 1;
  const nv = vs.length - 1;
  const filled: boolean[][] = Array.from({ length: nu }, () => Array<boolean>(nv).fill(false));
  for (let i = 0; i < nu; i += 1) {
    const cu = (us[i]! + us[i + 1]!) / 2;
    for (let j = 0; j < nv; j += 1) {
      const cv = (vs[j]! + vs[j + 1]!) / 2;
      filled[i]![j] = valid.some((r) => cu > r.u0 && cu < rectU1(r) && cv > r.v0 && cv < rectV1(r));
    }
  }
  const taken: boolean[][] = Array.from({ length: nu }, () => Array<boolean>(nv).fill(false));
  const out: Rect2[] = [];
  for (let j = 0; j < nv; j += 1) {
    for (let i = 0; i < nu; i += 1) {
      if (!filled[i]![j] || taken[i]![j]) continue;
      // 先向右扩展，再在整行宽度上向下扩展。
      let i1 = i;
      while (i1 + 1 < nu && filled[i1 + 1]![j] && !taken[i1 + 1]![j]) i1 += 1;
      let j1 = j;
      outer: while (j1 + 1 < nv) {
        for (let k = i; k <= i1; k += 1) {
          if (!filled[k]![j1 + 1] || taken[k]![j1 + 1]) break outer;
        }
        j1 += 1;
      }
      for (let a = i; a <= i1; a += 1) {
        for (let b = j; b <= j1; b += 1) taken[a]![b] = true;
      }
      out.push(rectFromBounds(us[i]!, vs[j]!, us[i1 + 1]!, vs[j1 + 1]!));
    }
  }
  return out;
}

/**
 * 正交轮廓 → 有向外轮廓边（按方向去重合并）。
 *
 * 做法：在坐标压缩网格上找"实/空"交界的单元边，按共线且首尾相接合并为长边；
 * 外法向直接由实侧指向空侧。适用于矩形与任意矩形分解得到的 L 形 / 凹口轮廓。
 */
export function footprintEdges(rects: readonly Rect2[], idPrefix = 'edge'): RoofEdge[] {
  const normalized = decomposeRects(rects);
  if (normalized.length === 0) return [];
  const us = [...new Set(normalized.flatMap((r) => [r.u0, rectU1(r)]))].sort((a, b) => a - b);
  const vs = [...new Set(normalized.flatMap((r) => [r.v0, rectV1(r)]))].sort((a, b) => a - b);
  const nu = us.length - 1;
  const nv = vs.length - 1;
  const filled: boolean[][] = Array.from({ length: nu }, () => Array<boolean>(nv).fill(false));
  for (let i = 0; i < nu; i += 1) {
    const cu = (us[i]! + us[i + 1]!) / 2;
    for (let j = 0; j < nv; j += 1) {
      const cv = (vs[j]! + vs[j + 1]!) / 2;
      filled[i]![j] = normalized.some((r) => cu > r.u0 && cu < rectU1(r) && cv > r.v0 && cv < rectV1(r));
    }
  }
  const raw: { axis: 'u' | 'v'; fixed: number; start: number; end: number; outward: -1 | 1 }[] = [];
  // 水平边界（沿 u）：位于每个 v 坐标，比较上下两行占用。
  for (let j = 0; j <= nv; j += 1) {
    for (let i = 0; i < nu; i += 1) {
      const below = j > 0 && filled[i]![j - 1]!;
      const above = j < nv && filled[i]![j]!;
      if (below === above) continue;
      // 占用在下方 → 外法向 +v；占用在上方（空在下）→ 外法向 -v。
      raw.push({ axis: 'u', fixed: vs[j]!, start: us[i]!, end: us[i + 1]!, outward: below ? 1 : -1 });
    }
  }
  // 竖直边界（沿 v）：位于每个 u 坐标，比较左右两列占用。
  for (let i = 0; i <= nu; i += 1) {
    for (let j = 0; j < nv; j += 1) {
      const left = i > 0 && filled[i - 1]![j]!;
      const right = i < nu && filled[i]![j]!;
      if (left === right) continue;
      // 占用在左侧 → 外法向 +u；占用在右侧（左侧为空）→ 外法向 -u。
      raw.push({ axis: 'v', fixed: us[i]!, start: vs[j]!, end: vs[j + 1]!, outward: left ? 1 : -1 });
    }
  }
  const merged = mergeCollinearEdges(raw);
  return merged.map((edge, index) => ({
    ...edge,
    id: `${idPrefix}.${edge.axis}${edge.outward > 0 ? '+' : '-'}.${index}`,
  }));
}

function mergeCollinearEdges(
  raw: readonly { axis: 'u' | 'v'; fixed: number; start: number; end: number; outward: -1 | 1 }[],
): { axis: 'u' | 'v'; fixed: number; start: number; end: number; outward: -1 | 1 }[] {
  const groups = new Map<string, { axis: 'u' | 'v'; fixed: number; outward: -1 | 1; spans: { start: number; end: number }[] }>();
  for (const e of raw) {
    const key = `${e.axis}|${e.fixed.toFixed(6)}|${e.outward}`;
    const g = groups.get(key) ?? { axis: e.axis, fixed: e.fixed, outward: e.outward, spans: [] };
    g.spans.push({ start: e.start, end: e.end });
    groups.set(key, g);
  }
  const out: { axis: 'u' | 'v'; fixed: number; start: number; end: number; outward: -1 | 1 }[] = [];
  for (const g of groups.values()) {
    g.spans.sort((a, b) => a.start - b.start);
    let cur = { ...g.spans[0]! };
    for (let k = 1; k < g.spans.length; k += 1) {
      const next = g.spans[k]!;
      if (next.start <= cur.end + EPS) cur.end = Math.max(cur.end, next.end);
      else {
        out.push({ axis: g.axis, fixed: g.fixed, start: cur.start, end: cur.end, outward: g.outward });
        cur = { ...next };
      }
    }
    out.push({ axis: g.axis, fixed: g.fixed, start: cur.start, end: cur.end, outward: g.outward });
  }
  return out;
}

/** 点是否在矩形集内。 */
export function footprintContains(rects: readonly Rect2[], point: Vec2): boolean {
  return rects.some(
    (r) => point.u >= r.u0 - EPS && point.u <= rectU1(r) + EPS && point.v >= r.v0 - EPS && point.v <= rectV1(r) + EPS,
  );
}

/** 平面相交面积（矩形重叠审计用；不重叠记 0）。 */
export function rectOverlapArea(a: Rect2, b: Rect2): number {
  const ox = Math.min(rectU1(a), rectU1(b)) - Math.max(a.u0, b.u0);
  const oz = Math.min(rectV1(a), rectV1(b)) - Math.max(a.v0, b.v0);
  return ox > 0 && oz > 0 ? ox * oz : 0;
}

export interface PairwiseOverlapAudit {
  readonly pairs: number;
  readonly overlapPairs: number;
}

/**
 * 成对重叠计数审计：遍历所有无序对，重叠面积超过阈值即计一次。
 * 是否同层 / 是否参与审计由调用方在传入前过滤。
 */
export function pairwiseOverlapAudit<T>(
  items: readonly T[],
  rectOf: (item: T) => Rect2,
  options: { readonly threshold?: number } = {},
): PairwiseOverlapAudit {
  const threshold = options.threshold ?? 0.01;
  let pairs = 0;
  let overlapPairs = 0;
  for (let i = 0; i < items.length; i += 1) {
    const a = rectOf(items[i]!);
    for (let j = i + 1; j < items.length; j += 1) {
      pairs += 1;
      if (rectOverlapArea(a, rectOf(items[j]!)) > threshold) overlapPairs += 1;
    }
  }
  return { pairs, overlapPairs };
}

/** 局部正交包围框（u0/u1/v0/v1）。 */
export interface LocalAabb {
  readonly u0: number;
  readonly u1: number;
  readonly v0: number;
  readonly v1: number;
}

/**
 * 定向矩形（中心 + 世界轴对齐占地 w/d）的四角经 `toLocal` 变换后的局部 AABB。
 * 用于把世界坐标摆放的家具 / 构件转进房间局部坐标做越界与重叠检查。
 */
export function orientedRectToLocalAabb(
  center: { readonly x: number; readonly z: number },
  footprint: readonly [number, number],
  toLocal: (point: { readonly x: number; readonly z: number }) => { readonly u: number; readonly v: number },
): LocalAabb {
  const halfW = footprint[0] / 2;
  const halfD = footprint[1] / 2;
  const corners = [
    { x: center.x - halfW, z: center.z - halfD },
    { x: center.x + halfW, z: center.z - halfD },
    { x: center.x - halfW, z: center.z + halfD },
    { x: center.x + halfW, z: center.z + halfD },
  ].map(toLocal);
  return {
    u0: Math.min(...corners.map((corner) => corner.u)),
    u1: Math.max(...corners.map((corner) => corner.u)),
    v0: Math.min(...corners.map((corner) => corner.v)),
    v1: Math.max(...corners.map((corner) => corner.v)),
  };
}

/** 两个局部正交包围框的相交面积。 */
export function localAabbOverlapArea(a: LocalAabb, b: LocalAabb): number {
  const ou = Math.min(a.u1, b.u1) - Math.max(a.u0, b.u0);
  const ov = Math.min(a.v1, b.v1) - Math.max(a.v0, b.v0);
  return ou > 0 && ov > 0 ? ou * ov : 0;
}
