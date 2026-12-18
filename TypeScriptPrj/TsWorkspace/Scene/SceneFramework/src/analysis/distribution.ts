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

/** 按给定键表生成全零计数表。 */
export function emptyCounts<TKey extends string>(keys: readonly TKey[]): Record<TKey, number> {
  const out = {} as Record<TKey, number>;
  for (const key of keys) out[key] = 0;
  return out;
}

/** 按分类键对条目计数（与 `frequencyTable` 不同，不要求样本 id，用于轻量分布读数）。 */
export function countBy<T>(items: readonly T[], keyOf: (item: T) => string): Record<string, number> {
  const out: Record<string, number> = {};
  for (const item of items) {
    const key = keyOf(item);
    out[key] = (out[key] ?? 0) + 1;
  }
  return out;
}

/**
 * 行 × 列计数矩阵：按行键累加各列计数，支持行快照、列合计、全局合计。
 * 行键动态出现；列键集合由构造参数声明并预置零值，避免各处手写 `?? 0`。
 */
export class TallyMatrix<TRow extends string, TCol extends string> {
  private readonly cols: readonly TCol[];
  private readonly rowMap = new Map<TRow, Record<TCol, number>>();

  constructor(cols: readonly TCol[]) {
    this.cols = cols;
  }

  add(row: TRow, col: TCol, count = 1): void {
    let entry = this.rowMap.get(row);
    if (!entry) {
      entry = emptyCounts(this.cols);
      this.rowMap.set(row, entry);
    }
    entry[col] = (entry[col] ?? 0) + count;
  }

  hasRow(row: TRow): boolean {
    return this.rowMap.has(row);
  }

  /** 行计数快照；未出现的行返回全零表（不写入矩阵）。 */
  rowOf(row: TRow): Record<TCol, number> {
    const entry = this.rowMap.get(row);
    return entry ? { ...entry } : emptyCounts(this.cols);
  }

  /** 单个单元格读数。 */
  get(row: TRow, col: TCol): number {
    return this.rowMap.get(row)?.[col] ?? 0;
  }

  /** 某列跨行合计。 */
  colTotal(col: TCol): number {
    let sum = 0;
    for (const entry of this.rowMap.values()) sum += entry[col] ?? 0;
    return sum;
  }

  /** 全部单元格合计。 */
  total(): number {
    let sum = 0;
    for (const entry of this.rowMap.values()) {
      for (const col of this.cols) sum += entry[col] ?? 0;
    }
    return sum;
  }

  /** 全部行快照（按首次出现顺序）。 */
  rows(): readonly (readonly [TRow, Record<TCol, number>])[] {
    return [...this.rowMap.entries()].map(([row, entry]) => [row, { ...entry }] as const);
  }

  /** 各列合计表（含未出现行贡献 0）。 */
  totals(): Record<TCol, number> {
    const out = emptyCounts(this.cols);
    for (const entry of this.rowMap.values()) {
      for (const col of this.cols) out[col] += entry[col] ?? 0;
    }
    return out;
  }
}
