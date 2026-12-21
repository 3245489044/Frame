/**
 * 决策引擎：`decide(request, rollFor, ctx, options)` 纯函数。
 *
 * 执行流：守卫过滤（记录拒收）→ 因子连乘（逐项分项）→ 策略抽取 → 回退判定 → 组装 `DecisionRecord`。
 * 随机数懒取：仅当存在"通过守卫的候选"时才调用 `rollFor()`（空池 / 全被拦截不消耗流，与轮盘算子同口径）；
 * `withoutReplacement` 不消耗随机数（不调用 `rollFor`）。
 */

import { Fnv1aHasher } from "../digest.js";
import { ConstraintBook, evaluateGuards } from "./guards.js";
import type { PolicyRegistry } from "./policy.js";
import type {
  DecisionRecord,
  DecisionRequest,
  DecisionResult,
  FallbackKind,
  PolicyCandidate,
  RetryOptions,
  RetryResult,
  RetryVerdict,
  RuleEntry,
  WeightBreakdown,
  WeightFactor,
} from "./types.js";
import { WeightFactorRegistry, composeEntry, positiveWeight } from "./weights.js";

/** 引擎运行时依赖（产品侧启动期构建一次并复用）。 */
export interface DecisionRuntime<Ctx = unknown> {
  readonly factors: WeightFactorRegistry<Ctx>;
  readonly constraints: ConstraintBook<Ctx>;
  readonly policies: PolicyRegistry;
}

/** 不消耗随机数的策略 id（调用方须保证与 `PolicyRegistry` 一致）。 */
const ROLL_FREE_POLICIES: ReadonlySet<string> = new Set(['withoutReplacement']);

function digestRecord(
  request: DecisionRequest,
  policy: string,
  attempt: number,
  roll: number | null,
  candidates: DecisionRecord['candidates'],
  picked: string | null,
  fallback: FallbackKind,
): string {
  const hasher = new Fnv1aHasher();
  hasher.mix(`${request.site.kind}|${request.site.layer}/${request.site.purpose}@${request.site.key}`);
  hasher.mix(`|${policy}|${attempt}|${roll === null ? 'null' : roll.toFixed(12)}|${picked ?? 'null'}|${fallback}`);
  for (const candidate of candidates) {
    const factors = Object.keys(candidate.factors)
      .map((id) => `${id}=${candidate.factors[id]!.toFixed(6)}`)
      .join(',');
    const guard = candidate.guard ? `!${candidate.guard.id}` : '';
    hasher.mix(`|${candidate.id}:${candidate.effective.toFixed(6)}:${factors}${guard}`);
  }
  return hasher.digest().toString(16).padStart(8, '0');
}

/**
 * 单次决策。`attempt` 仅用于 `decideWithRetry` 递增记录；`weights` 可选回传命中条目的分项。
 */
export function decide<Ctx>(
  request: DecisionRequest,
  rollFor: () => number,
  ctx: Ctx,
  runtime: DecisionRuntime<Ctx>,
  attempt = 0,
): DecisionResult {
  const factorList: readonly WeightFactor<Ctx>[] = runtime.factors.resolve(request.factors ?? []);
  const guardIds = request.guards ?? [];
  const guardList = guardIds.length > 0 ? runtime.constraints.resolve(guardIds) : [];
  const policyId = request.policy ?? 'weighted';
  const policy = runtime.policies.get(policyId);

  const candidates: DecisionRecord['candidates'][number][] = [];
  const breakdownByKey = new Map<string, WeightBreakdown>();
  const policyCandidates: PolicyCandidate[] = [];
  const unknownSet = new Set<string>();

  for (const entry of request.entries) {
    const base = positiveWeight(entry.baseWeight);
    const guardOutcome = guardList.length > 0 ? evaluateGuards(guardList, ctx, entry) : undefined;
    for (const id of guardOutcome?.unknowns ?? []) unknownSet.add(id);
    if (guardOutcome?.blocked) {
      candidates.push({
        id: entry.id,
        base,
        factors: {},
        effective: 0,
        guard: { ok: false, id: guardOutcome.blocked.id, ...(guardOutcome.blocked.reason ? { reason: guardOutcome.blocked.reason } : {}) },
      });
      continue;
    }
    const breakdown = composeEntry(entry, factorList, ctx, guardOutcome?.decay ?? 1);
    breakdownByKey.set(entry.id, breakdown);
    candidates.push({ id: entry.id, base: breakdown.base, factors: breakdown.factors, effective: breakdown.effective });
    policyCandidates.push({
      key: entry.id,
      weight: breakdown.effective,
      ...(entry.priority !== undefined ? { priority: entry.priority } : {}),
      ...(entry.guarantee !== undefined ? { guarantee: entry.guarantee } : {}),
      ...(entry.decision?.cost !== undefined ? { cost: entry.decision.cost } : {}),
    });
  }

  let picked: RuleEntry | null = null;
  let pickedBreakdown: WeightBreakdown | undefined;
  let roll: number | null = null;
  let fallback: FallbackKind = 'none';

  if (policyCandidates.length > 0 && !ROLL_FREE_POLICIES.has(policyId)) {
    roll = rollFor();
    const result = policy.run({ candidates: policyCandidates, roll });
    fallback = result.fallback;
    if (result.key !== null) {
      picked = request.entries.find((entry) => entry.id === result.key) ?? null;
      pickedBreakdown = breakdownByKey.get(result.key);
    }
  } else if (policyCandidates.length > 0) {
    // 无随机策略（如 withoutReplacement）：不取流，roll 记 null
    const result = policy.run({ candidates: policyCandidates, roll: 0 });
    fallback = result.fallback;
    if (result.key !== null) {
      picked = request.entries.find((entry) => entry.id === result.key) ?? null;
      pickedBreakdown = breakdownByKey.get(result.key);
    }
  }

  const unknowns = unknownSet.size > 0 ? [...unknownSet] : undefined;
  const digest = digestRecord(request, policyId, attempt, roll, candidates, picked?.id ?? null, fallback);
  const record: DecisionRecord = {
    site: request.site,
    policy: policyId,
    roll,
    attempt,
    candidates,
    ...(unknowns ? { unknowns } : {}),
    picked: picked?.id ?? null,
    fallback,
    digest,
  };
  return { picked, record, ...(pickedBreakdown ? { breakdown: pickedBreakdown } : {}) };
}

function normalizeRetryVerdict(verdict: boolean | RetryVerdict): RetryVerdict {
  return typeof verdict === 'boolean' ? { ok: verdict } : verdict;
}

/**
 * 约束重试：按 attempt 逐次 `decide`（每次从 `rollForAttempt(attempt)` 取流）→ `accept` 拒收则换 attempt
 * → 用尽返回 `picked: null, accepted: false, fallback: true`（调用方回落 canonical）。
 * 尝试上限：`retry.attemptLimit` ＞ 条目 `decision.attemptLimit` ＞ 3。
 */
export function decideWithRetry<Ctx>(
  request: DecisionRequest,
  ctx: Ctx,
  runtime: DecisionRuntime<Ctx>,
  retry: RetryOptions<Ctx>,
): RetryResult {
  let hintLimit: number | undefined;
  for (const entry of request.entries) {
    const limit = entry.decision?.attemptLimit;
    if (limit !== undefined && (hintLimit === undefined || limit > hintLimit)) hintLimit = limit;
  }
  const limit = Math.max(1, Math.floor(retry.attemptLimit ?? hintLimit ?? 3));
  const attempts: DecisionRecord[] = [];
  for (let attempt = 0; attempt < limit; attempt += 1) {
    const result = decide(request, retry.rollForAttempt(attempt), ctx, runtime, attempt);
    attempts.push(result.record);
    const entry = result.picked;
    if (!entry) break;
    if (!retry.accept) return { picked: entry, accepted: true, fallback: false, attempts };
    const verdict = normalizeRetryVerdict(retry.accept(entry, { attempt, roll: result.record.roll }));
    if (verdict.ok) return { picked: entry, accepted: true, fallback: false, attempts };
  }
  return { picked: null, accepted: false, fallback: true, attempts };
}