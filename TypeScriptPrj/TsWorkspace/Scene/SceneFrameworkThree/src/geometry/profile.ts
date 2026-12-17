/**
 * 2D 解析曲线剖面采样：把声明节点（line / quadratic / cubic / arc / ellipse）采样为离散
 * 2D 点列，并与既有折线 profile 合并；相邻重合点去重，避免挤出侧壁零面积三角形。
 *
 * 纯几何采样，不绑定具体武器 id / 模块名；曲线段按 `segments` 采样，高曲率段在求值侧
 * 由调用方传入段数。输出保持声明顺序，闭合由挤出 / 放样算子负责。
 */

import type { P2 } from "./solid.js";

export type { P2 };

/** 与声明 ProfileNode 对齐的运行时形状（契约字段名由适配层解释）。 */
export interface RuntimeProfileNode {
  readonly kind: string;
  readonly to?: readonly [number, number];
  readonly control?: readonly [number, number];
  readonly c1?: readonly [number, number];
  readonly c2?: readonly [number, number];
  readonly center?: readonly [number, number];
  readonly radius?: number;
  readonly rx?: number;
  readonly ry?: number;
  readonly from?: number;
  readonly sweepTo?: number;
}

function isFinitePair(p: unknown): p is readonly [number, number] {
  return Array.isArray(p) && p.length === 2 && Number.isFinite(p[0]) && Number.isFinite(p[1]);
}

/** 单条曲线段采样为点列；不含起点（起点由上一段 / 折线尾提供）。 */
function sampleNode(node: RuntimeProfileNode, segments: number): P2[] {
  const segs = Math.max(2, Math.round(segments));
  switch (node.kind) {
    case 'line': {
      if (!isFinitePair(node.to)) throw new Error('[profile] line 节点缺少 to');
      return [[node.to[0], node.to[1]]];
    }
    case 'quadratic': {
      if (!isFinitePair(node.control) || !isFinitePair(node.to)) {
        throw new Error('[profile] quadratic 节点缺少 control/to');
      }
      const out: P2[] = [];
      for (let i = 1; i <= segs; i++) {
        const t = i / segs;
        const u = 1 - t;
        out.push([
          u * u * 0 + 2 * u * t * node.control[0] + t * t * node.to[0],
          u * u * 0 + 2 * u * t * node.control[1] + t * t * node.to[1],
        ]);
      }
      return out;
    }
    case 'cubic': {
      if (!isFinitePair(node.c1) || !isFinitePair(node.c2) || !isFinitePair(node.to)) {
        throw new Error('[profile] cubic 节点缺少 c1/c2/to');
      }
      const out: P2[] = [];
      for (let i = 1; i <= segs; i++) {
        const t = i / segs;
        const u = 1 - t;
        const a = u * u * u;
        const b = 3 * u * u * t;
        const c = 3 * u * t * t;
        const d = t * t * t;
        out.push([
          a * 0 + b * node.c1[0] + c * node.c2[0] + d * node.to[0],
          a * 0 + b * node.c1[1] + c * node.c2[1] + d * node.to[1],
        ]);
      }
      return out;
    }
    case 'arc': {
      const cx = node.center?.[0] ?? 0;
      const cy = node.center?.[1] ?? 0;
      const r = Number.isFinite(node.radius) ? node.radius! : 0;
      const from = Number.isFinite(node.from) ? node.from! : 0;
      const to = Number.isFinite(node.sweepTo) ? node.sweepTo! : 0;
      if (r <= 1e-6) throw new Error('[profile] arc radius 需 > 0');
      return sampleEllipse(cx, cy, r, r, from, to, segs);
    }
    case 'ellipse': {
      const cx = node.center?.[0] ?? 0;
      const cy = node.center?.[1] ?? 0;
      const rx = Number.isFinite(node.rx) ? node.rx! : 0;
      const ry = Number.isFinite(node.ry) ? node.ry! : 0;
      const from = Number.isFinite(node.from) ? node.from! : 0;
      const to = Number.isFinite(node.sweepTo) ? node.sweepTo! : 0;
      if (rx <= 1e-6 || ry <= 1e-6) throw new Error('[profile] ellipse rx/ry 需 > 0');
      return sampleEllipse(cx, cy, rx, ry, from, to, segs);
    }
    default:
      throw new Error(`[profile] 未登记的曲线节点: ${String(node.kind)}`);
  }
}

function sampleEllipse(
  cx: number, cy: number, rx: number, ry: number, from: number, to: number, segs: number,
): P2[] {
  const sweep = to - from;
  const out: P2[] = [];
  for (let i = 1; i <= segs; i++) {
    const t = from + sweep * (i / segs);
    out.push([cx + Math.cos(t) * rx, cy + Math.sin(t) * ry]);
  }
  return out;
}

/**
 * 把折线 profile + 可选解析曲线节点合并为离散点列。
 * - `profile` 作为初始折线点（含起点）；
 * - `nodes` 从 profile 末点接续采样（首段 line 的起点即折线尾）；
 * - 若未给 profile，则节点首点作为起点。
 */
export function resolveProfilePoints(
  profile: readonly P2[] | undefined,
  nodes: readonly RuntimeProfileNode[] | undefined,
  segments = 6,
): P2[] {
  const out: P2[] = [];
  if (profile && profile.length > 0) {
    for (const p of profile) {
      if (isFinitePair(p)) out.push([p[0], p[1]]);
    }
  }
  if (!nodes || nodes.length === 0) return out;
  for (const node of nodes) {
    for (const pt of sampleNode(node, segments)) out.push(pt);
  }
  // 去重相邻重合点，避免挤出侧壁零面积三角形。
  const dedup: P2[] = [];
  for (const pt of out) {
    const last = dedup[dedup.length - 1];
    if (last && Math.abs(last[0] - pt[0]) < 1e-7 && Math.abs(last[1] - pt[1]) < 1e-7) continue;
    dedup.push(pt);
  }
  return dedup;
}
