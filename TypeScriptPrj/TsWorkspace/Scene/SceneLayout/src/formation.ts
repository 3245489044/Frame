/**
 * 摆位语法（formation）：把"一组同类件怎么摆"从代码里的临时坐标变成声明式数据。
 *
 * 输入只有三样东西：
 * - 宿主（大件/落点的中心与半尺寸）；
 * - 单件半尺寸（决定节距）；
 * - 空间度量（净距、抖动都由 `SpatialMetrics` 推导）。
 *
 * 输出是一组候选座位；是否真的放得下由调用方用 AABB / 门扇区 / 障碍统一过滤。
 * 这样"桶排成一排、托盘码一组、箱子上墙"是规则表的差异，不是又一段手写分支。
 */

import type { Rng } from "scene-framework";
import type { SpatialMetrics } from "./spatial.js";

export type FormationKind = "row" | "cluster" | "grid";

export interface FormationCount {
  /** 基准件数 */
  base: number;
  /** 每米宿主长边追加的件数 */
  perMeter: number;
  min: number;
  max: number;
}

export interface FormationGap {
  /** 固定净距（米） */
  base: number;
  /** 按单件长边追加的净距（米/米） */
  perExtent: number;
}

export interface FormationSpec {
  readonly kind: FormationKind;
  readonly count?: Partial<FormationCount>;
  readonly gap?: Partial<FormationGap>;
  /** 排列方向：默认顺宿主长边 */
  readonly align?: "host-long" | "axis-x" | "axis-z";
  /** 座位抖动上限（米）；默认 0.03，保持"摆过"但不破坏成排观感 */
  readonly jitter?: number;
}

export interface FormationExtent {
  readonly ex: number;
  readonly ez: number;
}

export interface FormationHost extends FormationExtent {
  readonly x: number;
  readonly z: number;
}

export interface FormationBounds {
  readonly minX: number;
  readonly maxX: number;
  readonly minZ: number;
  readonly maxZ: number;
}

export interface FormationContext {
  readonly host: FormationHost;
  readonly item: FormationExtent;
  readonly bounds: FormationBounds;
  readonly metrics: SpatialMetrics;
  readonly rng?: Rng;
}

export interface FormationSeat {
  readonly x: number;
  readonly z: number;
  readonly yaw: number;
}

const TAU = Math.PI * 2;
const EPS = 1e-6;

function clamp(value: number, min: number, max: number): number {
  return Math.min(max, Math.max(min, value));
}

/** 件数公式：宿主越长，排面越完整；上下限由规则表约束。 */
export function formationCount(spec: FormationSpec, hostLongEdge: number): number {
  const base = spec.count?.base ?? 2;
  const perMeter = spec.count?.perMeter ?? 0;
  const min = spec.count?.min ?? 2;
  const max = spec.count?.max ?? 4;
  return clamp(Math.round(base + perMeter * hostLongEdge), Math.min(min, max), Math.max(min, max));
}

/** 净距公式：固定缝 + 单件尺寸比例；小件靠得近，大件自然拉开。 */
export function formationGap(spec: FormationSpec, itemLongEdge: number, metrics: SpatialMetrics): number {
  const base = spec.gap?.base ?? metrics.itemGap;
  const perExtent = spec.gap?.perExtent ?? 0.25;
  return base + perExtent * itemLongEdge;
}

/** 单件转到 yaw 后的半尺寸。 */
export function extentAtYaw(item: FormationExtent, yaw: number): FormationExtent {
  const turned = Math.abs(Math.sin(yaw)) > 0.5;
  return turned ? { ex: item.ez, ez: item.ex } : { ex: item.ex, ez: item.ez };
}

function insideBounds(bounds: FormationBounds, x: number, z: number, ex: number, ez: number): boolean {
  return (
    x - ex >= bounds.minX - EPS &&
    x + ex <= bounds.maxX + EPS &&
    z - ez >= bounds.minZ - EPS &&
    z + ez <= bounds.maxZ + EPS
  );
}

function seatJitter(ctx: FormationContext, spec: FormationSpec): number {
  const limit = spec.jitter ?? 0.03;
  return ctx.rng ? ctx.rng.float(-limit, limit) : 0;
}

/** 沿宿主长边排一排；贴哪一侧由宿主到边界的余量决定。 */
function rowSeats(spec: FormationSpec, ctx: FormationContext, count: number): FormationSeat[] {
  const { host, item, bounds, metrics } = ctx;
  const axis =
    spec.align === "axis-x" ? "x" : spec.align === "axis-z" ? "z" : host.ex >= host.ez ? "x" : "z";
  const yaw = axis === "x" ? 0 : Math.PI / 2;
  const itemExt = extentAtYaw(item, yaw);
  const hostHalfAcross = axis === "x" ? host.ez : host.ex;
  const itemHalfAlong = axis === "x" ? itemExt.ex : itemExt.ez;
  const itemHalfAcross = axis === "x" ? itemExt.ez : itemExt.ex;
  const gap = formationGap(spec, Math.max(item.ex, item.ez) * 2, metrics);
  const pitch = itemHalfAlong * 2 + gap;

  // 两侧都试一遍：选"到边界余量更大"的那侧，天然避开贴墙的一条。
  const roomFor = (dir: 1 | -1): number => {
    const centerAcross = (axis === "x" ? host.z : host.x) + dir * (hostHalfAcross + gap + itemHalfAcross);
    const low = axis === "x" ? centerAcross - itemHalfAcross - bounds.minZ : centerAcross - itemHalfAcross - bounds.minX;
    const high = axis === "x" ? bounds.maxZ - centerAcross - itemHalfAcross : bounds.maxX - centerAcross - itemHalfAcross;
    return Math.min(low, high);
  };
  const dir: 1 | -1 = roomFor(1) >= roomFor(-1) ? 1 : -1;
  const across = (axis === "x" ? host.z : host.x) + dir * (hostHalfAcross + gap + itemHalfAcross);
  const start = (axis === "x" ? host.x : host.z) - ((count - 1) * pitch) / 2;

  const seats: FormationSeat[] = [];
  for (let i = 0; i < count; i += 1) {
    const along = start + i * pitch;
    const jitter = seatJitter(ctx, spec);
    const x = axis === "x" ? along : across + jitter;
    const z = axis === "x" ? across + jitter : along;
    if (!insideBounds(bounds, x, z, itemExt.ex, itemExt.ez)) continue;
    seats.push({ x, z, yaw });
  }
  return seats;
}

/** 绕宿主一圈散开；宿主退化为一个点时就是"小件聚会"。 */
function clusterSeats(spec: FormationSpec, ctx: FormationContext, count: number): FormationSeat[] {
  const { host, item, bounds, metrics } = ctx;
  const itemExt = extentAtYaw(item, 0);
  const gap = formationGap(spec, Math.max(item.ex, item.ez) * 2, metrics);
  const hostExt = Math.max(host.ex, host.ez);
  const radius = hostExt + gap + Math.max(itemExt.ex, itemExt.ez);
  const start = -Math.PI / 2;
  const seats: FormationSeat[] = [];
  for (let i = 0; i < count; i += 1) {
    const angle = start + (i * TAU) / count;
    const x = host.x + Math.cos(angle) * radius;
    const z = host.z + Math.sin(angle) * radius;
    if (!insideBounds(bounds, x, z, itemExt.ex, itemExt.ez)) continue;
    seats.push({ x, z, yaw: 0 });
  }
  return seats;
}

/** 贴宿主长边摆两列；列距按单件宽 + 净距。 */
function gridSeats(spec: FormationSpec, ctx: FormationContext, count: number): FormationSeat[] {
  const { host, item, bounds, metrics } = ctx;
  const axis = host.ex >= host.ez ? "x" : "z";
  const yaw = axis === "x" ? 0 : Math.PI / 2;
  const itemExt = extentAtYaw(item, yaw);
  const hostHalfAcross = axis === "x" ? host.ez : host.ex;
  const itemHalfAcross = axis === "x" ? itemExt.ez : itemExt.ex;
  const itemHalfAlong = axis === "x" ? itemExt.ex : itemExt.ez;
  const gap = formationGap(spec, Math.max(item.ex, item.ez) * 2, metrics);
  const lanePitch = itemHalfAcross * 2 + gap;
  const alongPitch = itemHalfAlong * 2 + gap;
  const lanes = 2;
  const columns = Math.ceil(count / lanes);
  const dir = (axis === "x" ? bounds.maxZ - host.z : bounds.maxX - host.x) >= (axis === "x" ? host.z - bounds.minZ : host.x - bounds.minX) ? 1 : -1;
  const acrossBase = (axis === "x" ? host.z : host.x) + dir * (hostHalfAcross + gap + itemHalfAcross);
  const alongBase = (axis === "x" ? host.x : host.z) - ((columns - 1) * alongPitch) / 2;

  const seats: FormationSeat[] = [];
  for (let i = 0; i < count; i += 1) {
    const lane = i % lanes;
    const column = Math.floor(i / lanes);
    const across = acrossBase + dir * lane * lanePitch;
    const along = alongBase + column * alongPitch;
    const x = axis === "x" ? along : across;
    const z = axis === "x" ? across : along;
    if (!insideBounds(bounds, x, z, itemExt.ex, itemExt.ez)) continue;
    seats.push({ x, z, yaw });
  }
  return seats;
}

/** 按规则产出候选座位；越界的座位直接丢弃，由调用方再做障碍/门扇区过滤。 */
export function formationSeats(spec: FormationSpec, ctx: FormationContext): FormationSeat[] {
  const hostLong = Math.max(ctx.host.ex, ctx.host.ez) * 2;
  const count = formationCount(spec, hostLong);
  if (spec.kind === "cluster") return clusterSeats(spec, ctx, count);
  if (spec.kind === "grid") return gridSeats(spec, ctx, count);
  return rowSeats(spec, ctx, count);
}
