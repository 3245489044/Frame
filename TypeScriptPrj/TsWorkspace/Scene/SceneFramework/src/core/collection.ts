/**
 * 轻量集合助手 —— 引擎无关纯函数。
 *
 * 收敛此前散落的 `Object.keys(map).sort()` 与 `[...new Set(arr)]` 重复写法：
 * 键名排序用码元序（不依赖 localeCompare，避免 ICU/语言环境差异），与稳定序列化口径一致。
 */

/** 取记录键的码元序排序副本；返回新数组，不改动入参。 */
export function sortedKeys(map: Record<string, unknown>): string[] {
  return Object.keys(map).sort();
}

/** 去重并按码元序排序；返回新数组，元素类型保持不变。仅支持字符串/数值（可排序基元）。 */
export function uniqueSorted<T extends string | number>(items: readonly T[]): T[] {
  return [...new Set(items)].sort((a, b) => (a < b ? -1 : a > b ? 1 : 0));
}
