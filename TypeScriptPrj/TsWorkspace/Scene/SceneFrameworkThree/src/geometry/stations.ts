/**
 * 站位截面（Profile Station）中性几何内核。
 *
 * 与具体武器 / 槽位 / 形制无关：站位是一条沿骨架参数 t∈[0,1] 排布的二维截面，
 * 由半宽、上下边界、倒角、截面形状与可选扭转 / 偏移 / 缩放描述。本模块是截面放样
 * 的唯一几何真源：
 *
 * 1. **参数域**：`t` 为真实参数（首末站位必须为 0 / 1，严格递增）；标量场用单调三次
 *    Hermite（PCHIP / Fritsch–Carlson）插值，过点误差为 0、区间内不越过相邻站位包络。
 * 2. **环拓扑**：所有形状共用同一规范角度槽位模板（点数 = `ringVertexCount(segments)`，
 *    槽位 k 基准角 = k·2π/N；多边形截面的尖角方向吸附到最近空槽位，角度偏移 ≤ 0.45 槽距
 *    以保证索引顺序不交换）。同索引 = 同角度扇区，因此任意两种形状之间逐索引插值都是
 *    合法且不自交的形状过渡。
 * 3. **形状求值**：round / ellipse 走解析径向函数，capsule 走解析（半平面 + 端圆），
 *    其余多边形（rect / trapezoid / octagon / d）对「通用角倒角后的凸多边形」做半平面
 *    径向求值 `r(θ) = min_i b_i / (n_i · d)`——`bevel` 对所有带尖角的多边形统一生效。
 * 4. **零静默回退**：非法站位 / 未登记形状 / 退化截面一律抛错。
 * 5. **预计算**：`prepareStations` 一次校验并缓存 PCHIP 节点切线，采样 O(log n)+O(1)；
 *    `adaptiveRingParamSeries` 按曲率（中点弦高误差）沿轴自适应细分；
 *    `ringVertexCountFor` 按圆度容差定环向点数。
 */

import type { P2, V3 } from "./solid.js";

/** 框架内支持的截面形状。 */
export type SectionShape =
  | "rect"
  | "trapezoid"
  | "round"
  | "ellipse"
  | "octagon"
  | "d"
  | "capsule";

/** 形状过渡描述：采样点所在站位区间两端的形状与线性权重。 */
export interface StationShapeMorph {
  readonly from: SectionShape;
  readonly to: SectionShape;
  /** 区间内权重：0 = from，1 = to。 */
  readonly frac: number;
}

/**
 * 站位截面：沿骨架参数 t 排布的二维截面（局部 x 横向、y 纵向）。
 * `bevel` 是通用角倒角：rect / trapezoid / octagon / d 的尖角按它切角（上限 0.45×短半轴）；
 * round / ellipse / capsule 天生无尖角，`bevel` 不改变其几何（契约仍校验 ≥ 0 且有限）。
 */
export interface ProfileStation {
  /** 骨架参数 t∈[0,1]。 */
  readonly t: number;
  /** 横向半宽（米），必须 > 0。 */
  readonly halfW: number;
  /** 截面上边界 y（米），必须 > bottomY。 */
  readonly topY: number;
  /** 截面下边界 y（米）。 */
  readonly bottomY: number;
  /** 通用角倒角（米，非负）；对带尖角的多边形生效。 */
  readonly bevel: number;
  /** 截面形状；缺省为矩形，未登记形状抛错。 */
  readonly shape?: string;
  /** 绕骨架切线扭转角（弧度），默认 0。 */
  readonly twist?: number;
  /** 截面中心相对骨架在截面内的横向 / 纵向偏移（局部 x/y），默认 [0, 0]。 */
  readonly offset?: readonly [number, number];
  /** 截面横向 / 纵向缩放（相对基准截面），默认 [1, 1]。 */
  readonly scale?: readonly [number, number];
  /** 形状过渡（仅采样结果携带；直接声明的站位不需要填写）。 */
  readonly morph?: StationShapeMorph;
}

/** 3D 骨架曲线：直线 / 折线 / 贝塞尔弧 / 样条控制点。 */
export interface ProfileSpine {
  readonly kind: "line" | "polyline" | "bezier" | "spline";
  /** 骨架点（局部坐标）：line 取起止，其余为控制点 / 端点序列。 */
  readonly points: readonly V3[];
  /** 骨架采样段数，默认按长度 / 曲线段推断。 */
  readonly segments?: number;
}

const SHAPE_NAMES: readonly SectionShape[] = ["rect", "trapezoid", "round", "ellipse", "octagon", "d", "capsule"];
const SHAPE_SET: ReadonlySet<string> = new Set(SHAPE_NAMES);
const TAU = Math.PI * 2;

/** 截面环类型归一化：缺省回落矩形；未登记形状抛错（不留静默回退）。 */
export function normalizeShape(raw: string | undefined): SectionShape {
  if (raw === undefined || raw === null || raw === "") return "rect";
  if (SHAPE_SET.has(raw)) return raw as SectionShape;
  throw new Error(`[stations] 未登记的截面形状: ${String(raw)}（支持 ${SHAPE_NAMES.join(" / ")}）`);
}

/** 环向顶点数：所有形状共用同一角度槽位模板，点数只由 `segments` 决定（≥ 8）。 */
export function ringVertexCount(segments: number): number {
  const n = Number.isFinite(segments) ? Math.round(segments) : 12;
  return Math.max(8, n);
}

// ─── 校验（零静默回退）────────────────────────────────────────

function validateStationFields(station: ProfileStation, index: number): void {
  const where = `[stations] 站位[${index}]`;
  if (!station || typeof station !== "object") throw new Error(`${where} 非对象`);
  const numeric: readonly NumericField[] = ["t", "halfW", "topY", "bottomY", "bevel"];
  for (const key of numeric) {
    if (!Number.isFinite(station[key] as number)) throw new Error(`${where}.${String(key)} 非有限数`);
  }
  if (station.halfW <= 0) throw new Error(`${where}.halfW 必须 > 0（当前 ${station.halfW}）`);
  if (station.topY <= station.bottomY) {
    throw new Error(`${where} 需要 topY > bottomY（当前 ${station.topY} / ${station.bottomY}）`);
  }
  if (station.bevel < 0) throw new Error(`${where}.bevel 不能为负（当前 ${station.bevel}）`);
  if (station.twist !== undefined && !Number.isFinite(station.twist)) throw new Error(`${where}.twist 非有限数`);
  for (const key of ["offset", "scale"] as const) {
    const pair = station[key];
    if (pair === undefined) continue;
    if (pair.length !== 2 || !Number.isFinite(pair[0]) || !Number.isFinite(pair[1])) {
      throw new Error(`${where}.${key} 需为两个有限数`);
    }
  }
  if (station.scale !== undefined && (station.scale[0] === 0 || station.scale[1] === 0)) {
    throw new Error(`${where}.scale 不能含 0`);
  }
  normalizeShape(station.shape);
  if (station.morph !== undefined) {
    if (station.morph.from === station.morph.to) throw new Error(`${where}.morph 两端形状相同，不应声明过渡`);
    if (!(station.morph.frac >= 0 && station.morph.frac <= 1)) throw new Error(`${where}.morph.frac 超出 [0,1]`);
  }
}

/**
 * 站位表校验：非空、字段合法、t 为 [0,1] 内严格递增、首站位 t=0、末站位 t=1。
 * 违规直接抛错（错误信息带站位下标），返回原表以便链式使用。
 */
export function validateStations(stations: readonly ProfileStation[]): readonly ProfileStation[] {
  if (!Array.isArray(stations) || stations.length === 0) throw new Error("[stations] 站位表不能为空");
  for (let i = 0; i < stations.length; i += 1) validateStationFields(stations[i]!, i);
  if (stations.length === 1) return stations;
  if (Math.abs(stations[0]!.t) > 1e-9) throw new Error(`[stations] 首站位 t 必须为 0（当前 ${stations[0]!.t}）`);
  for (let i = 1; i < stations.length; i += 1) {
    const prev = stations[i - 1]!.t;
    const cur = stations[i]!.t;
    if (!(cur > prev + 1e-9)) throw new Error(`[stations] 站位 t 需严格递增：站位[${i}] t=${cur} 未大于站位[${i - 1}] t=${prev}`);
    if (cur > 1 + 1e-9) throw new Error(`[stations] 站位[${i}] t=${cur} 超出 [0,1]`);
  }
  const last = stations[stations.length - 1]!.t;
  if (Math.abs(last - 1) > 1e-9) throw new Error(`[stations] 末站位 t 必须为 1（当前 ${last}）`);
  return stations;
}

// ─── 形状求值（解析径向 + 通用角倒角）────────────────────────

/** 径向函数：单位方向 (dx, dy) → 边界距离（相对截面中心）。 */
type RadialFn = (dx: number, dy: number) => number;

/** 尖角判定阈值（相邻边转向角小于此值视为平滑弧/圆角连接，不参与倒角与角点吸附）。 */
const CORNER_MIN_TURN = (30 * Math.PI) / 180;

/** 未倒角的多边形顶点（CCW，相对截面中心）。 */
function basePolygon(shape: SectionShape, hx: number, hy: number, segments: number): P2[] {
  switch (shape) {
    case "trapezoid": {
      const topHalf = hx * 0.72;
      return [[-hx, -hy], [hx, -hy], [topHalf, hy], [-topHalf, hy]];
    }
    case "octagon": {
      const c = Math.min(hx, hy) * 0.42;
      return [
        [-hx + c, -hy], [hx - c, -hy],
        [hx, -hy + c], [hx, hy - c],
        [hx - c, hy], [-hx + c, hy],
        [-hx, hy - c], [-hx, -hy + c],
      ];
    }
    case "d": {
      // D 形：前侧（+x）直边，后侧（-x）椭圆弧（圆心 -0.55hx，x 半径 0.55hx，y 半径 hy）。
      const arc = Math.max(32, Math.round(segments * 2));
      const pts: P2[] = [];
      for (let i = 0; i <= arc; i += 1) {
        const angle = Math.PI / 2 + (Math.PI * i) / arc;
        pts.push([-hx * 0.55 + Math.cos(angle) * hx * 0.55, Math.sin(angle) * hy]);
      }
      pts.push([hx, -hy], [hx, hy]);
      return pts;
    }
    case "rect":
    default:
      return [[-hx, -hy], [hx, -hy], [hx, hy], [-hx, hy]];
  }
}

/** 顶点转向角（>0 为左转/凸角，弧度）。 */
function turnAngle(prev: P2, cur: P2, next: P2): number {
  const ax = cur[0] - prev[0];
  const ay = cur[1] - prev[1];
  const bx = next[0] - cur[0];
  const by = next[1] - cur[1];
  const cross = ax * by - ay * bx;
  const dot = ax * bx + ay * by;
  return Math.atan2(cross, dot);
}

/** 通用角倒角：对带尖角的多边形每个尖角沿邻边各退 d（d ≤ 0.45×短半轴且 ≤ 0.45×邻边）切角。 */
function chamferPolygon(points: readonly P2[], bevel: number, hx: number, hy: number): P2[] {
  const limit = 0.45 * Math.min(hx, hy);
  const d0 = Math.min(bevel, limit);
  if (d0 <= 1e-9) return points.map((p) => [p[0], p[1]] as P2);
  const n = points.length;
  const out: P2[] = [];
  for (let i = 0; i < n; i += 1) {
    const prev = points[(i - 1 + n) % n]!;
    const cur = points[i]!;
    const next = points[(i + 1) % n]!;
    if (turnAngle(prev, cur, next) <= CORNER_MIN_TURN) {
      out.push([cur[0], cur[1]]);
      continue;
    }
    const lenPrev = Math.hypot(cur[0] - prev[0], cur[1] - prev[1]);
    const lenNext = Math.hypot(next[0] - cur[0], next[1] - cur[1]);
    const d = Math.min(d0, 0.45 * lenPrev, 0.45 * lenNext);
    if (d <= 1e-9) {
      out.push([cur[0], cur[1]]);
      continue;
    }
    out.push([
      cur[0] + ((prev[0] - cur[0]) / lenPrev) * d,
      cur[1] + ((prev[1] - cur[1]) / lenPrev) * d,
    ]);
    out.push([
      cur[0] + ((next[0] - cur[0]) / lenNext) * d,
      cur[1] + ((next[1] - cur[1]) / lenNext) * d,
    ]);
  }
  return out;
}

/** 凸多边形半平面径向函数：r(θ) = min_i b_i / (n_i · d)，n_i 为外法线、b_i > 0。 */
function polygonRadial(points: readonly P2[]): RadialFn {
  const n = points.length;
  const nx = new Float64Array(n);
  const ny = new Float64Array(n);
  const dist = new Float64Array(n);
  for (let i = 0; i < n; i += 1) {
    const a = points[i]!;
    const b = points[(i + 1) % n]!;
    const ex = b[0] - a[0];
    const ey = b[1] - a[1];
    const len = Math.hypot(ex, ey) || 1;
    // CCW 多边形外法线 = 边方向右转 90°：(ey, -ex) / len。
    const mx = ey / len;
    const my = -ex / len;
    nx[i] = mx;
    ny[i] = my;
    dist[i] = mx * a[0] + my * a[1];
  }
  return (dx, dy) => {
    let best = Infinity;
    for (let i = 0; i < n; i += 1) {
      const nd = nx[i]! * dx + ny[i]! * dy;
      if (nd > 1e-12) {
        const r = dist[i]! / nd;
        if (r < best) best = r;
      }
    }
    if (!(best > 0) || !Number.isFinite(best)) {
      throw new Error("[stations] 截面径向求值失败（非凸或退化多边形）");
    }
    return best;
  };
}

/** 胶囊（体育场形）解析径向函数：两平行直边半平面 + 两端半圆（仅取外侧半圆交点）。 */
function capsuleRadial(hx: number, hy: number): RadialFn {
  const horizontal = hx >= hy;
  const half = horizontal ? hx - hy : hy - hx;
  const r = horizontal ? hy : hx;
  return (dx, dy) => {
    let best = Infinity;
    if (horizontal) {
      if (Math.abs(dy) > 1e-12) {
        const s = hy / Math.abs(dy);
        if (Math.abs(s * dx) <= half + 1e-9) best = Math.min(best, s);
      }
      for (const side of [1, -1]) {
        const dot = side * half * dx;
        const disc = dot * dot - (half * half - r * r);
        if (disc < 0) continue;
        const s = dot + Math.sqrt(disc);
        if (s > 0 && side * s * dx >= half - 1e-9) best = Math.min(best, s);
      }
    } else {
      if (Math.abs(dx) > 1e-12) {
        const s = hx / Math.abs(dx);
        if (Math.abs(s * dy) <= half + 1e-9) best = Math.min(best, s);
      }
      for (const side of [1, -1]) {
        const dot = side * half * dy;
        const disc = dot * dot - (half * half - r * r);
        if (disc < 0) continue;
        const s = dot + Math.sqrt(disc);
        if (s > 0 && side * s * dy >= half - 1e-9) best = Math.min(best, s);
      }
    }
    if (!(best > 0) || !Number.isFinite(best)) {
      throw new Error("[stations] capsule 截面径向求值失败（退化截面）");
    }
    return best;
  };
}

interface ShapeEvaluator {
  readonly radial: RadialFn;
  /** 尖角方向角（用于角度槽位吸附；空数组表示全平滑）。 */
  readonly cornerAngles: readonly number[];
}

function buildShapeEvaluator(
  shape: SectionShape,
  hx: number,
  hy: number,
  bevel: number,
  segments: number,
): ShapeEvaluator {
  if (shape === "round" || shape === "ellipse") {
    return {
      radial: (dx, dy) => 1 / Math.hypot(dx / hx, dy / hy),
      cornerAngles: [],
    };
  }
  if (shape === "capsule") {
    return { radial: capsuleRadial(hx, hy), cornerAngles: [] };
  }
  const base = basePolygon(shape, hx, hy, segments);
  const corners: number[] = [];
  const n = base.length;
  for (let i = 0; i < n; i += 1) {
    const prev = base[(i - 1 + n) % n]!;
    const cur = base[i]!;
    const next = base[(i + 1) % n]!;
    if (turnAngle(prev, cur, next) > CORNER_MIN_TURN) {
      let angle = Math.atan2(cur[1], cur[0]);
      if (angle < 0) angle += TAU;
      corners.push(angle);
    }
  }
  const chamfered = chamferPolygon(base, bevel, hx, hy);
  return { radial: polygonRadial(chamfered), cornerAngles: corners };
}

/**
 * 规范角度槽位模板：槽位 k 基准角 = k·2π/N；每个尖角方向吸附到最近空槽位
 * （偏移 ≤ 0.45 槽距，保证相邻槽位顺序不交换 → 跨形状逐索引混合不自交）。
 */
function templateAngles(count: number, cornerAngles: readonly number[]): number[] {
  const step = TAU / count;
  const angles: number[] = new Array(count);
  for (let k = 0; k < count; k += 1) angles[k] = k * step;
  if (cornerAngles.length === 0) return angles;
  const used: boolean[] = new Array(count).fill(false);
  const sorted = [...cornerAngles].sort((a, b) => a - b);
  for (const ca of sorted) {
    let bestK = -1;
    let bestDiff = Infinity;
    for (let k = 0; k < count; k += 1) {
      if (used[k]) continue;
      let diff = Math.abs(angles[k]! - ca);
      if (diff > Math.PI) diff = TAU - diff;
      if (diff < bestDiff) {
        bestDiff = diff;
        bestK = k;
      }
    }
    if (bestK >= 0 && bestDiff <= step * 0.45) {
      used[bestK] = true;
      angles[bestK] = ca;
    }
  }
  return angles;
}

function ringOf(
  shape: SectionShape,
  halfW: number,
  topY: number,
  bottomY: number,
  bevel: number,
  segments: number,
): P2[] {
  const count = ringVertexCount(segments);
  const centerY = (topY + bottomY) / 2;
  const hx = halfW;
  const hy = (topY - bottomY) / 2;
  if (!(hx > 0 && hy > 0)) {
    throw new Error(`[stations] 截面退化：halfW=${halfW} topY=${topY} bottomY=${bottomY}`);
  }
  const evaluator = buildShapeEvaluator(shape, hx, hy, bevel, count);
  const angles = templateAngles(count, evaluator.cornerAngles);
  const ring: P2[] = [];
  for (let i = 0; i < count; i += 1) {
    const theta = angles[i]!;
    const dx = Math.cos(theta);
    const dy = Math.sin(theta);
    let r: number;
    try {
      r = evaluator.radial(dx, dy);
    } catch (error) {
      throw new Error(
        `[stations] 形状 ${shape} 在角度 ${((theta * 180) / Math.PI).toFixed(1)}° 径向求值失败：${(error as Error).message}`,
      );
    }
    if (!(r > 0) || !Number.isFinite(r)) {
      throw new Error(`[stations] 形状 ${shape} 在角度 ${((theta * 180) / Math.PI).toFixed(1)}° 径向值非法: ${r}`);
    }
    ring.push([dx * r, centerY + dy * r]);
  }
  return ring;
}

/**
 * 生成某站位截面环（规范角度槽位模板）。
 * 若站位携带 `morph`（`sampleStation` 的形状过渡结果），同参数下对两端形状各取一次环
 * 再逐索引线性插值，得到真实形状过渡。
 */
export function stationRing(station: ProfileStation, segments: number): P2[] {
  validateStationFields(station, 0);
  const morph = station.morph;
  const fromShape = morph ? morph.from : normalizeShape(station.shape);
  const toShape = morph ? morph.to : fromShape;
  const from = ringOf(fromShape, station.halfW, station.topY, station.bottomY, station.bevel, segments);
  if (!morph) return from;
  const to = ringOf(toShape, station.halfW, station.topY, station.bottomY, station.bevel, segments);
  const f = morph.frac;
  return from.map((p, i) => [p[0] + (to[i]![0] - p[0]) * f, p[1] + (to[i]![1] - p[1]) * f] as P2);
}

// ─── 站位插值（真实 t + 单调三次 Hermite）──────────────────────

type NumericField = "t" | "halfW" | "topY" | "bottomY" | "bevel";
const NUMERIC_FIELDS: readonly NumericField[] = ["halfW", "topY", "bottomY", "bevel"];

function locateSegment(stations: readonly ProfileStation[], t: number): number {
  let lo = 0;
  let hi = stations.length - 2;
  while (lo < hi) {
    const mid = (lo + hi + 1) >> 1;
    if (stations[mid]!.t <= t) lo = mid;
    else hi = mid - 1;
  }
  return lo;
}

/** PCHIP 节点切线表（Fritsch–Carlson 加权调和平均）：区间内保持单调、不越界。 */
function buildTangents(stations: readonly ProfileStation[], field: NumericField): Float64Array {
  const n = stations.length;
  const out = new Float64Array(n);
  if (n < 2) return out;
  const secant = (i: number): number => {
    const a = stations[i]!;
    const b = stations[i + 1]!;
    const h = b.t - a.t;
    return h > 1e-12 ? ((b[field] as number) - (a[field] as number)) / h : 0;
  };
  out[0] = secant(0);
  out[n - 1] = secant(n - 2);
  for (let i = 1; i < n - 1; i += 1) {
    const dPrev = secant(i - 1);
    const dNext = secant(i);
    if (dPrev * dNext <= 0) {
      out[i] = 0;
      continue;
    }
    const hPrev = stations[i]!.t - stations[i - 1]!.t;
    const hNext = stations[i + 1]!.t - stations[i]!.t;
    const w1 = 2 * hNext + hPrev;
    const w2 = hNext + 2 * hPrev;
    out[i] = (w1 + w2) / (w1 / dPrev + w2 / dNext);
  }
  return out;
}

/** 区间 i 内按真实 t 求值（线性 / 单调三次 Hermite，切线表预计算）。 */
function evalFieldAt(
  stations: readonly ProfileStation[],
  tangents: Float64Array,
  i: number,
  t: number,
  field: NumericField,
  smooth: boolean,
): number {
  const a = stations[i]!;
  const b = stations[i + 1]!;
  const h = b.t - a.t;
  const s = h > 1e-12 ? (t - a.t) / h : 0;
  const va = a[field] as number;
  const vb = b[field] as number;
  if (!smooth) return va + (vb - va) * s;
  const ma = tangents[i]! * h;
  const mb = tangents[i + 1]! * h;
  const s2 = s * s;
  const s3 = s2 * s;
  const h00 = 2 * s3 - 3 * s2 + 1;
  const h10 = s3 - 2 * s2 + s;
  const h01 = -2 * s3 + 3 * s2;
  const h11 = s3 - s2;
  return h00 * va + h10 * ma + h01 * vb + h11 * mb;
}

/** 站位预计算句柄：一次校验 + 切线表缓存，供沿轴多环采样复用。 */
export interface PreparedStations {
  readonly stations: readonly ProfileStation[];
  readonly count: number;
  /** 按真实 t 采样站位（clamp 到 [0,1]）。 */
  sample(t: number, smooth?: boolean): ProfileStation;
  /** 按真实 t 采样并生成截面环（等价于 `stationRing(sample(...), segments)`）。 */
  ringAt(t: number, segments: number, smooth?: boolean): P2[];
}

/** 预计算站位表：校验一次并缓存各标量场的 PCHIP 节点切线。 */
export function prepareStations(stations: readonly ProfileStation[]): PreparedStations {
  const list = validateStations(stations);
  const n = list.length;
  const tangents: Record<NumericField, Float64Array> = {
    t: new Float64Array(n),
    halfW: buildTangents(list, "halfW"),
    topY: buildTangents(list, "topY"),
    bottomY: buildTangents(list, "bottomY"),
    bevel: buildTangents(list, "bevel"),
  };

  const sample = (t: number, smooth = true): ProfileStation => {
    if (!Number.isFinite(t)) throw new Error(`[stations] 采样参数 t 非有限数: ${String(t)}`);
    const clamped = Math.min(1, Math.max(0, t));
    if (n === 1) {
      const only = list[0]!;
      return { ...only, t: clamped, morph: undefined };
    }
    const i = locateSegment(list, clamped);
    const a = list[i]!;
    const b = list[i + 1]!;
    const h = b.t - a.t;
    const frac = Math.min(1, Math.max(0, h > 1e-12 ? (clamped - a.t) / h : 0));
    const mix = (x: number, y: number): number => x + (y - x) * frac;
    const values: Record<Exclude<NumericField, "t">, number> = {
      halfW: evalFieldAt(list, tangents.halfW, i, clamped, "halfW", smooth),
      topY: evalFieldAt(list, tangents.topY, i, clamped, "topY", smooth),
      bottomY: evalFieldAt(list, tangents.bottomY, i, clamped, "bottomY", smooth),
      bevel: evalFieldAt(list, tangents.bevel, i, clamped, "bevel", smooth),
    };
    const twist = mix(a.twist ?? 0, b.twist ?? 0);
    const offA = a.offset ?? [0, 0];
    const offB = b.offset ?? [0, 0];
    const offset: [number, number] = [mix(offA[0], offB[0]), mix(offA[1], offB[1])];
    const scA = a.scale ?? [1, 1];
    const scB = b.scale ?? [1, 1];
    const scale: [number, number] = [mix(scA[0], scB[0]), mix(scA[1], scB[1])];
    const shapeA = normalizeShape(a.shape);
    const shapeB = normalizeShape(b.shape);
    const morph: StationShapeMorph | undefined = shapeA === shapeB
      ? undefined
      : { from: shapeA, to: shapeB, frac };
    const shape = morph ? (frac < 0.5 ? shapeA : shapeB) : shapeA;
    return {
      t: clamped,
      halfW: values.halfW,
      topY: values.topY,
      bottomY: values.bottomY,
      bevel: Math.max(0, values.bevel),
      shape,
      ...(morph ? { morph } : {}),
      ...(twist !== 0 ? { twist } : {}),
      ...(offset[0] !== 0 || offset[1] !== 0 ? { offset } : {}),
      ...(scale[0] !== 1 || scale[1] !== 1 ? { scale } : {}),
    };
  };

  return {
    stations: list,
    count: n,
    sample,
    ringAt: (t: number, segments: number, smooth = true): P2[] => stationRing(sample(t, smooth), segments),
  };
}

/**
 * 采样站位：按真实 t 定位区间；`smooth` 为 true 时半宽 / 上下边 / 倒角走单调三次
 * Hermite（PCHIP，不过冲、不越出相邻站位包络），否则线性；twist / offset / scale
 * 按区间比例线性混合；两端形状不同时附带 `morph` 过渡信息（环由 `stationRing` 混合）。
 */
export function sampleStation(
  stations: readonly ProfileStation[],
  t: number,
  smooth = true,
): ProfileStation {
  return prepareStations(stations).sample(t, smooth);
}

/** 采样站位并生成其截面环（等价于 `stationRing(sampleStation(...), segments)`）。 */
export function stationRingAt(
  stations: readonly ProfileStation[],
  t: number,
  segments: number,
  smooth = true,
): P2[] {
  return prepareStations(stations).ringAt(t, segments, smooth);
}

/**
 * 沿轴环参数序列：包含全部站位 t（保证声明站位过点误差为 0），并把 [0,1] 均匀
 * 分为 `divisions` 段补点；结果升序、去重（重合时保留站位 t 原值）。
 */
export function ringParamSeries(stations: readonly ProfileStation[], divisions: number): number[] {
  const list = validateStations(stations);
  const div = Math.max(1, Math.floor(Number.isFinite(divisions) ? divisions : 8));
  const points: { t: number; station: boolean }[] = [];
  for (const st of list) points.push({ t: st.t, station: true });
  for (let k = 0; k <= div; k += 1) points.push({ t: k / div, station: false });
  points.sort((a, b) => a.t - b.t || Number(b.station) - Number(a.station));
  const out: number[] = [];
  for (const point of points) {
    const last = out.length > 0 ? out[out.length - 1]! : undefined;
    if (last !== undefined && point.t - last <= 1e-6) {
      if (point.station) out[out.length - 1] = point.t;
      continue;
    }
    out.push(point.t);
  }
  return out;
}

export interface AdaptiveRingParamOptions {
  /** 弦高容差（米）：区间中点对端点线性插值的最大允许偏差（默认 0.0002 m）。 */
  readonly sagitta?: number;
  /** 每个站位区间的最大二分深度（默认 4 → 每区间最多 16 段）。 */
  readonly maxDepth?: number;
}

/**
 * 曲率自适应环参数序列：以声明站位为根，逐区间按「中点相对端点弦的最大标量偏差」
 * 递归二分直到 ≤ sagitta 或达到 maxDepth；常截面/线性区段只保留两端（最少三角），
 * 曲率大段自动加密。结果包含全部站位 t，升序无重复。
 */
export function adaptiveRingParamSeries(
  prepared: PreparedStations,
  options: AdaptiveRingParamOptions = {},
): number[] {
  const list = prepared.stations;
  const sagitta = options.sagitta ?? 0.0002;
  if (!(sagitta > 0)) throw new Error(`[stations] sagitta 必须 > 0（当前 ${sagitta}）`);
  const maxDepth = Math.max(0, Math.floor(options.maxDepth ?? 4));
  if (list.length < 2) return [0, 1];
  const out: number[] = [list[0]!.t];
  const split = (t0: number, t1: number, depth: number): void => {
    const mid = (t0 + t1) / 2;
    if (depth < maxDepth && t1 - t0 > 1e-5) {
      const s0 = prepared.sample(t0, true);
      const s1 = prepared.sample(t1, true);
      const sm = prepared.sample(mid, true);
      let err = 0;
      for (const field of NUMERIC_FIELDS) {
        err = Math.max(err, Math.abs((sm[field] as number) - ((s0[field] as number) + (s1[field] as number)) / 2));
      }
      if (err > sagitta) {
        split(t0, mid, depth + 1);
        split(mid, t1, depth + 1);
        return;
      }
    }
    out.push(t1);
  };
  for (let i = 0; i < list.length - 1; i += 1) {
    split(list[i]!.t, list[i + 1]!.t, 0);
  }
  out.sort((a, b) => a - b);
  return out;
}

export interface RingVertexOptions {
  /** 显式指定分段数（优先于容差推算）。 */
  readonly segments?: number;
  /** 圆度弦高容差（米，默认 0.0001 m → 对应圆度误差 ≤ ~1.2%）。 */
  readonly chordTolerance?: number;
  readonly min?: number;
  readonly max?: number;
}

/**
 * 环向分段数：显式 `segments` 优先；否则按含圆族（round / ellipse / 含圆 morph）站位的
 * 最小曲率半径与弦高容差推算圆度所需点数 `ceil(π / acos(1 - tol / r))`，再与下限取大。
 * 纯多边形截面取默认下限（12），保证尖角吸附槽位充足。
 */
export function ringVertexCountFor(
  stations: readonly ProfileStation[],
  options: RingVertexOptions = {},
): number {
  const list = validateStations(stations);
  const min = Math.max(8, Math.floor(options.min ?? 8));
  const max = Math.max(min, Math.floor(options.max ?? 48));
  if (options.segments !== undefined) {
    if (!Number.isFinite(options.segments)) throw new Error(`[stations] segments 非有限数: ${String(options.segments)}`);
    return Math.min(max, Math.max(8, Math.round(options.segments)));
  }
  const tol = options.chordTolerance ?? 0.0001;
  let minRadius = Infinity;
  let maxCorners = 0;
  const consider = (shape: string | undefined, r: number): void => {
    const name = normalizeShape(shape);
    if (name === "round" || name === "ellipse") minRadius = Math.min(minRadius, r);
    else if (name === "rect" || name === "trapezoid" || name === "d") maxCorners = Math.max(maxCorners, 4);
    else if (name === "octagon") maxCorners = Math.max(maxCorners, 8);
  };
  for (const st of list) {
    const r = Math.min(st.halfW, (st.topY - st.bottomY) / 2);
    consider(st.shape, r);
    if (st.morph) {
      consider(st.morph.from, r);
      consider(st.morph.to, r);
    }
  }
  // 多边形：尖角槽位 + 每边至少一个补点 → 角点数 + 4（rect/trapezoid 8，octagon 12）。
  const polygonNeeded = maxCorners > 0 ? maxCorners + 4 : 0;
  if (!Number.isFinite(minRadius) || minRadius <= 0) return Math.min(max, Math.max(min, polygonNeeded));
  const ratio = Math.min(0.999, Math.max(1e-6, tol / minRadius));
  const needed = Math.ceil(Math.PI / Math.acos(1 - ratio));
  return Math.min(max, Math.max(min, polygonNeeded, needed));
}