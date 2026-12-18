/**
 * 门禁级别与通用评分卡引擎：按域权重把检查项聚合成域分 / 总分 / 整改清单。
 *
 * 口径：
 * - 缺证据的域显式记 `unknown=true`、`score=0`、`confidence=0`，不伪造中性分；
 * - 域内任一 `bad` 硬失败把该域分置 0；
 * - `ok=1`、`warn=0.6`，`na` 不参与分母；
 * - 总分 = Σ(域分 × 域权重)；等级按调用方给定的等级带，硬失败存在时需 hardPass 的档位降级。
 * 域词表、域权重、等级带全部由调用方声明，引擎不内置任何领域常量。
 */

export type GateLevel = 'ok' | 'warn' | 'bad' | 'na';

export interface ScoreCheck<TDomain extends string> {
  readonly id: string;
  readonly domain: TDomain;
  readonly level: GateLevel;
  readonly value: number | null;
  readonly threshold: string;
  readonly text: string;
  /** 域内权重；缺省 1。 */
  readonly weight?: number;
  /** 是否硬约束；缺省 bad 即视为硬失败。 */
  readonly hard?: boolean;
}

export interface ScoreCheckResult<TDomain extends string> {
  readonly id: string;
  readonly domain: TDomain;
  readonly level: GateLevel;
  readonly value: number | null;
  readonly threshold: string;
  readonly text: string;
  readonly weight: number;
  readonly score: number;
  readonly hard: boolean;
  readonly passed: boolean | null;
}

export interface ScoreDomain<TDomain extends string> {
  readonly domain: TDomain;
  readonly score: number;
  readonly gap: number;
  readonly weight: number;
  readonly confidence: number;
  readonly unknown: boolean;
  readonly hardFail: readonly string[];
  readonly checks: readonly ScoreCheckResult<TDomain>[];
}

export interface ScoreRemediation<TDomain extends string> {
  readonly domain: TDomain;
  readonly id: string;
  readonly level: GateLevel | 'unknown';
  readonly text: string;
  readonly priority: number;
}

export interface GradeBand<TGrade extends string> {
  readonly id: TGrade;
  readonly min: number;
  readonly requireHardPass?: boolean;
}

export interface ScorecardSpec<TDomain extends string, TGrade extends string> {
  readonly domains: readonly TDomain[];
  readonly domainWeights: Readonly<Record<TDomain, number>>;
  readonly grades: readonly GradeBand<TGrade>[];
}

export interface Scorecard<TSemanticDomain extends string, TDomain extends string, TGrade extends string> {
  readonly semanticDomains: TSemanticDomain;
  readonly domains: Readonly<Record<TDomain, ScoreDomain<TDomain>>>;
  readonly total: {
    readonly score: number;
    readonly gap: number;
    readonly grade: TGrade;
    readonly hardFail: readonly string[];
    readonly confidence: number;
  };
  readonly remediation: readonly ScoreRemediation<TDomain>[];
}

export const GATE_LEVEL_SCORE: Readonly<Record<GateLevel, number>> = { ok: 1, warn: 0.6, bad: 0, na: 0 };

export function scoreDomain<TDomain extends string>(
  domain: TDomain,
  checks: readonly ScoreCheck<TDomain>[],
  weight: number,
): ScoreDomain<TDomain> {
  const results: ScoreCheckResult<TDomain>[] = checks.map((check) => {
    const checkWeight = check.weight ?? 1;
    return {
      id: check.id,
      domain: check.domain,
      level: check.level,
      value: check.value,
      threshold: check.threshold,
      text: check.text,
      weight: checkWeight,
      score: GATE_LEVEL_SCORE[check.level],
      hard: check.hard ?? check.level === 'bad',
      passed: check.level === 'ok' ? true : check.level === 'na' ? null : false,
    };
  });
  const hardFail = results.filter((check) => check.hard && check.level === 'bad').map((check) => check.id);
  const scoped = results.filter((check) => check.level !== 'na');
  const collected = results.filter((check) => check.level === 'ok' || check.level === 'warn');
  const totalWeight = collected.reduce((sum, check) => sum + check.weight, 0);
  const score = hardFail.length > 0
    ? 0
    : totalWeight > 0
      ? collected.reduce((sum, check) => sum + check.score * check.weight, 0) / totalWeight
      : 0;
  const unknown = scoped.length === 0;
  return {
    domain,
    score,
    gap: 1 - score,
    weight,
    confidence: scoped.length > 0 ? collected.length / scoped.length : 0,
    unknown,
    hardFail,
    checks: results,
  };
}

/** 按域权重聚合成评分卡；等级按等级带判定，硬失败存在时 requireHardPass 档位降级。 */
export function aggregateScorecard<TSemanticDomain extends string, TDomain extends string, TGrade extends string>(
  semanticDomains: TSemanticDomain,
  checks: readonly ScoreCheck<TDomain>[],
  spec: ScorecardSpec<TDomain, TGrade>,
): Scorecard<TSemanticDomain, TDomain, TGrade> {
  const byDomain = new Map<TDomain, ScoreCheck<TDomain>[]>();
  for (const check of checks) {
    const list = byDomain.get(check.domain) ?? [];
    list.push(check);
    byDomain.set(check.domain, list);
  }
  const domains = Object.fromEntries(
    spec.domains.map((domain) => [domain, scoreDomain(domain, byDomain.get(domain) ?? [], spec.domainWeights[domain])]),
  ) as Record<TDomain, ScoreDomain<TDomain>>;
  const hardFail = spec.domains.flatMap((domain) => domains[domain].hardFail);
  const score = spec.domains.reduce((sum, domain) => sum + domains[domain].score * domains[domain].weight, 0);
  const confidence = spec.domains.reduce(
    (sum, domain) => sum + domains[domain].confidence * domains[domain].weight,
    0,
  );
  const remediation: ScoreRemediation<TDomain>[] = [];
  for (const domain of spec.domains) {
    const result = domains[domain];
    for (const check of result.checks) {
      if (check.level !== 'bad' && check.level !== 'warn') continue;
      remediation.push({
        domain,
        id: check.id,
        level: check.level,
        text: check.text,
        priority: (check.level === 'bad' ? 100 : 10) + result.weight,
      });
    }
    if (result.unknown) {
      remediation.push({
        domain,
        id: `${domain.toLowerCase()}.unknown`,
        level: 'unknown',
        text: `${domain} 域缺少有效读数（未采集），不计分`,
        priority: result.weight,
      });
    }
  }
  remediation.sort((a, b) => b.priority - a.priority);

  let grade = spec.grades.length > 0 ? spec.grades[spec.grades.length - 1]!.id : (undefined as unknown as TGrade);
  const hardPass = hardFail.length === 0;
  for (const band of spec.grades) {
    if (score >= band.min) {
      grade = band.requireHardPass && !hardPass ? spec.grades[spec.grades.length - 1]!.id : band.id;
      break;
    }
  }
  return {
    semanticDomains,
    domains,
    total: { score, gap: 1 - score, grade, hardFail, confidence },
    remediation,
  };
}