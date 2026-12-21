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

import { decomposeRects, footprintBounds, rectU1, rectV1, rectsOverlap, subtractRects, type Rect2 } from './rect.js';

const EPS = 1e-9;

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

/** R5：两两区域矩形投影是否相交（用于 `region-overlap` 致命审计；由 `auditRoofRegions` 委托，保留旧导出）。 */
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

// ───────────────────────────── R5：屋面轮廓 + 缝规则 ─────────────────────────────

/** 轮廓顶点（米；区域局部坐标）。 */
export interface OutlinePoint {
  readonly u: number;
  readonly v: number;
}

/**
 * 屋面平面轮廓（R5 真源）：外环 + 洞环（直角多边形）。
 * `rings[0]` 为外环（逆时针，内部在左），其余为洞环（顺时针）；`bounds` 为外接矩形。
 * `rects` 分解降级为轮廓的派生读数（供尚未升级的逐矩形求解器消费）。
 */
export interface RoofOutline {
  readonly rings: readonly (readonly OutlinePoint[])[]; // 外环 + 洞环（直角多边形，单位米）
  readonly bounds: Rect2;
  /** 派生只读：外轮廓的轴对齐最大矩形分解（与 rings 并集相同）。 */
  readonly rects: readonly Rect2[];
}

/** 坐标压缩网格：返回唯一的 u / v 坐标与每格是否被矩形并集覆盖（按格心判定）。 */
function compressedFill(rects: readonly Rect2[]): { us: number[]; vs: number[]; filled: boolean[][]; nu: number; nv: number } {
  const valid = rects.filter((r) => r.w > EPS && r.d > EPS);
  const us = [...new Set(valid.flatMap((r) => [r.u0, rectU1(r)]))].sort((a, b) => a - b);
  const vs = [...new Set(valid.flatMap((r) => [r.v0, rectV1(r)]))].sort((a, b) => a - b);
  const nu = Math.max(0, us.length - 1);
  const nv = Math.max(0, vs.length - 1);
  const filled: boolean[][] = Array.from({ length: nu }, () => Array<boolean>(nv).fill(false));
  for (let i = 0; i < nu; i += 1) {
    const cu = (us[i]! + us[i + 1]!) / 2;
    for (let j = 0; j < nv; j += 1) {
      const cv = (vs[j]! + vs[j + 1]!) / 2;
      filled[i]![j] = valid.some((r) => cu > r.u0 && cu < rectU1(r) && cv > r.v0 && cv < rectV1(r));
    }
  }
  return { us, vs, filled, nu, nv };
}

/** 矩形集并集 → 轮廓（外环 + 洞环）。空集返回 null。 */
export function rectsToOutline(rects: readonly Rect2[]): RoofOutline | null {
  const normalized = decomposeRects(rects);
  if (normalized.length === 0) return null;
  const bounds = footprintBounds(normalized)!;
  const { us, vs, filled, nu, nv } = compressedFill(normalized);
  type Edge = { a: OutlinePoint; b: OutlinePoint };
  const edges: Edge[] = [];
  const pt = (u: number, v: number): OutlinePoint => ({ u, v });
  for (let i = 0; i < nu; i += 1) {
    for (let j = 0; j < nv; j += 1) {
      if (!filled[i]![j]) continue;
      // 每条边界边按「内部在左」取向：外环逆时针，洞环顺时针。
      if (j === 0 || !filled[i]![j - 1]) edges.push({ a: pt(us[i]!, vs[j]!), b: pt(us[i + 1]!, vs[j]!) });
      if (i === nu - 1 || !filled[i + 1]![j]) edges.push({ a: pt(us[i + 1]!, vs[j]!), b: pt(us[i + 1]!, vs[j + 1]!) });
      if (j === nv - 1 || !filled[i]![j + 1]) edges.push({ a: pt(us[i + 1]!, vs[j + 1]!), b: pt(us[i]!, vs[j + 1]!) });
      if (i === 0 || !filled[i - 1]![j]) edges.push({ a: pt(us[i]!, vs[j + 1]!), b: pt(us[i]!, vs[j]!) });
    }
  }
  const key = (p: OutlinePoint): string => `${p.u.toFixed(6)}|${p.v.toFixed(6)}`;
  const byStart = new Map<string, Edge[]>();
  for (const e of edges) {
    const list = byStart.get(key(e.a)) ?? [];
    list.push(e);
    byStart.set(key(e.a), list);
  }
  const used = new Set<Edge>();
  const rawRings: OutlinePoint[][] = [];
  for (const startEdge of edges) {
    if (used.has(startEdge)) continue;
    const ring: OutlinePoint[] = [];
    let cur: Edge | undefined = startEdge;
    let guard = 0;
    while (cur && !used.has(cur) && guard <= edges.length + 1) {
      used.add(cur);
      ring.push(cur.a);
      const nextList: Edge[] = byStart.get(key(cur.b)) ?? [];
      cur = nextList.find((candidate: Edge) => !used.has(candidate));
      guard += 1;
    }
    if (ring.length >= 4) rawRings.push(collapseCollinear(ring));
  }
  const areaOf = (ring: readonly OutlinePoint[]): number => {
    let s = 0;
    for (let k = 0; k < ring.length; k += 1) {
      const p = ring[k]!;
      const q = ring[(k + 1) % ring.length]!;
      s += p.u * q.v - q.u * p.v;
    }
    return s / 2;
  };
  const sorted = rawRings.sort((a, b) => Math.abs(areaOf(b)) - Math.abs(areaOf(a)));
  return { rings: sorted, bounds, rects: normalized };
}

/** 去掉环上的共线中间点（同方向连续边合并为两端点）。 */
function collapseCollinear(ring: readonly OutlinePoint[]): OutlinePoint[] {
  const out: OutlinePoint[] = [];
  const n = ring.length;
  for (let k = 0; k < n; k += 1) {
    const prev = ring[(k - 1 + n) % n]!;
    const cur = ring[k]!;
    const next = ring[(k + 1) % n]!;
    const horizontal = Math.abs(prev.v - cur.v) < EPS && Math.abs(cur.v - next.v) < EPS;
    const vertical = Math.abs(prev.u - cur.u) < EPS && Math.abs(cur.u - next.u) < EPS;
    if (!horizontal && !vertical) out.push(cur);
  }
  return out;
}

/** 点在轮廓内（奇偶规则，环上点视为在内）。 */
export function outlineContains(outline: RoofOutline, point: OutlinePoint): boolean {
  let inside = false;
  for (const ring of outline.rings) {
    for (let i = 0, j = ring.length - 1; i < ring.length; j = i, i += 1) {
      const a = ring[i]!;
      const b = ring[j]!;
      const straddle = a.v > point.v !== b.v > point.v;
      const cross = straddle ? ((b.u - a.u) * (point.v - a.v)) / (b.v - a.v) + a.u : 0;
      if (straddle && point.u < cross) inside = !inside;
    }
  }
  return inside;
}

/**
 * 轮廓最小带宽（米）：坐标压缩网格上，沿 u / 沿 v 的每个连续实心段长度取最小。
 * 矩形 = min(w, d)；L 形 = 臂厚；回字形 = 环厚与洞宽中较小者；单调轮廓 = 最窄横截面。
 * 用于窄条守卫：`minWidth < 2 × 坡板进深` 的条带不得单独起举折分段（整顶降级直线坡）。
 */
export function outlineMinWidth(outline: RoofOutline): number {
  const pts = outline.rings.flat();
  const us = [...new Set(pts.map((p) => p.u))].sort((a, b) => a - b);
  const vs = [...new Set(pts.map((p) => p.v))].sort((a, b) => a - b);
  const nu = Math.max(0, us.length - 1);
  const nv = Math.max(0, vs.length - 1);
  if (nu === 0 || nv === 0) return 0;
  const filled: boolean[][] = Array.from({ length: nu }, () => Array<boolean>(nv).fill(false));
  for (let i = 0; i < nu; i += 1) {
    for (let j = 0; j < nv; j += 1) {
      filled[i]![j] = outlineContains(outline, { u: (us[i]! + us[i + 1]!) / 2, v: (vs[j]! + vs[j + 1]!) / 2 });
    }
  }
  let min = Infinity;
  // 沿 u 的连续段（每一行 v 带）。
  for (let j = 0; j < nv; j += 1) {
    let run = 0;
    for (let i = 0; i < nu; i += 1) {
      if (filled[i]![j]) run += us[i + 1]! - us[i]!;
      else {
        if (run > EPS) min = Math.min(min, run);
        run = 0;
      }
    }
    if (run > EPS) min = Math.min(min, run);
  }
  // 沿 v 的连续段（每一列 u 带）。
  for (let i = 0; i < nu; i += 1) {
    let run = 0;
    for (let j = 0; j < nv; j += 1) {
      if (filled[i]![j]) run += vs[j + 1]! - vs[j]!;
      else {
        if (run > EPS) min = Math.min(min, run);
        run = 0;
      }
    }
    if (run > EPS) min = Math.min(min, run);
  }
  return Number.isFinite(min) ? min : 0;
}

/** 同区相邻矩形的共享边（seam）：两矩形的共线边界重合段（不含仅点接触）。 */
export interface RoofSeam {
  /** 共享边方向：`'u'` = 水平边（v = fixed）；`'v'` = 竖直边（u = fixed）。 */
  readonly edgeAxis: 'u' | 'v';
  readonly fixed: number;
  readonly start: number;
  readonly end: number;
  /** 共享边两侧的矩形下标（对应 `region.rects`）。 */
  readonly a: number;
  readonly b: number;
}

/** 计算同区矩形两两之间的共享边（seam）。 */
export function seamsOf(rects: readonly Rect2[]): readonly RoofSeam[] {
  const out: RoofSeam[] = [];
  for (let a = 0; a < rects.length; a += 1) {
    for (let b = a + 1; b < rects.length; b += 1) {
      const ra = rects[a]!;
      const rb = rects[b]!;
      const verticalPairs: [number, number][] = [
        [rectU1(ra), rb.u0],
        [ra.u0, rectU1(rb)],
      ];
      for (const [uA, uB] of verticalPairs) {
        if (Math.abs(uA - uB) > EPS) continue;
        const s = Math.max(ra.v0, rb.v0);
        const e = Math.min(rectV1(ra), rectV1(rb));
        if (e - s > EPS) out.push({ edgeAxis: 'v', fixed: uA, start: s, end: e, a, b });
      }
      const horizontalPairs: [number, number][] = [
        [rectV1(ra), rb.v0],
        [ra.v0, rectV1(rb)],
      ];
      for (const [vA, vB] of horizontalPairs) {
        if (Math.abs(vA - vB) > EPS) continue;
        const s = Math.max(ra.u0, rb.u0);
        const e = Math.min(rectU1(ra), rectU1(rb));
        if (e - s > EPS) out.push({ edgeAxis: 'u', fixed: vA, start: s, end: e, a, b });
      }
    }
  }
  return out;
}

/** R5 区域审计读数（替代单纯跨区重叠检查）。 */
export interface RoofRegionAudit {
  /** 跨区矩形投影重叠（致命）。 */
  readonly overlaps: readonly { readonly a: string; readonly b: string }[];
  /** 区内窄条 / 退化轮廓（`minWidth < narrowBelow`；`narrowBelow ≤ 0` 时为空）。 */
  readonly narrow: readonly { readonly regionId: string; readonly minWidth: number }[];
  /** 每区共享边（seam）条数：> 0 表示该区是多个矩形拼成的复合轮廓。 */
  readonly seams: readonly { readonly regionId: string; readonly count: number }[];
}

/**
 * R5：屋面区域审计 —— 跨区重叠（既有 `roofRegionOverlaps`）+ 区内窄条 / 退化轮廓 + 缝（seam）统计。
 * @param regions 归一后的屋面区域
 * @param options.narrowBelow 窄条阈值（米）；缺省 0 只统计不告警
 */
export function auditRoofRegions(
  regions: readonly RoofRegion[],
  options: { readonly narrowBelow?: number } = {},
): RoofRegionAudit {
  const narrowBelow = options.narrowBelow ?? 0;
  const overlaps = roofRegionOverlaps(regions);
  const narrow: { regionId: string; minWidth: number }[] = [];
  const seams: { regionId: string; count: number }[] = [];
  for (const region of regions) {
    const outline = rectsToOutline(region.rects);
    if (!outline) continue;
    const minWidth = outlineMinWidth(outline);
    if (narrowBelow > 0 && minWidth < narrowBelow - EPS) narrow.push({ regionId: region.id, minWidth });
    const count = seamsOf(region.rects).length;
    if (count > 0) seams.push({ regionId: region.id, count });
  }
  return { overlaps, narrow, seams };
}