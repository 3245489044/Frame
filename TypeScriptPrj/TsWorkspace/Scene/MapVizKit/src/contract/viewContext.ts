/**
 * 面板视图产物上下文（MapVizKit 中立载体）。
 *
 * 定位：面板视图层的唯一跨生产者载体。视图生产者（注册表）只读 / 写本上下文，
 * 不直接构造 THREE / DOM，也不绕过管线调世界生成器。栅格 / 快照 / 实装句柄统一在此
 * 定型，壳体与裁决函数只消费契约形状。
 *
 * 边界：
 * - 本文件只放纯数据形状，不含 RNG、几何、THREE / DOM / fs；
 * - 缺数据时字段置空 / 空数组，不给占位假值；
 * - 栅格抽稀口径与采样入口对齐世界侧地形场，不在视图层另算高度。
 */

import type { PanelMissingReason, PanelViewDescriptor } from './descriptor.js';
import type { TopdownLayout } from './layout.js';
import type { TerrainField } from './terrain.js';

/**
 * 栅格指标类型：高度场 / 可走性 / 道具密度，以及模型级指标（三角密度 / 零件占用）。
 * 绘制层按 `elevation` 走高程色带，其余指标走热力色带；新指标由适配层注入采样函数。
 */
export type PanelRasterMetric =
  | 'elevation'
  | 'walkability'
  | 'density'
  | 'triangle-density'
  | 'part-occupancy';

/**
 * 单条栅格视图数据（地形高度 / 可走性 / 密度共用形状）。
 *
 * 行主序：第 j 行第 i 列下标 = `j * width + i`，与世界侧高度场同序。
 */
export interface PanelRaster {
  /** 栅格横向格数。 */
  readonly width: number;
  /** 栅格纵向格数。 */
  readonly depth: number;
  /** 单格世界尺寸（米）。 */
  readonly cell: number;
  /** 指标类型。 */
  readonly metric: PanelRasterMetric;
  /** 行主序采样值；缺数据时为空数组，不给占位假值。 */
  readonly samples: readonly number[];
}

/** 实装宿主挂接信息：live-preview 视图如何接入面板容器。 */
export interface PanelLiveHandle {
  /** dev server 路由（vite 运行时）；无实装宿主时为 null。 */
  readonly route: string | null;
  /** 宿主工厂引用（入口模块 / 工厂键），供内嵌挂接；可空。 */
  readonly hostFactory?: string;
}

/** 静态快照产物引用。 */
export interface PanelSnapshot {
  /** 内联 data URL；无截图时为 null。 */
  readonly image: string | null;
  /** 磁盘产物路径（溯源 / 回填用）；无截图时为 null。 */
  readonly imagePath: string | null;
}

/**
 * 面板视图上下文：一条面板描述符裁决出的全部视图产物。
 *
 * 字段分组：
 * - `views`：该面板声明的视图能力（来自描述符，裁决时只读）；
 * - `snapshot`：静态整图快照；
 * - `rasters`：按数据契约键索引的栅格（地形 / 可走性 / 密度）；
 * - `live`：实装宿主挂接句柄。
 */
export interface PanelViewContext {
  /** 所属面板 id。 */
  readonly panelId: string;
  /** 声明的视图能力清单。 */
  readonly views: readonly PanelViewDescriptor[];
  /** 静态整图快照。 */
  readonly snapshot: PanelSnapshot;
  /** 栅格视图：dataKey → 栅格数据。 */
  readonly rasters: Readonly<Record<string, PanelRaster>>;
  /** 实装宿主挂接句柄。 */
  readonly live: PanelLiveHandle;
  /** 布局计划子集（俯视 / 示意视图用）；无布局时为 undefined。 */
  readonly layout?: Readonly<TopdownLayout>;
  /** 地形场（地形 / 等高线视图用）；无地形场时为 undefined。 */
  readonly terrain?: Readonly<TerrainField>;
}

/**
 * 单条视图裁决结果：生产者按上下文产物产出可渲染数据，或判定缺失并给原因 / 兜底文案。
 * 生产者不直接操作 DOM，只返回纯数据；壳体据此渲染或置灰。
 */
export type PanelViewResult =
  | {
      readonly status: 'ready';
      /** 视图产物键（回查用）。 */
      readonly artifactKey: string;
      /** 视图数据契约键。 */
      readonly dataKey: string;
      /** 快照 data URL（snapshot 视图用）；其他视图为 null。 */
      readonly image: string | null;
      /** 栅格数据键（terrain-map / heatmap / orthographic / plan-topdown 视图用）；无栅格为 null。 */
      readonly rasterKey: string | null;
      /** 实装宿主路由（live-preview 视图用）；无实装为 null。 */
      readonly liveRoute: string | null;
    }
  | {
      readonly status: 'missing';
      readonly reason: PanelMissingReason;
      readonly hint?: string;
    };
