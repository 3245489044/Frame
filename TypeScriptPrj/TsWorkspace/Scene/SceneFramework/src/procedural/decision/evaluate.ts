/**
 * 生成器评价（ERA · Expressive Range Analysis）通用算子（零域词）。
 *
 * 输入是已归一化的指标样本 `(x, y)`（通常 ∈ [0,1]）；输出：
 * - `metricPairHistogram`：二维分布直方图（覆盖范围与聚集位置，替代只看均值）；
 * - `coverageOfTargetRegion`：落在目标区内的样本占比（门禁判据）；
 * - `collapseRate`：单一指标落在最高频格子的样本占比（塌缩读数）；
 * - `metricSummary`：单指标均值 / 标准差 / 极值（基线 JSON 用）。
 *
 * 全部为纯函数：不取随机、不读配置，阈值由调用方传入。
 */

/** 一个样本点：`x / y` 为两条指标轴（建议归一化到 [0,1]），`id` 只用于回溯（种子 / 楼栋 id）。 */
export interface MetricSample {
  readonly x: number;
  readonly y: number;
  readonly id?: string;
}

/** 矩形区域（目标区 / 指标轴范围）。 */
export interface MetricRange {
  readonly xMin: number;
  readonly xMax: number;
  readonly yMin: number;
  readonly yMax: number;
}

/** 二维直方图的一个非空格。 */
export interface MetricHistogramBin {
  readonly xIndex: number;
  readonly yIndex: number;
  readonly count: number;
}

/** 二维直方图结果（`bins` 行主序：yIndex 升序、同格内 xIndex 升序，只含非空格）。 */
export interface MetricPairHistogram {
  readonly count: number;
  readonly xRange: readonly [number, number];
  readonly yRange: readonly [number, number];
  readonly xBins: number;
  readonly yBins: number;
  readonly bins: readonly MetricHistogramBin[];
  readonly maxCount: number;
}

export interface MetricPairHistogramOptions {
  readonly xRange?: readonly [number, number];
  readonly yRange?: readonly [number, number];
  readonly xBins?: number;
  readonly yBins?: number;
}

function isFiniteSample(sample: MetricSample): boolean {
  return Number.isFinite(sample.x) && Number.isFinite(sample.y);
}

function sanitizeRange(range: readonly [number, number] | undefined): [number, number] {
  if (!range) return [0, 1];
  const lo = Number.isFinite(range[0]) ? range[0] : 0;
  const hi = Number.isFinite(range[1]) && range[1] > lo ? range[1] : lo + 1;
  return [lo, hi];
}

function binIndex(value: number, range: readonly [number, number], bins: number): number {
  const span = range[1] - range[0];
  const normalized = (value - range[0]) / span;
  const index = Math.floor(normalized * bins);
  if (!Number.isFinite(index)) return 0;
  return Math.min(bins - 1, Math.max(0, index));
}

/** 二维分布直方图：越界样本钳到边缘格；非有限样本跳过；空输入返回全零。 */
export function metricPairHistogram(
  samples: readonly MetricSample[],
  options: MetricPairHistogramOptions = {},
): MetricPairHistogram {
  const xRange = sanitizeRange(options.xRange);
  const yRange = sanitizeRange(options.yRange);
  const xBins = Math.max(1, Math.floor(options.xBins ?? 10));
  const yBins = Math.max(1, Math.floor(options.yBins ?? 10));
  const counts = new Map<number, number>();
  let count = 0;
  for (const sample of samples) {
    if (!isFiniteSample(sample)) continue;
    const xi = binIndex(sample.x, xRange, xBins);
    const yi = binIndex(sample.y, yRange, yBins);
    const key = yi * xBins + xi;
    counts.set(key, (counts.get(key) ?? 0) + 1);
    count += 1;
  }
  const bins: MetricHistogramBin[] = [];
  let maxCount = 0;
  for (const [key, binCount] of counts) {
    const yIndex = Math.floor(key / xBins);
    const xIndex = key - yIndex * xBins;
    bins.push({ xIndex, yIndex, count: binCount });
    if (binCount > maxCount) maxCount = binCount;
  }
  bins.sort((a, b) => (a.yIndex - b.yIndex) || (a.xIndex - b.xIndex));
  return { count, xRange, yRange, xBins, yBins, bins, maxCount };
}

/** 落在目标区内的有效样本占比（0–1）；空样本 / 无有效样本返回 0。边界含端点。 */
export function coverageOfTargetRegion(samples: readonly MetricSample[], region: MetricRange): number {
  let total = 0;
  let hits = 0;
  for (const sample of samples) {
    if (!isFiniteSample(sample)) continue;
    total += 1;
    if (
      sample.x >= region.xMin && sample.x <= region.xMax
      && sample.y >= region.yMin && sample.y <= region.yMax
    ) {
      hits += 1;
    }
  }
  return total > 0 ? hits / total : 0;
}

export interface CollapseRateOptions {
  readonly bins?: number;
  readonly range?: readonly [number, number];
}

/** 单指标塌缩读数：落在最高频格子的样本占比（0–1）；样本 ≤ 1 或无有效值返回 0。 */
export function collapseRate(values: readonly number[], options: CollapseRateOptions = {}): number {
  const valid = values.filter((value) => Number.isFinite(value));
  if (valid.length <= 1) return 0;
  const bins = Math.max(1, Math.floor(options.bins ?? 8));
  let min = options.range ? options.range[0] : Infinity;
  let max = options.range ? options.range[1] : -Infinity;
  if (!options.range) {
    for (const value of valid) {
      if (value < min) min = value;
      if (value > max) max = value;
    }
  }
  const range: [number, number] = [min, max > min ? max : min + 1];
  const counts = new Array<number>(bins).fill(0);
  for (const value of valid) counts[binIndex(value, range, bins)]! += 1;
  let top = 0;
  for (const count of counts) if (count > top) top = count;
  return top / valid.length;
}

/** 单指标摘要（基线 JSON 用）。 */
export interface MetricSummary {
  readonly count: number;
  readonly mean: number;
  readonly std: number;
  readonly min: number;
  readonly max: number;
}

export function metricSummary(values: readonly number[]): MetricSummary {
  const valid = values.filter((value) => Number.isFinite(value));
  if (valid.length === 0) return { count: 0, mean: 0, std: 0, min: 0, max: 0 };
  let total = 0;
  let min = Infinity;
  let max = -Infinity;
  for (const value of valid) {
    total += value;
    if (value < min) min = value;
    if (value > max) max = value;
  }
  const mean = total / valid.length;
  let variance = 0;
  for (const value of valid) variance += (value - mean) * (value - mean);
  return { count: valid.length, mean, std: Math.sqrt(variance / valid.length), min, max };
}