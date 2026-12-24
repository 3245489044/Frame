/**
 * 抽取策略族（纯函数）：权重轮盘 / 优先级先行 / 无放回最小代价 / 归一退化。
 *
 * - `weighted`：单次轮盘（`roulettePick`，边界 `lt`、零总权 `uniform`）；
 * - `legacyWeighted`：与 `weighted` 同算法，独立 id 用于账本与迁移期开关标明"旧口径"；
 * - `priorityFirst`：取最高 `priority` 档后再轮盘，该档被清空时退回全部候选；
 * - `withoutReplacement`：按 `cost` 升序取首（同价取权重高者，再按序），不消耗随机数；
 * - `constrainedRetry`：与 `weighted` 同算法（重试循环由 `decideWithRetry` 承担），独立 id 便于读数。
 *
 * 策略不读全局状态、不持 RNG：`roll` 由引擎懒取后传入。
 */

import { roulettePick, type RoulettePolicy, type WeightedEntry } from "../draw.js";
import type { DrawPolicy, PolicyCandidate, PolicyInput, PolicyResult, FallbackKind } from "./types.js";
import { positiveWeight } from "./weights.js";

function toWeighted(candidates: readonly PolicyCandidate[]): WeightedEntry<string>[] {
  return candidates.map((candidate) => ({
    key: candidate.key,
    value: candidate.key,
    weight: candidate.weight,
  }));
}

/** 单次轮盘：空候选返回 null；零总权先保底集合等概率，再全池等概率（记 `fallback`）。 */
function runRoulette(
  candidates: readonly PolicyCandidate[],
  roll: number,
  roulette: RoulettePolicy = { zeroTotal: 'uniform', boundary: 'lt' },
): PolicyResult {
  if (candidates.length === 0) return { key: null, fallback: 'none' };
  let total = 0;
  for (const candidate of candidates) total += positiveWeight(candidate.weight);
  if (!(total > 0)) {
    const zeroTotal = roulette.zeroTotal ?? 'uniform';
    if (zeroTotal === 'null') return { key: null, fallback: 'none' };
    if (zeroTotal === 'first') return { key: candidates[0]!.key, fallback: 'pool-first' };
    const guarantees = candidates.filter((candidate) => candidate.guarantee === true);
    const pool = guarantees.length > 0 ? guarantees : candidates;
    const hit = roulettePick(toWeighted(pool), roll, { zeroTotal: 'uniform', boundary: roulette.boundary ?? 'lt' });
    const fallback: FallbackKind = guarantees.length > 0 ? 'guarantee' : 'pool-first';
    return { key: hit?.key ?? pool[0]!.key, fallback };
  }
  const hit = roulettePick(toWeighted(candidates), roll, {
    zeroTotal: roulette.zeroTotal ?? 'uniform',
    boundary: roulette.boundary ?? 'lt',
  });
  return { key: hit?.key ?? candidates[candidates.length - 1]!.key, fallback: 'none' };
}

/** 权重轮盘（框架缺省策略）。 */
export const weightedPolicy: DrawPolicy = {
  id: 'weighted',
  run(input: PolicyInput): PolicyResult {
    return runRoulette(input.candidates, input.roll);
  },
};

/** 迁移期旧口径轮盘（与 `weighted` 同算法；独立 id 进决策记录）。 */
export const legacyWeightedPolicy: DrawPolicy = {
  id: 'legacyWeighted',
  run(input: PolicyInput): PolicyResult {
    return runRoulette(input.candidates, input.roll);
  },
};

/** 优先级先行：最高优先级档内轮盘；该档为空退回全部候选。 */
export const priorityFirstPolicy: DrawPolicy = {
  id: 'priorityFirst',
  run(input: PolicyInput): PolicyResult {
    const { candidates, roll } = input;
    if (candidates.length === 0) return { key: null, fallback: 'none' };
    let top = -Infinity;
    for (const candidate of candidates) {
      const priority = candidate.priority ?? 0;
      if (priority > top) top = priority;
    }
    const tier = candidates.filter((candidate) => (candidate.priority ?? 0) === top);
    return runRoulette(tier.length > 0 ? tier : candidates, roll);
  },
};

/**
 * 最小代价贪心（确定性，`rollFree`：不取随机数）：代价升序 → 权重降序 → 原序。
 *
 * 候选合法性（F-03 兜底）：
 * - `cost` 必须显式给出且为有限数或 `+Infinity`；缺省 / NaN / −Infinity 直接抛错（调用方声明错误）；
 * - `cost === +Infinity` 表示明确不可选（如有效权重被清零的条目），不参与比较；
 * - 有效权重 ≤ 0 的候选不可选（与轮盘「零权重不出池」口径一致）；
 * - 过滤后为空返回 `{ key: null, fallback: 'none' }`，不硬选无效候选。
 */
export const withoutReplacementPolicy: DrawPolicy = {
  id: 'withoutReplacement',
  rollFree: true,
  run(input: PolicyInput): PolicyResult {
    const { candidates } = input;
    if (candidates.length === 0) return { key: null, fallback: 'none' };
    let best: PolicyCandidate | undefined;
    for (const candidate of candidates) {
      const cost = candidate.cost;
      if (cost === undefined || Number.isNaN(cost) || cost === Number.NEGATIVE_INFINITY) {
        throw new Error(`withoutReplacement 候选 cost 非法：${candidate.key}=${String(cost)}`);
      }
      if (cost === Number.POSITIVE_INFINITY) continue;
      if (!(positiveWeight(candidate.weight) > 0)) continue;
      if (!best) {
        best = candidate;
        continue;
      }
      const costDelta = cost - best.cost!;
      if (costDelta < 0) {
        best = candidate;
      } else if (costDelta === 0) {
        const weightDelta = positiveWeight(candidate.weight) - positiveWeight(best.weight);
        if (weightDelta > 0) best = candidate;
      }
    }
    if (!best) return { key: null, fallback: 'none' };
    return { key: best.key, fallback: 'none' };
  },
};

/** 约束重试：策略本身同轮盘（重试由 `decideWithRetry` 驱动，attempt 进记录）。 */
export const constrainedRetryPolicy: DrawPolicy = {
  id: 'constrainedRetry',
  run(input: PolicyInput): PolicyResult {
    return runRoulette(input.candidates, input.roll);
  },
};

/**
 * 变体下标旧口径（`pickWeightedIndex` 逐位复刻）：零总权取首项（`first`）、边界 `lt`。
 * 调用方须把 roll 预钳到 `[0, 0.999999999]`（与旧下标算子一致）。
 */
export const legacyIndexPolicy: DrawPolicy = {
  id: 'legacyIndex',
  run(input: PolicyInput): PolicyResult {
    return runRoulette(input.candidates, input.roll, { zeroTotal: 'first', boundary: 'lt' });
  },
};

/** 策略注册表：`constrainedRetry` 与 `legacyWeighted` 为显式别名条目，读数时可按 id 区分。 */
export class PolicyRegistry {
  private readonly policies = new Map<string, DrawPolicy>();
  /** 登记即记名：id 账本独立于 Map，`ids()` 不依赖迭代器展开。 */
  private readonly order: string[] = [];

  constructor(entries?: readonly DrawPolicy[]) {
    if (entries) this.register(...entries);
  }

  register(...policies: readonly DrawPolicy[]): this {
    for (const policy of policies) {
      if (this.policies.has(policy.id)) throw new Error(`DrawPolicy 重复登记：${policy.id}`);
      this.policies.set(policy.id, policy);
      this.order.push(policy.id);
    }
    return this;
  }

  has(id: string): boolean {
    return this.policies.has(id);
  }

  ids(): string[] {
    return this.order.slice();
  }

  get(id: string): DrawPolicy {
    const policy = this.policies.get(id);
    if (!policy) throw new Error(`DrawPolicy 未登记：${id}`);
    return policy;
  }
}

/** 框架缺省策略全集（不含旧口径别名之外的域配置）。 */
export function createDefaultPolicies(): PolicyRegistry {
  return new PolicyRegistry([
    weightedPolicy,
    legacyWeightedPolicy,
    priorityFirstPolicy,
    withoutReplacementPolicy,
    constrainedRetryPolicy,
    legacyIndexPolicy,
  ]);
}