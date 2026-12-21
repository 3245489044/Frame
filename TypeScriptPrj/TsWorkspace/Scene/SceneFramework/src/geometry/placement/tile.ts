/**
 * 几何内核 · 精确覆盖铺排（算法 A，P0 通用算法原语）。
 *
 * 取代"按开间中心摆一块"的旧口径：沿长度铺件一律按**件实际尺寸**求数量，
 * 余量走统一决策树（压缝 / 限幅拉伸 / 对称留缝 / 单件越界），超限显式上报缺口。
 *
 * 纯函数、零 THREE、零随机。所有坐标为标量区间（米）。
 */

export interface Interval {
  readonly s0: number;
  readonly s1: number;
}

export type TileFit = 'overlap' | 'stretch';

export interface TilePolicy {
  /** 默认 'overlap'：只允许压缝/轻微压缩，不拉伸；'stretch' 允许限幅拉伸填满。 */
  readonly fit?: TileFit;
  /** 单件允许的压缝/压缩容差（米），默认 0.06（与贴接容差同口径）。 */
  readonly overlapTol?: number;
  /** 拉伸上限（相对件尺寸的比例），默认 0.12。 */
  readonly stretchTol?: number;
  /** 留缝模式下的对齐方式，默认 'center'（对称分摊到两端）；'spread' 把缝均摊到相邻件之间（两端齐边）。 */
  readonly align?: 'start' | 'center' | 'end' | 'spread';
  /** 屋面分道搭接时每道沿坡面法线的抬升（米），缺省 0.02（与 `CONTACT_DEFAULTS.lapLiftMeters` 同口径）。 */
  readonly lapLiftMeters?: number;
}

export type TileMode = 'empty' | 'exact' | 'overlap' | 'stretch' | 'gap' | 'overhang';

export interface ResidualDecision {
  readonly count: number;
  readonly mode: TileMode;
  /** 每件沿铺排轴的缩放系数（只允许沿铺排轴，禁止竖向拉伸）。 */
  readonly scale: number;
  /** span − count × piece × scale；gap 时为正（露出长度），overhang 时为负。 */
  readonly residual: number;
}

const EPS = 1e-9;

/**
 * 残余量决策树（算法 26）：
 * 1. 数量先取 `round(span / piece)`；
 * 2. 单件差 ≤ overlapTol → exact / overlap（均分压缩）；
 * 3. 差为负（需拉长）→ fit='stretch' 且 ≤ stretchTol → stretch；否则退一件留缝；
 * 4. 压缝超限 → 退一件后走拉伸或留缝；
 * 5. 退无可退（1 件仍放不下）→ overhang，显式上报不静默缩放。
 */
export function resolveResidual(span: number, piece: number, policy: TilePolicy = {}): ResidualDecision {
  if (span <= EPS || piece <= EPS) return { count: 0, mode: 'empty', scale: 1, residual: Math.max(0, span) };
  const fit = policy.fit ?? 'overlap';
  const overlapTol = policy.overlapTol ?? 0.06;
  const stretchTol = policy.stretchTol ?? 0.12;

  let count = Math.max(1, Math.round(span / piece));
  for (let attempt = 0; attempt < 2; attempt += 1) {
    const scale = span / (count * piece);
    const delta = piece - span / count; // 每件需要压缩（正）或拉伸（负）的绝对值
    if (Math.abs(delta) <= overlapTol + EPS) {
      const mode: TileMode = Math.abs(scale - 1) <= EPS ? 'exact' : 'overlap';
      return { count, mode, scale, residual: 0 };
    }
    if (delta < 0) {
      const need = scale - 1;
      if (fit === 'stretch' && need <= stretchTol + EPS) {
        return { count, mode: 'stretch', scale, residual: 0 };
      }
      return { count, mode: 'gap', scale: 1, residual: span - count * piece };
    }
    // delta > overlapTol：压缝过多，退一件再试。
    if (count > 1) {
      count -= 1;
      continue;
    }
    return { count: 1, mode: 'overhang', scale: 1, residual: span - piece };
  }
  return { count, mode: 'exact', scale: span / (count * piece), residual: 0 };
}

export interface TileSpanResult {
  /** 相对区间起点 0 的件中心坐标。 */
  readonly centers: readonly number[];
  readonly scales: readonly number[];
  readonly count: number;
  readonly mode: TileMode;
  /** 未覆盖的区间（相对 0 的局部坐标；exact/overlap/stretch 为空）。 */
  readonly gaps: readonly Interval[];
  /**
   * 出口必须消费缩放（mode 为 overlap / stretch）才允许落件（I-C1 No Silent Outlet）。
   * 出口不支持缩放时不得静默丢弃 scales，应改走 gap 分支并交给 `contactAudit` 报 gap-excess。
   */
  readonly requiresFit: boolean;
}

/** 区间 [0, span] 内按件宽精确铺排。 */
export function tileSpan(span: number, piece: number, policy: TilePolicy = {}): TileSpanResult {
  const decision = resolveResidual(span, piece, policy);
  if (decision.mode === 'empty') return { centers: [], scales: [], count: 0, mode: 'empty', gaps: [], requiresFit: false };
  const needsFit = decision.mode === 'overlap' || decision.mode === 'stretch';
  const { count, scale } = decision;
  const centers: number[] = [];
  if (decision.mode === 'gap' || decision.mode === 'overhang') {
    const occupied = count * piece * scale;
    const align = policy.align ?? 'center';
    if (align === 'spread' && decision.mode === 'gap' && count > 1) {
      // 两端齐边：中心落在等分格心，剩余缝量均摊到相邻件之间的 count−1 道缝。
      const cell = span / count;
      for (let i = 0; i < count; i += 1) centers.push((i + 0.5) * cell);
      const jointGap = (span - occupied) / (count - 1);
      const gaps: Interval[] = [];
      if (jointGap > EPS) {
        for (let i = 1; i < count; i += 1) {
          const joint = i * cell;
          gaps.push({ s0: joint - jointGap / 2, s1: joint + jointGap / 2 });
        }
      }
      return { centers, scales: Array.from({ length: count }, () => scale), count, mode: decision.mode, gaps, requiresFit: needsFit };
    }
    const slack = span - occupied;
    const offset = align === 'start' ? 0 : align === 'end' ? slack : align === 'spread' ? slack / 2 : slack / 2;
    for (let i = 0; i < count; i += 1) centers.push(offset + (i + 0.5) * piece);
    const gaps: Interval[] = [];
    if (slack > EPS && decision.mode === 'gap') {
      if (offset > EPS) gaps.push({ s0: 0, s1: offset });
      const tail = offset + occupied;
      if (span - tail > EPS) gaps.push({ s0: tail, s1: span });
    }
    return {
      centers,
      scales: Array.from({ length: count }, () => scale),
      count,
      mode: decision.mode,
      gaps,
      requiresFit: needsFit,
    };
  }
  const cell = span / count;
  for (let i = 0; i < count; i += 1) centers.push((i + 0.5) * cell);
  return { centers, scales: Array.from({ length: count }, () => scale), count, mode: decision.mode, gaps: [], requiresFit: needsFit };
}

/** 区间代数：从 [s0,s1] 中扣除 blocked，返回升序可用段。 */
export function subtractIntervals(span: Interval, blocked: readonly Interval[]): Interval[] {
  const lo = span.s0;
  const hi = Math.max(lo, span.s1);
  if (hi - lo <= EPS) return [];
  const cuts = blocked
    .map((b) => ({ s0: Math.max(lo, Math.min(b.s0, b.s1)), s1: Math.min(hi, Math.max(b.s0, b.s1)) }))
    .filter((b) => b.s1 - b.s0 > EPS)
    .sort((a, b) => a.s0 - b.s0);
  const free: Interval[] = [];
  let cursor = lo;
  for (const cut of cuts) {
    if (cut.s0 > cursor + EPS) free.push({ s0: cursor, s1: cut.s0 });
    cursor = Math.max(cursor, cut.s1);
  }
  if (hi > cursor + EPS) free.push({ s0: cursor, s1: hi });
  return free;
}

/** 区间并集（合并重叠/相邻）。 */
export function mergeIntervals(list: readonly Interval[]): Interval[] {
  const sorted = list.filter((i) => i.s1 - i.s0 > EPS).sort((a, b) => a.s0 - b.s0);
  const out: Interval[] = [];
  for (const item of sorted) {
    const last = out[out.length - 1];
    if (last && item.s0 <= last.s1 + EPS) out[out.length - 1] = { s0: last.s0, s1: Math.max(last.s1, item.s1) };
    else out.push({ ...item });
  }
  return out;
}

export interface TileBlockedResult {
  readonly centers: readonly number[];
  readonly scales: readonly number[];
  readonly gaps: readonly Interval[];
  readonly covered: readonly Interval[];
  readonly coverage: number;
  /** 任一可用段需要缩放出口（见 `TileSpanResult.requiresFit`）。 */
  readonly requiresFit: boolean;
}

/** 带禁区（洞口 / 角柱）的区间铺排：先扣禁区，再对每段可用区间独立 `tileSpan`。 */
export function tileSpanBlocked(
  span: Interval,
  blocked: readonly Interval[],
  piece: number,
  policy: TilePolicy = {},
): TileBlockedResult {
  const free = subtractIntervals(span, blocked);
  const centers: number[] = [];
  const scales: number[] = [];
  const gaps: Interval[] = [];
  const covered: Interval[] = [];
  let requiresFit = false;
  for (const seg of free) {
    const len = seg.s1 - seg.s0;
    const res = tileSpan(len, piece, policy);
    if (res.requiresFit) requiresFit = true;
    for (let i = 0; i < res.count; i += 1) {
      centers.push(seg.s0 + res.centers[i]!);
      scales.push(res.scales[i]!);
    }
    for (const g of res.gaps) gaps.push({ s0: seg.s0 + g.s0, s1: seg.s0 + g.s1 });
    const spanCovered = res.count * piece * (res.scales[0] ?? 1);
    covered.push({ s0: seg.s0, s1: seg.s0 + Math.min(len, spanCovered) });
  }
  const total = Math.max(0, span.s1 - span.s0);
  const blockedLen = mergeIntervals(blocked.map((b) => ({ s0: Math.max(span.s0, Math.min(b.s0, b.s1)), s1: Math.min(span.s1, Math.max(b.s0, b.s1)) })))
    .reduce((sum, b) => sum + Math.max(0, b.s1 - b.s0), 0);
  const effective = total - blockedLen;
  const coveredLen = covered.reduce((sum, c) => sum + Math.max(0, c.s1 - c.s0), 0);
  return {
    centers,
    scales,
    gaps,
    covered: mergeIntervals(covered),
    coverage: effective <= EPS ? 1 : Math.min(1, coveredLen / effective),
    requiresFit,
  };
}

/** 覆盖审计（算法 28）：返回区间内未被节点覆盖的缺口。 */
export function coverageCheck1D(
  span: Interval,
  nodes: readonly { readonly center: number; readonly scale?: number }[],
  piece: number,
): Interval[] {
  const covered = mergeIntervals(
    nodes.map((n) => {
      const half = (piece * (n.scale ?? 1)) / 2;
      return { s0: n.center - half, s1: n.center + half };
    }),
  );
  return subtractIntervals(span, covered);
}

export interface Tile2DNode {
  readonly u: number;
  readonly v: number;
  readonly scaleU: number;
  readonly scaleV: number;
  readonly i: number;
  readonly j: number;
  /** 该行/列是否需要缩放出口（消费 `scaleU` / `scaleV`）。 */
  readonly requiresFitU: boolean;
  readonly requiresFitV: boolean;
}

/** 矩形面内二维铺排（算法 19）：两轴分别走 `tileSpan`，行列交叉产出节点。 */
export function tile2D(
  rect: { readonly u0: number; readonly v0: number; readonly w: number; readonly d: number },
  pieceW: number,
  pieceD: number,
  policy: TilePolicy = {},
): readonly Tile2DNode[] {
  const alongU = tileSpan(rect.w, pieceW, policy);
  const alongV = tileSpan(rect.d, pieceD, policy);
  const nodes: Tile2DNode[] = [];
  if (alongU.count === 0 || alongV.count === 0) return nodes;
  for (let j = 0; j < alongV.count; j += 1) {
    for (let i = 0; i < alongU.count; i += 1) {
      nodes.push({
        u: rect.u0 + alongU.centers[i]!,
        v: rect.v0 + alongV.centers[j]!,
        scaleU: alongU.scales[i]!,
        scaleV: alongV.scales[j]!,
        i,
        j,
        requiresFitU: alongU.requiresFit,
        requiresFitV: alongV.requiresFit,
      });
    }
  }
  return nodes;
}

export interface PolylineNode {
  readonly s: number;
  readonly u: number;
  readonly v: number;
  readonly yaw: number;
  readonly scale: number;
}

/**
 * 沿折线连续铺件（算法 21）：按累计弧长推进 `tileSpan`，拐点处自动换向。
 * 折线按点序列给出；每段独立铺排，段端剩余量对称分摊（不留角部空洞）。
 */
export function tileAlongPolyline(
  points: readonly { readonly u: number; readonly v: number }[],
  piece: number,
  policy: TilePolicy = {},
): readonly PolylineNode[] {
  if (points.length < 2) return [];
  const nodes: PolylineNode[] = [];
  for (let k = 0; k < points.length - 1; k += 1) {
    const a = points[k]!;
    const b = points[k + 1]!;
    const du = b.u - a.u;
    const dv = b.v - a.v;
    const len = Math.hypot(du, dv);
    if (len <= EPS) continue;
    const res = tileSpan(len, piece, policy);
    const yaw = Math.atan2(-dv, du);
    for (let i = 0; i < res.count; i += 1) {
      const s = res.centers[i]!;
      nodes.push({ s, u: a.u + (du * s) / len, v: a.v + (dv * s) / len, yaw, scale: res.scales[i]! });
    }
  }
  return nodes;
}