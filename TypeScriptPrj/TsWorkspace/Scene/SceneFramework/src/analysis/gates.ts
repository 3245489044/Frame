/**
 * 测量门禁通用词表：判级（GateLevel）、单项门禁结果结构、硬/观感判级函数。
 *
 * 只提供结果结构与判级口径；具体阈值与读数派生由调用方按领域实现。
 */

import type { GateLevel } from './scorecard.js';

export type { GateLevel } from './scorecard.js';

/** 单项门禁结果：读数 + 级别 + 一句说明；域归属与稳定 id 由调用方给定泛型。 */
export interface GateResult<TDomain extends string = string> {
  /** 稳定门禁 id（评分卡按 id 归因；缺省由调用方按序回退）。 */
  readonly id?: string;
  /** 所属评分域（缺省记未知域外）。 */
  readonly domain?: TDomain;
  readonly level: GateLevel;
  /** 实测读数（数值型指标；非数值给 null）。 */
  readonly value: number | null;
  /** 阈值描述，便于探针落表。 */
  readonly threshold: string;
  readonly text: string;
}

/**
 * 门禁判级：硬指标不达 → bad；观感不达 → warn；缺证据 → na。
 * 注意：空件表不算"缺证据"——读数 0 本身就是结果（没出件是失败，不是待观测）。
 */
export function gateLevelOf(
  kind: 'readability' | 'presentation',
  passed: boolean,
  hasEvidence: boolean = true,
): GateLevel {
  if (!hasEvidence) return 'na';
  if (passed) return 'ok';
  return kind === 'readability' ? 'bad' : 'warn';
}

/** 一条门禁裁决记录。 */
export interface GateOutcome {
  readonly id: string;
  readonly pass: boolean;
  /** 不通过时的原因文本；缺省回退 id。 */
  readonly failure?: string | null;
  readonly level?: GateLevel;
  readonly domain?: string;
  readonly threshold?: string;
}

/** 门禁收集器：统一收集裁决、生成失败摘要与结构化 GateResult。 */
export class GateCollector {
  private readonly outcomes: GateOutcome[] = [];

  add(outcome: GateOutcome): this {
    this.outcomes.push(outcome);
    return this;
  }

  get pass(): boolean {
    return this.outcomes.every((outcome) => outcome.pass);
  }

  failures(): string[] {
    return this.outcomes.filter((outcome) => !outcome.pass).map((outcome) => outcome.failure ?? outcome.id);
  }

  all(): readonly GateOutcome[] {
    return this.outcomes;
  }

  results(): GateResult[] {
    return this.outcomes.map((outcome) => ({
      id: outcome.id,
      ...(outcome.domain ? { domain: outcome.domain } : {}),
      level: outcome.level ?? (outcome.pass ? 'ok' : 'bad'),
      value: null,
      threshold: outcome.threshold ?? '',
      text: outcome.pass ? outcome.id : outcome.failure ?? outcome.id,
    }));
  }
}
