/**
 * 配方参数解析：从 `Record<string, unknown>` 中读类型化参数并做兜底。
 *
 * 纯工具，不依赖噪声/剖面/渲染层；预设闭包只声明"要哪个参数、什么兜底"，
 * 类型校验与非法值收敛集中在这一份，不在每个闭包里各写一遍 typeof 判断。
 */

/** 配方参数表（键名 → 任意 JSON 值），只读。 */
export type Params = Readonly<Record<string, unknown>>;

/** 线性空间 RGB 三元组（0..1）。 */
export type Rgb = readonly [number, number, number];

/** 读数值参数：非有限数回退兜底。 */
export function readNum(params: Params, key: string, fallback: number): number {
  const value = params[key];
  return typeof value === "number" && Number.isFinite(value) ? value : fallback;
}

/** 读整数值参数：四舍五入并夹到可选区间。 */
export function readInt(params: Params, key: string, fallback: number, min?: number, max?: number): number {
  let value = Math.round(readNum(params, key, fallback));
  if (min !== undefined) value = Math.max(min, value);
  if (max !== undefined) value = Math.min(max, value);
  return value;
}

/** 读颜色参数：长度 3 且每项为有限数才采纳，否则回退兜底。 */
export function readColor(params: Params, key: string, fallback: Rgb): Rgb {
  const value = params[key];
  if (Array.isArray(value) && value.length === 3 && value.every((item) => typeof item === "number" && Number.isFinite(item))) {
    return [value[0] as number, value[1] as number, value[2] as number];
  }
  return fallback;
}

/** 读布尔参数：非布尔值回退兜底。 */
export function readBool(params: Params, key: string, fallback: boolean): boolean {
  const value = params[key];
  return typeof value === "boolean" ? value : fallback;
}
