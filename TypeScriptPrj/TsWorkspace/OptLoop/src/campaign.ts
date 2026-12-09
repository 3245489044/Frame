/**
 * 编排层：批量生成候选试验 → 并发执行 → 门禁淘汰 → 按软目标排名。
 *
 * 策略：
 * - `baseline`：只跑基线参数，作为对照与指标基线；
 * - `grid`：单旋钮依次扫边界/默认（一次只动一个旋钮，渲染侧须显式指定泳道），定位参数敏感度；
 * - `mutate`：在基线附近做确定性随机扰动，探索邻域；
 * - `evolve`：骨架阶段等同 mutate，预留"以上一代精英为父代"的回灌接口。
 *
 * 编排层不知道场景长什么样：评测器（生成 + 审计 + 打分）由调用方注入，
 * 框架只负责候选生成、并发上限、排名与问题码统计。
 */

import { createRng } from 'scene-framework';
import type { KnobSchema, OptKnob } from './knob.js';
import { makeTrial, type TrialSpec } from './trial.js';

export type CampaignStrategy = 'baseline' | 'grid' | 'mutate' | 'evolve';

/** 一次评测的最小结果契约：门禁 + 分数 + 问题码。 */
export interface ScoredTrial {
  readonly spec: TrialSpec;
  readonly passed: boolean;
  readonly issues: readonly string[];
  /** 软目标分 0..1；门禁未通过记 -Infinity。 */
  readonly softScore: number;
  /** 排名总分：门禁通过等于 softScore，否则 -Infinity。 */
  readonly score: number;
}

export interface CampaignOptions<T extends ScoredTrial> {
  /** 参数 schema，用于收敛与下发。 */
  schema: KnobSchema;
  seeds: readonly string[];
  /** 候选试验总数上限。 */
  trials: number;
  concurrency: number;
  strategy: CampaignStrategy;
  baseParams?: Readonly<Record<string, number>>;
  /** grid 策略扫描的旋钮集合；缺省只扫生成侧，渲染侧须显式传入 `schema.render`。 */
  knobs?: readonly OptKnob[];
  rngSeed?: number;
  /** 评测器：单条试验的生成 → 门禁 → 打分，由调用方实现。 */
  evaluate: (spec: TrialSpec) => Promise<T>;
}

export interface CampaignSummary<T extends ScoredTrial> {
  seeds: number;
  total: number;
  passed: number;
  rejected: number;
  avgSoftScore: number;
  top: readonly T[];
  byIssue: Record<string, number>;
}

export interface CampaignReport<T extends ScoredTrial> {
  startedAt: string;
  finishedAt: string;
  results: readonly T[];
  ranked: readonly T[];
  summary: CampaignSummary<T>;
}

/** 带并发上限的批量执行；超出 limit 的试验排队，不一次性全部拉起。 */
export async function evaluateAll<T>(
  specs: readonly TrialSpec[],
  concurrency: number,
  evaluate: (spec: TrialSpec) => Promise<T>,
): Promise<T[]> {
  const limit = Math.max(1, Math.floor(concurrency));
  const results: T[] = new Array(specs.length);
  let cursor = 0;

  const worker = async (): Promise<void> => {
    while (cursor < specs.length) {
      const index = cursor;
      cursor += 1;
      results[index] = await evaluate(specs[index]);
    }
  };

  await Promise.all(Array.from({ length: Math.min(limit, specs.length) }, worker));
  return results;
}

function gridSpecs(
  schema: KnobSchema,
  base: Readonly<Record<string, number>>,
  seeds: readonly string[],
  maxTrials: number,
  knobs: readonly OptKnob[],
): TrialSpec[] {
  const specs: TrialSpec[] = [];
  let index = 0;
  for (const knob of knobs) {
    for (const value of [knob.min, knob.default, knob.max]) {
      if (specs.length >= maxTrials) break;
      for (const seed of seeds) {
        if (specs.length >= maxTrials) break;
        const params = schema.clamp({ ...base, [knob.id]: value });
        specs.push(
          makeTrial(schema, {
            id: `grid-${index++}`,
            seed,
            params,
            strategy: 'grid',
            note: `${knob.id}=${params[knob.id]}`,
          }),
        );
      }
    }
  }
  return specs;
}

function mutateSpecs(
  schema: KnobSchema,
  base: Readonly<Record<string, number>>,
  seeds: readonly string[],
  maxTrials: number,
  rngSeed: number,
  strategy: 'mutate' | 'evolve',
  knobs: readonly OptKnob[],
): TrialSpec[] {
  const rng = createRng(rngSeed);
  const specs: TrialSpec[] = [];
  // 去重：只按"实际被扰动的旋钮"签名，避免产出参数完全相同的假候选。
  // 渲染侧旋钮目前不接入结构（无指标差异），默认不参与扰动，否则整条候选恒等。
  const seen = new Set<string>();
  /** 参数组合维度与步长有限，穷举几次仍重复说明邻域已探尽。 */
  const maxAttempts = Math.max(maxTrials * 12, 40);
  let attempt = 0;
  while (specs.length < maxTrials && attempt < maxAttempts) {
    for (const seed of seeds) {
      if (specs.length >= maxTrials || attempt >= maxAttempts) break;
      attempt += 1;
      const params: Record<string, number> = { ...base };
      const touched: string[] = [];
      // 每条候选扰动 1–3 个旋钮，幅度取步长的 0.5–2 倍。
      const knobCount = rng.int(1, Math.min(3, knobs.length));
      for (let k = 0; k < knobCount; k += 1) {
        const knob = rng.pick(knobs);
        const delta = (rng.chance(0.5) ? 1 : -1) * knob.step * rng.float(0.5, 2);
        params[knob.id] = (params[knob.id] ?? knob.default) + delta;
        touched.push(knob.id);
      }
      const clamped = schema.clamp(params);
      const signature = [...new Set(touched)]
        .sort()
        .map((id) => `${id}=${clamped[id]}`)
        .join(',');
      if (seen.has(signature)) continue;
      seen.add(signature);
      specs.push(
        makeTrial(schema, {
          id: `${strategy}-${specs.length}`,
          seed,
          params: clamped,
          strategy,
          note: `random perturbation (${signature})`,
        }),
      );
    }
  }
  return specs;
}

function baselineSpecs(
  schema: KnobSchema,
  base: Readonly<Record<string, number>>,
  seeds: readonly string[],
): TrialSpec[] {
  return seeds.map((seed, index) =>
    makeTrial(schema, { id: `baseline-${index}`, seed, params: base, strategy: 'baseline', note: 'baseline' }),
  );
}

export async function runCampaign<T extends ScoredTrial>(options: CampaignOptions<T>): Promise<CampaignReport<T>> {
  const startedAt = new Date().toISOString();
  const base = options.schema.clamp(options.baseParams ?? options.schema.defaults);

  let specs: TrialSpec[];
  const knobs = options.knobs ?? options.schema.generative;
  switch (options.strategy) {
    case 'grid':
      specs = gridSpecs(options.schema, base, options.seeds, options.trials, knobs);
      break;
    case 'mutate':
    case 'evolve':
      specs = mutateSpecs(options.schema, base, options.seeds, options.trials, options.rngSeed ?? 1, options.strategy, knobs);
      break;
    case 'baseline':
    default:
      specs = baselineSpecs(options.schema, base, options.seeds);
      break;
  }

  const results = await evaluateAll(specs, options.concurrency, options.evaluate);

  const ranked = [...results].sort((a, b) => b.score - a.score);
  const passed = results.filter((result) => result.passed);
  const byIssue: Record<string, number> = {};
  for (const result of results) {
    for (const issue of result.issues) {
      const code = issue.split(':')[0];
      byIssue[code] = (byIssue[code] ?? 0) + 1;
    }
  }

  const avgSoftScore =
    passed.length > 0 ? passed.reduce((sum, result) => sum + result.softScore, 0) / passed.length : 0;

  const summary: CampaignSummary<T> = {
    seeds: options.seeds.length,
    total: results.length,
    passed: passed.length,
    rejected: results.length - passed.length,
    avgSoftScore,
    top: ranked.slice(0, Math.min(5, ranked.length)),
    byIssue,
  };

  return {
    startedAt,
    finishedAt: new Date().toISOString(),
    results,
    ranked,
    summary,
  };
}
