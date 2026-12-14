/**
 * 资产加权抽取：角色权重 × 同款衰减 × 主题分级倍率，以及 Fenwick 权重索引。
 * 抽样口径统一为 `rng.next() * 总和`，按下标顺序找第一个前缀和越过的候选。
 */

import type { Rng } from "scene-framework";

import type { LayoutRole } from "../../config.js";
import { gradeOf, themeWeightOf, type ThemeSpec } from "../theme.js";
import type { NormalizedAssetSpec, WeightIndex } from "./types.js";
import { assetWeightForRole } from "./geometry.js";

/** 按权重抽一个；权重必须为正，全部为 0 时按均分兜底。 */
export function weightedPick<T>(items: readonly T[], weightOf: (item: T) => number, rng: Rng): T | null {
  if (items.length === 0) return null;
  let total = 0;
  for (const item of items) total += Math.max(0, weightOf(item));
  if (total <= 0) return items[rng.int(0, items.length - 1)];
  let cursor = rng.next() * total;
  for (const item of items) {
    cursor -= Math.max(0, weightOf(item));
    if (cursor <= 0) return item;
  }
  return items[items.length - 1];
}

/** 资产选择：按角色权重 × 去重权重，避免同一间房里同一模型刷满。 */
export function pickAssetForClass(
  assets: readonly NormalizedAssetSpec[],
  request: {
    readonly className: string;
    readonly role: LayoutRole;
    readonly uses: ReadonlyMap<string, number>;
    readonly rng: Rng;
    /** 被排除的资产（簇已满、或上一个候选排不下）。 */
    readonly exclude?: ReadonlySet<string>;
    /** 限定材质：decor=可穿行小件，solid=实体掩体；缺省不限。 */
    readonly material?: 'decor' | 'solid';
  },
): NormalizedAssetSpec | null {
  const pool = assets.filter(
    (asset) =>
      asset.classes.includes(request.className) &&
      (!asset.roles || asset.roles.includes(request.role)) &&
      !request.exclude?.has(asset.id) &&
      (request.material === undefined ||
        (request.material === 'decor' ? !asset.solid : asset.solid)),
  );
  return weightedPick(
    pool,
    (asset) => {
      const base = assetWeightForRole(asset, request.role);
      const uses = request.uses.get(asset.id) ?? 0;
      // 实体掩体强去重，避免一房刷满同一种掩体；装饰中等去重，既能成簇重复，
      // 又不会让先抽中的一件一路霸榜、把同槽其它候选挤成个位数（赢家通吃）。
      const decay = asset.solid ? 1 + uses : 1 + uses * 0.5;
      return base / decay;
    },
    request.rng,
  );
}

/**
 * 目录按「槽位类别 × 实体/装饰」预分组，避免每次选件全目录扫描。
 * 键为 `${className}::${material ?? 'any'}`；角色过滤仍在选件时按 role 做。
 */
export function groupAssetsByClass(
  assets: readonly NormalizedAssetSpec[],
): ReadonlyMap<string, readonly NormalizedAssetSpec[]> {
  const groups = new Map<string, NormalizedAssetSpec[]>();
  const materialKey = (asset: NormalizedAssetSpec): string => (asset.solid ? 'solid' : 'decor');
  for (const asset of assets) {
    for (const className of asset.classes) {
      for (const material of [materialKey(asset), 'any'] as const) {
        const key = `${className}::${material}`;
        let bucket = groups.get(key);
        if (!bucket) groups.set(key, (bucket = []));
        bucket.push(asset);
      }
    }
  }
  return groups;
}

/** 从预分组里按类别 + 材质取候选；过滤条件与 pickAssetForClass 一致（角色/排除仍在调用方）。 */
export function poolFromGroup(
  groups: ReadonlyMap<string, readonly NormalizedAssetSpec[]>,
  request: { readonly className: string; readonly material?: 'decor' | 'solid' },
): readonly NormalizedAssetSpec[] {
  const material = request.material ?? 'any';
  return groups.get(`${request.className}::${material}`) ?? [];
}

/** 选件权重：角色基准 × 同款衰减 × 主题分级倍率。抽成函数供池缓存复用同一口径。 */
export function weightOf(request: {
  readonly role: LayoutRole;
  readonly uses: ReadonlyMap<string, number>;
  readonly themeContext?: { primary: ThemeSpec; companions: readonly string[] } | null;
}): (asset: NormalizedAssetSpec) => number {
  const themedContext = request.themeContext ?? null;
  return (asset) => {
    const base = assetWeightForRole(asset, request.role);
    const uses = request.uses.get(asset.id) ?? 0;
    const decay = asset.solid ? 1 + uses : 1 + uses * 0.5;
    let mult = 1;
    if (themedContext && asset.theme) {
      mult = themeWeightOf(gradeOf(asset.theme, themedContext.primary, themedContext.companions));
    }
    return (base / decay) * mult;
  };
}

/**
 * 在已过滤类别的候选池里选件；角色 / 排除 / 材质 / 去重权重口径与
 * `pickAssetForClass` 一致，供预分组索引复用，避免重复全目录扫描。
 *
 * 试过但**最终没采用**的"多铺型号"做法（2026-12-09，4 种子并集）：
 * - 未上车件加权（fresh ×1.35）：覆盖率 439 → 413；
 * - 按种子把权重偏置到池子某一段（分区 ×1.45 / ×1.15）：439 → 423 / 409。
 * 两者都让单图总件数从 ~750 掉到 ~700：选件偏好改变了件尺寸分布，先烧完按面积计的
 * 覆盖率预算，反而少见到模型。结论：提覆盖率要给容量，不是给选件加偏置。
 */
export function pickAssetFromPool(
  pool: readonly NormalizedAssetSpec[],
  request: {
    readonly role: LayoutRole;
    readonly uses: ReadonlyMap<string, number>;
    readonly rng: Rng;
    readonly exclude?: ReadonlySet<string>;
    readonly material?: 'decor' | 'solid';
    /** 簇主题标签（旧匹配）：命中同标签候选优先，没有则退回全池。 */
    readonly theme?: string;
    /** 主题分级上下文：主主题 + 配套族；提供后按分级权重梯度选件。 */
    readonly themeContext?: { primary: ThemeSpec; companions: readonly string[] } | null;
  },
): NormalizedAssetSpec | null {
  const filtered = pool.filter(
    (asset) =>
      (!asset.roles || asset.roles.includes(request.role)) &&
      !request.exclude?.has(asset.id) &&
      (request.material === undefined ||
        (request.material === 'decor' ? !asset.solid : asset.solid)),
  );
  const themedContext = request.themeContext ?? null;
  // 无分级上下文时退回旧标签白名单；有上下文时主池只收主主题 + 配套族，
  // 跨域点缀不进主池，仅在主池为空时兜底。
  const themed =
    !themedContext && request.theme
      ? filtered.filter((asset) => asset.tags.includes(request.theme as string))
      : [];
  const themedPool = themedContext
    ? filtered.filter((asset) => {
        if (!asset.theme) return false;
        const grade = gradeOf(asset.theme, themedContext.primary, themedContext.companions);
        return grade === "primary" || grade === "companion";
      })
    : [];
  const picked = themedContext
    ? themedPool.length > 0
      ? themedPool
      : filtered
    : themed.length >= 2
      ? themed
      : filtered;
  return weightedPick(picked, weightOf(request), request.rng);
}

/**
 * 权重索引：Fenwick（树状数组）前缀和。
 *
 * 为什么不用「数组过滤 + 逐项累加」：自动排布是拒绝采样，同一槽位一次摆放要抽上百次，
 * 每次重算总和与线性扫描都是 O(候选数)。这里把总和变成 O(1)、抽样变成 O(log n)，
 * 同款衰减按 id 改一个叶子即可，不需要重建。
 *
 * 抽样口径与 `weightedPick` 一致：`rng.next() * 总和`，按下标顺序找第一个前缀和越过的候选。
 */
export function createWeightIndex(
  items: readonly NormalizedAssetSpec[],
  weightAt: (asset: NormalizedAssetSpec) => number,
): WeightIndex {
  const count = items.length;
  const leaf = new Float64Array(count);
  /** 基准权重：衰减一律按「基准 × 系数」覆盖，避免连乘漂移。 */
  const base = new Float64Array(count);
  const tree = new Float64Array(count + 1);
  const position = new Map<string, number>();
  let totalWeight = 0;
  for (let i = 0; i < count; i++) {
    const weight = Math.max(0, weightAt(items[i]));
    base[i] = weight;
    leaf[i] = weight;
    totalWeight += weight;
    position.set(items[i].id, i);
  }
  // 线性建树：每个节点先把自身计入，再并到父节点。
  for (let i = 1; i <= count; i++) {
    tree[i] += leaf[i - 1];
    const parent = i + (i & -i);
    if (parent <= count) tree[parent] += tree[i];
  }

  const writeLeaf = (index: number, weight: number): void => {
    const delta = weight - leaf[index];
    if (delta === 0) return;
    leaf[index] = weight;
    totalWeight += delta;
    for (let node = index + 1; node <= count; node += node & -node) tree[node] += delta;
  };

  return {
    size: count,
    total: () => totalWeight,
    leafWeight(id) {
      const index = position.get(id);
      return index === undefined ? undefined : leaf[index];
    },
    scaleWeight(id, factor) {
      const index = position.get(id);
      if (index === undefined) return;
      writeLeaf(index, Math.max(0, base[index] * factor));
    },
    pick(rng, exclude) {
      if (count === 0) return null;
      const saved: number[] = [];
      if (exclude && exclude.size > 0) {
        for (const id of exclude) {
          const index = position.get(id);
          if (index === undefined || leaf[index] === 0) continue;
          saved.push(index, leaf[index]);
          writeLeaf(index, 0);
        }
      }
      let picked: NormalizedAssetSpec | null = null;
      if (totalWeight > 0) {
        let target = rng.next() * totalWeight;
        let cursor = 0;
        let step = 1;
        while (step * 2 <= count) step *= 2;
        for (; step > 0; step >>= 1) {
          const next = cursor + step;
          if (next <= count && tree[next] <= target) {
            cursor = next;
            target -= tree[next];
          }
        }
        picked = cursor < count ? items[cursor] : items[count - 1];
      }
      for (let i = saved.length - 2; i >= 0; i -= 2) writeLeaf(saved[i], saved[i + 1]);
      return picked;
    },
  };
}
