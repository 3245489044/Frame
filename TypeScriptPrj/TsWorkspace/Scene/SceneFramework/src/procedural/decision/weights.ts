/**
 * 权重合成：`effective = baseWeight × Π factor`（唯一公式）。
 *
 * - 因子按请求给出的 id 顺序连乘（顺序由注册表声明，调用点不得重排）；
 * - 每步结果合法化为非负有限数（NaN / 负数按 0，与轮盘 `positiveWeight` 同口径）；
 * - 条目可在 `decision.factors[id]` 上给逐条目覆盖乘数；
 * - 本文件不读随机、不读域契约。
 */

import type { FactorOutcome, RuleEntry, WeightBreakdown, WeightFactor } from "./types.js";

/** 权重合法化：只接受有限正数，其余按 0 处理。 */
export function positiveWeight(weight: number): number {
  return Number.isFinite(weight) && weight > 0 ? weight : 0;
}

/** 命名权重因子注册表：产品侧启动期一次性登记，引擎只按 id 取。 */
export class WeightFactorRegistry<Ctx = unknown> {
  private readonly factors = new Map<string, WeightFactor<Ctx>>();
  /** 登记即记名：id 账本独立于 Map，`ids()` 不依赖迭代器展开（产物降级 / ES5 helper 下同样可靠）。 */
  private readonly order: string[] = [];

  register(...factors: readonly WeightFactor<Ctx>[]): this {
    for (const factor of factors) {
      if (this.factors.has(factor.id)) throw new Error(`WeightFactor 重复登记：${factor.id}`);
      this.factors.set(factor.id, factor);
      this.order.push(factor.id);
    }
    return this;
  }

  has(id: string): boolean {
    return this.factors.has(id);
  }

  ids(): string[] {
    return this.order.slice();
  }

  /** 按 id 顺序解析；未登记的 id 直接抛错（配置错误应在启动期暴露）。 */
  resolve(ids: readonly string[]): readonly WeightFactor<Ctx>[] {
    return ids.map((id) => {
      const factor = this.factors.get(id);
      if (!factor) throw new Error(`WeightFactor 未登记：${id}`);
      return factor;
    });
  }
}

function normalizeOutcome(raw: number | FactorOutcome, min: number | undefined): FactorOutcome {
  const factor = typeof raw === 'number' ? raw : raw.factor;
  const note = typeof raw === 'number' ? undefined : raw.note;
  const floor = min !== undefined && Number.isFinite(min) ? min : 0;
  const clamped = positiveWeight(factor);
  return { factor: Math.max(floor, clamped), ...(note ? { note } : {}) };
}

/** 逐条目合成（引擎与批量入口共用同一份实现）。 */
export function composeEntry<Ctx>(
  entry: RuleEntry,
  factors: readonly WeightFactor<Ctx>[],
  ctx: Ctx,
  decay = 1,
): WeightBreakdown {
  let effective = positiveWeight(entry.baseWeight);
  const breakdown: Record<string, number> = {};
  for (const factor of factors) {
    const outcome = normalizeOutcome(factor.weightFor(entry, ctx), factor.min);
    const hint = entry.decision?.factors?.[factor.id];
    const hintFactor = hint === undefined ? 1 : positiveWeight(hint);
    const factorValue = outcome.factor * hintFactor;
    breakdown[factor.id] = factorValue;
    effective = positiveWeight(effective * factorValue);
  }
  const decayFactor = Number.isFinite(decay) && decay > 0 ? decay : 0;
  if (decayFactor !== 1) effective = positiveWeight(effective * decayFactor);
  return { key: entry.id, base: positiveWeight(entry.baseWeight), factors: breakdown, effective };
}

/**
 * 逐条目合成有效权重。`factors` 顺序即连乘顺序；空因子表 = 只做基准合法化。
 */
export function composeWeights<Ctx>(
  entries: readonly RuleEntry[],
  factors: readonly WeightFactor<Ctx>[],
  ctx: Ctx,
): WeightBreakdown[] {
  return entries.map((entry) => composeEntry(entry, factors, ctx));
}