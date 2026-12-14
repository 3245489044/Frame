/**
 * SceneLayout — 程序化布局的纯核心公共入口。
 *
 * 与 scene-framework 的分工：
 *   SceneFramework：声明式场景（SceneDecl → loc → ScenePlan），描述“摆什么、摆在哪”；
 *   SceneLayout：在这些位置之前，先决定“有哪些房间、门开在哪、内容落在哪块空间”；
 *   二者的接缝是 layoutToSceneDecl()：布局计划 → SceneDecl → planScene()。
 *
 * 数据流：
 *   LayoutConfig → generateLayout() → LayoutPlan
 *     （seed 派生 layout/loot/spawn/decor 四条流；先房间图，后墙/门/物件/锚点）
 *   → validateLayout() 诊断
 *   → layoutToSceneDecl() → SceneDecl → scene-framework planScene()
 *
 * 约束：零 THREE、零 DOM、零全局随机；所有坐标正交（格边界），不支持任意角度旋转。
 */

// ─── 诊断 ────────────────────────────────────────────────
export { LayoutDiagnosticCode } from "./diagnostics.js";
export type { LayoutDiagnosticCodeName } from "./diagnostics.js";

// ─── 配置 ────────────────────────────────────────────────
export type {
  AutoLayoutSpec,
  ContentProgramSpec,
  ProgramOpeningSpec,
  CorridorSpec,
  DecorScatterSpec,
  DoorSpec,
  GroupShellSpec,
  GroupSpec,
  LayoutConfig,
  LayoutGridSpec,
  LayoutRole,
  LootSpec,
  NormalizedGroupSpec,
  NormalizedContentProgram,
  NormalizedLayoutConfig,
  NormalizedZoneSpec,
  RoofStyle,
  RoomSizeSpec,
  RoomTemplate,
  SpawnSpec,
  TemplatePropSpec,
  WallSpec,
  ZoneSpec,
} from "./config.js";
export {
  DEFAULT_BRANCH,
  DEFAULT_DOORS,
  DEFAULT_GROUP,
  DEFAULT_MARGIN,
  DEFAULT_WALL,
  DEFAULT_ZONE,
  normalizeLayoutConfig,
  validateLayoutConfig,
} from "./config.js";
// ─── 资产目录（模型无关的排布元数据）──────────────────────
export type {
  AssetSpec,
  AssetVariantSpec,
  ColliderSpec,
  NormalizedAssetSpec,
  NormalizedVariantSpec,
  PropAffinity,
} from "./assignment/assets.js";
export {
  PROP_CLASS,
  areaOf,
  assetWeightForRole,
  colliderOf,
  createAssetPoolCache,
  createWeightIndex,
  extentOf,
  groupAssetsByClass,
  normalizeAsset,
  normalizeAssets,
  pickAssetFromPool,
  pickAssetForClass,
  poolFromGroup,
  validateAssets,
  variantOf,
  weightedPick,
  yawOptionsOf,
} from "./assignment/assets.js";

// ─── 模型库目录 → 布局分类（规则映射，模型无关）──────────
export type {
  CatalogAsset,
  CatalogFootprint,
  CatalogMaterial,
  CatalogOverride,
  CatalogSelection,
  ClassifiedAsset,
  GeometryFacts,
  SizeBand,
} from "./assignment/catalog.js";
export {
  CLEARANCE_BY_SIZE,
  DEFAULT_MAX_TRIANGLES,
  SIZE_THRESHOLDS,
  TALL_HEIGHT,
  buildCatalogAssets,
  catalogRejections,
  classifyCatalogAsset,
  geometryOf,
  selectCatalogAsset,
  toAssetSpec,
} from "./assignment/catalog.js";

// ─── 密度系数（面积/线密度先验、角色系数纯函数）────────────
export {
  ROLE_CLEARANCE_FRACTION,
  ROLE_DENSITY_FACTOR,
  THEME_QUOTA_FACTOR,
  areaSlotCount,
  effectiveArea,
  geometryQuota,
  lineSlotCount,
  perAreaDensity,
  themeQuotaFactor,
} from "./assignment/density.js";

// ─── 主题分级 ────────────────────────────────────────────
export type { ThemeBinding, ThemeCatalog, ThemeGrade, ThemeSpec } from "./assignment/theme.js";
export {
  THEME_MIN_ASSETS,
  THEME_WEIGHT,
  collectThemeSpecs,
  companionsOf,
  gradeOf,
  resolveAssetTheme,
  specForSub,
  themeWeightOf,
} from "./assignment/theme.js";

// ─── 房间骨架 ────────────────────────────────────────────
export type { ArchetypeSlotSpec, ResolvedSlot, RoomArchetype, SlotRole } from "./assignment/archetype.js";
export {
  DEFAULT_ARCHETYPES,
  DEFAULT_MAX_COVERAGE,
  archetypeFits,
  pickArchetype,
  resolveSlots,
  validateArchetypes,
} from "./assignment/archetype.js";

// ─── 自动排布 ────────────────────────────────────────────
export type { AutoKeepOut, AutoLayoutOptions, AutoLayoutResult } from "./generation/autoplace.js";
export { planAutoProps } from "./generation/autoplace.js";

// ─── 平面几何 ────────────────────────────────────────────
export type { Aabb } from "./geo/aabb.js";
export {
  aabbContains,
  aabbContainsPoint,
  aabbExpanded,
  aabbFromCenter,
  aabbOfProp,
  aabbOverlaps,
  aabbUnion,
  tiltedColliderSize,
} from "./geo/aabb.js";
export type { TiltHalfExtent } from "./geo/aabb.js";
export type { Rect2D } from "./geo/rect.js";
export {
  axisGap1D,
  axisGapWithOverlap,
  rectContains,
  rectContainsPoint,
  rectExpanded,
  rectIntersection,
  rectsOverlap,
  rectUnion,
} from "./geo/rect.js";

// ─── 空间度量（净距/通道/守卫的公式推导） ────────────────
export type { SpatialPolicy, SpatialMetrics } from "./geo/spatial.js";
export { DEFAULT_AGENT_RADIUS, deriveSpatialMetrics } from "./geo/spatial.js";

// ─── 摆位语法（声明式成组：排 / 簇 / 格）────────────────
export type {
  FormationBounds,
  FormationContext,
  FormationCount,
  FormationExtent,
  FormationGap,
  FormationHost,
  FormationKind,
  FormationSeat,
  FormationSpec,
  RandomEnvelope,
} from "./assignment/formation.js";
export { extentAtYaw, formationCount, formationGap, formationSeats, sampleEnvelopeSeat } from "./assignment/formation.js";

// ─── 随机流 ──────────────────────────────────────────────
export type { LayoutStreamName, LayoutStreams } from "./util/streams.js";
export { createLayoutStream, createLayoutStreams } from "./util/streams.js";
export type { RandomAlgorithm, RandomScope, SceneSeed } from "./random/sceneRandom.js";
export {
  createSceneRandom,
  createSceneStream,
  encodeSceneSeed,
  joinStreamPath,
  observedStreamPaths,
  resetStreamObservation,
  unregisteredStreamPaths,
} from "./random/sceneRandom.js";
export type { StreamRoot } from "./random/registry.js";
export { isRegisteredStreamPath, STREAM_ROOTS, streamRootOf } from "./random/registry.js";

// ─── 计划 ────────────────────────────────────────────────
export type {
  EnclosureRole,
  GateSide,
  GroupKind,
  LayoutAnchor,
  LayoutAnchorKind,
  LayoutCluster,
  LayoutBuilding,
  LayoutDoor,
  LayoutFloorInfo,
  LayoutGate,
  LayoutGridInfo,
  LayoutGridRect,
  LayoutGroup,
  LayoutOpening,
  LayoutPerimeterFeature,
  LayoutPlan,
  LayoutProp,
  LayoutPropCollider,
  LayoutRect,
  LayoutRoofSpec,
  LayoutRoom,
  LayoutRoomProgram,
  LayoutShell,
  LayoutSpace,
  LayoutStair,
  LayoutSurfaceRegion,
  LayoutWall,
  LayoutZone,
  SpaceKind,
  StructureDigestParts,
} from "./plan.js";
export { canonical, contentDigestOf, structureDigest } from "./plan.js";

// ─── 地面契约（平台 / 坡道 / 高度场 / 装配体 / 验收）────────
export type {
  AssemblyBase,
  AssemblyDeck,
  GroundAuditOptions,
  GroundAuditResult,
  GroundDiagnostic,
  GroundDiagnosticCode,
  GroundField,
  GroundHeightField,
  GroundGradient,
  GroundIssue,
  GroundIssueCode,
  GroundMetrics,
  GroundPad,
  GroundPadEdge,
  GroundPlan,
  GroundRamp,
  GroundRange,
  GroundRect,
  GroundSample,
  GroundSeat,
  GroundSite,
  GroundSurface,
  LayoutAssembly,
  LayoutAssemblyPart,
  SeatOptions,
  SeatResult,
  SeatedAssembly,
} from "./ground/ground.js";
export {
  GROUND_PRIORITY,
  GROUND_STEP_UP,
  MIN_DECK_THICKNESS,
  auditGround,
  groundRectArea,
  groundRectContains,
  groundSiteOf,
  orderGroundPads,
  resolveGround,
  seatAssemblies,
  seatValue,
  unionGroundRect,
} from "./ground/ground.js";

// ─── 表面分层（贴地面的统一阶梯） ────────────────────────
export type { SurfaceConflict, SurfaceLayer, SurfaceLevel } from "./ground/layers.js";
export { SURFACE_LAYERS, SURFACE_MIN_GAP, coplanarConflicts, layerY } from "./ground/layers.js";

// ─── 地形分区（高程 + 坡度 + 材质带一体判定）──────────────
export type { CellBandKind, TerrainBand, TerrainBandCriteria, TerrainBandSample } from "./terrain/bands.js";
export {
  BAND_CELL_KIND,
  DEFAULT_BAND_CRITERIA,
  bandBlendT,
  bandCellKindOf,
  bandConflictScore,
  classifyBand,
} from "./terrain/bands.js";

// ─── 生成与校验 ──────────────────────────────────────────
export { generateLayout } from "./generation/graph.js";
export { validateLayout } from "./validation/validate.js";
export { collectAdjacency, selectDoors } from "./doors/relations.js";
export type { DoorCandidate, DoorSelection } from "./doors/relations.js";
export { buildWalls } from "./doors/walls.js";
export type { PropPlacement } from "./generation/template.js";
export { pickTemplate, placeScatterProps, placeTemplateProps } from "./generation/template.js";
export type { AnchorPlacement } from "./generation/anchors.js";
export { makeBaseYaw, placeAnchors } from "./generation/anchors.js";
export { doorsOfRoom, samplePoint } from "./generation/sampling.js";

// ─── 几何基础 ────────────────────────────────────────────
export type { Direction, Growth, Rect } from "./geo/rooms.js";
export {
  candidateRect,
  configGridInfo,
  directionOrder,
  growFrom,
  insideGrid,
  intersects,
  pickEntryRect,
  pickRoomSize,
  rectCenter,
  requiredOverlapCells,
  roomWorld,
  shiftRange,
  toGridRect,
} from "./geo/rooms.js";

// ─── SceneDecl 桥 ────────────────────────────────────────
export type { LayoutSceneOptions } from "./scene/assemble.js";
export { layoutToSceneDecl } from "./scene/assemble.js";

// ─── 可编程验收 ──────────────────────────────────────────
export type {
  AuditBox,
  AuditPoint,
  AuditRect,
  WalkAuditIssue,
  WalkAuditIssueCode,
  WalkAuditOptions,
  WalkAuditResult,
  WalkRaster,
  WalkRasterOptions,
} from "./validation/audit.js";
export { auditWalkability, walkRaster } from "./validation/audit.js";

// ─── 网格空地（地块规划的纯算法层）────────────────────────
export type { GridRect } from "./geo/freeRects.js";
export { maximalFreeRects, markGridRect } from "./geo/freeRects.js";

// ─── 碰撞预算守卫 ───────────────────────────────────────
export type { ColliderBudgetOptions, ColliderBudgetResult } from "./assignment/budget.js";
export { countColliders, enforceColliderBudget } from "./assignment/budget.js";

// ─── 内容程序 ────────────────────────────────────────────
export type { ProgramAssignment } from "./assignment/programs.js";
export { assignContentPrograms, programLabelsOf } from "./assignment/programs.js";

// ─── 房间用途（purpose）──────────────────────────────────
export type { NormalizedPurpose, PurposeCast, PurposeSpec } from "./assignment/purpose.js";
export {
  PURPOSE_CAST_WEIGHT,
  castAgainstPurpose,
  normalizePurpose,
  purposeRoleAffinity,
  purposeCastWeight,
  purposesForRole,
  validatePurposes,
} from "./assignment/purpose.js";
export type { PurposeAssignment } from "./assignment/purposeAssign.js";
export { assignPurposes, purposeIndex } from "./assignment/purposeAssign.js";

// ─── 区域原语（按方块看场景，内容按区域排布）────────────────
export type {
  ContentRegionRuleSpec,
  ContentRegionSelection,
  LayoutRegion,
  RegionBand,
  RegionBlock,
  RegionCellQuery,
  RegionIndexInput,
  RegionRect,
} from "./generation/regions.js";
export { buildRegionIndex, selectContentRegions } from "./generation/regions.js";

// ─── 外壳板片（屋顶 / 女儿墙）─────────────────────────────
export type { ShellFrame, ShellFrameOptions, ShellPanel } from "./scene/shell.js";
export { buildShellFrame, groupRectWorld, shellTop } from "./scene/shell.js";

// ─── 屋顶规划（脊线 / 坡面 / 檐口 + 结构审计）─────────────
export type {
  RoofAuditInput,
  RoofIssue,
  RoofIssueCode,
} from "./roof/audit.js";
export { ROOF_TOLERANCE, auditRoof } from "./roof/audit.js";
export type {
  RoofPlan,
  RoofSlope,
} from "./plan.js";
export {
  DEFAULT_ROOF_OVERHANG,
  DEFAULT_ROOF_RISE,
  defaultRidgeAxis,
  planRoof,
} from "./roof/planner.js";
export type {
  RoofPanelGeom,
  RoofRafter,
  RoofFascia,
  RoofGeometry,
  RoofSide,
} from "./roof/geometry.js";
export {
  DEFAULT_ROOF_THICKNESS,
  DEFAULT_RAFTER_SPACING,
  DEFAULT_FASCIA_HEIGHT,
  DEFAULT_FASCIA_THICKNESS,
  panelGeom,
  raftersOf,
  fasciaOf,
  deriveRoofGeometry,
} from "./roof/geometry.js";

// ─── 格网模件（3 m 模件建筑的纯计算层）────────────────────
export type { LocalFrame, LocalFitQuery, LocalPoint, Size2, WorldPoint } from "./modular/frame.js";
export {
  QUARTER_TURNS,
  axisExtent,
  fitsLocal,
  footprintAtYaw,
  frameOfRect,
  halfAtYaw,
  isQuarterTurn,
  localAxisDirection,
  localToWorld,
  worldToLocal,
} from "./modular/frame.js";
export type { FacadeBay, FacadeBayKind, FacadeBayOptions } from "./modular/facade.js";
export { planFacadeBays } from "./modular/facade.js";
export type {
  FacadeAnchorKind,
  FacadeBand,
  FacadeDetailOptions,
  FacadeDetailResult,
  FacadeOpening,
  FacadePieceRule,
  FacadePlacement,
  FacadeRun,
  FacadeSide,
  FacadeSlot,
} from "./modular/facadeDetail.js";
export { FACADE_SIDE_YAW, planFacadeDetail } from "./modular/facadeDetail.js";
export type { ColumnPanelsOptions, GridPanelsOptions, PanelPlacement, RowPanelsOptions } from "./modular/panels.js";
export { columnPanels, gridPanels, rowPanels } from "./modular/panels.js";
export type {
  GridCells,
  GridPartitionEdge,
  GridPartitionOptions,
  GridPartitionPlan,
  GridRoom,
} from "./modular/partition.js";
export { partitionGrid } from "./modular/partition.js";

// ─── 体量（格块集合：挖角 / 加建 / 占据与朝外判定）─────────
export type {
  MassingBlock,
  MassingCells,
  MassingCorner,
  MassingLayout,
  MassingOp,
  MassingRect,
  MassingRole,
  MassingSide,
  MassingSpec,
} from "./modular/massing.js";
export {
  annexRect,
  cornerCut,
  edgeOpen,
  massingBounds,
  massingIssues,
  massingKey,
  massingOccupancy,
  planMassing,
  rectanglesOverlap,
  rectMassing,
  subtractCorner,
} from "./modular/massing.js";
