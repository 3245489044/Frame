/**
 * 通用重试循环：跑 → 判据 → 换流再跑 → best-of 兜底。
 *
 * 内核只控制循环骨架；是否可重试、salt 如何派生、什么叫更优、兜底产物长什么样，
 * 全部由接入域策略注入。内核不认识"结构没长成形"等领域失败语义。
 */

export interface RetryPolicy<C> {
  /** 最大尝试次数。 */
  readonly maxAttempts: number;
  /** 本次产物是否需要换流重试。 */
  retryable(candidate: C): boolean;
  /** current 是否优于 incumbent（best-of 比较；与 best-of 选择同口径）。 */
  isBetter(current: C, incumbent: C): boolean;
  /** 非首趟即命中时的备注钩子（如注入一条 Retried 诊断）；返回最终产物。 */
  note?(candidate: C, attempt: number): C;
}

export interface RetryOptions<C> {
  /** 产出第 attempt 次候选；attempt 从 0 起。 */
  produce(attempt: number): C;
  policy: RetryPolicy<C>;
}

/**
 * 等价语义：
 * 1. 逐次产出候选，维护当前最优（按 `isBetter`）；
 * 2. 候选不可重试即采纳：首趟原样返回，非首趟经 `note` 钩子附加备注；
 * 3. 全部尝试结束仍可重试时，返回当前最优。
 */
export function runWithRetry<C>(options: RetryOptions<C>): C {
  const { produce, policy } = options;
  let best: C | undefined;

  for (let attempt = 0; attempt < policy.maxAttempts; attempt++) {
    const current = produce(attempt);
    if (best === undefined || policy.isBetter(current, best)) best = current;

    if (!policy.retryable(current)) {
      if (attempt === 0) return current;
      return policy.note ? policy.note(current, attempt) : current;
    }
  }

  return best as C;
}
