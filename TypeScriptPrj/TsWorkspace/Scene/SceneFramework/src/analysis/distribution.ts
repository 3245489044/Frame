/**
 * 分布统计（通用）：频率表、池覆盖率、归一化香农熵、序列反重复指标。
 *
 * 只读样本序列，不读随机、不改输入；缺样本 / 缺池显式 null，不伪造满覆盖。
 */

export interface Frequency {
  readonly count: number;
  /** 出现该键的样本数（按样本 id 去重）。 */
  readonly seeds: number;
  /** 占该维度总次数的比例（0–1）。 */
  readonly share: number;
}

export type FrequencyTable = Readonly<Record<string, Frequency>>;

export interface LabelledSample {
  readonly seed: string;
}

/** 统计每个取值出现次数、覆盖的样本数与占比。 */
export function frequencyTable<TSample extends LabelledSample>(
  samples: readonly TSample[],
  valuesOf: (sample: TSample) => readonly string[],
): { readonly table: Record<string, Frequency>; readonly total: number } {
  const counts = new Map<string, { count: number; seeds: Set<string> }>();
  let total = 0;
  for (const sample of samples) {
    for (const value of valuesOf(sample)) {
      const entry = counts.get(value) ?? { count: 0, seeds: new Set<string>() };
      entry.count += 1;
      entry.seeds.add(sample.seed);
      counts.set(value, entry);
      total += 1;
    }
  }
  const table: Record<string, Frequency> = {};
  for (const [key, entry] of counts) {
    table[key] = {
      count: entry.count,
      seeds: entry.seeds.size,
      share: total > 0 ? entry.count / total : 0,
    };
  }
  return { table, total };
}

/** 池覆盖率：池内出现过的键占池大小比例；池缺省或为空返回 null。 */
export function poolCoverageOf(table: FrequencyTable, pool?: readonly string[]): number | null {
  const keys = pool ? [...new Set(pool)] : [];
  if (keys.length === 0) return null;
  const hit = keys.filter((key) => table[key] !== undefined && table[key]!.count > 0).length;
  return hit / keys.length;
}

/** 归一化 Shannon 熵（0–1，按观测到的取值数归一）；无观测记 null，单值记 0。 */
export function normalizedEntropy(table: FrequencyTable): number | null {
  const counts = Object.values(table).map((entry) => entry.count).filter((count) => count > 0);
  if (counts.length === 0) return null;
  const total = counts.reduce((sum, count) => sum + count, 0);
  if (counts.length === 1) return 0;
  let entropy = 0;
  for (const count of counts) {
    const p = count / total;
    entropy -= p * Math.log2(p);
  }
  return entropy / Math.log2(counts.length);
}

export interface AntiRepeatStats {
  /** 相邻同值比例；无相邻对记 null。 */
  readonly adjacentSameRatio: number | null;
  /** 最长连续同值长度；无元素记 0。 */
  readonly maxRun: number;
  /** 序列签名重复占比（0–1）；少于 2 个序列记 0。 */
  readonly repeatedSignatureRatio: number;
}

/** 序列反重复指标：相邻同值比例、最长同值连续、重复签名占比。 */
export function antiRepeat(sequences: readonly (readonly string[])[]): AntiRepeatStats {
  let adjacentPairs = 0;
  let adjacentSame = 0;
  let maxRun = 0;
  for (const sequence of sequences) {
    let run = 0;
    let previous: string | null = null;
    for (const value of sequence) {
      if (value === previous) run += 1;
      else run = 1;
      if (previous !== null) {
        adjacentPairs += 1;
        if (value === previous) adjacentSame += 1;
      }
      previous = value;
      maxRun = Math.max(maxRun, run);
    }
  }
  const signatures = sequences.map((sequence) => sequence.join('>'));
  let repeated = 0;
  for (let i = 0; i < signatures.length; i += 1) {
    if (signatures.indexOf(signatures[i]!) < i) repeated += 1;
  }
  return {
    adjacentSameRatio: adjacentPairs > 0 ? adjacentSame / adjacentPairs : null,
    maxRun,
    repeatedSignatureRatio: signatures.length >= 2 ? repeated / signatures.length : 0,
  };
}