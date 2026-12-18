/**
 * 预算降级（通用）：从一批可承载条目中按策略选出超预算部分，返回应被降级的键集合。
 *
 * 纯函数：只认策略对象提供的 `protectedOf`（永不被降级）与 `priorityOf`（数值越小越先降级），
 * 不认角色表、件册或建筑语义；策略表由调用方注入。
 */

export interface DemotionPolicy<T> {
  /** 受保护条目：不参与降级。 */
  readonly protectedOf: (entry: T) => boolean;
  /** 降级优先顺序：数值越小越先被降级。 */
  readonly priorityOf: (entry: T) => number;
  /** 取条目的稳定键（用于返回降级集合）。 */
  readonly keyOf: (entry: T) => string;
}

/**
 * 预算超限时摘除低优先级条目的键：受保护项跳过；按 `priorityOf` 升序（稳定排序）
 * 取前 `overflow` 个。预算足够或没有可降级条目时返回空集合。
 */
export function demoteToBudget<T>(
  entries: readonly T[],
  budget: number,
  policy: DemotionPolicy<T>,
): Set<string> {
  const demoted = new Set<string>();
  const overflow = entries.length - budget;
  if (!(overflow > 0)) return demoted;
  const candidates = entries
    .filter((entry) => !policy.protectedOf(entry))
    .map((entry, index) => ({ entry, index, priority: policy.priorityOf(entry) }))
    .sort((a, b) => a.priority - b.priority || a.index - b.index);
  for (const candidate of candidates.slice(0, overflow)) {
    demoted.add(policy.keyOf(candidate.entry));
  }
  return demoted;
}