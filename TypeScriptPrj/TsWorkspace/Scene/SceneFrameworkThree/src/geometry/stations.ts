/**
 * 站位截面（Profile Station）中性几何内核。
 *
 * 与具体武器 / 槽位 / 形制无关：站位是一条沿骨架参数 t∈[0,1] 排布的二维截面，
 * 由半宽、上下边界、倒角、截面形状与可选扭转 / 偏移 / 缩放描述；本模块只做
 * 站位归一化、环向采样（含弧长等距重采样）与站位平滑插值，不产出 three 几何
 * （几何放样由适配层算子负责）。
 *
 * 类型与 decl-weapon `MassStation / SpineSpec` 结构对齐：声明侧类型可直接结构传入，
 * 框架不反向依赖声明模块。
 */

import type { P2, V3 } from "./solid.js";

/** 框架内支持的截面形状（其余形状由归一化回落到矩形）。 */
export type SectionShape =
  | "rect"
  | "trapezoid"
  | "round"
  | "ellipse"
  | "octagon"
  | "d"
  | "capsule";

/** 站位截面：沿骨架参数 t 排布的二维截面（局部 x 横向、y 纵向）。 */
export interface ProfileStation {
  /** 骨架参数 t∈[0,1]。 */
  readonly t: number;
  /** 横向半宽（米）。 */
  readonly halfW: number;
  /** 截面上边界 y（米）。 */
  readonly topY: number;
  /** 截面下边界 y（米）。 */
  readonly bottomY: number;
  /** 倒角（米）；按截面高度比例裁切上下角。 */
  readonly bevel: number;
  /** 截面形状；非支持值归一化为矩形。 */
  readonly shape?: string;
  /** 绕骨架切线扭转角（弧度），默认 0。 */
  readonly twist?: number;
  /** 截面中心相对骨架在截面内的横向 / 纵向偏移（局部 x/y），默认 [0, 0]。 */
  readonly offset?: readonly [number, number];
  /** 截面横向 / 纵向缩放（相对基准截面），默认 [1, 1]。 */
  readonly scale?: readonly [number, number];
}

/** 3D 骨架曲线：直线 / 折线 / 贝塞尔弧 / 样条控制点。 */
export interface ProfileSpine {
  readonly kind: "line" | "polyline" | "bezier" | "spline";
  /** 骨架点（局部坐标）：line 取起止，其余为控制点 / 端点序列。 */
  readonly points: readonly V3[];
  /** 骨架采样段数，默认按长度 / 曲线段推断。 */
  readonly segments?: number;
}

/** 各截面类型的环点数（同一放样内必须一致，故按类型固定）。 */
export const SECTION_RING_SIZES: Readonly<Record<SectionShape, number>> = {
  rect: 4,
  trapezoid: 4,
  round: 12,
  ellipse: 12,
  octagon: 8,
  d: 10,
  capsule: 12,
};

/** 截面环类型归一化：未知 / 未登记形状回退矩形，保证放样拓扑闭合。 */
export function normalizeShape(raw: string | undefined): SectionShape {
  const value = raw ?? "rect";
  return value in SECTION_RING_SIZES ? (value as SectionShape) : "rect";
}

/**
 * 相邻站位截面形状混合：返回用于环生成的形状。
 * 形状可混合时（圆 / 椭圆同属圆族；矩形 / 梯形同属多边形族）取线性过渡后的基准形状；
 * 跨族（多边形 ↔ 圆）不做几何混合，按 frac 取相邻站位之一，避免环型错配。
 */
function blendShape(a: SectionShape, b: SectionShape, frac: number): SectionShape {
  if (a === b) return a;
  const roundFamily: ReadonlySet<SectionShape> = new Set(["round", "ellipse"]);
  const polyFamily: ReadonlySet<SectionShape> = new Set(["rect", "trapezoid", "octagon"]);
  if (roundFamily.has(a) && roundFamily.has(b)) return frac < 0.5 ? a : b;
  if (polyFamily.has(a) && polyFamily.has(b)) return frac < 0.5 ? a : b;
  return frac < 0.5 ? a : b;
}

function ringOf(
  shape: SectionShape,
  halfW: number,
  topY: number,
  bottomY: number,
  bevel: number,
  segments: number,
): P2[] {
  const centerY = (topY + bottomY) / 2;
  const halfH = (topY - bottomY) / 2;
  const hx = halfW;
  const hy = halfH;

  switch (shape) {
    case "round":
    case "ellipse": {
      const count = Math.max(8, segments);
      const ring: P2[] = [];
      for (let i = 0; i < count; i++) {
        const angle = (i / count) * Math.PI * 2;
        ring.push([Math.cos(angle) * hx, centerY + Math.sin(angle) * hy]);
      }
      return ring;
    }
    case "octagon": {
      const c = Math.min(hx, hy) * 0.42;
      return [
        [-hx + c, bottomY], [hx - c, bottomY],
        [hx, bottomY + c], [hx, topY - c],
        [hx - c, topY], [-hx + c, topY],
        [-hx, topY - c], [-hx, bottomY + c],
      ];
    }
    case "d": {
      // D 形：前侧（+x）直边，后侧（-x）圆弧。
      const count = Math.max(6, Math.floor(segments / 2));
      const ring: P2[] = [];
      for (let i = 0; i <= count; i++) {
        const angle = Math.PI / 2 - (Math.PI * i) / count;
        ring.push([-hx * 0.55 + Math.cos(angle) * hx * 0.55, centerY + Math.sin(angle) * hy]);
      }
      ring.push([hx, bottomY], [hx, topY]);
      return ring;
    }
    case "capsule": {
      const count = Math.max(4, Math.floor(segments / 3));
      const ring: P2[] = [];
      const r = Math.min(hx, hy);
      for (let i = 0; i <= count; i++) {
        const angle = (Math.PI * i) / count;
        ring.push([-hx + r + Math.cos(angle) * r, centerY + Math.sin(angle) * hy]);
      }
      for (let i = 0; i <= count; i++) {
        const angle = Math.PI + (Math.PI * i) / count;
        ring.push([hx - r + Math.cos(angle) * r, centerY + Math.sin(angle) * hy]);
      }
      return ring;
    }
    case "trapezoid": {
      const topHalf = hx * 0.72;
      return [
        [-hx, bottomY], [hx, bottomY],
        [topHalf, topY], [-topHalf, topY],
      ];
    }
    case "rect":
    default: {
      const b = Math.min(Math.max(0, bevel), hx * 0.45, hy * 0.45);
      if (b <= 1e-6) {
        return [[-hx, bottomY], [hx, bottomY], [hx, topY], [-hx, topY]];
      }
      return [
        [-hx + b, bottomY], [hx - b, bottomY], [hx, bottomY + b], [hx, topY - b],
        [hx - b, topY], [-hx + b, topY], [-hx, topY - b], [-hx, bottomY + b],
      ];
    }
  }
}

/** 退化截面回退为基准矩形环，避免零面积环参与重采样。 */
function fallbackRectRing(halfW: number, topY: number, bottomY: number): P2[] {
  const w = Math.max(halfW, 0.001);
  const h = Math.max(Math.abs(topY - bottomY) * 0.5, 0.001);
  const cy = (topY + bottomY) / 2;
  return [[-w, cy - h], [w, cy - h], [w, cy + h], [-w, cy + h]];
}

/**
 * 把闭合环归一化到目标点数；出口长度强制等于 `count`。
 *
 * 抽稀按闭合弧长等距取点；加密保留原锚点并在锚点段内按弧长插补。
 * 退化环或重采样偏差会回退基准矩形，不让不一致拓扑进入放样侧面配对。
 */
function normalizeRingToCount(ring: P2[], count: number): P2[] {
  const target = Math.max(3, Math.floor(count));
  const source = ring.filter(([x, y]) => Number.isFinite(x) && Number.isFinite(y));
  if (source.length < 3) {
    return fallbackRectRing(0.01, 0, -0.02).slice(0, target);
  }

  const cum: number[] = [0];
  let total = 0;
  for (let i = 0; i < source.length; i++) {
    const a = source[i]!;
    const b = source[(i + 1) % source.length]!;
    total += Math.hypot(b[0] - a[0], b[1] - a[1]);
    cum.push(total);
  }
  if (total <= 1e-9) {
    const center = source[0]!;
    return Array.from({ length: target }, (_, k) => {
      const angle = (k / target) * Math.PI * 2;
      return [center[0] + Math.cos(angle) * 0.001, center[1] + Math.sin(angle) * 0.001];
    });
  }

  if (target <= source.length) {
    const out: P2[] = [];
    for (let k = 0; k < target; k++) {
      const dist = (total * k) / target;
      let i = 0;
      while (i < source.length - 1 && cum[i + 1]! < dist) i++;
      const a = source[i]!;
      const b = source[(i + 1) % source.length]!;
      const seg = cum[i + 1]! - cum[i]! || 1e-9;
      const f = Math.min(1, Math.max(0, (dist - cum[i]!) / seg));
      out.push([a[0] + (b[0] - a[0]) * f, a[1] + (b[1] - a[1]) * f]);
    }
    return out;
  }

  const segLen = source.map((_, i) => Math.max(1e-9, cum[i + 1]! - cum[i]!));
  const alloc = segLen.map((len) => Math.max(1, Math.floor((target * len) / total)));
  let assigned = alloc.reduce((s, x) => s + x, 0);
  let longest = 0;
  for (let i = 1; i < source.length; i += 1) if (segLen[i]! > segLen[longest]!) longest = i;
  alloc[longest]! += target - assigned;
  assigned = alloc.reduce((s, x) => s + x, 0);
  if (assigned !== target) alloc[longest]! += target - assigned;

  const out: P2[] = [];
  for (let i = 0; i < source.length; i++) {
    const a = source[i]!;
    const b = source[(i + 1) % source.length]!;
    const steps = alloc[i]!;
    for (let s = 0; s < steps; s += 1) {
      const f = steps === 1 ? 0 : s / (steps - 1);
      out.push([a[0] + (b[0] - a[0]) * f, a[1] + (b[1] - a[1]) * f]);
    }
  }
  if (out.length !== target) {
    const fallback = fallbackRectRing(0.01, 0, -0.02);
    return normalizeRingToCount(fallback, target);
  }
  return out;
}

/** 生成某站位截面环；点数归一到 `targetCount`，保证跨站位一致。 */
export function stationRing(station: ProfileStation, segments: number, targetCount?: number): P2[] {
  const shape = normalizeShape(station.shape);
  const ring = ringOf(shape, station.halfW, station.topY, station.bottomY, station.bevel, segments);
  if (!targetCount) return ring;
  return normalizeRingToCount(ring, targetCount);
}

/** 站位 t 值归一化：未声明 / 非有限 t 按序列位置回填，保证插值区间有效。 */
export function normalizeStationT(stations: readonly ProfileStation[]): readonly ProfileStation[] {
  if (stations.length === 0) return stations;
  return stations.map((st, i) => {
    const t = typeof st.t === "number" && Number.isFinite(st.t)
      ? st.t
      : stations.length === 1 ? 0 : i / (stations.length - 1);
    return t === st.t ? st : { ...st, t: Math.min(1, Math.max(0, t)) };
  });
}

/** 标量三次平滑（Catmull-Rom 转 Hermite）插值；越界钳制端点。 */
function smoothField(
  stations: readonly ProfileStation[],
  t: number,
  field: "halfW" | "topY" | "bottomY" | "bevel",
): number {
  const n = stations.length;
  if (n === 1) return stations[0]![field];
  const clamped = Math.min(1, Math.max(0, t));
  const scaled = clamped * (n - 1);
  const i = Math.min(n - 2, Math.floor(scaled));
  const f = scaled - i;
  const a = stations[i]!;
  const b = stations[i + 1]!;
  const p0 = stations[Math.max(0, i - 1)]!;
  const p1 = stations[Math.min(n - 1, i + 2)]!;
  const v0 = a[field];
  const v1 = b[field];
  const m0 = (v1 - p0[field]) / 2;
  const m1 = (p1[field] - v0) / 2;
  const f2 = f * f;
  const f3 = f2 * f;
  const h00 = 2 * f3 - 3 * f2 + 1;
  const h10 = f3 - 2 * f2 + f;
  const h01 = -2 * f3 + 3 * f2;
  const h11 = f3 - f2;
  return h00 * v0 + h10 * m0 + h01 * v1 + h11 * m1;
}

/**
 * 平滑插值站位；`smooth` 为 true 时半宽 / 高度 / 倒角走三次平滑，否则线性插值。
 * 形状取相邻站位中更靠近 t 的一方；twist/offset/scale 线性混合。
 */
export function sampleStation(
  stations: readonly ProfileStation[],
  t: number,
  smooth = true,
): ProfileStation {
  if (stations.length === 0) throw new Error("[stations] stations 不能为空");
  if (stations.length === 1) return stations[0]!;
  const normalized = normalizeStationT(stations);
  const clamped = Math.min(1, Math.max(0, t));
  const scaled = clamped * (normalized.length - 1);
  const index = Math.min(normalized.length - 2, Math.floor(scaled));
  const frac = scaled - index;
  const a = normalized[index]!;
  const b = normalized[index + 1]!;
  const mix = (x: number, y: number): number => x + (y - x) * frac;
  const halfW = smooth ? smoothField(normalized, clamped, "halfW") : mix(a.halfW, b.halfW);
  const topY = smooth ? smoothField(normalized, clamped, "topY") : mix(a.topY, b.topY);
  const bottomY = smooth ? smoothField(normalized, clamped, "bottomY") : mix(a.bottomY, b.bottomY);
  const bevel = smooth ? smoothField(normalized, clamped, "bevel") : mix(a.bevel, b.bevel);
  const twist = mix(a.twist ?? 0, b.twist ?? 0);
  const offA = a.offset ?? [0, 0];
  const offB = b.offset ?? [0, 0];
  const offset: [number, number] = [mix(offA[0], offB[0]), mix(offA[1], offB[1])];
  const scA = a.scale ?? [1, 1];
  const scB = b.scale ?? [1, 1];
  const scale: [number, number] = [mix(scA[0], scB[0]), mix(scA[1], scB[1])];
  const halfWRaw = Math.max(0.001, halfW);
  const topYClamped = Math.max(topY, bottomY + 0.002);
  const bottomYClamped = Math.min(bottomY, topYClamped - 0.002);
  const bevelClamped = Math.max(0, bevel);
  const shape = blendShape(normalizeShape(a.shape), normalizeShape(b.shape), frac);
  return {
    t: clamped,
    halfW: halfWRaw,
    topY: topYClamped,
    bottomY: bottomYClamped,
    bevel: bevelClamped,
    shape,
    ...(twist !== 0 ? { twist } : {}),
    ...(offset[0] !== 0 || offset[1] !== 0 ? { offset } : {}),
    ...(scale[0] !== 1 || scale[1] !== 1 ? { scale } : {}),
  };
}
