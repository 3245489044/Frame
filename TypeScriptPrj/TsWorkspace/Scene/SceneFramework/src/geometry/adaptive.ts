/**
 * 自适应细分策略 —— 引擎无关纯计算。
 *
 * 现状（均匀重采样）：脊线/母线一律按 `refine` 倍数加密，平面段与折角段同密度，
 * 平坦区浪费三角、角筋区又可能不够圆。这里把「每段该放几个采样站」拆成纯计算策略：
 * 按相邻控制点的转折角分配站数——方向几乎不变的段降到基础站数，折角/曲率大的段加密到上限。
 *
 * 纯计算层只出站数方案与三角数估算，不创建 THREE 对象；适配器（sweep/lathe）拿方案
 * 去重采样，曲面仍走解析式生成，保留解析法线优势。
 *
 * 两个入口共用同一套站数分配规则：
 * - `planRefinement`：开放折线（脊线 / 母线）。
 * - `planSectionRefinement`：闭合截面（lathe / 扫掠截面环），首尾相邻段参与转折角计算。
 */

export interface RefinementOptions {
  /** 每段基础站数（平坦段），≥1。 */
  readonly baseStations?: number;
  /** 单段站数上限（折角段），≥baseStations。 */
  readonly maxStations?: number;
  /** 转折角阈值（弧度）：低于该角按平坦处理，高于则按夹角线性加密。 */
  readonly angleThreshold?: number;
  /** 截面边数（用于估算三角数）；不传只出站数，三角数为 null。 */
  readonly sides?: number;
}

export interface RefinementPlan {
  /** 每段（相邻控制点之间）分配的站数。 */
  readonly perSegment: readonly number[];
  /** 重采样后控制站总数（含首尾）。 */
  readonly totalStations: number;
  /** 相邻段平均转折角（弧度）。 */
  readonly meanTurnAngle: number;
  /** 估算三角数（沿截面 sides 扫过 totalStations）；未给 sides 时为 null。 */
  readonly estimatedTriangles: number | null;
}

const DEG = Math.PI / 180;

/** 闭合截面细分选项：站数分配参数与开放折线一致，只多一个环闭合开关。 */
export interface SectionRefinementOptions extends RefinementOptions {
  /** 是否按闭合环分配（末段回到首点，首尾相邻参与转折角）；默认 true。 */
  readonly closed?: boolean;
}

import { GEOM_EPS, NORMALIZE_EPS } from "../math/num.js";

/** 判定环首末点为同一位置的容差（与锚点同单位，绝对容差）。 */
const RING_EPS = GEOM_EPS;

function sub(a: readonly number[], b: readonly number[]): number[] {
  return a.map((x, i) => x - (b[i] as number));
}

function dot(a: readonly number[], b: readonly number[]): number {
  return a.reduce((sum, x, i) => sum + x * (b[i] as number), 0);
}

function norm(a: readonly number[]): number {
  return Math.sqrt(a.reduce((sum, x) => sum + x * x, 0));
}

/** 相邻两边在公共点处的转折角（弧度，0 = 共线平直）。 */
function turnAngle(prev: readonly number[], curr: readonly number[], next: readonly number[]): number {
  const e1 = sub(curr, prev);
  const e2 = sub(next, curr);
  const n1 = norm(e1);
  const n2 = norm(e2);
  if (n1 < NORMALIZE_EPS || n2 < NORMALIZE_EPS) return 0;
  const cos = Math.min(1, Math.max(-1, dot(e1, e2) / (n1 * n2)));
  return Math.acos(cos);
}

/**
 * 站数分配规则（唯一实现）：夹角 0 → base；达到/超过阈值 → max；中间线性插值取整。
 * `planRefinement` 与 `planSectionRefinement` 共用，避免两处口径漂移。
 */
function allocateStations(angle: number, base: number, max: number, threshold: number): number {
  const t = Math.min(1, angle / threshold);
  return Math.round(base + (max - base) * t);
}

/** 归一化细分参数：base ≥ 1、max ≥ base、阈值 ≥ 1e-3（弧度）。 */
function resolveOptions(options: RefinementOptions): { base: number; max: number; threshold: number } {
  const base = Math.max(1, Math.round(options.baseStations ?? 1));
  const max = Math.max(base, Math.round(options.maxStations ?? 4));
  const threshold = Math.max(1e-3, options.angleThreshold ?? 30 * DEG);
  return { base, max, threshold };
}

/**
 * 按转折角为每段分配站数。
 *
 * 站数在 [base, max] 之间：夹角 0 → base；达到/超过阈值 → max；中间线性插值取整。
 */
export function planRefinement(
  points: readonly (readonly number[])[],
  options: RefinementOptions = {},
): RefinementPlan {
  const { base, max, threshold } = resolveOptions(options);
  const sides = options.sides;

  if (points.length < 2) {
    return {
      perSegment: [],
      totalStations: points.length,
      meanTurnAngle: 0,
      estimatedTriangles: sides !== undefined ? 0 : null,
    };
  }

  const perSegment: number[] = [];
  let angleSum = 0;
  for (let i = 0; i < points.length - 1; i++) {
    const prev = points[Math.max(0, i - 1)] as readonly number[];
    const curr = points[i] as readonly number[];
    const next = points[Math.min(points.length - 1, i + 1)] as readonly number[];
    const angle = turnAngle(prev, curr, next);
    angleSum += angle;
    perSegment.push(allocateStations(angle, base, max, threshold));
  }

  // 每段 stations 是该段内部的子步数；总控制站 = 1 + Σ(每段子步)。
  const totalStations = 1 + perSegment.reduce((sum, s) => sum + s, 0);
  const meanTurnAngle = angleSum / perSegment.length;
  const estimatedTriangles = sides !== undefined ? totalStations * sides * 2 : null;

  return { perSegment, totalStations, meanTurnAngle, estimatedTriangles };
}

/** 两点在允许维度内逐分量差值都不超过容差。 */
function samePoint(a: readonly number[], b: readonly number[]): boolean {
  const dim = Math.min(a.length, b.length);
  for (let i = 0; i < dim; i++) {
    if (Math.abs((a[i] as number) - (b[i] as number)) > RING_EPS) return false;
  }
  return true;
}

/**
 * 闭合截面（截面环）的站数方案 —— 与 {@link planRefinement} 同一套分配规则。
 *
 * 与开放折线的区别：段数 = 有效点数（末点回到首点），首尾相邻参与转折角计算；
 * 环上没有「额外端点」，因此 `totalStations` = Σ`perSegment`（不再 +1）。
 *
 * 约定：
 * - `closed !== false` 时若末点与首点重合（常见的显式闭合写法），先剔除重复末点，
 *   避免产生一条零长度闭合段；不重合则原样参与闭合。
 * - 有效点 < 3 视为退化环（无法围出截面），只回 `totalStations = 点数`，不出分段方案。
 * - 重复点（零长度边）在转折角里按 0 处理，不产生 NaN；该段取基础站数。
 *
 * 纯计算：不建曲线对象、不改点列；截面样条重采样由 lathe/扫掠适配器消费方案后执行。
 *
 * @param points  截面折线点（任意维数，常见 2D 或 3D）。
 * @param options 站数参数 + 闭合开关；`sides` 给了才估算三角数。
 */
export function planSectionRefinement(
  points: readonly (readonly number[])[],
  options: SectionRefinementOptions = {},
): RefinementPlan {
  const { base, max, threshold } = resolveOptions(options);
  const sides = options.sides;
  const closed = options.closed ?? true;

  // 开放折线与 planRefinement 完全同口径，直接复用。
  if (!closed) return planRefinement(points, options);

  const ring =
    points.length >= 2 && samePoint(points[0] as readonly number[], points[points.length - 1] as readonly number[])
      ? points.slice(0, -1)
      : points;

  const count = ring.length;
  if (count < 3) {
    return {
      perSegment: [],
      totalStations: count,
      meanTurnAngle: 0,
      estimatedTriangles: sides !== undefined ? 0 : null,
    };
  }

  const perSegment: number[] = [];
  let angleSum = 0;
  for (let i = 0; i < count; i++) {
    const prev = ring[(i - 1 + count) % count] as readonly number[];
    const curr = ring[i] as readonly number[];
    const next = ring[(i + 1) % count] as readonly number[];
    const angle = turnAngle(prev, curr, next);
    angleSum += angle;
    perSegment.push(allocateStations(angle, base, max, threshold));
  }

  const totalStations = perSegment.reduce((sum, s) => sum + s, 0);
  const meanTurnAngle = angleSum / count;
  const estimatedTriangles = sides !== undefined ? totalStations * sides * 2 : null;

  return { perSegment, totalStations, meanTurnAngle, estimatedTriangles };
}

/**
 * Catmull-Rom 样条在段内参数 t∈[0,1] 处取值；端点按重复外插（与 sweep/lathe 既有
 * 重采样口径一致）。逐分量插值，不依赖具体维度。
 */
function catmullRom(
  p0: readonly number[],
  p1: readonly number[],
  p2: readonly number[],
  p3: readonly number[],
  t: number,
): number[] {
  const t2 = t * t;
  const t3 = t2 * t;
  const dim = p1.length;
  const out: number[] = [];
  for (let i = 0; i < dim; i++) {
    out.push(
      0.5 *
        (2 * p1[i]! +
          (-p0[i]! + p2[i]!) * t +
          (2 * p0[i]! - 5 * p1[i]! + 4 * p2[i]! - p3[i]!) * t2 +
          (-p0[i]! + 3 * p1[i]! - 3 * p2[i]! + p3[i]!) * t3),
    );
  }
  return out;
}

/**
 * 逐段非均匀加密：每段按 `perSegment[i]` 个子步数在该段内样条插值。
 *
 * 与均匀重采样的区别：各段子步数可不同——平坦段取基础站数，折角段按 `planRefinement`
 * 方案加密；输出站点沿脊线分布不再等密。纯计算，不创建 THREE 对象；端点保持不动。
 *
 * @param points     控制点（任意维数）。
 * @param perSegment 每段子步数；长度短于段数时缺段按 1 处理，小于 1 钳到 1。
 */
export function resampleSegments(
  points: readonly (readonly number[])[],
  perSegment: readonly number[],
): number[][] {
  if (points.length < 2) return points.map((point) => [...point]);

  const count = points.length;
  const at = (index: number): number[] => points[Math.max(0, Math.min(count - 1, index))] as number[];
  const out: number[][] = [];

  for (let i = 0; i < count - 1; i++) {
    const raw = perSegment[i] ?? 1;
    const steps = Math.max(1, Math.round(Number.isFinite(raw) ? raw : 1));
    const p0 = at(i - 1);
    const p1 = at(i);
    const p2 = at(i + 1);
    const p3 = at(i + 2);
    for (let step = 0; step < steps; step++) {
      out.push(catmullRom(p0, p1, p2, p3, step / steps));
    }
  }
  out.push([...at(count - 1)]);
  return out;
}
