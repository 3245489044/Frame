/**
 * 声明式随机生成框架（DGF）· 统一出口。
 *
 * 零域词：只认规则条目 / 站点 / 因子 / 策略 / 守卫 / 记录，不认建筑、道具或关卡。
 */

export type {
  RuleDecisionHints,
  RuleEntry,
  DecisionSite,
  FactorOutcome,
  WeightFactor,
  ConstraintVerdict,
  ConstraintScope,
  ConstraintSeverity,
  ConstraintMode,
  Constraint,
  WeightBreakdown,
  PolicyCandidate,
  PolicyInput,
  FallbackKind,
  PolicyResult,
  DrawPolicy,
  DecisionRecord,
  DecisionRequest,
  DecisionResult,
  RetryVerdict,
  RetryOptions,
  RetryResult,
} from "./types.js";
export { WeightFactorRegistry, composeWeights, composeEntry, positiveWeight } from "./weights.js";
export { ConstraintBook, evaluateGuards } from "./guards.js";
export type { GuardOutcome } from "./guards.js";
export {
  PolicyRegistry,
  createDefaultPolicies,
  weightedPolicy,
  legacyWeightedPolicy,
  priorityFirstPolicy,
  withoutReplacementPolicy,
  constrainedRetryPolicy,
  legacyIndexPolicy,
} from "./policy.js";
export { createDiversityState, cooledWeight, noteDiversity } from "./cooling.js";
export type { DiversityState, DiversityCoolingOptions } from "./cooling.js";
export { decide, decideWithRetry } from "./engine.js";
export type { DecisionRuntime } from "./engine.js";
export { DecisionLedger, normalizedEntropyOfCounts } from "./ledger.js";
export type { DecisionSiteMetrics, DecisionLedgerSummary, PlacementSiteMetrics, PlacementLedgerSummary } from "./ledger.js";
export {
  currentDecisionLedger,
  withDecisionLedger,
  recordToCurrentLedger,
  recordPlacementToCurrentLedger,
  activeDecisionLedgerDepth,
} from "./context.js";
export { controlBandAt, controlBiasOf } from "./control.js";
export type { ControlBandSpec, ControlFieldSpec } from "./control.js";
export {
  metricPairHistogram,
  coverageOfTargetRegion,
  collapseRate,
  metricSummary,
} from "./evaluate.js";
export type {
  MetricSample,
  MetricRange,
  MetricHistogramBin,
  MetricPairHistogram,
  MetricPairHistogramOptions,
  CollapseRateOptions,
  MetricSummary,
} from "./evaluate.js";