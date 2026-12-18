/**
 * 覆盖率统计（通用只读派生）：给一组角色池 + 一组已用 id，算 used/total/ratio/missing。
 * 供装配器用量账、探针、页面、单测共用。
 */

export interface CoverageResult {
  readonly used: number;
  readonly total: number;
  readonly ratio: number;
  readonly missing: string[];
}

export function coverageOf(
  roleSets: Iterable<readonly string[]>,
  modelIds: Iterable<string>,
): CoverageResult {
  const kit = new Set<string>();
  for (const ids of roleSets) for (const id of ids) kit.add(id);
  const used = new Set<string>();
  for (const id of modelIds) if (kit.has(id)) used.add(id);
  return {
    used: used.size,
    total: kit.size,
    ratio: kit.size > 0 ? used.size / kit.size : 1,
    missing: [...kit].filter((id) => !used.has(id)),
  };
}