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
import type { PanelViewDescriptor, PanelViewKind } from '../contract/descriptor.js';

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

/** 栅格型视图（地形 / 热力 / 三视图 / 俯视）的缺件口径：上下文无对应栅格即 missing。 */
function rasterProducer(
  context: PanelViewContext,
  view: PanelViewDescriptor,
): PanelViewResult {
  const raster = context.rasters[view.dataKey];
  if (!raster || raster.samples.length === 0) {
    return { status: 'missing', reason: 'no-static-product', hint: view.missingHint };
  }
  return {
    status: 'ready',
    artifactKey: view.artifactKey,
    dataKey: view.dataKey,
    image: null,
    rasterKey: view.dataKey,
    liveRoute: null,
  };
}

/**
 * 构造默认视图注册表：各视图类型生产者在此集中登记。
 * 快照 / 读数 / 三视图 / 地形 / 热力 / 俯视读取上下文产物；栅格与实装产物由适配层回填。
 * 新增视图只在本注册表补生产者，壳体与裁决函数不增分支。
 */
export function createPanelViewRegistry(): PanelViewRegistry {
  return {
    snapshot: (context, view) =>
      context.snapshot.image
        ? {
            status: 'ready',
            artifactKey: view.artifactKey,
            dataKey: view.dataKey,
            image: context.snapshot.image,
            rasterKey: null,
            liveRoute: null,
          }
        : {
            status: 'missing',
            reason: 'no-static-product',
            hint: view.missingHint,
          },
    metrics: (_context, view) => ({
      status: 'ready',
      artifactKey: view.artifactKey,
      dataKey: view.dataKey,
      image: null,
      rasterKey: null,
      liveRoute: null,
    }),
    orthographic: rasterProducer,
    'terrain-map': rasterProducer,
    heatmap: rasterProducer,
    'plan-topdown': rasterProducer,
    'live-preview': (context, view) =>
      context.live.route
        ? {
            status: 'ready',
            artifactKey: view.artifactKey,
            dataKey: view.dataKey,
            image: null,
            rasterKey: null,
            liveRoute: context.live.route,
          }
        : {
            status: 'missing',
            reason: 'requires-dev-server',
            hint: view.missingHint,
          },
  };
}

/** 默认视图注册表实例（宿主读取入口）。 */
export const defaultPanelViewRegistry = createPanelViewRegistry();
