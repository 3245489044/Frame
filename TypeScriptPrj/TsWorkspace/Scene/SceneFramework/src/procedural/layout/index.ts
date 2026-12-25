/**
 * 空间排布协议层（Layout Protocol）· 统一出口。
 *
 * 零域词：只认场 / 聚拢点 / 分布 / 采样 / 分数 / 落位记录，不认建筑、地块、树或关卡。
 */

export type {
  Vec2,
  FieldChannel,
  FieldValues,
  SpatialField,
  FieldOpName,
  FieldOp,
  AttractionKind,
  AttractionFalloff,
  AttractionGeom,
  AttractionSite,
  AttractionSample,
  ScatterDomain,
  RejectReason,
  RejectReasons,
  ScatterRequest,
  ScatterPoint,
  ScatterResult,
  DistributionSpec,
  DistributionSample,
  Proposal,
  ScoreTerm,
  ProposalGuard,
  PickRequest,
  ScoredCandidate,
  PickResult,
  PlacementGuardVerdict,
  PlacementRecord,
  SemanticRuleWhen,
  SemanticRuleEmit,
  SemanticRule,
  SemanticRuleContext,
  AssignmentResult,
} from "./types.js";

export { applyFieldOp, composeField, defineField, sampleChannel } from "./field.js";
export {
  attractionDistance,
  attractionField,
  attractionKernel,
  distToSegment,
  potentialAt,
  validateAttractionSites,
} from "./attraction.js";
export {
  distributionMean,
  distributionQuantile,
  sampleDistribution,
  validateDistribution,
} from "./distribution.js";
export { densityRadius, headingFromIndex, sampleScatter, totalRejects } from "./scatter.js";
export {
  minCostAssignment,
  pickBestOf,
  scoreProposal,
  solveMinCostAssignment,
} from "./score.js";
export {
  drawSemanticRule,
  pickSemanticRule,
  selectSemanticRules,
  semanticRuleMatches,
  validateSemanticRules,
} from "./rules.js";