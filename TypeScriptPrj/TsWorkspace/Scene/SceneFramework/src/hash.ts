/**
 * 稳定序列化与场景摘要：跨包唯一的「同一份数据 = 同一串字节 = 同一个摘要」实现。
 *
 * 纪律：
 * - 对象键按码元序排序（不用 localeCompare，避免 ICU/语言环境差异）。
 * - 数组保序（顺序是语义）。
 * - 数字统一四舍五入到 1e-4，-0 归一为 0，非有限数写 null。
 * - undefined 在对象里省略、在数组里写 null（与 JSON.stringify 一致）。
 *
 * 与 SceneBake/hash.ts 的 stableStringify 不同：那份是字节级序列化（不取整、
 * 非有限数抛错），用于 GLB 内容哈希；两者不能合并。
 */

import { hashSeed } from "./procedural/rng.js";
import { roundTo } from "./math/num.js";

/** 稳定序列化：键排序、数字四舍五入到 1e-4、跳过 undefined。 */
export function canonical(value: unknown): string {
  if (value === null) return "null";
  if (typeof value === "number") {
    if (!Number.isFinite(value)) return "null";
    const rounded = roundTo(value, 4);
    return JSON.stringify(Object.is(rounded, -0) ? 0 : rounded);
  }
  if (typeof value === "string" || typeof value === "boolean") return JSON.stringify(value);
  if (typeof value === "undefined") return "null";
  if (Array.isArray(value)) return `[${value.map(canonical).join(",")}]`;
  if (typeof value === "object") {
    const record = value as Record<string, unknown>;
    const keys = Object.keys(record)
      .filter((key) => record[key] !== undefined)
      .sort();
    return `{${keys.map((key) => `${JSON.stringify(key)}:${canonical(record[key])}`).join(",")}}`;
  }
  return "null";
}

/** 8 位十六进制摘要；scope 是调用方的盐值，保持各自既有口径。 */
export function digestOf(scope: string, value: unknown): string {
  return hashSeed(scope, canonical(value)).toString(16).padStart(8, "0");
}
