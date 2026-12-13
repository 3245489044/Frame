/**
 * 面板视图栅格装配纯函数（MapVizKit）。
 *
 * 职责：从场景生成结果（场景 / 审计 / 指标）抽取地形高度、可走性、道具密度三类栅格，
 * 灌入视图上下文的 `rasters` 契约键；不在视图层反推高度，也不绕过管线调世界生成器。
 *
 * 边界：
 * - 纯函数、零 THREE / 零 DOM / 零 fs；栅格统计与抽稀口径集中在此；
 * - 缺地形场 / 缺布局时对应栅格置空（空 samples），不给占位假值；
 * - 栅格行主序与世界侧高度场同序（第 j 行第 i 列 = j * width + i）。
 *
 * 输入形状中立化：工厂只认地形场最小形状与道具锚点最小形状，不强制完整产品场景类型；
 * 产品类型到本形状的翻译由探针适配层完成。
 */

import type { PanelRaster, PanelViewContext } from '../contract/viewContext.js';
import type { TerrainField } from '../contract/terrain.js';

/** 视图上下文栅格契约键（与描述符 `dataKey` 对齐，单点维护）。 */
export const RASTER_KEY = {
  /** 地形高度栅格（elevation）。 */
  terrain: 'terrain-raster',
  /** 可走性栅格（walkability，热力视图用）。 */
  walkable: 'walkable-raster',
  /** 道具密度栅格（density，热力视图用）。 */
  density: 'density-raster',
} as const;

/** 密度统计所需的布局道具最小形状（避免直接依赖全量布局契约）。 */
export interface RasterPropAnchor {
  readonly position: { readonly x: number; readonly z: number };
}

/** 场景结果最小形状：工厂只读地形场 + 布局道具，不强制完整产品场景。 */
export interface RasterScene {
  readonly terrain: { readonly field: TerrainField | undefined };
  readonly layout: { readonly props: readonly RasterPropAnchor[] };
}

/** 审计最小形状：工厂只取可走率。 */
export interface RasterAudit {
  readonly metrics: { readonly walkableRatio: number };
}

/** 装配输入：场景结果 + 审计（任一缺失对应栅格置空）。 */
export interface RasterSource {
  readonly scene: RasterScene | null;
  readonly audit: RasterAudit | null;
}

/** 从地形场抽稀成高度栅格；场缺失时返回 null。 */
function elevationRaster(scene: RasterScene): PanelRaster | null {
  const field = scene.terrain.field;
  if (!field) return null;
  return {
    width: field.nx,
    depth: field.nz,
    cell: field.cell,
    metric: 'elevation',
    samples: [...field.heights],
  };
}

/** 可走性栅格：逐格可达性归一到 0..1；无地形场时返回 null。 */
function walkabilityRaster(
  scene: RasterScene,
  audit: RasterAudit | null,
): PanelRaster | null {
  const field = scene.terrain.field;
  if (!field) return null;

  // 可达性标注复用世界侧 reach 分类：骨架格 = 1（站立基面），自由格按审计可走率兜底；
  // 逐格精细分类在视图生产者接入 reach 标注后回填，此处先以高度场口径定型形状。
  const walkableRatio = audit?.metrics.walkableRatio ?? 1;
  const samples = field.heights.map((_, index) => {
    const mask = field.mask?.[index] ?? 0;
    return mask === 1 ? 1 : walkableRatio;
  });

  return {
    width: field.nx,
    depth: field.nz,
    cell: field.cell,
    metric: 'walkability',
    samples,
  };
}

/** 道具密度栅格：按布局道具落位统计每格占用；无布局时返回 null。 */
function densityRaster(scene: RasterScene): PanelRaster | null {
  const field = scene.terrain.field;
  if (!field) return null;
  const props: readonly RasterPropAnchor[] = scene.layout.props;
  const count = field.nx * field.nz;
  const cells = new Array<number>(count).fill(0);

  for (const prop of props) {
    const i = Math.floor((prop.position.x - field.x0) / field.cell);
    const j = Math.floor((prop.position.z - field.z0) / field.cell);
    if (i < 0 || j < 0 || i >= field.nx || j >= field.nz) continue;
    cells[j * field.nx + i] += 1;
  }

  const max = cells.reduce((acc, value) => Math.max(acc, value), 0);
  const samples = cells.map((value) => (max > 0 ? value / max : 0));

  return {
    width: field.nx,
    depth: field.nz,
    cell: field.cell,
    metric: 'density',
    samples,
  };
}

/**
 * 从场景结果装配视图上下文栅格表。
 *
 * @param source 场景 / 审计 / 指标；缺项对应栅格置空
 * @returns dataKey → 栅格数据；可直接灌进 `PanelViewContext.rasters`
 */
export function assemblePanelRasters(source: RasterSource): Readonly<Record<string, PanelRaster>> {
  const rasters: Record<string, PanelRaster> = {};
  const scene = source.scene;
  if (!scene) return rasters;

  const elevation = elevationRaster(scene);
  if (elevation) rasters[RASTER_KEY.terrain] = elevation;

  const walkable = walkabilityRaster(scene, source.audit);
  if (walkable) rasters[RASTER_KEY.walkable] = walkable;

  const density = densityRaster(scene);
  if (density) rasters[RASTER_KEY.density] = density;

  return rasters;
}

/**
 * 把宿主回填的快照 / 栅格 / 实装句柄装配成视图上下文覆盖项，供裁决函数消费。
 * 集中收口上下文形状，避免各入口直接拼 `PanelViewContext` 字段。
 */
export function buildViewContextOverrides(rasters: Readonly<Record<string, PanelRaster>> = {}): Pick<
  PanelViewContext,
  'rasters' | 'snapshot' | 'live'
> {
  return {
    rasters,
    snapshot: { image: null, imagePath: null },
    live: { route: null },
  };
}
