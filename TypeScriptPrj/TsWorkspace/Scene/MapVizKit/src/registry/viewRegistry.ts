/**
 * 面板视图生产者注册表（MapVizKit，对齐场景管线 `SceneStageRegistry` 范式）。
 *
 * 职责：按视图类型登记生产者；新增一种视图只在此注册，壳体 / 裁决函数不增分支。
 * 生产者签名与场景阶段处理器同构：读视图上下文产物，就地产出纯数据结果，
 * 不直接构造 THREE / DOM，也不绕过管线调世界生成器。
 *
 * 边界：
 * - 注册表只放类型与注册形状，不含渲染 / 落盘 / fs；
 * - 产物存在性由裁决纯函数配合注入回调判定，注册表不读磁盘；
 * - 缺产物时生产者返回 missing 结果并附兜底文案，不给占位假图 / 假数据。
 */

import type { PanelViewContext, PanelViewResult } from '../contract/viewContext.js';
import type {
  PanelViewDescriptor,
  PanelViewKind,
  PanelViewSource,
} from '../contract/descriptor.js';

/**
 * 视图生产者签名：读上下文 + 视图声明，产出该视图可渲染数据。
 * 纯函数、无 DOM / THREE / fs；缺失时返回 missing 结果。
 */
export type PanelViewProducer = (
  context: PanelViewContext,
  view: PanelViewDescriptor,
) => PanelViewResult;

/**
 * 视图注册表：视图类型 → 生产者。
 * 与 `SceneStageRegistry` 同构：阶段键对应视图类型，处理器对应生产者。
 */
export type PanelViewRegistry = Readonly<Partial<Record<PanelViewKind, PanelViewProducer>>>;

/**
 * 按视图类型从注册表取生产者；未注册返回 undefined，由裁决层判 unreachable。
 */
export function viewProducerFor(
  registry: PanelViewRegistry,
  kind: PanelViewKind,
): PanelViewProducer | undefined {
  return registry[kind];
}

/** 缺省来源推断：按视图类型落到上下文对应一组产物。 */
function inferSource(kind: PanelViewKind): PanelViewSource {
  switch (kind) {
    case 'live-preview':
      return 'live';
    case 'snapshot':
      return 'snapshot';
    case 'orthographic':
    case 'plan-topdown':
      return 'layout';
    case 'terrain-map':
      return 'terrain';
    case 'heatmap':
      return 'raster';
    case 'metrics':
      return 'metrics';
  }
}

/** 取视图声明的来源；未标注时按类型推断。 */
function sourceOf(view: PanelViewDescriptor): PanelViewSource {
  return view.source ?? inferSource(view.kind);
}

/** 上下文是否具备该视图产物；缺数据时不给占位假值。 */
function hasProduct(context: PanelViewContext, view: PanelViewDescriptor): boolean {
  switch (sourceOf(view)) {
    case 'live':
      return Boolean(context.live.route);
    case 'snapshot':
      return Boolean(context.snapshot.image);
    case 'layout':
      return Boolean(context.layout);
    case 'terrain':
      return Boolean(context.terrain);
    case 'raster': {
      const raster = context.rasters[view.dataKey];
      return Boolean(raster && raster.samples.length > 0);
    }
    case 'metrics':
      return true;
  }
}

/**
 * 通用生产者：从上下文对应来源取产物，产物缺 → missing；
 * 就绪结果按来源回填快照 / 栅格键 / 实装路由。
 */
function producePanelView(
  context: PanelViewContext,
  view: PanelViewDescriptor,
): PanelViewResult {
  if (!hasProduct(context, view)) {
    return { status: 'missing', reason: 'no-static-product', hint: view.missingHint };
  }

  const source = sourceOf(view);
  return {
    status: 'ready',
    artifactKey: view.artifactKey,
    dataKey: view.dataKey,
    image: source === 'snapshot' ? context.snapshot.image : null,
    rasterKey: source === 'raster' ? view.dataKey : null,
    liveRoute: source === 'live' ? context.live.route : null,
  };
}

/**
 * 构造默认视图注册表：各视图类型生产者在此集中登记。
 * 快照 / 读数 / 三视图 / 地形 / 热力 / 俯视读取上下文产物；栅格与实装产物由适配层回填。
 * 新增视图只在本注册表补生产者，壳体与裁决函数不增分支。
 */
export function createPanelViewRegistry(): PanelViewRegistry {
  return {
    'live-preview': producePanelView,
    snapshot: producePanelView,
    metrics: producePanelView,
    orthographic: producePanelView,
    'terrain-map': producePanelView,
    heatmap: producePanelView,
    'plan-topdown': producePanelView,
  };
}

/** 默认视图注册表实例（宿主读取入口）。 */
export const defaultPanelViewRegistry = createPanelViewRegistry();
