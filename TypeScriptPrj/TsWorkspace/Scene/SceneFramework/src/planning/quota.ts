/**
 * 配额分配器（通用）：把「能力预检 → 剔除记账 → 保底槽 → 加权轮换填充 → 缺口记账」抽成纯算法。
 *
 * 确定性：只依赖输入序列、权重与容量，不读跨会话状态。
 * 1. 不可用项进 excluded（带诊断载荷），不静默占位；
 * 2. 可用项按权重降序（同权重保持输入序）各占一个保底槽；容量不足的进 shortfall；
 * 3. 保底后的剩余名额按「已分配数 / 权重」最小者填充（平手取已分配数更少、再取输入序更前）。
 */

export interface QuotaItemResult<TItem, TDiagnostic> {
  readonly available: boolean;
  readonly diagnostics: readonly TDiagnostic[];
}

export interface QuotaRequest<TItem, TBucket extends string, TDiagnostic> {
  readonly items: readonly TItem[];
  readonly bucket: TBucket;
  readonly capacity: number;
  readonly check: (item: TItem) => QuotaItemResult<TItem, TDiagnostic>;
  /** 权重；非有限/非正数回落 1。 */
  readonly weightOf?: (item: TItem) => number;
}

export interface QuotaSlot<TItem, TBucket extends string> {
  readonly item: TItem;
  readonly bucket: TBucket;
  readonly guaranteed: boolean;
}

export interface QuotaExcluded<TItem, TBucket extends string, TDiagnostic> {
  readonly item: TItem;
  readonly bucket: TBucket;
  readonly diagnostics: readonly TDiagnostic[];
}

export interface QuotaCapacity {
  readonly budget: number;
  readonly available: number;
  readonly placed: number;
  readonly excluded: number;
  readonly shortfall: number;
}

export interface QuotaPlan<TItem, TBucket extends string, TDiagnostic> {
  readonly slots: readonly QuotaSlot<TItem, TBucket>[];
  readonly excluded: readonly QuotaExcluded<TItem, TBucket, TDiagnostic>[];
  readonly shortfall: readonly TItem[];
  readonly capacity: QuotaCapacity;
}

const FILL_EPS = 1e-12;

export function allocateQuota<TItem, TBucket extends string, TDiagnostic>(
  request: QuotaRequest<TItem, TBucket, TDiagnostic>,
): QuotaPlan<TItem, TBucket, TDiagnostic> {
  const { items, bucket, capacity, check, weightOf } = request;
  const available: TItem[] = [];
  const excluded: QuotaExcluded<TItem, TBucket, TDiagnostic>[] = [];

  for (const item of items) {
    const result = check(item);
    if (result.available) available.push(item);
    else excluded.push({ item, bucket, diagnostics: result.diagnostics });
  }

  const weightFor = (item: TItem): number => {
    const raw = weightOf ? weightOf(item) : 1;
    return Number.isFinite(raw) && raw > 0 ? raw : 1;
  };
  const ordered = available
    .map((item, index) => ({ item, weight: weightFor(item), index }))
    .sort((a, b) => b.weight - a.weight || a.index - b.index);

  const slots: QuotaSlot<TItem, TBucket>[] = [];
  const shortfall: TItem[] = [];
  const placed = new Map<number, number>();

  const availableCount = ordered.length;
  if (availableCount > 0 && capacity > 0) {
    const guaranteedCount = Math.min(availableCount, capacity);
    for (let i = 0; i < guaranteedCount; i += 1) {
      const entry = ordered[i]!;
      slots.push({ item: entry.item, bucket, guaranteed: true });
      placed.set(entry.index, 1);
    }
    for (let i = guaranteedCount; i < availableCount; i += 1) {
      shortfall.push(ordered[i]!.item);
    }
    for (let i = guaranteedCount; i < capacity; i += 1) {
      let best = ordered[0]!;
      let bestCount = placed.get(best.index) ?? 0;
      let bestRatio = bestCount / best.weight;
      for (const candidate of ordered.slice(1)) {
        const count = placed.get(candidate.index) ?? 0;
        const ratio = count / candidate.weight;
        const better = ratio < bestRatio - FILL_EPS || (Math.abs(ratio - bestRatio) <= FILL_EPS && count < bestCount);
        if (better) {
          best = candidate;
          bestCount = count;
          bestRatio = ratio;
        }
      }
      slots.push({ item: best.item, bucket, guaranteed: false });
      placed.set(best.index, bestCount + 1);
    }
  }

  return {
    slots,
    excluded,
    shortfall,
    capacity: {
      budget: capacity,
      available: availableCount,
      placed: slots.length,
      excluded: excluded.length,
      shortfall: shortfall.length,
    },
  };
}