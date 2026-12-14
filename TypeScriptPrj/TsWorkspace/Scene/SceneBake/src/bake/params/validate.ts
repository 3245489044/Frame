/**
 * 参数读取与区间校验（公共唯一来源）。
 *
 * 此前「读未知值 → 判有限数字 → 夹到 [min,max]」在 kindParams / extrude / relief /
 * shellHoles 各写一份，报错键与兜底口径不一致。这里按两种语义收敛：
 *
 * - `readFiniteNumber`：硬拒绝——缺省回落 fallback，非有限 / 越界直接抛 `props/param-invalid`。
 * - `readNumberSoft`：软回退——非有限回落 fallback，仅越界抛错（extrude 历史口径）。
 *
 * 数组 / 区间 / 枚举对象的解析与标量校验不同构，仍留在各自读取器内，不强行合并。
 */

import { SceneBakeError } from "../../errors.js";

/** 判定值是否为有限数字（不抛错、不回退）。 */
export function isFiniteNumber(value: unknown): value is number {
  return typeof value === "number" && Number.isFinite(value);
}

/** 越界 / 非法值统一抛错。 */
function reject(key: string, value: unknown, min: number, max: number): never {
  throw new SceneBakeError(
    "props/param-invalid",
    `参数 ${key} 必须是 ${min}..${max} 的数字，实际: ${String(value)}`,
    { key, value },
  );
}

/**
 * 硬拒绝读取数字：`undefined` 回落 `fallback`；非有限或超出 `[min,max]` 直接拒绝。
 */
export function readFiniteNumber(
  params: Readonly<Record<string, unknown>>,
  key: string,
  fallback: number,
  min: number,
  max: number,
): number {
  const value = params[key];
  if (value === undefined) return fallback;
  if (!isFiniteNumber(value) || value < min || value > max) reject(key, value, min, max);
  return value;
}

/**
 * 软回退读取数字：非有限回落 `fallback`；仅当已是数字但超出 `[min,max]` 时拒绝。
 * 保留 extrude 历史口径：非法类型不报错，交给兜底值。
 */
export function readNumberSoft(
  params: Readonly<Record<string, unknown>>,
  key: string,
  fallback: number,
  min: number,
  max: number,
): number {
  const value = params[key];
  if (!isFiniteNumber(value)) return fallback;
  if (value < min || value > max) {
    throw new SceneBakeError("props/param-invalid", `参数 ${key}=${value} 超出 [${min}, ${max}]`, {
      key,
      value,
    });
  }
  return value;
}
