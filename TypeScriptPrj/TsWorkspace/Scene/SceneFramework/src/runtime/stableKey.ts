/**
 * 稳定键辅助（通用）：去重 + 码元序排序 + 规范序列化键。
 *
 * 排序一律用码元比较（`a < b ? -1 : a > b ? 1 : 0`），不用 localeCompare，避免语言环境差异。
 */

import { canonical } from '../hash.js';

/** 去重并按码元序稳定排序字符串列表。 */
export function normalizeSortedKeys<T extends string>(keys: readonly T[]): T[] {
  return [...new Set(keys)].sort((a, b) => (a < b ? -1 : a > b ? 1 : 0));
}

/** 码元序字符串比较器（稳定排序复用）。 */
export function compareCodeUnits(a: string, b: string): number {
  return a < b ? -1 : a > b ? 1 : 0;
}

/**
 * 稳定规范键：`undefined` 字段省略；其余字段走框架 `canonical` 序列化。
 * `sortedKeys` 中的字段在序列化前做去重 + 码元序排序（如包清单）。
 */
export function stableCanonicalKeyOf(
  fields: Readonly<Record<string, unknown>>,
  sortedKeys: readonly string[] = [],
): string {
  const normalized: Record<string, unknown> = { ...fields };
  for (const key of sortedKeys) {
    const value = normalized[key];
    if (Array.isArray(value)) {
      normalized[key] = normalizeSortedKeys(value as readonly string[]);
    }
  }
  const cleaned: Record<string, unknown> = {};
  for (const [key, value] of Object.entries(normalized)) {
    if (value !== undefined) cleaned[key] = value;
  }
  return canonical(cleaned);
}