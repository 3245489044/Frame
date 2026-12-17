/**
 * 只读记录深合并 —— 引擎无关纯值工具。
 *
 * 收敛产品侧"基线 → 局部覆写"对象合并之前各自维护的一套 null / 数组 / 嵌套判定口径：
 * 框架只提供一份中性递归合并，不做数组拼接 / 去重，不修改入参。
 *
 * 合并策略：
 * - `override` 为 `undefined` / `null` / 数组 / 非普通对象：不覆盖，原样返回 `base`；
 * - 两侧对应值均为普通对象（非 null、非数组）：递归合并；
 * - 其余情形（数组、标量、null、非普通对象）：`override` 整体替换；
 * - 数组不做条目级合并，是否整体替换由调用方在调用前决定。
 */

/** 普通对象（排除 null 与数组）判定。 */
function isPlainRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null && !Array.isArray(value);
}

/**
 * 把 `override` 的字段叠到 `base` 上：嵌套普通对象递归，其余整体替换。
 * 返回新对象；`base` 与 `override` 均不被改写。
 */
export function mergeDeep<T extends Record<string, unknown>>(base: T, override: unknown): T {
  if (!isPlainRecord(override)) return base;

  const out: Record<string, unknown> = { ...base };
  for (const [key, value] of Object.entries(override)) {
    const existing = out[key];
    if (isPlainRecord(existing) && isPlainRecord(value)) {
      out[key] = mergeDeep(existing, value);
    } else {
      out[key] = value;
    }
  }
  return out as T;
}
