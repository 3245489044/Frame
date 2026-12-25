/**
 * SceneFrameworkThree — Three.js 适配层公共入口。
 *
 * 本包消费 scene-framework 产出的 ScenePlan，通过 PropRegistry / BatchCollector /
 * MaterialLibrary 构建 THREE 内容，并把碰撞体交给 ColliderSink。
 * 不依赖 DOM/WebGL；构建与测试可在 Node 中完成。
 */

export type { BuildContext, PropBuilder, UpdateFn } from "./adapter/context.js";
export { orientedColliderAabb, placeAsset, placePart, placeProp } from "./adapter/placement.js";
export type {
  OrientedCollider,
  PlaceAssetOptions,
  PlacementContext,
  PlaceSpec,
} from "./adapter/placement.js";
export { PropRegistry } from "./adapter/registry.js";
export { BatchCollector } from "./adapter/batches.js";
export type { BatchSpec, InstanceAttributeSpec } from "./adapter/batches.js";
export { ASSET_INSTANCE_KEY, compactAssetInstances } from "./adapter/compact.js";
export type { CompactOptions, CompactStats } from "./adapter/compact.js";
export { batchStaticMeshes, isStaticEligible } from "./adapter/batchMeshes.js";
export type { MeshBatchOptions, MeshBatchStats } from "./adapter/batchMeshes.js";
export { auditRenderables } from "./adapter/auditRenderables.js";
export type { RenderableAudit } from "./adapter/auditRenderables.js";
export { mergeStaticBatches } from "./adapter/mergeStatic.js";
export type { MergeOptions, MergeStats } from "./adapter/mergeStatic.js";
export { canonicalizeStaticMaterials, createMaterialCanonicalizer, tintFreeSignature } from "./adapter/materialCanon.js";
export { ChunkCuller } from "./adapter/chunkCull.js";
// 引擎借鉴 04：静态冻结 / 运行时增量合批原语
export {
  STATIC_FROZEN_KEY,
  freezeStatic,
  freezeStaticTree,
  isStaticFrozen,
  thawStatic,
  thawStaticTree,
} from "./adapter/staticFreeze.js";
export { IncrementalAssetBatcher } from "./adapter/incrementalBatches.js";
export type {
  IncrementalAddResult,
  IncrementalBatchOptions,
  IncrementalBatchStats,
  IncrementalRemoveResult,
  IncrementalSlotRef,
} from "./adapter/incrementalBatches.js";
export { auditBatchedMeshAdoption } from "./adapter/batchedMeshAudit.js";
export type {
  BatchedMeshAudit,
  BatchedMeshAuditOptions,
  BatchedMeshMaterialBreakdown,
} from "./adapter/batchedMeshAudit.js";
export { SHADOW_CASTER_LAYER, ShadowCasterSet } from "./adapter/shadowCasters.js";
export type {
  ShadowCasterSetOptions,
  ShadowCasterSetStats,
  ShadowCasterSyncResult,
  ShadowCasterWindow,
} from "./adapter/shadowCasters.js";
export type {
  ChunkCullOptions,
  ChunkCullStats,
  ChunkCullUpdate,
  ChunkLodLevel,
  ChunkVisibilityDiff,
} from "./adapter/chunkCull.js";
export type { MaterialCanonicalizer, MaterialCanonOptions, MaterialCanonStats } from "./adapter/materialCanon.js";
export { declareSceneDeps } from "./adapter/deps.js";
export type { DeclareSceneDepsOptions, PropDependencySource } from "./adapter/deps.js";
export {
  DEFAULT_DECAL_LIFT,
  decalInstanceMatrix,
  decalKey,
  decalVariant,
  groupDecals,
} from "./decals.js";
export type { DecalProfile, DecalProfileTable, DecalSite, DecalSurface } from "./decals.js";
export { scatterField } from "./adapter/fields.js";
export type { ScatterPlacement, ScatterSpec } from "./adapter/fields.js";
export { MaterialLibrary } from "./adapter/materials.js";
export type { RegisterMaterialOptions } from "./adapter/materials.js";

// ─── 材质通道策略（不透明 / alphaTest / 透明叠加）─────────────

export {
  CHANNEL_POLICIES,
  MaterialPolicyRegistry,
  applyChannelPolicy,
  channelOf,
  policyFor,
  reportMaterialChannels,
} from "./materialChannel.js";
export type {
  MaterialChannel,
  MaterialChannelEntry,
  MaterialChannelPolicy,
  MaterialChannelReport,
} from "./materialChannel.js";
export {
  applyProceduralSurface,
  buildSurfaceTextures,
  createSurfaceCache,
  readSurfaceExtras,
  surfaceKey,
} from "./adapter/surfaces.js";
export type { SurfaceCache, SurfaceExtras, SurfaceMaps, SurfaceTextures } from "./adapter/surfaces.js";
export { installMaskShader } from "./adapter/maskShader.js";
export type { MaskInstallOptions } from "./adapter/maskShader.js";
export { installAppearanceShader } from "./adapter/appearanceShader.js";
export type {
  AppearanceInstallOptions,
  AppearanceMacroSpec,
  AppearanceVariationSpec,
} from "./adapter/appearanceShader.js";
export {
  DEFAULT_TILE_METERS,
  installGrainShader,
  installTriplanarShader,
  perturbNormalFromFrame,
  projectionFrame,
  resolveProjection,
  roleWeights,
} from "./adapter/triplanar.js";
export type {
  GrainInstallOptions,
  ProjectionFrame,
  ProjectionSpace,
  ResolvedGrainProjection,
  ResolvedProjection,
  ResolvedTriplanarProjection,
  SurfaceProjection,
  SurfaceProjectionFaceRoles,
  TriplanarInstallOptions,
  TriplanarRoleMaps,
} from "./adapter/triplanar.js";
export {
  MATERIAL_BUILDERS,
  OPTICAL_CLASSES,
  OPTICAL_CLASS_DEFAULTS,
  applyOpticalTier,
  buildOpticalMaterial,
  isOpticalClass,
  opticalTierVariants,
  readOpticalExtras,
  renderPolicyOf,
  resolveRenderPolicy,
} from "./adapter/materialBuilder.js";
export type {
  BuiltMaterial,
  ClassPolicyOverrides,
  MaterialBuildContext,
  MaterialBuilder,
  OpticalClass,
  OpticalExtras,
  OpticalGradientExtras,
  OpticalReflectionExtras,
  OpticalTierOptions,
  OpticalTransmissiveExtras,
  RenderPolicy,
  RenderSort,
} from "./adapter/materialBuilder.js";
// P2-2 运行时子集材质模板注册表（runtime-plan/v1 → three onBeforeCompile 注入 + 特征键变体缓存）。
export { attachMaterialRuntime, runtimeMaterialStats, resetRuntimeMaterialStats } from "./adapter/materialRuntime.js";
export type { RuntimePlan, RuntimeUniformDecl, RuntimePlanGlsl, AttachRuntimeResult } from "./adapter/materialRuntime.js";
// G1 材质增强器栈（基础通用框架）：可组合/可卸载/可克隆的唯一增强入口。
export {
  installMaterialEnhancer,
  listMaterialEnhancers,
  collectEnhancerVertexAttributes,
  cloneMaterialWithEnhancers,
} from "./adapter/materialEnhancer.js";
export type { MaterialEnhancer, EnhancerVertexAttributeSpec } from "./adapter/materialEnhancer.js";
// B4 StaticBatch：静态合批原语 + 逐部件高亮增强器（逐像素等价，合批网格保留材质增强器栈）。
export {
  buildStaticBatch,
  defaultStaticBatchKeyOf,
  staticBatchAttributeLayout,
  getStaticBatchInfo,
  getStaticBatchPartAt,
  staticBatchSourceOf,
  isStaticBatchSource,
} from "./adapter/staticBatch.js";
export type {
  StaticBatchOptions,
  StaticBatchResult,
  StaticBatchInfo,
  StaticBatchRange,
  StaticBatchSourceInfo,
} from "./adapter/staticBatch.js";
export {
  PART_HIGHLIGHT_DEFAULT_COLOR,
  PART_HIGHLIGHT_DEFAULT_INTENSITY,
  PART_HIGHLIGHT_ENHANCER_ID,
  PART_HIGHLIGHT_FEATURE_KEY,
  PART_HIGHLIGHT_NONE,
  PART_ID_ATTRIBUTE,
  ensurePartHighlight,
  partHighlightSupported,
  currentPartHighlightNumber,
} from "./adapter/partHighlight.js";
export type { PartHighlightHandle, PartHighlightOptions } from "./adapter/partHighlight.js";
// B3 PackedOrm：ORM 三槽（roughness/metalness/ao 同贴图）单次采样增强器（逐像素等价）。
export {
  PACKED_ORM_ENHANCER_ID,
  PACKED_ORM_FEATURE_KEY,
  PACKED_ORM_SHADER_VERSION,
  installPackedOrm,
  packedOrmEligible,
  patchPackedOrmFragment,
} from "./adapter/packedOrm.js";
// F1 材质变体注册表（基础通用框架）：同源材质 × featureKey 唯一共享变体 + 句柄引用计数，供预热器枚举。
export { MaterialVariantRegistry } from "./adapter/materialVariantRegistry.js";
export type {
  MaterialVariantCreation,
  MaterialVariantHandle,
  MaterialVariantRegistryStats,
  MaterialVariantSpec,
} from "./adapter/materialVariantRegistry.js";
// 预设档位表（强度/平铺物理尺寸/像素边长/各向异性）由框架定义，产品只查表，不自己填数。
export {
  DEFAULT_SURFACE_PROFILE,
  SURFACE_PROFILES,
  SURFACE_SIZE_SCALE,
  surfaceProfileOf,
  surfaceSizeFor,
} from "scene-framework";
export type { SurfaceProfile } from "scene-framework";
export { buildScene } from "./adapter/instance.js";
export type { BuildSceneOptions, SceneInstance } from "./adapter/instance.js";
export { AssetLibrary, createGltfAssetLoader } from "./adapter/assets.js";
export type {
  AssetFootprint,
  AssetLibraryOptions,
  AssetLoader,
  AssetMaterialResolver,
  AssetMaterialTreatment,
  AssetPart,
  AssetPrefab,
  AssetSource,
  AssetLodLevel,
  AssetSurfaceResolver,
  LoadedAssetModel,
} from "./adapter/assets.js";
export { GlbPropBuilder } from "./adapter/glbBuilder.js";
export type { GlbPropBuilderOptions } from "./adapter/glbBuilder.js";

export { AabbPhysicsSink, ArrayColliderSink } from "./physics/sink.js";
export type { ColliderSink } from "./physics/sink.js";

// ─── 自适应分辨率调度（纯逻辑，无 three / DOM 依赖）────────────

export { AdaptiveResolutionController } from "./adaptiveResolution.js";
export type { AdaptiveResolutionOptions } from "./adaptiveResolution.js";

// ─── 宿主装配部件：壳 / 视口 / 分层相机 / 太阳阴影 / 探针 ────

export { RenderHostShell } from "./host/hostShell.js";
export type {
  HostCameraOptions,
  HostPerspectiveCameraOptions,
  HostOrthographicCameraOptions,
  HostRendererOptions,
  HostShellOptions,
} from "./host/hostShell.js";

export { LayeredCameraRig } from "./host/layeredCameraRig.js";
export type { LayeredCameraOptions } from "./host/layeredCameraRig.js";

export { SunShadowRig } from "./host/sunShadowRig.js";
export type { ShadowFitSize, SunShadowRigOptions } from "./host/sunShadowRig.js";

// 全局 ShaderChunk 补丁托管 + 着色器失败诊断采集（单源 / 幂等 / 可观察）
export {
  applyShaderChunkPatch,
  isShaderChunkPatchApplied,
  shaderChunkPatchVersion,
  subscribeShaderChunkPatch,
} from "./host/shaderChunkPatch.js";
export type {
  ShaderChunkPatchReceipt,
  ShaderChunkPatchSpec,
} from "./host/shaderChunkPatch.js";
export { ShaderErrorCollector } from "./host/shaderErrorCollector.js";
export type {
  ShaderDiagnosticsSnapshot,
  ShaderErrorCollectorOptions,
  ShaderErrorInput,
  ShaderErrorStage,
  ShaderIssue,
} from "./host/shaderErrorCollector.js";

export { ViewportSync } from "./host/viewportSync.js";
export type { PostViewportSink, ViewportSyncOptions } from "./host/viewportSync.js";

export { RenderProbe, MaterialSwitchCounter } from "./host/renderProbe.js";
export type { ProbeLogSummary, ProbePassStats, ProbeSnapshot } from "./host/renderProbe.js";

// ─── Shader 变体治理（预热清单 / 运行时未登记兜底）────────────
export {
  ShaderVariantTracker,
  describeShaderVariant,
  recordShaderVariantUse,
  shaderVariantKeyOf,
  shaderVariantUsage,
} from "./adapter/shaderVariants.js";
export type {
  NormalizedShaderVariantContext,
  RuntimeVariantRecord,
  ShaderVariantContext,
  ShaderVariantDescriptor,
  ShaderVariantParts,
  ShaderVariantTrigger,
  VariantObservation,
} from "./adapter/shaderVariants.js";

export { SkyDomeRig } from "./host/skyDomeRig.js";
export type { SkyDomeRigOptions, SkyProfile } from "./host/skyDomeRig.js";

// 场景状态摘要（B1 帧需求调度的兜底脏判定：相机 × 渲染器 × 场景树 → 32 位摘要）
export { sceneFrameDigest } from "./host/frameStateDigest.js";
export type { SceneFrameDigestInput } from "./host/frameStateDigest.js";

export { FogRig } from "./host/fogRig.js";
export type { FogRigOptions } from "./host/fogRig.js";

export { StudioLightRig } from "./host/studioLightRig.js";
export type { LightSpec, StudioLightRigOptions, StudioLightRole } from "./host/studioLightRig.js";
export { createFallbackEnvironment } from "./host/environmentFallback.js";

// ─── 几何适配层 ───────────────────────────────────────────────

export type { GeometryFactoryFn } from "./geometry/factory.js";
export { GeometryFactory, INLINE_GEOMETRY_FACTORIES, estimateTriangles } from "./geometry/factory.js";
export {
  roundedBoxGeometry,
  roundedBoxTriangleCount,
  type RoundedBoxOptions,
} from "./geometry/roundedBox.js";
export {
  bakeContactAO,
  capsuleProfile,
  circleProfile,
  creaseNormals,
  dedupeProfile,
  ensurePlanarUv,
  extrudeSide,
  extrudeSolid,
  extrudeZ,
  applyGeometryMask,
  applyGrainAxis,
  applySurfaceVariant,
  loftSolid,
  mergeSolids,
  paintGeometry,
  rectProfile,
  revolveZ,
  ringProfile,
  roundProfile,
  roundedCylinderZ,
  sectionAt,
  triangleCount,
  weldSolid,
} from "./geometry/solid.js";
export { creaseNormalsByEdge } from "./geometry/creaseNormals.js";
export type { CreaseNormalOptions } from "./geometry/creaseNormals.js";
export type { SurfaceVariantOptions } from "./geometry/solid.js";
export { stripDegenerateTriangles } from "./geometry/degenerate.js";
export {
  booleanSolids,
  evaluateSolidExpression,
  intersectSolids,
  repairTJunctions,
  runSolidProgram,
  subtractSolid,
  unionSolids,
} from "./geometry/boolean.js";
export type {
  RepairTJunctionsOptions,
  SolidBooleanOp,
  SolidBooleanOptions,
  SolidExpression,
  SolidExpressionBoolean,
  SolidExpressionLeaf,
  SolidProgramSpec,
  SolidProgramStep,
} from "./geometry/boolean.js";
export {
  assignBoxUv,
  assignCylindricalUv,
  assignSphericalUv,
  assignUv,
} from "./geometry/uvAssign.js";
export type { UvKind } from "./geometry/uvAssign.js";
export type {
  ContactAoOptions,
  ExtrudeOptions,
  GrainAxisSpec,
  MergeSolidsOptions,
  P2,
  PaintOptions,
  SolidOptions,
  SurfacePaint,
  V3,
} from "./geometry/solid.js";

// ─── 解析曲线剖面采样 ──────────────────────────────────────────

export { resolveProfilePoints } from "./geometry/profile.js";
export type { P2 as ProfileP2, RuntimeProfileNode } from "./geometry/profile.js";

// ─── 站位截面中性内核（环向采样 / 站位插值）────────────────────

export {
  adaptiveRingParamSeries,
  normalizeShape,
  prepareStations,
  ringParamSeries,
  ringVertexCount,
  ringVertexCountFor,
  sampleStation,
  stationRing,
  stationRingAt,
  validateStations,
} from "./geometry/stations.js";
export type {
  AdaptiveRingParamOptions,
  PreparedStations,
  ProfileSpine,
  ProfileStation,
  RingVertexOptions,
  SectionShape,
  StationShapeMorph,
} from "./geometry/stations.js";

// ─── 环放样唯一算子 ────────────────────────────────────────────

export { ringLoft } from "./geometry/ringLoft.js";
export type { RingLoftResult, RingLoftRing, RingLoftSpec } from "./geometry/ringLoft.js";

// ─── 区域三角裁剪 ──────────────────────────────────────────────

export { clipTriangleToRegion } from "./geometry/clip.js";
export type { ClipPoint } from "./geometry/clip.js";

// ─── 关卡三层契约 ──────────────────────────────────────────────

export type {
  LevelAnchor,
  LevelBuilderOptions,
  LevelDefinition,
  LevelInstance,
  LevelState,
  PropPlacement,
} from "./world/level.js";
export { buildLevel, createLevelState, definitionToPlan } from "./world/level.js";
