/**
 * 多样性冷却原语（框架侧，零域词）：近因窗口 + 累计阈值的乘性降权。
 *
 * 从产品 `packs/variationDiversity.ts` 泛化而来，公式与缺省逐项一致：
 * - 近因窗口内每重复一次乘 `1 / (1 + recentRepeats × repeatPenalty)`；
 * - 累计次数超过 `repeatThreshold` 后每超一次乘 `1 / (1 + excess × 0.5)`；
 * - 因子下限 `minFactor`（避免整池归零），再乘回 `baseWeight`；
 * - 未传状态直接返回 `baseWeight`（零开销、零行为变化）。
 *
 * 状态对象由调用方按单次生成（同组 / 同场 / 同批次）显式持有并 `noteDiversity`，框架不藏全局状态。
 */

/** 可变多样性状态：调用方按组群 / 场地 / 批次持有，采样器只读，命中后显式 `noteDiversity`。 */
export interface DiversityState {
  counts: Record<string, number>;
  recent: string[];
}

export interface DiversityCoolingOptions {
  /** 近因窗口长度（只看最近 N 次命中）。缺省 6。 */
  readonly recentWindow?: number;
  /** 近因窗口内每重复一次的降权系数（乘 1/(1 + repeat * penalty)）。缺省 1.5。 */
  readonly repeatPenalty?: number;
  /** 累计超过该次数后开始额外衰减。缺省 3。 */
  readonly repeatThreshold?: number;
  /** 权重下限（避免整池归零）。缺省 0.05。 */
  readonly minFactor?: number;
}

export function createDiversityState(): DiversityState {
  return { counts: {}, recent: [] };
}

/**
 * 冷却后的有效权重：`baseWeight × recentFactor × countFactor`，因子下限保护正权重。
 * 状态缺省直接返回 baseWeight（canonical 路径不引入任何新计算）。
 */
export function cooledWeight(
  baseWeight: number,
  key: string,
  state: DiversityState | undefined,
  options: DiversityCoolingOptions = {},
): number {
  if (!state || !(baseWeight > 0)) return baseWeight;
  const windowSize = Math.max(0, options.recentWindow ?? 6);
  const repeatPenalty = options.repeatPenalty ?? 1.5;
  const threshold = options.repeatThreshold ?? 3;
  const minFactor = options.minFactor ?? 0.05;

  const recent = windowSize > 0 ? state.recent.slice(-windowSize) : [];
  const recentRepeats = recent.filter((entry) => entry === key).length;
  const total = state.counts[key] ?? 0;
  const excess = Math.max(0, total - threshold);
  const recentFactor = 1 / (1 + recentRepeats * repeatPenalty);
  const countFactor = excess === 0 ? 1 : 1 / (1 + excess * 0.5);
  const factor = Math.max(minFactor, recentFactor * countFactor);
  return baseWeight * factor;
}

/** 记录一次命中：累计次数 + 追加近因序列（保留最近 32 项足够冷却窗口使用）。 */
export function noteDiversity(state: DiversityState | undefined, key: string | null): void {
  if (!state || !key) return;
  state.counts[key] = (state.counts[key] ?? 0) + 1;
  state.recent.push(key);
  if (state.recent.length > 32) state.recent.splice(0, state.recent.length - 32);
}