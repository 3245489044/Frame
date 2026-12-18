/**
 * 形制槽位包络派生（通用纯算子）：
 *
 * - 槽位轴向占用：`span` 中值优先，其次 `size[0]`，缺失回退 1；
 * - 槽间间隙：取 `gap` 上界（解算超压时先压到下界，包络按上界留余量）；
 * - 轴向包络 = ceil(尺寸和 + 间隙和)，与显式预算取 min，夹到非负；
 * - 能力贴合权重：条目数与槽位数齐平时为 1，偏少/偏多线性折损并夹到 [floor, 1]。
 *
 * 不依赖形制目录或随机源；槽位声明以最小结构形状注入。
 */

/** 槽位包络声明最小形状。 */
export interface SlotEnvelopeDecl {
  readonly span?: readonly [number, number];
  readonly size?: readonly number[];
  readonly gap?: readonly [number, number];
}

/** 形制包络声明最小形状。 */
export interface PatternEnvelopeSpec {
  readonly slots: readonly SlotEnvelopeDecl[];
}

function midpoint(band: readonly [number, number]): number {
  return (band[0] + band[1]) / 2;
}

/** 槽位轴向占用（格）：与解算器 `spanOf` 同口径。 */
export function axialSpanOf(slot: SlotEnvelopeDecl): number {
  if (slot.span) return midpoint(slot.span);
  if (slot.size) return slot.size[0]!;
  return 1;
}

function upperBound(band: readonly [number, number] | undefined): number {
  if (!band) return 0;
  return Math.max(band[0] ?? 0, band[1] ?? 0);
}

/** 反推轴向包络格数：各槽位轴向尺寸 + 槽间间隙上界，向上取整并与预算取 min。 */
export function resolvePatternEnvelopeCells(spec: PatternEnvelopeSpec, budgetCells: number): number {
  if (spec.slots.length === 0) return budgetCells;
  let spanSum = 0;
  let gapSum = 0;
  spec.slots.forEach((slot, index) => {
    spanSum += axialSpanOf(slot);
    if (index > 0) gapSum += upperBound(slot.gap);
  });
  const derived = Math.ceil(spanSum + gapSum);
  return Math.max(0, Math.min(derived, budgetCells));
}

/**
 * 能力贴合权重：基础权重 × (floor + (1 - floor) × min/ max)，再取整并保底 1。
 * 条目数缺省 / 非法时直接返回基础权重（兼容旧口径）。
 */
export function capacityFitWeight(
  baseWeight: number,
  capacity: number,
  slotCount: number | undefined,
  floor = 0.25,
): number {
  if (slotCount === undefined || !Number.isFinite(slotCount) || slotCount <= 0) return baseWeight;
  if (capacity <= 0) return baseWeight;
  const fit = Math.min(slotCount, capacity) / Math.max(slotCount, capacity);
  const fitFactor = floor + (1 - floor) * fit;
  return Math.max(1, Math.round(baseWeight * fitFactor));
}