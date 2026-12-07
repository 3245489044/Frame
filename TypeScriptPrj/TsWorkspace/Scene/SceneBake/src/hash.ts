/**
 * 稳定序列化与哈希：全链唯一的「同一份内容 = 同一串字节」实现。
 *
 * 纪律：
 * - 对象键按字节序排序；数组保序（顺序是语义，不排序）。
 * - 数字统一走 JS 的 Number#toString（ECMA 规范固定），-0 归一为 0。
 * - undefined 在对象里省略、在数组里写 null（与 JSON.stringify 一致）。
 * - 禁止用 gold-plated 的 toFixed / 百分比格式化，避免二次源。
 */

import { createHash } from "node:crypto";

export function sha256Hex(data: string | Uint8Array): string {
  const hash = createHash("sha256");
  hash.update(data);
  return hash.digest("hex");
}

function writeNumber(value: number): string {
  if (!Number.isFinite(value)) {
    throw new Error(`稳定序列化不支持非有限数字: ${String(value)}`);
  }
  if (Object.is(value, -0)) return "0";
  return String(value);
}

function writeValue(value: unknown, indent: number, depth: number): string {
  const pad = indent > 0 ? "\n" + " ".repeat(indent * (depth + 1)) : "";
  const padEnd = indent > 0 ? "\n" + " ".repeat(indent * depth) : "";
  const sep = indent > 0 ? ", " : ",";
  const sepLines = indent > 0 ? "," : ",";

  if (value === null) return "null";

  switch (typeof value) {
    case "string":
      return JSON.stringify(value);
    case "number":
      return writeNumber(value);
    case "boolean":
      return value ? "true" : "false";
    case "undefined":
      return "null";
    case "object":
      break;
    default:
      throw new Error(`稳定序列化不支持的类型: ${typeof value}`);
  }

  if (Array.isArray(value)) {
    if (value.length === 0) return "[]";
    const items = value.map((item) => writeValue(item, indent, depth + 1));
    return indent > 0
      ? `[${pad}${items.join(sepLines + " ".repeat(indent * (depth + 1)))}${padEnd}]`
      : `[${items.join(",")}]`;
  }

  const record = value as Record<string, unknown>;
  const keys = Object.keys(record)
    .filter((key) => record[key] !== undefined)
    .sort();
  if (keys.length === 0) return "{}";

  const entries = keys.map((key) => {
    const rendered = writeValue(record[key], indent, depth + 1);
    return `${JSON.stringify(key)}:${indent > 0 ? " " : ""}${rendered}`;
  });
  // 紧凑模式用逗号直连；缩进模式用逗号 + 换行。
  const joined = indent > 0 ? entries.join(sepLines + " ".repeat(indent * (depth + 1))) : entries.join(sep);
  return indent > 0 ? `{${pad}${joined}${padEnd}}` : `{${joined}}`;
}

/** 紧凑规范串（用于哈希与比较）。 */
export function stableStringify(value: unknown): string {
  return writeValue(value, 0, 0);
}

/** 缩进规范串（用于落盘，人可读且字节稳定）。 */
export function stableStringifyPretty(value: unknown, indent = 2): string {
  return writeValue(value, indent, 0) + "\n";
}

/** 内容哈希：对任意可 JSON 化的值求 sha256。 */
export function contentHash(value: unknown): string {
  return sha256Hex(stableStringify(value));
}
