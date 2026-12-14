/**
 * MapVizKit 公共入口。
 *
 * 地图调试可视框架：中立契约（描述符 / 视图上下文 / 地形场 / 栅格）、栅格装配纯函数、
 * 视图生产者注册表与裁决纯函数。视图组件（俯视 / 正交示意 / 地形等高线 / 热力）与面板壳
 * 分批在本包 `views/` / `panel/` 落地。
 *
 * 边界：本包引擎无关，不 import 任何产品代码；three 为 peer 依赖，仅视图组件使用。
 */

// ─── 中立契约 ────────────────────────────────────────────────

export type {
  PanelRuntime,
  PanelSourceProject,
  PanelLocator,
  PanelDescriptor,
  PanelViewKind,
  PanelViewDescriptor,
  PanelMissingReason,
  PanelAvailability,
} from './contract/descriptor.js';

export type { TerrainField } from './contract/terrain.js';

export type {
  PanelRasterMetric,
  PanelRaster,
  PanelLiveHandle,
  PanelSnapshot,
  PanelViewContext,
  PanelViewResult,
} from './contract/viewContext.js';

// ─── 栅格装配纯函数 ──────────────────────────────────────────

export {
  RASTER_KEY,
  assemblePanelRasters,
  buildViewContextOverrides,
  type RasterPropAnchor,
  type RasterScene,
  type RasterAudit,
  type RasterSource,
  type RasterProbeBounds,
  type RasterSurfaceCode,
  type RasterProbeTarget,
  type RasterProbeSample,
} from './raster/assemble.js';

// ─── 视图注册表与裁决 ─────────────────────────────────────────

export {
  createPanelViewRegistry,
  defaultPanelViewRegistry,
  viewProducerFor,
  type PanelViewProducer,
  type PanelViewRegistry,
} from './registry/viewRegistry.js';

export {
  resolvePanelViews,
  summarizeViewResolution,
  buildPanelViewContext,
  type ResolvedPanelViews,
} from './registry/resolveViews.js';

// ─── 视图组件（纯 2D / 栅格） ────────────────────────────────

export {
  drawRaster,
  elevationColor,
  heatColor,
} from './views/rasterView.js';

export {
  drawTopdown,
  mountTopdown,
  type TopdownHandle,
} from './views/topView.js';

// ─── 面板生命周期 ──────────────────────────────────────────────

export { ViewHandleCollector, type ViewHandle } from './panel/handleCollector.js';

// ─── 三视图 / 示意 3D / 地形等高线（three peer） ─────────────

export {
  buildSchematic,
  type SchematicBounds,
  type SchematicHandle,
} from './views/schematic3d.js';

export {
  buildTerrainContent,
  type TerrainHandle,
} from './views/terrain3d.js';

export {
  OrthographicTripleView,
  mountSchematicTriple,
  mountTerrainTriple,
  mountContentTriple,
  boundsFromBox,
  type TripleContent,
  type TripleViewHandle,
} from './views/tripleView.js';

export type {
  TopdownRect,
  TopdownRoom,
  TopdownWall,
  TopdownProp,
  TopdownAnchor,
  TopdownGate,
  TopdownZone,
  TopdownLayout,
} from './contract/layout.js';
