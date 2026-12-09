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
import type { LayoutRole } from "./config.js";
import { lineSlotCount } from "./density.js";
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

/**
 * 单件姿态的随机包络：规律来自成组关系，随机只作用于关系内的每件姿态。
 *
 * - 位置抖动在 x/z 上独立采样；`y` 是离地抬升（堆叠/码放），不再向下压；
 * - 朝向是混合分布：默认偏置 `baseYaw ± spread`，`freeChance` 命中后改为全向；
 * - 倾斜按概率命中，`rx/rz` 各自在 ±max 内采样，并做落地补偿避免悬空；
 * - `scale` 是实例层尺寸微差的占位字段，座位层不消费。
 *
 * 包络缺省（字段全 0 或未给 rng）时，座位坐标/朝向与改造前逐位一致。
 */
export interface RandomEnvelope {
  readonly position?: {
    /** 沿 x 抖动上限（米）。 */
    readonly x?: number;
    /** 沿 z 抖动上限（米）。 */
    readonly z?: number;
    /** 离地抬升（米）：堆叠/码放用，不向下。 */
    readonly y?: number;
  };
  readonly yaw?: {
    /** 朝向偏置半幅（弧度）：yaw = base ± spread。 */
    readonly spread?: number;
    /** 命中后改为全向 [0, 2π) 的概率（0–1）。 */
    readonly freeChance?: number;
  };
  readonly tilt?: {
    /** 倾斜概率（0–1）。 */
    readonly chance?: number;
    /** 最大倾斜角（弧度）：rx/rz 各自在 ±max 内采样。 */
    readonly max?: number;
  };
  /** 可选：实例尺寸微差（倍率区间）；座位层不消费，留给实例/渲染层。 */
  readonly scale?: { readonly min?: number; readonly max?: number };
}

export interface FormationSpec {
  readonly kind: FormationKind;
  readonly count?: Partial<FormationCount>;
  readonly gap?: Partial<FormationGap>;
  /** 排列方向：默认顺宿主长边 */
  readonly align?: "host-long" | "axis-x" | "axis-z";
  /** 座位抖动上限（米）；默认 0.03，保持"摆过"但不破坏成排观感 */
  readonly jitter?: number;
  /** 单件姿态随机包络；缺省即为 0，输出与改造前一致。 */
  readonly random?: RandomEnvelope;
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
  /** 房间语义角色：进入线密度公式的角色系数 R；缺省按 main 基准。 */
  readonly role?: LayoutRole;
  /** 全局密度档 S；缺省 1，即不缩放。 */
  readonly scale?: number;
}

export interface FormationSeat {
  readonly x: number;
  readonly z: number;
  /** 离地抬升（米）：未倾斜/未堆叠时为 0。 */
  readonly y: number;
  readonly yaw: number;
  /** 倾斜角（绕世界 x，弧度；顺序 YXZ）；未倾斜为 0。 */
  readonly rx: number;
  /** 倾斜角（绕世界 z，弧度；顺序 YXZ）；未倾斜为 0。 */
  readonly rz: number;
}

const TAU = Math.PI * 2;
const EPS = 1e-6;

function clamp(value: number, min: number, max: number): number {
  return Math.min(max, Math.max(min, value));
}

/**
 * 件数公式：`n = clamp(round(floor + q_c · L · R(role) · S), n_min, n_max)`。
 * 宿主越长排面越完整；上下限由规则表约束。
 */
export function formationCount(
  spec: FormationSpec,
  hostLongEdge: number,
  role: LayoutRole = "main",
  scale = 1,
): number {
  const floor = spec.count?.base ?? 2;
  const perMeter = spec.count?.perMeter ?? 0;
  const min = spec.count?.min ?? 2;
  const max = spec.count?.max ?? 4;
  const raw = lineSlotCount(perMeter, floor, hostLongEdge, role, scale);
  return clamp(raw, Math.min(min, max), Math.max(min, max));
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

function clamp01(value: number): number {
  return Math.min(1, Math.max(0, value));
}

/**
 * 把基础座位（关系内的理想落点）套上随机包络，产出单件姿态。
 * 包络缺省或没有 rng 时，原样返回 y=0、rx=rz=0、朝向不变的座位。
 */
function envelopeSeat(
  spec: FormationSpec,
  ctx: FormationContext,
  base: { x: number; z: number; yaw: number },
): FormationSeat {
  const env = spec.random;
  const rng = ctx.rng;
  if (!env || !rng) {
    return { x: base.x, z: base.z, y: 0, yaw: base.yaw, rx: 0, rz: 0 };
  }

  let x = base.x;
  let z = base.z;
  let y = 0;
  if (env.position) {
    const px = Math.max(0, env.position.x ?? 0);
    const pz = Math.max(0, env.position.z ?? 0);
    if (px > 0) x += rng.float(-px, px);
    if (pz > 0) z += rng.float(-pz, pz);
    y = Math.max(0, env.position.y ?? 0);
  }

  let yaw = base.yaw;
  if (env.yaw) {
    const freeChance = clamp01(env.yaw.freeChance ?? 0);
    if (freeChance > 0 && rng.chance(freeChance)) {
      yaw = rng.next() * TAU;
    } else {
      const spread = Math.max(0, env.yaw.spread ?? 0);
      if (spread > 0) yaw = base.yaw + rng.float(-spread, spread);
    }
    // 规范到 [0, 2π)：存储与下游碰撞口径一致，负偏置不再外泄。
    yaw = ((yaw % TAU) + TAU) % TAU;
  }

  let rx = 0;
  let rz = 0;
  if (env.tilt) {
    const chance = clamp01(env.tilt.chance ?? 0);
    const max = Math.max(0, env.tilt.max ?? 0);
    if (chance > 0 && max > 0 && rng.chance(chance)) {
      rx = rng.float(-max, max);
      rz = rng.float(-max, max);
      // 落地补偿：倾斜后低端触地，抬升量 = sin|rx|×半深 + sin|rz|×半宽，避免悬空穿地。
      const lift = Math.sin(Math.abs(rx)) * ctx.item.ez + Math.sin(Math.abs(rz)) * ctx.item.ex;
      y = Math.max(y, lift);
    }
  }

  return { x, z, y, yaw, rx, rz };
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
    seats.push(envelopeSeat(spec, ctx, { x, z, yaw }));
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
    seats.push(envelopeSeat(spec, ctx, { x, z, yaw: 0 }));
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
    seats.push(envelopeSeat(spec, ctx, { x, z, yaw }));
  }
  return seats;
}

/** 按规则产出候选座位；越界的座位直接丢弃，由调用方再做障碍/门扇区过滤。 */
export function formationSeats(spec: FormationSpec, ctx: FormationContext): FormationSeat[] {
  const hostLong = Math.max(ctx.host.ex, ctx.host.ez) * 2;
  const count = formationCount(spec, hostLong, ctx.role ?? "main", ctx.scale ?? 1);
  if (spec.kind === "cluster") return clusterSeats(spec, ctx, count);
  if (spec.kind === "grid") return gridSeats(spec, ctx, count);
  return rowSeats(spec, ctx, count);
}

/**
 * 对外层链路（环带排、配件贴边）单独开放的包络采样：
 * 给定一个基础座位（关系内的理想落点），返回套完随机包络后的单件姿态。
 * 不生成排面、不挑宿主，排数/预算/大门约束仍由调用方守住。
 */
export function sampleEnvelopeSeat(
  spec: FormationSpec,
  ctx: FormationContext,
  base: { x: number; z: number; yaw: number },
): FormationSeat {
  return envelopeSeat(spec, ctx, base);
}
