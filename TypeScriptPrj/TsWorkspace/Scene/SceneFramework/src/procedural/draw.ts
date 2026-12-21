/**
 * 确定性抽取算子族：加权清单的取法。**只认数据，不认清单语义**（不引用任何产品目录）。
 *
 * 三个算子分工分开，混在一起就是"筛空就松一档、再空就退整组"的失真源头：
 *
 * - `pickWeighted`：软偏好。**约束先行**（filter 是硬过滤，不参与权重），再按权重轮盘；
 * - `pickWithoutReplacement`：同一父体量内不重复；
 * - `pickWithQuota`：欠额优先（把覆盖率从副作用改成显式约束）。
 *
 * 取数口径（决定可复现性）：
 * - 有候选时**恰好取一次**随机数，无论权重长什么样——权重改了不挪下游序列；
 * - 无候选时**不取**随机数，返回 `null`，调用方自己决定兜底；
 * - 权重全为 0 / 负数时退化为等概率，而不是除零。
 *
 * 账本：给了 `record` 回调就记一条 `DrawRecord`，没给就是零成本（不构造对象）。
 * 随机源是 `() => number`（`[0,1)`），与具体 Rng 实现解耦。
 */

export interface WeightedEntry<T> {
  readonly key: string;
  readonly value: T;
  readonly weight: number;
}

/** 池内条目：与 `WeightedEntry` 同形。 */
export type DrawItem<T> = WeightedEntry<T>;

export interface DrawPool<T> {
  readonly id: string;
  readonly items: readonly DrawItem<T>[];
}

/** 一条抽取记录（账本挂钩用）。 */
export interface DrawRecord {
  /** 归属层标签（适配层提供词表，框架只透传字符串）。 */
  readonly layer: string;
  /** 父体量可读路径（账本按它分组）。 */
  readonly path: string;
  readonly purpose: string;
  /** 清单 id。 */
  readonly pool: string;
  readonly key: string;
  readonly weight?: number;
}

/** 抽取上下文：层 / 路径 / 目的 + 可选账本回调。 */
export interface DrawContext {
  readonly layer: string;
  readonly path: string;
  readonly purpose: string;
  readonly record?: (event: DrawRecord) => void;
}

/** 硬约束：不满足的条目根本不进轮盘。 */
export type DrawConstraint<T> = (item: DrawItem<T>) => boolean;

/** 由 `[取值, 权重]` 表造池；`keyOf` 缺省用 `String(value)`。 */
export function drawPoolFrom<T>(
  id: string,
  entries: readonly (readonly [T, number])[],
  keyOf: (value: T) => string = (value) => String(value),
): DrawPool<T> {
  return {
    id,
    items: entries.map(([value, weight]) => ({ key: keyOf(value), value, weight })),
  };
}

function candidates<T>(pool: DrawPool<T>, filter?: DrawConstraint<T>): DrawItem<T>[] {
  if (pool.items.length === 0) return [];
  if (!filter) return [...pool.items];
  return pool.items.filter((item) => filter(item));
}

/**
 * 轮盘边界与退化策略（所有调用点显式选择，禁止各写一套累加循环）：
 * - `zeroTotal`：有效权重和 ≤ 0 时的结果；`uniform` 全条目等概率（框架默认）、`first` 取首项、`null` 无结果；
 * - `boundary`：落点恰好等于累计权重时的归属；`lt` 归下一项（框架默认），`le` 归当前项（旧玩法轮盘口径）。
 */
export interface RoulettePolicy {
  readonly zeroTotal?: 'uniform' | 'first' | 'null';
  readonly boundary?: 'lt' | 'le';
}

/** 权重合法化：只接受有限正数，其余按 0 处理；负权重不再污染总权重与命中区间。 */
function positiveWeight(weight: number): number {
  return Number.isFinite(weight) && weight > 0 ? weight : 0;
}

/** 落点钳到 [0, 1)；非法值按 0。 */
function safeRoll(roll: number): number {
  if (!Number.isFinite(roll)) return 0;
  if (roll <= 0) return 0;
  return Math.min(roll, 1 - Number.EPSILON);
}

/**
 * 裸表轮盘核心（无账本、无上下文）：
 * - 空表返回 `null`；
 * - 权重先合法化（负数 / NaN 视为 0），不再出现负权重扭曲分布；
 * - 有效权重和 ≤ 0 时按 `policy.zeroTotal`（默认等概率取一件）；
 * - 否则累加权重后按 `roll` 落点取；浮点兜底归最后一项。
 * `roll ∈ [0,1)`；上层各自负责权重预处理与随机数来源。
 */
export function roulettePick<T>(
  entries: readonly WeightedEntry<T>[],
  roll: number,
  policy: RoulettePolicy = {},
): WeightedEntry<T> | null {
  if (entries.length === 0) return null;
  const r = safeRoll(roll);
  const weights = entries.map((entry) => positiveWeight(entry.weight));
  let total = 0;
  for (const weight of weights) total += weight;
  if (!(total > 0)) {
    const zeroTotal = policy.zeroTotal ?? 'uniform';
    if (zeroTotal === 'null') return null;
    if (zeroTotal === 'first') return entries[0]!;
    return entries[Math.min(entries.length - 1, Math.floor(r * entries.length))]!;
  }
  let threshold = r * total;
  const hitWhenZero = policy.boundary === 'le';
  for (let index = 0; index < entries.length; index += 1) {
    threshold -= weights[index]!;
    if (hitWhenZero ? threshold <= 0 : threshold < 0) return entries[index]!;
  }
  return entries[entries.length - 1]!;
}

/** 权重轮盘；`roll` 已取好，便于把"取几次随机数"与"怎么用"分开。调用点已保证表非空。 */
function roulette<T>(items: readonly DrawItem<T>[], roll: number): DrawItem<T> {
  return roulettePick(items, roll)!;
}

function record<T>(context: DrawContext, pool: DrawPool<T>, item: DrawItem<T>): void {
  context.record?.({
    layer: context.layer,
    path: context.path,
    purpose: context.purpose,
    pool: pool.id,
    key: item.key,
    weight: item.weight,
  });
}

export interface PickOptions<T> extends DrawContext {
  readonly filter?: DrawConstraint<T>;
}

/** 软偏好抽取。 */
export function pickWeighted<T>(
  rng: () => number,
  pool: DrawPool<T>,
  options: PickOptions<T>,
): DrawItem<T> | null {
  const items = candidates(pool, options.filter);
  if (items.length === 0) return null;
  const item = roulette(items, rng());
  record(options, pool, item);
  return item;
}

/** 不重复抽取：`used` 里出现过的 key 直接出局。 */
export function pickWithoutReplacement<T>(
  rng: () => number,
  pool: DrawPool<T>,
  used: ReadonlySet<string>,
  options: PickOptions<T>,
): DrawItem<T> | null {
  return pickWeighted(rng, pool, {
    ...options,
    filter: (item) => !used.has(item.key) && (options.filter?.(item) ?? true),
  });
}

/**
 * 欠额优先：`remaining` 里计数 > 0 的条目优先；全满额（或表里没有）才回到整池。
 * `remaining` 用"还差几次"表达，调用方抽完自己减一——算子不持状态。
 */
export function pickWithQuota<T>(
  rng: () => number,
  pool: DrawPool<T>,
  remaining: ReadonlyMap<string, number>,
  options: PickOptions<T>,
): DrawItem<T> | null {
  const owed = (item: DrawItem<T>): boolean => (remaining.get(item.key) ?? 0) > 0;
  const withQuota = candidates(pool, (item) => owed(item) && (options.filter?.(item) ?? true));
  if (withQuota.length > 0) {
    const item = roulette(withQuota, rng());
    record(options, pool, item);
    return item;
  }
  return pickWeighted(rng, pool, options);
}

/** 清单覆盖：本次抽到的取值集合（门禁 / 探针用）。 */
export function distinctValues<T>(pool: DrawPool<T>): number {
  return new Set(pool.items.map((item) => item.key)).size;
}
