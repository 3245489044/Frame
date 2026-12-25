/**
 * 决策账本（`DecisionLedger`）：按站点种类聚合 `DecisionRecord`，给出站点级读数。
 *
 * 口径：
 * - 聚合累加器无界（计数 / 回退 / 拦截 / 尝试 / 因子范围）；
 * - 明细只保留每类最近 `maxPerKind` 条（缺省 64），供探针与 `--verbose` 审计；
 * - 熵为命中分布的归一化 Shannon 熵（按已观测到的不同命中数归一，n ≤ 1 记 0）；
 * - `guardRejectRate` = 被拦截候选数 / 全部候选数（含拦截候选）；`fallbackRate` = 回退决策占比；
 * - 账本只活在单次生成内，禁止跨种子复用（冷却反馈只读本次生成）。
 */

import { Fnv1aHasher } from "../digest.js";
import type { PlacementRecord } from "../layout/types.js";
import type { DecisionRecord } from "./types.js";

/** 站点种类级聚合读数。 */
export interface DecisionSiteMetrics {
  readonly kind: string;
  /** 决策次数（含未命中）。 */
  readonly count: number;
  /** 未命中（`picked === null`）次数。 */
  readonly nullPicks: number;
  /** 回退决策条数（`fallback !== 'none'`）。 */
  readonly fallbacks: number;
  /** 候选总数（含被守卫拦截的候选）。 */
  readonly candidates: number;
  /** 被守卫拦截的候选数。 */
  readonly guardRejected: number;
  /** 归一化命中熵：0 = 完全塌缩到单一取值，1 = 各命中均匀。 */
  readonly entropy: number;
  /** 最高频命中占比。 */
  readonly top1Share: number;
  /** 回退占比（`fallback !== 'none'`）。 */
  readonly fallbackRate: number;
  /** 候选被守卫拦截的比例。 */
  readonly guardRejectRate: number;
  /** 尝试次数直方图（attempt → 决策条数）。 */
  readonly attemptHistogram: Readonly<Record<string, number>>;
  /** 各因子乘数范围（因子 id → { min, max }）；未启用因子时为空对象。 */
  readonly factorRange: Readonly<Record<string, { readonly min: number; readonly max: number }>>;
}

/** 决策账本摘要。 */
export interface DecisionLedgerSummary {
  readonly total: number;
  readonly byKind: Readonly<Record<string, DecisionSiteMetrics>>;
}

/** 落位站点级聚合读数（`place.*` 记录；N5）。 */
export interface PlacementSiteMetrics {
  readonly site: string;
  readonly count: number;
  readonly guardUnknowns: number;
  readonly guardFails: number;
  /** 有候选分数记录的条数（用于算择优增益）。 */
  readonly scored: number;
  /** `delta = 次优 − 最优` 的均值（无记录记 0）。 */
  readonly candidateDeltaMean: number;
}

/** 落位账本摘要（与选择摘要并列，不互相污染熵 / 回退口径）。 */
export interface PlacementLedgerSummary {
  readonly total: number;
  readonly bySite: Readonly<Record<string, PlacementSiteMetrics>>;
}

interface KindAccumulator {
  count: number;
  nullPicks: number;
  fallback: number;
  candidates: number;
  guardRejected: number;
  pickedCounts: Map<string, number>;
  attempts: Map<number, number>;
  factorRange: Map<string, { min: number; max: number }>;
}

interface PlacementAccumulator {
  count: number;
  guardUnknowns: number;
  guardFails: number;
  deltaSum: number;
  deltaCount: number;
}

/** 决策账本。 */
export class DecisionLedger {
  private readonly maxPerKind: number;
  private readonly accumulators = new Map<string, KindAccumulator>();
  private readonly byKind = new Map<string, DecisionRecord[]>();
  private readonly placementAccumulators = new Map<string, PlacementAccumulator>();
  private readonly placementList: PlacementRecord[] = [];
  private hasher = new Fnv1aHasher();
  private total = 0;
  private placementTotal = 0;

  constructor(maxPerKind = 64) {
    this.maxPerKind = Math.max(1, Math.floor(maxPerKind));
  }

  /** 记一条决策记录（实时聚合 + 有界明细 + 摘要续算）。 */
  record(record: DecisionRecord): void {
    const kind = record.site.kind;
    const acc = this.accumulator(kind);
    acc.count += 1;
    if (record.picked === null) {
      acc.nullPicks += 1;
    } else {
      acc.pickedCounts.set(record.picked, (acc.pickedCounts.get(record.picked) ?? 0) + 1);
    }
    if (record.fallback !== 'none') acc.fallback += 1;
    acc.candidates += record.candidates.length;
    for (const candidate of record.candidates) {
      if (candidate.guard && candidate.guard.ok === false) acc.guardRejected += 1;
      for (const [id, factor] of Object.entries(candidate.factors)) {
        const range = acc.factorRange.get(id);
        if (!range) acc.factorRange.set(id, { min: factor, max: factor });
        else {
          if (factor < range.min) range.min = factor;
          if (factor > range.max) range.max = factor;
        }
      }
    }
    acc.attempts.set(record.attempt, (acc.attempts.get(record.attempt) ?? 0) + 1);
    const list = this.byKind.get(kind) ?? [];
    list.push(record);
    if (list.length > this.maxPerKind) list.shift();
    this.byKind.set(kind, list);
    this.hasher.mix(`|${kind}:${record.digest}`);
    this.total += 1;
  }

  /**
   * 记一条落位记录（`place.*` 站点；N5）。
   * 与选择记录共享同一本账本与摘要哈希，但聚合口径独立（落位不看熵 / 回退，看守卫未知数、候选增益）。
   */
  recordPlacement(record: PlacementRecord): void {
    const site = record.site;
    let acc = this.placementAccumulators.get(site);
    if (!acc) {
      acc = { count: 0, guardUnknowns: 0, guardFails: 0, deltaSum: 0, deltaCount: 0 };
      this.placementAccumulators.set(site, acc);
    }
    acc.count += 1;
    for (const verdict of record.guardVerdicts ?? []) {
      if (verdict.verdict === "unknown") acc.guardUnknowns += 1;
      else if (verdict.verdict === "fail") acc.guardFails += 1;
    }
    const scores = record.candidateScores ?? [];
    if (scores.length >= 2) {
      let best = Number.POSITIVE_INFINITY;
      let second = Number.POSITIVE_INFINITY;
      for (const item of scores) {
        if (item.score < best) {
          second = best;
          best = item.score;
        } else if (item.score < second) {
          second = item.score;
        }
      }
      if (Number.isFinite(best) && Number.isFinite(second)) {
        acc.deltaSum += second - best;
        acc.deltaCount += 1;
      }
    }
    this.placementList.push(record);
    if (this.placementList.length > this.maxPerKind * 8) this.placementList.shift();
    this.hasher.mix(`|place:${site}:${record.pickedId}`);
    this.placementTotal += 1;
  }

  private accumulator(kind: string): KindAccumulator {
    let acc = this.accumulators.get(kind);
    if (!acc) {
      acc = {
        count: 0,
        nullPicks: 0,
        fallback: 0,
        candidates: 0,
        guardRejected: 0,
        pickedCounts: new Map(),
        attempts: new Map(),
        factorRange: new Map(),
      };
      this.accumulators.set(kind, acc);
    }
    return acc;
  }

  /** 已记录的决策总数。 */
  get size(): number {
    return this.total;
  }

  /** 某类站点的明细记录（有界）。 */
  recordsOf(kind: string): readonly DecisionRecord[] {
    return this.byKind.get(kind) ?? [];
  }

  /** 全部类别的明细记录（有界）。 */
  records(): readonly DecisionRecord[] {
    const out: DecisionRecord[] = [];
    for (const list of this.byKind.values()) out.push(...list);
    return out;
  }

  /** 全部记录摘要（回放比对用）。 */
  decisionsDigest(): string {
    return this.hasher.digest().toString(16).padStart(8, '0');
  }

  /** 落位记录条数（`place.*`）。 */
  get placementSize(): number {
    return this.placementTotal;
  }

  /** 落位明细记录（有界）。 */
  placementRecords(): readonly PlacementRecord[] {
    return this.placementList;
  }

  /** 落位站点级聚合摘要。 */
  placementSummary(): PlacementLedgerSummary {
    const bySite: Record<string, PlacementSiteMetrics> = {};
    for (const [site, acc] of this.placementAccumulators) {
      bySite[site] = {
        site,
        count: acc.count,
        guardUnknowns: acc.guardUnknowns,
        guardFails: acc.guardFails,
        scored: acc.deltaCount,
        candidateDeltaMean: acc.deltaCount > 0 ? acc.deltaSum / acc.deltaCount : 0,
      };
    }
    return { total: this.placementTotal, bySite };
  }

  /** 站点级聚合摘要。 */
  summary(): DecisionLedgerSummary {
    const out: Record<string, DecisionSiteMetrics> = {};
    for (const [kind, acc] of this.accumulators) {
      let hits = 0;
      for (const value of acc.pickedCounts.values()) hits += value;
      let top1 = 0;
      for (const value of acc.pickedCounts.values()) if (value > top1) top1 = value;
      const entropy = normalizedEntropyOfCounts([...acc.pickedCounts.values()]);
      const attempts: Record<string, number> = {};
      for (const [attempt, count] of [...acc.attempts.entries()].sort((a, b) => a[0] - b[0])) {
        attempts[String(attempt)] = count;
      }
      const factorRange: Record<string, { readonly min: number; readonly max: number }> = {};
      for (const [id, range] of acc.factorRange) factorRange[id] = { min: range.min, max: range.max };
      out[kind] = {
        kind,
        count: acc.count,
        nullPicks: acc.nullPicks,
        fallbacks: acc.fallback,
        candidates: acc.candidates,
        guardRejected: acc.guardRejected,
        entropy,
        top1Share: hits > 0 ? top1 / hits : 0,
        fallbackRate: acc.count > 0 ? acc.fallback / acc.count : 0,
        guardRejectRate: acc.candidates > 0 ? acc.guardRejected / acc.candidates : 0,
        attemptHistogram: attempts,
        factorRange,
      };
    }
    return { total: this.total, byKind: out };
  }

  /** 清空（只在测试 / 显式重开一次生成时调用）；摘要哈希同步重建（F-01：清账后与新账本逐位一致）。 */
  clear(): void {
    this.accumulators.clear();
    this.byKind.clear();
    this.placementAccumulators.clear();
    this.placementList.length = 0;
    this.hasher = new Fnv1aHasher();
    this.total = 0;
    this.placementTotal = 0;
  }
}

/** 归一化 Shannon 熵：n ≤ 1 记 0；否则 H / ln(n)（n = 实际非零计数项数）。 */
export function normalizedEntropyOfCounts(counts: readonly number[]): number {
  const positive = counts.filter((count) => count > 0);
  if (positive.length <= 1) return 0;
  let total = 0;
  for (const count of positive) total += count;
  let entropy = 0;
  for (const count of positive) {
    const p = count / total;
    entropy -= p * Math.log(p);
  }
  return entropy / Math.log(positive.length);
}