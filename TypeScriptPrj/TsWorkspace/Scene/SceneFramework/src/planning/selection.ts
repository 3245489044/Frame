/**
 * 候选选择策略（通用）：结构性否决 → 硬门槛 viable / fallback → 可替换选优。
 * 算子纯函数，不改候选、不读随机流。
 */

export interface CandidatePool<T> {
  readonly viable: readonly T[];
  readonly fallback: readonly T[];
}

export interface SelectionPolicy<T> {
  readonly structuralReject: (candidate: T) => boolean;
  readonly withinLimits: (candidate: T) => boolean;
  readonly choose: (pool: CandidatePool<T>) => T | null;
}

/** 先剔结构性否决，再按硬门槛分 viable / fallback。 */
export function partitionByPolicy<T>(
  candidates: readonly T[],
  policy: Pick<SelectionPolicy<T>, 'structuralReject' | 'withinLimits'>,
): CandidatePool<T> {
  const fallback = candidates.filter((candidate) => !policy.structuralReject(candidate));
  const viable = fallback.filter((candidate) => policy.withinLimits(candidate));
  return { viable, fallback };
}

/** 从分层池中选优：viable 优先，空则退回 fallback；按给定比较器排序取首项。 */
export function pickFromPool<T>(pool: CandidatePool<T>, compare: (a: T, b: T) => number): T | null {
  const source = pool.viable.length > 0 ? pool.viable : pool.fallback;
  if (source.length === 0) return null;
  return source.slice().sort(compare)[0]!;
}