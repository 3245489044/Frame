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

/** 快照栅格范围（世界米制，行列与地形场同序）。 */
export interface RasterProbeBounds {
  readonly x0: number;
  readonly z0: number;
  readonly nx: number;
  readonly nz: number;
  readonly cell: number;
}

/** 地表中立分类码：适配层把产品地表类型映射成此枚举，产品类型不进 kit。 */
export type RasterSurfaceCode = 'walk' | 'water' | 'block';

/** 快照物资落位最小形状（只取世界 XZ）。 */
export interface RasterProbeTarget {
  readonly x: number;
  readonly z: number;
}

/**
 * 快照采样最小形状：从已加载 Level 注入真实贴地高度 / 地表分类 / 物资落位。
 * kit 不认识产品 Level 类型，只经此回调读数；回调由适配层绑定当前关卡实例。
 */
export interface RasterProbeSample {
  readonly bounds: RasterProbeBounds;
  readonly groundHeight: (x: number, z: number) => number;
  readonly surfaceCode: (x: number, z: number) => RasterSurfaceCode;
  readonly harvestables: readonly RasterProbeTarget[];
}

/** 装配输入：场景结果 + 审计 + 可选快照采样（任一缺失对应栅格置空）。 */
export interface RasterSource {
  readonly scene: RasterScene | null;
  readonly audit: RasterAudit | null;
  /** 已加载世界的真实采样；缺省时栅格回退地形场 / 布局道具兜底。 */
  readonly probe?: RasterProbeSample;
}

/** 把世界坐标落进栅格行列；越界返回 null。 */
function locateCell(
  bounds: RasterProbeBounds,
  x: number,
  z: number,
): { i: number; j: number } | null {
  const i = Math.floor((x - bounds.x0) / bounds.cell);
  const j = Math.floor((z - bounds.z0) / bounds.cell);
  if (i < 0 || j < 0 || i >= bounds.nx || j >= bounds.nz) return null;
  return { i, j };
}

/** 从快照栅格逐格采贴地高度；无快照时回退地形场高度。 */
function elevationRaster(scene: RasterScene, probe: RasterProbeSample | undefined): PanelRaster | null {
  if (probe) {
    const { bounds, groundHeight } = probe;
    const samples: number[] = new Array(bounds.nx * bounds.nz);
    for (let j = 0; j < bounds.nz; j += 1) {
      for (let i = 0; i < bounds.nx; i += 1) {
        const x = bounds.x0 + (i + 0.5) * bounds.cell;
        const z = bounds.z0 + (j + 0.5) * bounds.cell;
        samples[j * bounds.nx + i] = groundHeight(x, z);
      }
    }
    return { width: bounds.nx, depth: bounds.nz, cell: bounds.cell, metric: 'elevation', samples };
  }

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

/** 可走性栅格：快照按地表分类，缺省回退地形场 mask + 审计可走率。 */
function walkabilityRaster(
  scene: RasterScene,
  audit: RasterAudit | null,
  probe: RasterProbeSample | undefined,
): PanelRaster | null {
  if (probe) {
    const { bounds, surfaceCode } = probe;
    const samples: number[] = new Array(bounds.nx * bounds.nz);
    for (let j = 0; j < bounds.nz; j += 1) {
      for (let i = 0; i < bounds.nx; i += 1) {
        const x = bounds.x0 + (i + 0.5) * bounds.cell;
        const z = bounds.z0 + (j + 0.5) * bounds.cell;
        const code = surfaceCode(x, z);
        samples[j * bounds.nx + i] = code === 'walk' ? 1 : code === 'block' ? 0.15 : 0.35;
      }
    }
    return { width: bounds.nx, depth: bounds.nz, cell: bounds.cell, metric: 'walkability', samples };
  }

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

/** 密度栅格：快照按物资落位统计，缺省回退布局道具占用。 */
function densityRaster(scene: RasterScene, probe: RasterProbeSample | undefined): PanelRaster | null {
  if (probe) {
    const { bounds, harvestables } = probe;
    const count = bounds.nx * bounds.nz;
    const cells = new Array<number>(count).fill(0);
    for (const target of harvestables) {
      const cell = locateCell(bounds, target.x, target.z);
      if (!cell) continue;
      cells[cell.j * bounds.nx + cell.i] += 1;
    }
    const max = cells.reduce((acc, value) => Math.max(acc, value), 0);
    const samples = cells.map((value) => (max > 0 ? value / max : 0));
    return { width: bounds.nx, depth: bounds.nz, cell: bounds.cell, metric: 'density', samples };
  }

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

  const probe = source.probe;

  const elevation = elevationRaster(scene, probe);
  if (elevation) rasters[RASTER_KEY.terrain] = elevation;

  const walkable = walkabilityRaster(scene, source.audit, probe);
  if (walkable) rasters[RASTER_KEY.walkable] = walkable;

  const density = densityRaster(scene, probe);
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
