/**
 * 面板视图可用性裁决纯函数（MapVizKit）。
 *
 * 职责：输入一条面板描述符 + 视图注册表 + 注入的产物存在性判定，逐条视图裁决
 * ready / missing / unreachable。纯函数、无 fs、无 DOM；存在性由宿主注入回调，便于单测对拍。
 *
 * 裁决口径：
 * - 视图类型已注册生产者：按上下文产物产出结果；产物缺 → missing，附描述符兜底文案；
 * - 视图类型未注册生产者 → unreachable（契约缺实现，属框架缺口，不给假数据）；
 * - 描述符未声明视图 → 空裁决表，壳体按"仅入口"处理。
 */

import type {
  PanelDescriptor,
  PanelMissingReason,
  PanelViewKind,
} from '../contract/descriptor.js';
import type { PanelViewContext, PanelViewResult } from '../contract/viewContext.js';
import { viewProducerFor, type PanelViewRegistry } from './viewRegistry.js';

/** 单条视图裁决结果：绑定视图类型 + 生产者产出。 */
export interface ResolvedPanelView {
  /** 视图类型。 */
  readonly kind: PanelViewKind;
  /** 裁决结果（ready / missing / unreachable）。 */
  readonly result: PanelViewResult;
}

/** 一条面板的全部视图裁决表：视图类型 → 裁决结果；未声明类型为 undefined。 */
export type ResolvedPanelViews = Readonly<Partial<Record<PanelViewKind, PanelViewResult>>>;

/**
 * 构造一条面板的视图上下文（纯数据装配）。
 * 栅格 / 快照 / 实装 / 布局 / 地形由宿主产物回填；缺产物置空，不给占位假值。
 */
export function buildPanelViewContext(
  descriptor: PanelDescriptor,
  context: Partial<Omit<PanelViewContext, 'panelId' | 'views'>> = {},
): PanelViewContext {
  return {
    panelId: descriptor.id,
    views: descriptor.views,
    snapshot: context.snapshot ?? { image: null, imagePath: null },
    rasters: context.rasters ?? {},
    live: context.live ?? { route: null },
    layout: context.layout,
    terrain: context.terrain,
  };
}

/**
 * 裁决单条视图：取生产者 → 产出结果；未注册 → unreachable。
 */
function resolveOneView(
  registry: PanelViewRegistry,
  context: PanelViewContext,
  view: PanelDescriptor['views'][number],
): PanelViewResult {
  const producer = viewProducerFor(registry, view.kind);
  if (!producer) {
    return {
      status: 'missing',
      reason: 'unreachable',
      hint: `视图类型 ${view.kind} 未注册生产者`,
    };
  }
  return producer(context, view);
}

/**
 * 裁决一条面板的全部视图。
 *
 * @param descriptor 面板描述符（含声明的视图清单）
 * @param registry 视图生产者注册表
 * @param contextOverrides 宿主回填的快照 / 栅格 / 实装 / 布局 / 地形；缺省置空
 * @returns 视图类型 → 裁决结果；未声明类型为 undefined
 */
export function resolvePanelViews(
  descriptor: PanelDescriptor,
  registry: PanelViewRegistry,
  contextOverrides?: Partial<Omit<PanelViewContext, 'panelId' | 'views'>>,
): ResolvedPanelViews {
  const context = buildPanelViewContext(descriptor, contextOverrides);
  const resolved: { [K in PanelViewKind]?: PanelViewResult } = {};

  for (const view of descriptor.views ?? []) {
    resolved[view.kind] = resolveOneView(registry, context, view);
  }

  return resolved;
}

/** 统计一张视图裁决表的 ready / missing 分布（供 manifest 摘要与门禁）。 */
export function summarizeViewResolution(views: ResolvedPanelViews): {
  readonly ready: number;
  readonly missing: number;
  readonly reasons: Readonly<Record<PanelMissingReason, number>>;
} {
  const reasons: Record<PanelMissingReason, number> = {
    'no-static-product': 0,
    'requires-dev-server': 0,
    'probe-only': 0,
    unreachable: 0,
  };
  let ready = 0;
  let missing = 0;

  for (const result of Object.values(views)) {
    if (!result) continue;
    if (result.status === 'ready') {
      ready += 1;
    } else {
      missing += 1;
      reasons[result.reason] += 1;
    }
  }

  return { ready, missing, reasons };
}
