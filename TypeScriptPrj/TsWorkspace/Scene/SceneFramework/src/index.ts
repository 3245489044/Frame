/**
 * SceneFramework — 纯核心公共入口。
 *
 * 本包只承载与引擎无关的声明式场景能力：SceneDecl、loc 受控词表、loc → placement
 * 反解、ScenePlan、校验与诊断，以及交互内核 InteractionKit（InteractionSpec /
 * InteractionRegistry / resolveFocus / InteractionController）。不依赖 THREE、DOM、
 * Canvas 或 WebGL。
 *
 * 数据流：
 *   SceneDecl + LocProvider(seed/ctx) → validate → resolve(loc → placements)
 *   → join(node × placement) → ScenePlan（objects / colliders / anchors / diagnostics）
 *   每帧：场景同步器 → InteractionRegistry → resolveFocus → InteractionController
 */

// ─── 声明契约 ────────────────────────────────────────────────

export type {
  AnchorDecl,
  ColliderDecl,
  LocDecl,
  NodeDecl,
  PlacementDecl,
  SceneDecl,
  TransformDecl,
} from "./decl.js";

// ─── 诊断 ────────────────────────────────────────────────────

export { DiagnosticBag, DiagnosticCode } from "./diagnostics.js";
export type { Diagnostic, DiagnosticCodeName, DiagnosticSeverity } from "./diagnostics.js";

// ─── loc 反解 ────────────────────────────────────────────────

export type {
  LocContext,
  LocProvider,
  LocResolution,
  ResolvedPlacement,
} from "./loc/provider.js";
export { DeclaredLocProvider } from "./loc/declared.js";
export { CompositeLocProvider, ProceduralLocProvider } from "./loc/procedural.js";
export type {
  CustomLocRule,
  LineLocRule,
  ProceduralLocRule,
  ProceduralRuleSet,
  ScatterLocRule,
  SeriesLocRule,
} from "./loc/procedural.js";

// ─── 计划 ────────────────────────────────────────────────────

export type {
  ScenePlan,
  ScenePlanAnchor,
  ScenePlanCollider,
  ScenePlanObject,
} from "./plan.js";
export { planScene, ScenePlanner } from "./planner.js";
export type { ScenePlannerOptions } from "./planner.js";

// ─── 校验 ────────────────────────────────────────────────────

export { validateSceneDecl } from "./validation.js";

// ─── 声明增量改写 ─────────────────────────────────────────────

export { editDecl, SceneDeclEditor } from "./declEdit.js";
export type { NodeEdit } from "./declEdit.js";

// ─── 数学 ────────────────────────────────────────────────────

export type { Mat4, Transform } from "./math/mat4.js";
export {
  mat4Compose,
  mat4Equals,
  mat4FromTransform,
  mat4Identity,
  mat4Multiply,
  mat4TransformDirection,
  mat4TransformPoint,
  mat4Translation,
} from "./math/mat4.js";
export type { Quat } from "./math/quat.js";
export {
  quatEquals,
  quatFromEuler,
  quatIdentity,
  quatMultiply,
  quatNormalize,
  quatRotate,
} from "./math/quat.js";
export type { Vec3, Vec3Input } from "./math/vec3.js";
export {
  toVec3,
  vadd,
  vcross,
  vdot,
  vequals,
  vlength,
  vmul,
  vnormalize,
  vscale,
  vsub,
  vec3,
  cross3,
  crossTuple,
  dot3,
  faceNormal3d,
  normalize3,
  sub3,
  triArea3d,
} from "./math/vec3.js";
export type { Aabb } from "./math/aabb.js";
export { aabbEquals, aabbFromBox } from "./math/aabb.js";
export type { WallSpan, WallCorner, WallCornerTolerance } from "./math/wallCorners.js";
export { findWallCorners } from "./math/wallCorners.js";
export { clamp, clampInt, damp, lerp, smoothstep, smoothstep01, roundTo, roundToStep, GEOM_EPS, PHYS_EPS, NORMALIZE_EPS, CROSS_ZERO_EPS, uvEdgeFade } from "./math/num.js";
export { SPRING_MAX_STEP, springStep } from "./math/spring.js";
export type { SpringState } from "./math/spring.js";
export { tileCount, tile } from "./math/layout.js";
export { isQuarterTurn, footprintAtYaw, axisExtent, halfAtYaw } from "./math/yaw.js";
export { localAxisDirection, localToWorld, worldToLocal, fitsLocal } from "./math/frame2d.js";

// ─── 过程化 ──────────────────────────────────────────────────

export type { Rng } from "./procedural/rng.js";
export { createRng, hashSeed, parkMiller, numericalRecipesLcg } from "./procedural/rng.js";
export type {
  AppearanceOptions,
  AppearanceSample,
  AppearanceSeed,
  AppearanceSegment,
} from "./procedural/appearance.js";
export {
  APPEARANCE_PROFILE,
  appearanceHash,
  decodeSVariantCode,
  deriveAppearance,
  encodeSVariant,
  variantSeed,
} from "./procedural/appearance.js";
export {
  drawPoolFrom,
  roulettePick,
  pickWeighted,
  pickWithoutReplacement,
  pickWithQuota,
  distinctValues,
} from "./procedural/draw.js";
export type {
  WeightedEntry,
  DrawItem,
  DrawPool,
  DrawRecord,
  DrawContext,
  DrawConstraint,
  PickOptions,
  RoulettePolicy,
} from "./procedural/draw.js";

// ─── 声明式随机生成框架（DGF） ────────────────────────────────

export { WeightFactorRegistry, composeWeights, composeEntry, positiveWeight } from "./procedural/decision/index.js";
export { ConstraintBook, evaluateGuards } from "./procedural/decision/index.js";
export {
  PolicyRegistry,
  createDefaultPolicies,
  weightedPolicy,
  legacyWeightedPolicy,
  priorityFirstPolicy,
  withoutReplacementPolicy,
  constrainedRetryPolicy,
  legacyIndexPolicy,
} from "./procedural/decision/index.js";
export { createDiversityState, cooledWeight, noteDiversity } from "./procedural/decision/index.js";
export type { DiversityState, DiversityCoolingOptions } from "./procedural/decision/index.js";
export { decide, decideWithRetry } from "./procedural/decision/index.js";
export { DecisionLedger, normalizedEntropyOfCounts } from "./procedural/decision/index.js";
export {
  currentDecisionLedger,
  withDecisionLedger,
  recordToCurrentLedger,
  recordPlacementToCurrentLedger,
  activeDecisionLedgerDepth,
} from "./procedural/decision/index.js";
export { controlBandAt, controlBiasOf } from "./procedural/decision/index.js";
export type { ControlBandSpec, ControlFieldSpec } from "./procedural/decision/index.js";
export {
  metricPairHistogram,
  coverageOfTargetRegion,
  collapseRate,
  metricSummary,
} from "./procedural/decision/index.js";
export type {
  MetricSample,
  MetricRange,
  MetricHistogramBin,
  MetricPairHistogram,
  MetricPairHistogramOptions,
  CollapseRateOptions,
  MetricSummary,
} from "./procedural/decision/index.js";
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
  GuardOutcome,
  DecisionRuntime,
  DecisionSiteMetrics,
  DecisionLedgerSummary,
} from "./procedural/decision/index.js";

// ─── 空间排布协议层（Layout Protocol，零域词）──────────────────

export {
  applyFieldOp,
  composeField,
  defineField,
  sampleChannel,
  attractionDistance,
  attractionField,
  attractionKernel,
  distToSegment,
  potentialAt,
  validateAttractionSites,
  distributionMean,
  distributionQuantile,
  sampleDistribution,
  validateDistribution,
  densityRadius,
  headingFromIndex,
  sampleScatter,
  totalRejects,
  minCostAssignment,
  pickBestOf,
  scoreProposal,
  solveMinCostAssignment,
  drawSemanticRule,
  pickSemanticRule,
  selectSemanticRules,
  semanticRuleMatches,
  validateSemanticRules,
} from "./procedural/layout/index.js";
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
} from "./procedural/layout/index.js";

// ─── 分层随机域 ───────────────────────────────────────────────

export { observeStreams, withObservedStreams, streamListenerCount, hasStreamListeners, emitStream } from "./procedural/observe.js";
export type { StreamEvent } from "./procedural/observe.js";

export { RandomLedger } from "./procedural/ledger.js";
export type {
  DrawEvent,
  LayerUsage,
  PoolUsage,
  LedgerReport,
  LedgerRegistry,
  LedgerGateOptions,
} from "./procedural/ledger.js";

export { RandomScope, isLegalSegmentValue } from "./procedural/scope.js";
export type {
  ScopeHash,
  ScopeVersion,
  PurposePlacement,
  ScopeSegment,
  ScopeRegistry,
  ScopeStreamFactories,
  ScopeOptions,
} from "./procedural/scope.js";
export {
  HASH_MIX_A,
  HASH_MIX_B,
  FNV_OFFSET,
  FNV_PRIME,
  imulMix,
  sinHash01,
  hashString31,
  Fnv1aHasher,
} from "./procedural/digest.js";
export { canonical, digestOf, digestOfCanonical, hashSeedOfCanonical } from "./hash.js";
export {
  clamp01,
  domainWarp,
  fbm2,
  fbm3,
  hash21,
  hash31,
  mixN,
  noise2,
  noise3,
  smooth01,
  tileFbm,
  toSRGB,
  voronoi2,
  voronoi3,
} from "./procedural/noise.js";
export type { VoronoiSample } from "./procedural/noise.js";
export type { BakedPixels, MetricBumpDecl, SurfaceSample, SurfaceSampleBuffers } from "./procedural/surface.js";
export {
  bakeMapPixels,
  bakeSurfaceSampleRows,
  bumpMidlevel,
  bumpSlopeScale,
  createSurfaceSampleBuffers,
  finalizeSurfaceNormals,
} from "./procedural/surface.js";
export type { NoiseDomainDecl, ResolvedNoiseDomain, DomainSample } from "./procedural/noiseDomain.js";
export { resolveNoiseDomain, sampleNoise, sampleDomain } from "./procedural/noiseDomain.js";
export type {
  HeightFieldDecl,
  HeightFeatureDecl,
  HeightMaskDecl,
  HeightBlend,
  HeightSource,
  ResolvedHeightField,
} from "./procedural/heightField.js";
export { resolveHeightField, resolveHeightSampler, sampleHeightField } from "./procedural/heightField.js";
export type {
  SurfaceLayerDecl,
  SurfaceLayersDecl,
  SurfaceLayerKind,
  ColorEditDecl,
} from "./procedural/layerGraph.js";
export { resolveLayerSurface, validateLayerTree } from "./procedural/layerGraph.js";
export type { SurfaceResolveDecl, SurfaceResolveResult, SurfaceResolveCode } from "./procedural/surfaceResolver.js";
export { resolveSurface, requireSurface } from "./procedural/surfaceResolver.js";
export {
  readNum,
  readInt,
  readColor,
  readBool,
  readString,
  readPositive,
  readPositiveSet,
  axisAlongX,
  axisYaw,
} from "./procedural/params.js";
export type { Params } from "./procedural/params.js";

export type {
  GenericMaterialDecl,
  MaterialLayerDecl,
  SignalDecl,
  SignalOperator,
  ChannelTargetDecl,
  ProjectionMode,
  TriplanarDecl,
  TilingDecl,
} from "./procedural/genericMaterial.js";
export { resolveGenericMaterial, validateGenericMaterial, evaluateSignal } from "./procedural/genericMaterial.js";
export type {
  GraphValue,
  GraphEvalCtx,
  GraphInputValue,
  GraphNodeDecl,
  MaterialGraphOutputs,
  MaterialGraphDecl,
  GraphOpDef,
  CompiledStep,
  CompiledGraph,
  GraphOutputChannel,
  GraphCompileResult,
  MaterialGraphResolveResult,
  GraphSampleCtx,
  GraphSurfaceFn,
} from "./procedural/graph/index.js";
export {
  GRAPH_OPS,
  GRAPH_OP_NAMES,
  noise3dFbm,
  GRAPH_ATTR_CHANNELS,
  GRAPH_ATTR_DEFAULTS,
  compileMaterialGraph,
  parseGraphRef,
  resolveMaterialGraph,
} from "./procedural/graph/index.js";
export type {
  SurfaceChannelsDecl,
  BakedTexture,
  BakedTextureMetrics,
  TextureQualityReport,
  TextureRepetitionReport,
  BakeAbortSignal,
  BakeChunkContext,
} from "./procedural/texturePipeline.js";
export {
  resolveChannels,
  bakeDepthPixels,
  measureTextureQuality,
  measureBakedTexture,
  lumaOfSRGB,
  bakeTexture,
  bakeTextureCooperative,
  textureQuality,
  textureRepetition,
} from "./procedural/texturePipeline.js";
export type { PresetFactory, Rgb, SurfaceFn } from "./procedural/presets/index.js";
export {
  profileAlbedo,
  profileHeight,
  profileRoughness,
  sampleProfile,
  sampleProfileDomain,
} from "./procedural/profile.js";
export type { MaterialProfile, ProfileDomain } from "./procedural/profile.js";
export {
  composeSample,
  applyTints,
  makeSample,
  rustLayer,
} from "./procedural/sampleBuilder.js";
export type { ChannelEdits, TintStep, RustLayer } from "./procedural/sampleBuilder.js";
export {
  SURFACE_PRESETS,
  SURFACE_PRESET_NAMES,
  STONE_PARAM_KEYS,
  asphaltSample,
  corrugatedSample,
} from "./procedural/presets/index.js";
export type { SurfacePresetMeta } from "./procedural/surfaceMeta.js";
export {
  SURFACE_PRESET_META,
  SURFACE_PRESET_PARAM_KEYS,
  surfaceMetaOf,
  surfacePresetAllowedForFamily,
  surfaceParamKeysOf,
  unknownSurfaceParams,
  isOpticalSurfacePreset,
} from "./procedural/surfaceMeta.js";
export type { LithologyName, LithologyProfile, LithologyTexture } from "./procedural/lithology.js";
export {
  LITHOLOGIES,
  LITHOLOGY_NAMES,
  hexToLinear,
  isLithologyName,
  lithologyOf,
  srgbToLinear,
} from "./procedural/lithology.js";
export {
  GENERIC_SAMPLES,
  genericConcrete,
  genericWood,
  genericBrushedMetal,
  genericFabric,
  genericRust,
} from "./procedural/presets/genericSamples.js";
export {
  DEFAULT_SURFACE_PROFILE,
  SURFACE_PROFILES,
  SURFACE_SIZE_SCALE,
  surfaceProfileOf,
  surfaceSizeFor,
  tileMetersOf,
} from "./procedural/surfaceProfile.js";
export type { SurfaceProfile } from "./procedural/surfaceProfile.js";
export {
  WOOD_SPECIES,
  WOOD_SPECIES_NAMES,
  anisoFbm,
  readWoodFieldOptions,
  woodField,
  woodFieldDomain,
  woodFieldSample,
  woodFieldSignal,
  woodSpeciesOf,
} from "./procedural/fields/grainField.js";
export type { WoodFieldDomain, WoodFieldOptions, WoodSpecies } from "./procedural/fields/grainField.js";
export type { CacheParams, RecipeKey, RecipeKeyInput } from "./procedural/recipeCache.js";
export { RecipeCache, recipeKey } from "./procedural/recipeCache.js";

// ─── 材质声明体系（PBR 响应 / 五族 / 做旧 / 贴花 / 天空 / Uber 通道，纯值） ───

export * from "./material/index.js";

// ─── 几何契约 ─────────────────────────────────────────────────

export type { BuiltGeometry, BuilderParams, GeometryBuilder } from "./geometry/builder.js";
export { GeometryRegistry } from "./geometry/builder.js";
export type { TangentResult, TangentSource } from "./geometry/tangent.js";
export { computeTangents } from "./geometry/tangent.js";
export type { QualityReport, QualitySource, UvDensityReport } from "./geometry/quality.js";
export { QUALITY_GATE, analyzeGeometry, measureUvDensity } from "./geometry/quality.js";
export type { Contour, ContourIssue, ContourPoint, ContourRing } from "./geometry/contour.js";
export {
  contourBounds,
  parseContourPoints,
  pointInRing,
  ringArea,
  validateContour,
  validateRing,
} from "./geometry/contour.js";
export type { DisplaceOptions, DisplaceResult, HeightSampler } from "./geometry/displace.js";
export { computeDisplacement } from "./geometry/displace.js";
export type { SamplerDescriptor, SamplerFactory } from "./geometry/sampler.js";
export { SamplerError, SamplerRegistry } from "./geometry/sampler.js";
export type { RefinementOptions, RefinementPlan, SectionRefinementOptions } from "./geometry/adaptive.js";
export { planRefinement, planSectionRefinement, resampleSegments } from "./geometry/adaptive.js";
export type { SlotGroup, SlotRule, SlotAssignment } from "./geometry/slots.js";
export { assignSlots } from "./geometry/slots.js";
export * from "./geometry/placement/index.js";
export * from "./geometry/solid/index.js";
export * from "./interior/index.js";
export * from "./assemble/index.js";
export * from "./planning/index.js";
export * from "./analysis/index.js";
export * from "./semantic/index.js";
export type { MaterialLayer, LayerSampleFn, LayerWeight } from "./procedural/layers.js";
export { blendLayers, layerWeight } from "./procedural/layers.js";
export type {
  ConstraintKind,
  PartTemplate,
  TemplateInstance,
  TemplateInstanceNode,
  TemplateNodeDecl,
  TemplateParamDecl,
} from "./assembly/template.js";
export { TemplateError, instantiateTemplate } from "./assembly/template.js";
export type { FeatureDecl, FeatureInstance, FeatureKind } from "./assembly/feature.js";
export { FeatureError, describeFeature } from "./assembly/feature.js";
export type { CsgDecision, ResolveFeatureOptions } from "./assembly/csg.js";
export { intersectsAabb, resolveFeature } from "./assembly/csg.js";
export type { ConstraintAxis, ConstraintRequest, ConstraintSolution } from "./assembly/constraint.js";
export { ConstraintError, solveConstraint } from "./assembly/constraint.js";
export type {
  ExpandPatternOptions,
  PatternAxis,
  PatternDecl,
  PatternPlacement,
  PatternPlane,
  PatternRotation,
  PatternSpin,
  GridPatternDecl,
  HelixPatternDecl,
  LinePatternDecl,
  RingPatternDecl,
  SeriesPatternDecl,
} from "./assembly/pattern.js";
export { PatternError, expandPattern } from "./assembly/pattern.js";

// ─── 参数化道具（族构建器：按参数出紧凑配方）──────────────────────

export type {
  CompactBudget,
  CompactMaterialRow,
  CompactRecipe,
  CompactRow,
  MaterialDef,
  ParamDecl,
  ParamValues,
  PartKind,
  PartSpec,
  PropGroup,
  RecipeOptions,
} from "./assembly/archetypeRuntime.js";
export { MATERIALS, SOFT_TRI_LIMIT, WHEEL_DETAIL, BULGE_RATIO_CAP, bevelSegmentsFor, defaultBevelSegments, resolveBevel, bevelRatioFor, resolveBulge, bulgeTriangleDelta, assertParams, budgetOf, buildPropRecipe, paramDefaults, r4, subdivLevelsOf, toRow, triOf } from "./assembly/archetypeRuntime.js";
export type { RowKind, RowExtraField } from "./assembly/rowSchema.js";
export { ROW_KIND_SCHEMA, ROW_EXTRA_KEYS, ROW_EXTRA_SCHEMA, UNIVERSAL_EXTRA, rowExtraFields, rowExtraField } from "./assembly/rowSchema.js";
export { CONTAINER_GROUPS } from "./assembly/archetypeContainer.js";
export type { DecodedRow, RowBox, RecipeAABB } from "./assembly/archetypeBounds.js";
export { decodeRow, isClampedBevel, recipeAABB, rowAABB, rotSigned } from "./assembly/archetypeBounds.js";
export type { CellExpr, InferredGroup } from "./assembly/archetypeInfer.js";
export { inferGroup } from "./assembly/archetypeInfer.js";
export {
  PROP_GROUPS,
  buildProp,
  hasPropGroup,
  listPropGroups,
  propDefaults,
  registerRecipeGroup,
  registerRecipeGroups,
} from "./assembly/propRegistry.js";
export type {
  AssemblySpec,
  ComponentSpec,
  DetailLevel,
  FaceFrame,
  HostFace,
  MountDecl,
  MountTransform,
  RowSink,
  SocketDecl,
} from "./assembly/component.js";
export {
  ComponentError,
  FACE_BASIS,
  buildAssembly,
  composeWheelParts,
  faceFrame,
  getComponent,
  hasComponent,
  listComponents,
  registerComponent,
  resolveDetail,
  resolveMount,
  resolveParams,
  transformPart,
} from "./assembly/component.js";
export type { ComponentDecl } from "./assembly/componentDecl.js";
export {
  compileComponentDecl,
  evalExpr,
  isComponentDecl,
  loadComponentDecls,
  resolveDeclValue,
} from "./assembly/componentDecl.js";

// ─── 第三批协议骨架（LOD / 图集 / 特征 / 预览需求）──────────────

export type { LodTier, LodTierPlan, LodPlanResult } from "./geometry/lod.js";
export { LodError, DEFAULT_LOD_TIERS, planLodTiers } from "./geometry/lod.js";
export type { AtlasRect, AtlasSlot, AtlasPackResult, AtlasRotatingPackResult } from "./geometry/atlas.js";
export { AtlasError, packAtlas, packAtlasRotating, rectsOverlap } from "./geometry/atlas.js";
export type {
  SimplifyEdge,
  SimplifyEdgeQuality,
  SimplifyEdgeRef,
  SimplifyOptions,
  SimplifyPlan,
} from "./geometry/simplify.js";
export { SimplifyError, edgeCollapseCost, edgeCollapseError, planSimplification } from "./geometry/simplify.js";
export type { SimplifyMeshOptions, SimplifyMeshResult, SimplifyMeshSource } from "./geometry/simplifyExecute.js";
export { simplifyMesh } from "./geometry/simplifyExecute.js";
export type {
  CoplanarCrossEdge,
  CoplanarCrossReason,
  CoplanarGroupOptions,
  CoplanarGroupsResult,
  CoplanarTriTopology,
  CoplanarVec3,
} from "./geometry/coplanarGroups.js";
export { buildTriTopology, coplanarGroups, dihedralDegOf, nextHalfEdge, triNormalOf } from "./geometry/coplanarGroups.js";
export type {
  PlanarSimplifyDelimit,
  PlanarSimplifyGroupStat,
  PlanarSimplifyOptions,
  PlanarSimplifyResult,
  PlanarSimplifySource,
  PlanarSimplifyStats,
} from "./geometry/planarSimplify.js";
export { planarSimplify } from "./geometry/planarSimplify.js";
export { UvError, markSeamEdges, projectIslandToSlot } from "./geometry/uv.js";
export { edgeHigh, edgeKey, edgeKeyNumeric, edgeLow, EDGE_STRIDE } from "./geometry/topology.js";
export { FrameworkError, isFrameworkError } from "./errors.js";
export { NameRegistry } from "./core/registry.js";
export { sortedKeys, uniqueSorted } from "./core/collection.js";
export { mergeDeep } from "./core/merge.js";
export { UnionFind } from "./core/unionFind.js";
export { IssueLedger } from "./core/issueLedger.js";
export type {
  AssetChannels,
  PreviewAssessment,
  PreviewChannel,
  PreviewLighting,
  PreviewRequirements,
} from "./render/preview.js";
export { DEFAULT_PBR_PREVIEW, assessPreview } from "./render/preview.js";

// ─── 帧需求调度（纯状态机，执行在 scene-framework-three / 宿主渲染器） ───────

export { FrameDemand } from "./render/frameDemand.js";
export type { FrameDemandStats } from "./render/frameDemand.js";

// ─── 静态合批策略（纯分组数学，执行在 scene-framework-three） ─────────

export { batchKeyOf, planMeshBatches } from "./render/batchPolicy.js";
export type {
  BatchCandidate,
  MeshBatchGroup,
  MeshBatchOptions,
  MeshBatchPlan,
} from "./render/batchPolicy.js";

// ─── 材质签名（"着色等价"的判定，执行在 scene-framework-three） ───────

export { signatureOf } from "./render/materialSignature.js";
export type { MaterialSignatureInput } from "./render/materialSignature.js";

// ─── 运行时基础 ───────────────────────────────────────────────

export type { Disposable } from "./runtime/disposable.js";
export { disposeAll, isDisposable } from "./runtime/disposable.js";

// ─── 导航（栅格 A*，纯数据、零 THREE）────────────────────────────

export type { NavBox, NavPoint, NavGridOptions, NavRandom, NavBakeOptions, NavWorldGrid } from "./world/navigation.js";
export { NavGrid, buildNavGrid } from "./world/navigation.js";

// ─── 物理 ────────────────────────────────────────────────────

export { AabbPhysicsWorld } from "./physics/world.js";
export type { MoveResult, RayHit } from "./physics/world.js";

// ─── 交互（InteractionKit）─────────────────────────────────────

export type {
  CancelPolicy,
  FocusResult,
  FocusStatus,
  InteractionEntry,
  InteractionMode,
  InteractionPoint,
  InteractionSpec,
  InteractionView,
} from "./interaction/index.js";
export { InteractionController, InteractionRegistry, resolveFocus } from "./interaction/index.js";
export type { InteractionEvents, InteractionTick } from "./interaction/index.js";

// ─── 世界运行时（引用计数常驻 + 分帧构建，零 THREE）───────────────

export type {
  BuildBudget,
  BuildContextLike,
  BuildSchedulerOptions,
  SchedulableStage,
} from "./runtime/buildScheduler.js";
export { BuildScheduler } from "./runtime/buildScheduler.js";
export type { StagePlanEntry } from "./runtime/stagePlan.js";
export { orderStages, planStages, runStagesNow, satisfiesStage } from "./runtime/stagePlan.js";
export * from "./runtime/lruCache.js";
export * from "./runtime/stableKey.js";
export * from "./runtime/scope.js";
export * from "./render/metadata.js";
export type {
  DisposableWorld,
  WorldHandleOf,
  WorldManagerOf,
  WorldManagerOptions,
  WorldManagerStats,
} from "./runtime/worldManager.js";
export { WorldManagerImpl } from "./runtime/worldManager.js";

// ─── 可见性 / LOD（纯 CPU 数学，执行在 scene-framework-three）──────

export type {
  CameraSnapshot,
  RenderLodLevel,
  RenderProxy,
  RenderScenePort,
  RenderSceneStats,
} from "./render/renderSceneContracts.js";
export { CulledRenderScene } from "./render/renderScene.js";

// ─── 宿主渲染能力档位（引擎无关契约，three 适配器按档位装配）─────────

export type {
  LightingProfile,
  PostPipelineCapabilities,
  RenderCapabilities,
  RenderProfile,
  ShadowProfile,
  ViewportSize,
} from "./render/hostProfile.js";
export {
  GAME_SHELL_CAPABILITIES,
  PROBE_CAPABILITIES,
  STUDIO_CAPABILITIES,
  resolveCapabilities,
} from "./render/hostProfile.js";

// ─── 视口解析（纯函数，three 适配器读取 DOM 后传入数值）─────────────

export type { ViewportInput } from "./render/viewport.js";
export { resolveContainerSize, resolveViewportSize } from "./render/viewport.js";

// ─── 内容寻址键（构建期 / 运行期同一实现）────────────────────────

export {
  CONTENT_BUILDERS,
  canonicalJson,
  contentAddressKey,
  contentAddressOf,
  contentDigestOfBytes,
  sha256Hex,
  utf8Bytes,
} from "./cache/contentAddress.js";
export type { ContentAddressKey, ContentAddressParts, ContentBuilderKind } from "./cache/contentAddress.js";

// ─── LOD 链（LodChain/v1，构建期预烘与运行时生成共用）────────────

export {
  DEFAULT_LOD_CHAIN_TIERS,
  LOD_CHAIN_SCHEMA,
  buildLodChain,
  lodChainContentKey,
  lodChainSourceHash,
  lodLevelAtDistance,
  validateLodChainTiers,
} from "./geometry/lodChain.js";
export type {
  BuildLodChainOptions,
  LodChain,
  LodChainLevel,
  LodChainSource,
  LodChainTierDecl,
} from "./geometry/lodChain.js";

// ─── IR 内核（统一属性契约 / 表达式内核 / 依赖图 / 修改器栈 / 资产覆盖）──

export * from "./ir/index.js";



