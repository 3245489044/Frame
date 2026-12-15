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

/** 读字符串参数：非字符串回退兜底。 */
export function readString(params: Params, key: string, fallback: string): string {
  const value = params[key];
  return typeof value === "string" ? value : fallback;
}

/**
 * 读正数参数：有限数且 `> 0` 才采纳，否则返回 null。
 *
 * 供布局/装配层逐节点校验尺寸段使用：任一非法尺寸直接跳过该节点，
 * 不再在每个循环里手写 `Number.isFinite && > 0` 判空。
 */
export function readPositive(params: Params, key: string): number | null {
  const value = params[key];
  return typeof value === "number" && Number.isFinite(value) && value > 0 ? value : null;
}

/** 一组正数参数：任一缺失或非正数返回 null（调用方记跳过并继续下一节点）。 */
export function readPositiveSet<K extends string>(
  params: Params,
  keys: readonly K[],
): Record<K, number> | null {
  const result = {} as Record<K, number>;
  for (const key of keys) {
    const value = readPositive(params, key);
    if (value === null) return null;
    result[key] = value;
  }
  return result;
}

/**
 * 轴向裁决：节点参数落在 X 轴（长边沿 X）返回 true，否则 Z 轴。
 *
 * 同一形状两种写法：`axis: 'x'` 与 `wallAxis: 'x'` 都由这里识别，
 * 调用方不再各自写 `String(params.axis) === 'x'`。
 */
export function axisAlongX(params: Params, axisKey = "axis"): boolean {
  return readString(params, axisKey, "z") === "x";
}

/** 轴向对应的绕 Y 旋转角：X 轴 0，Z 轴 π/2。 */
export function axisYaw(axisX: boolean): number {
  return axisX ? 0 : Math.PI / 2;
}
