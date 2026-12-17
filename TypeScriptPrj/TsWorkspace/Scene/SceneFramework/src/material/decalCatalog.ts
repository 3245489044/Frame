/**
 * D5 · 贴花图集目录声明档（纯值层，零 THREE、零 GLSL、零 DOM）。
 *
 * 口径：
 * - 通用贴花 atlas：苔 / 水渍 / 裂纹 / 烟熏 / 剥落 / 题字 / 铭牌 / 警示斜条 / 编号，
 *   一张图集承载，减少 draw call；本文件只声明**槽位目录 + 图集网格 + 贴花通道口径**纯数据；
 * - 贴花跟随表面法线 / 曲率、局部磨损与贴图分层；实际图集烘焙 / 采样由装配侧与贴花通道消费，
 *   本层不构造 CanvasTexture、不写 shader；
 * - 与既有 `containerDecalLook`（船公司贴字版式档案）正交：那张是"品牌题字"的版式骨架，
 *   本目录是跨材质通用贴花槽位的登记位；运行时容器贴字仍走既有通道，不在此重排。
 *
 * 边界：
 * - 不写颜色 / 强度美术数（颜色归调色板，强度归贴花通道档位）；
 * - 槽位 id 是稳定键，进缓存键与声明对拍；图集网格（cols/rows/cell）供装配侧换算 UV。
 */

import type { MaterialFamily } from './familyPresets.js';

/** 贴花类别：遮罩类（与做旧词汇复用观感）与版式类（文字 / 标识 / 警示）。 */
export type DecalKind = 'mask' | 'layout';

/** 一条贴花图集槽位条目。 */
export interface DecalCatalogEntry {
  /** 槽位 id（稳定键，进缓存键 / 声明对拍）。 */
  readonly id: string;
  /** 中文说明（纯注释，不进键）。 */
  readonly label: string;
  /** 类别：遮罩 / 版式。 */
  readonly kind: DecalKind;
  /** 适用 PBR 族；空数组 = 全族可挂。 */
  readonly appliesTo: readonly MaterialFamily[];
  /** 贴附作用面（与做旧作用面口径对齐）。 */
  readonly surface: 'upward' | 'ground_contact' | 'edges' | 'facade' | 'decal_site';
  /** 承载通道：遮罩 / albedo / 粗糙度 / 法线 / 题字字形…的语义槽位。 */
  readonly channels: readonly string[];
  /** 关联的做旧词汇 id（复用同一遮罩观感时对齐；空 = 无关联）。 */
  readonly aging?: readonly string[];
}

/**
 * 通用贴花图集目录。
 * 顺序即图集排布顺序；新增贴花只加条目，不改装配代码闭包。
 * 与清单一一对应：苔 / 水渍 / 裂纹 / 烟熏 / 剥落 / 题字 / 铭牌 / 警示斜条 / 编号。
 */
export const DECAL_CATALOG: readonly DecalCatalogEntry[] = [
  {
    id: 'moss',
    label: '苔 / 苔藓附着',
    kind: 'mask',
    appliesTo: ['polymer', 'textile', 'colloid'],
    surface: 'upward',
    channels: ['mask', 'albedo', 'roughness'],
  },
  {
    id: 'water_stain',
    label: '水渍 / 湿润印',
    kind: 'mask',
    appliesTo: ['metal', 'polymer', 'textile', 'colloid'],
    surface: 'ground_contact',
    channels: ['mask', 'roughness', 'albedo'],
    aging: ['water_stain'],
  },
  {
    id: 'crack',
    label: '裂纹 / 开裂缝',
    kind: 'mask',
    appliesTo: ['polymer', 'textile'],
    surface: 'facade',
    channels: ['mask', 'crack_normal'],
    aging: ['crack'],
  },
  {
    id: 'smoke',
    label: '烟熏黑渍',
    kind: 'mask',
    appliesTo: ['metal', 'polymer', 'textile'],
    surface: 'upward',
    channels: ['mask', 'albedo'],
    aging: ['smoke'],
  },
  {
    id: 'peeling',
    label: '漆面剥落 / 露底',
    kind: 'mask',
    appliesTo: ['polymer', 'metal'],
    surface: 'facade',
    channels: ['mask', 'bare_substrate'],
    aging: ['peeling'],
  },
  {
    id: 'lettering',
    label: '题字 / 涂鸦',
    kind: 'layout',
    appliesTo: [],
    surface: 'decal_site',
    channels: ['glyph', 'albedo'],
  },
  {
    id: 'nameplate',
    label: '铭牌 / 标牌',
    kind: 'layout',
    appliesTo: ['metal', 'polymer'],
    surface: 'decal_site',
    channels: ['glyph', 'albedo', 'metalness'],
  },
  {
    id: 'hazard_stripe',
    label: '警示斜条',
    kind: 'layout',
    appliesTo: [],
    surface: 'decal_site',
    channels: ['albedo', 'alpha'],
  },
  {
    id: 'serial',
    label: '编号 / 箱号',
    kind: 'layout',
    appliesTo: [],
    surface: 'decal_site',
    channels: ['glyph', 'albedo'],
  },
];

/** 按 id 索引的目录；缺失返回 null（调用方不静默兜底成未知贴花）。 */
const CATALOG_BY_ID = new Map(DECAL_CATALOG.map((entry) => [entry.id, entry]));

/** 取贴花槽位条目；未知 id 返回 null。 */
export function decalCatalogEntry(id: string): DecalCatalogEntry | null {
  return CATALOG_BY_ID.get(id) ?? null;
}

/** 贴花槽位 id 是否合法（声明校验用；非法 id 由 validateMaterial 类门禁报出）。 */
export function isValidDecalId(id: string): boolean {
  return CATALOG_BY_ID.has(id);
}

/** 某族适用的全部贴花槽位；全族可挂（appliesTo 为空）一并返回。 */
export function decalCatalogForFamily(family: MaterialFamily): readonly DecalCatalogEntry[] {
  return DECAL_CATALOG.filter(
    (entry) => entry.appliesTo.length === 0 || entry.appliesTo.includes(family),
  );
}

/** 图集网格口径：供装配侧把槽位 id 换算成图集 UV 偏移 / 缩放。 */
export interface DecalAtlasGrid {
  /** 单格边长（像素）。 */
  readonly cell: number;
  /** 图集列数。 */
  readonly cols: number;
  /** 图集行数。 */
  readonly rows: number;
}

/**
 * 图集排布：目录条目顺序按列优先填入网格；cols/rows 决定图集尺寸，cell 为单格像素。
 * 条目数 ≤ cols×rows；超出由装配侧再扩图集，本档不静默截断。
 */
export const DECAL_ATLAS_GRID: DecalAtlasGrid = {
  cell: 256,
  cols: 5,
  rows: 2,
};

/** 槽位在图集内的列 / 行坐标（列优先）；未知 id 返回 null。 */
export function decalAtlasCell(id: string): { col: number; row: number } | null {
  const index = DECAL_CATALOG.findIndex((entry) => entry.id === id);
  if (index < 0) return null;
  return {
    col: index % DECAL_ATLAS_GRID.cols,
    row: Math.floor(index / DECAL_ATLAS_GRID.cols),
  };
}

/** 目录条目数与图集容量对账（门禁 / 诊断用）。 */
export function decalAtlasCapacity(): { entries: number; capacity: number; ok: boolean } {
  const capacity = DECAL_ATLAS_GRID.cols * DECAL_ATLAS_GRID.rows;
  return { entries: DECAL_CATALOG.length, capacity, ok: DECAL_CATALOG.length <= capacity };
}
