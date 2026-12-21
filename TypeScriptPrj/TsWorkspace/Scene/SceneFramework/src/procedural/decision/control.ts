/**
 * 控制场（Control Field）通用求值（零域词、纯函数）。
 *
 * 一份控制场 = 沿一根轴（`u` / `v`）的若干位置带 `t ∈ [0,1]`；每条带用标签乘数表
 * （`tierBias` / `styleBias`，键为任意标签字符串）调制命中该带条目的权重：
 *
 *   bias(entry, position) = Π_{tag ∈ tags(entry)} tierBias[tag] × styleBias[tag]（未命中键 = 1）
 *
 * 口径：
 * - `position` 非有限值按 0.5 处理并夹到 `[0,1]`；不在任何带内 → 1（不施加）；
 * - 乘数必须有限且 ≥ 0，否则该键忽略；总乘数非有限 / 负 → 1；
 * - 不取随机、不读全局状态；带顺序取声明顺序，命中第一条包含该位置的带。
 */

/** 一条控制带：位置区间 + 标签乘数表 + 可选高度比例带（米制换算由调用方做）。 */
export interface ControlBandSpec {
  readonly t: readonly [number, number];
  readonly tierBias?: Readonly<Record<string, number>>;
  readonly styleBias?: Readonly<Record<string, number>>;
  /** 相对分区主高的比例带 `[lo, hi]`（可选，供高度类因子 / 读数消费）。 */
  readonly heightScale?: readonly [number, number];
}

/** 控制场声明：轴向 + 位置带列表。 */
export interface ControlFieldSpec {
  readonly axis: 'u' | 'v';
  readonly bands: readonly ControlBandSpec[];
}

function finiteNonNegative(value: unknown): number | undefined {
  return typeof value === 'number' && Number.isFinite(value) && value >= 0 ? value : undefined;
}

/** 命中位置 `position` 的控制带；未命中 / 控制场为空返回 undefined。 */
export function controlBandAt(
  field: ControlFieldSpec | undefined,
  position: number,
): ControlBandSpec | undefined {
  if (!field || field.bands.length === 0) return undefined;
  const raw = Number.isFinite(position) ? position : 0.5;
  const t = Math.min(1, Math.max(0, raw));
  for (const band of field.bands) {
    const lo = Math.min(band.t[0], band.t[1]);
    const hi = Math.max(band.t[0], band.t[1]);
    if (t >= lo - 1e-9 && t <= hi + 1e-9) return band;
  }
  return undefined;
}

/** 条目标签在位置 `position` 上得到的控制偏置乘数（未命中 = 1）。 */
export function controlBiasOf(
  field: ControlFieldSpec | undefined,
  position: number,
  tags: readonly string[],
): number {
  const band = controlBandAt(field, position);
  if (!band) return 1;
  let bias = 1;
  for (const tag of tags) {
    const tier = finiteNonNegative(band.tierBias?.[tag]);
    if (tier !== undefined) bias *= tier;
    const style = finiteNonNegative(band.styleBias?.[tag]);
    if (style !== undefined) bias *= style;
  }
  return Number.isFinite(bias) && bias >= 0 ? bias : 1;
}