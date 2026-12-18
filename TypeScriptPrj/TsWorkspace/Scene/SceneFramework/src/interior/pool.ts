/**
 * 布置件池与容量纯函数（通用）：房间容量折算、加权取件、走廊 / 关系件分池。
 *
 * 只认注入的条目视图（权重 / 锚位 / 三轴尺寸）与显式策略阈值，不认件册、常量表、
 * 建筑风格；产品侧适配层把自身常量表绑成 `FurnishPoolPolicy` 后调用本文函数。
 * 零随机状态：随机只以 `roll`（[0,1) 标量）传入，便于调用方精确控制取数次数。
 */

import { clamp } from '../math/num.js';
import { roulettePick } from '../procedural/draw.js';

export interface FurnishPoolPolicy {
  /** 走廊件高度上限（米）：高于此值的贴墙件不进走廊池。 */
  readonly corridorMaxHeight: number;
  /** 关系件浅主件进深上限（米）。 */
  readonly deepMainMax: number;
  /** 小副件占地面积上限（m²）。 */
  readonly smallPartArea: number;
  /** 小副件最窄边上限（米）。 */
  readonly smallPartMaxEdge: number;
  /** 取件权重的下限兜底，避免零权重件被轮盘饿死。 */
  readonly minWeight: number;
}

/** 池内条目最小视图：三轴尺寸口径 `[w, d, h]`（米）。 */
export interface FurnishPoolItem {
  readonly weight: number;
  readonly anchor: string;
  readonly size: readonly number[];
}

/**
 * 一间房能放几件：面积给"容量"（`ceil(面积 / areaPerPart)`），上下限由调用方给。
 * 面积或单件折算非法时按 1 件保底，绝不返回 0 / NaN。
 */
export function roomAllowanceParts(area: number, maxPerRoom: number, areaPerPart: number): number {
  return clamp(Math.ceil(area / areaPerPart), 1, maxPerRoom);
}

/**
 * 按权重从候选池挑一件（给定一次轮盘标量 `roll`）。
 * `used` 为已用集合；无候选返回 null（不消费额外随机数——随机数由调用方先取）。
 */
export function pickWeightedPoolItem<T extends { readonly weight: number }>(
  items: Readonly<Record<string, T>>,
  ids: readonly string[],
  used: ReadonlySet<string>,
  roll: number,
  minWeight: number,
): string | null {
  const candidates = ids.filter((id) => items[id] && !used.has(id));
  if (candidates.length === 0) return null;
  const entries = candidates.map((id) => ({
    key: id,
    value: id,
    weight: Math.max(minWeight, items[id]!.weight),
  }));
  return roulettePick(entries, roll)?.key ?? null;
}

/** 走廊件池：只留"贴墙 + 不过高"的件（判据按高度与锚位，不按型号白名单）。 */
export function corridorPool<T extends FurnishPoolItem>(
  items: Readonly<Record<string, T>>,
  ids: readonly string[],
  policy: FurnishPoolPolicy,
): readonly string[] {
  return ids.filter((id) => {
    const item = items[id];
    return item !== undefined && item.anchor === 'wall' && item.size[2] <= policy.corridorMaxHeight;
  });
}

/** 关系件浅主件池：进深不超过 `deepMainMax`。 */
export function shallowPool<T extends FurnishPoolItem>(
  items: Readonly<Record<string, T>>,
  pool: readonly string[],
  policy: FurnishPoolPolicy,
): readonly string[] {
  return pool.filter((id) => (items[id]?.size[1] ?? Number.POSITIVE_INFINITY) <= policy.deepMainMax);
}

/** 关系件小副件池：占地不超过 `smallPartArea` 或最窄边不超过 `smallPartMaxEdge`。 */
export function smallPool<T extends FurnishPoolItem>(
  items: Readonly<Record<string, T>>,
  pool: readonly string[],
  policy: FurnishPoolPolicy,
): readonly string[] {
  return pool.filter((id) => {
    const size = items[id]?.size;
    return size
      ? size[0] * size[1] <= policy.smallPartArea || Math.min(size[0], size[1]) <= policy.smallPartMaxEdge
      : false;
  });
}

/** 组内选件池：关系件按"浅主件 + 小副件"分档，可选不足退回全池。 */
export function poolAt<T extends FurnishPoolItem>(
  items: Readonly<Record<string, T>>,
  pool: readonly string[],
  relation: string,
  index: number,
  policy: FurnishPoolPolicy,
): readonly string[] {
  if (relation === 'run') return pool;
  const wanted = index === 0 ? shallowPool(items, pool, policy) : smallPool(items, pool, policy);
  return wanted.length >= 1 ? wanted : pool;
}