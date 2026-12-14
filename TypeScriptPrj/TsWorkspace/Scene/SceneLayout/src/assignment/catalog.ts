/**
 * 模型库目录 → 布局资产：分类规则与目录自动生成器。
 *
 * 分层职责（见 Docs/随机场景生成-资产目录通用框架设计.md）：
 * - 模型库是事实源：footprint / colliders / domain / category / subtype / stats 自带；
 * - 本模块是框架内唯一的「库标签 → 布局语义」映射点；
 * - 使用层只做窄覆写（启用范围、类别权重、个别 solid/禁用），不再逐件登记几何与分类。
 *
 * 约束：零 THREE、零 DOM、零产品模型名；规则表只按库标签与几何推导，不点名具体 id。
 */

import type { Vec2Tuple } from "../types.js";

/** 房间角色（与 config.ts LayoutRole 一致；本地窄声明以切断运行时传递依赖）。 */
type LayoutRole = "entry" | "main" | "branch" | "exit" | "corridor";

/** 空间关系偏好（与 assets.ts 词表一致；本地声明以切断运行时传递依赖）。 */
export type PropAffinity = "wall" | "corner" | "center" | "line" | "cluster" | "scatter";

/** 标准槽位类别（与 assets.ts PROP_CLASS 一致；本地常量副本）。 */
const PROP_CLASS = {
  mass: "cover.mass",
  low: "cover.low",
  tall: "prop.tall",
  decor: "prop.decor",
} as const;

/** 目录条目排布元数据（结构与 assets.ts AssetSpec 对齐；本地超集声明）。 */
interface CatalogAssetSpec {
  readonly id: string;
  readonly kind: string;
  readonly name?: string;
  readonly size: Vec2Tuple;
  readonly height?: number;
  readonly clearance?: number;
  readonly classes: readonly string[];
  readonly roles?: readonly LayoutRole[];
  readonly weight?: number;
  readonly solid?: boolean;
  readonly tags?: readonly string[];
  readonly params?: Readonly<Record<string, unknown>>;
}

// ─── 库条目只读契约（与 BuildOutput/catalog.json 对齐）────────────

/** 库内 footprint 归一化包络；min/max 可选，运行时以 size 为准。 */
export interface CatalogFootprint {
  readonly size: readonly [number, number, number];
  readonly center: readonly [number, number, number];
  readonly min?: readonly [number, number, number];
  readonly max?: readonly [number, number, number];
}

/** 库内材质条目（生成器只读取名，不重建材质）。 */
export interface CatalogMaterial {
  readonly name?: string;
  readonly baseColor?: readonly number[];
}

export interface CatalogStats {
  readonly triangleCount?: number;
  readonly meshCount?: number;
}

/** catalog.json 的一条资产；字段缺失时分类规则按缺省兜底。 */
export interface CatalogAsset {
  readonly id: string;
  readonly glb?: string;
  readonly url?: string;
  readonly sha256?: string;
  readonly bytes?: number;
  readonly scope?: string;
  readonly domain?: string;
  readonly category?: string;
  readonly subtype?: string;
  readonly colliders?: number;
  readonly footprint?: CatalogFootprint;
  readonly materials?: readonly CatalogMaterial[];
  readonly stats?: CatalogStats;
}

// ─── 分类规则表：库标签 → 布局语义 ───────────────────────────────

/** 体量档占地面积阈值（m²，x × z 投影）。 */
export const SIZE_THRESHOLDS = {
  /** 小于该面积视为小件（散件/装饰）。 */
  smallArea: 0.3,
  /** 大于等于该面积视为大件（掩体主体）。 */
  massArea: 1.5,
} as const;

/** 竖向件高度阈值（米）。 */
export const TALL_HEIGHT = 1.8;

/** 超过该高度视为结构/杆架，不进散件目录（使用层可在例外表单独放行）。 */
export const STRUCTURE_HEIGHT = 3;

/** 窄围栏板：投影面积极小、长边超长，属于围墙构件而非可落位散件。 */
export const FENCE_PANEL_THIN = 0.2;
export const FENCE_PANEL_LONG = 2;

/** 按占地档位给的默认净空（米）。 */
export const CLEARANCE_BY_SIZE = { small: 0.2, mid: 0.25, mass: 0.35 } as const;

/** 三角面数上限：超过视为重模型，默认不进自动散件目录（使用层可覆写）。 */
export const DEFAULT_MAX_TRIANGLES = 15000;

/**
 * 可穿行装饰类别：这些库类别里的小件默认 `solid:false`，不产生碰撞、不计掩体预算、
 * 不参与通路守卫。判定先看类别标签，几何上仍是小件才落装饰槽。
 */
const DECOR_CATEGORY_PREFIXES: readonly string[] = [
  "municipal/traffic-control",
  "municipal/waste",
  "military/ordnance",
  "logistics/unit-load",
];

/** 竖向件类别：灯杆、立柱、脚手架优先叠 `prop.tall`。 */
const TALL_CATEGORY_PREFIXES: readonly string[] = [
  "municipal/street",
  "construction/scaffold",
];

/** 排除类别：车辆、吊机、船体、建筑本体不进室内/堆场散件节奏。 */
const EXCLUDED_CATEGORY_PREFIXES: readonly string[] = [
  "logistics/vehicle",
  "port/crane",
  "port/vessel",
  "site/building",
  "site/ruin",
];

/**
 * 排除 id 关键词：战术爆炸物、地雷、信号杆/信号头等不宜作房间散件的物件。
 * 按库内命名前缀归类，不绑定具体产品；库改名后在此集中维护。
 */
const EXCLUDED_ID_PATTERNS: readonly RegExp[] = [
  /_mine(_|$)/,
  /_satchel/,
  /_demo(_|$)/,
  /_dynamite/,
  /_fuze/,
  /_signal_mast/,
  /_signal_head/,
  /_beacon_/,
];

/** 类别 → 缺省基础权重；未列出的类别取默认 1。 */
const CATEGORY_WEIGHTS: Readonly<Record<string, number>> = {
  "military/ordnance": 1.2,
  "logistics/container-unit": 1.4,
  "municipal/barrier": 1.2,
  "municipal/waste": 1,
  "military/fortification": 1.1,
};

function categoryOf(entry: CatalogAsset): string {
  return (entry.category ?? "").toLowerCase();
}

function hasPrefix(category: string, prefixes: readonly string[]): boolean {
  return prefixes.some((prefix) => category.startsWith(prefix));
}

// ─── 体量 / 几何推导 ─────────────────────────────────────────────

export type SizeBand = "small" | "mid" | "mass";

export interface GeometryFacts {
  /** 占地 [沿 x, 沿 z]（米）。 */
  readonly size: Vec2Tuple;
  /** 高度（米）。 */
  readonly height: number;
  readonly area: number;
  readonly band: SizeBand;
  readonly tall: boolean;
}

/** 从库 footprint 归一化几何事实；缺 footprint 时返回 null（不静默落位）。 */
export function geometryOf(entry: CatalogAsset): GeometryFacts | null {
  const fp = entry.footprint;
  if (!fp || !Array.isArray(fp.size) || fp.size.length !== 3) return null;
  const [sx, sy, sz] = fp.size;
  if (!(sx > 0) || !(sy > 0) || !(sz > 0)) return null;
  const size: Vec2Tuple = [sx, sz];
  const area = sx * sz;
  const band: SizeBand = area >= SIZE_THRESHOLDS.massArea ? "mass" : area < SIZE_THRESHOLDS.smallArea ? "small" : "mid";
  return { size, height: sy, area, band, tall: sy >= TALL_HEIGHT };
}

// ─── 分类结果 ────────────────────────────────────────────────────

export interface ClassifiedAsset {
  readonly id: string;
  readonly kind: string;
  readonly name: string;
  readonly geometry: GeometryFacts;
  /** 布局槽位类别。 */
  readonly classes: readonly string[];
  /** 是否产生碰撞（实体掩体 vs 可穿行装饰）。 */
  readonly solid: boolean;
  readonly affinity: PropAffinity;
  readonly tags: readonly string[];
  readonly weight: number;
  readonly clearance: number;
  readonly excluded: boolean;
  readonly reason?: string;
}

function classifyClasses(entry: CatalogAsset, geo: GeometryFacts): { classes: string[]; solid: boolean; affinity: PropAffinity } {
  const category = categoryOf(entry);
  const decorCategory = hasPrefix(category, DECOR_CATEGORY_PREFIXES);
  const tallCategory = hasPrefix(category, TALL_CATEGORY_PREFIXES);

  const classes: string[] = [];
  let solid = true;

  // 体量档由几何面积决定，类别前缀只做竖向/装饰倾向，不越级升大件。
  if (geo.band === "mass") {
    // 小件港口家具（系船柱等）投影虽大但高度低，不按主体掩体处理。
    const smallQuay = category.startsWith("port/quay-furniture") && geo.height < 1.5;
    if (smallQuay) classes.push(PROP_CLASS.low, PROP_CLASS.decor);
    else classes.push(PROP_CLASS.mass, PROP_CLASS.low);
  } else if (geo.band === "mid") {
    classes.push(PROP_CLASS.low, PROP_CLASS.decor);
  } else {
    // 小件：类别倾向决定实体还是装饰。
    if (decorCategory) solid = false;
    classes.push(PROP_CLASS.decor);
    if (solid) classes.push(PROP_CLASS.low);
  }

  if (geo.tall || tallCategory) classes.push(PROP_CLASS.tall);

  // 去重空槽位；mass/low/decor/tall 顺序固定。
  const ordered = [PROP_CLASS.mass, PROP_CLASS.low, PROP_CLASS.tall, PROP_CLASS.decor];
  const unique = ordered.filter((slot) => classes.includes(slot));

  const affinity: PropAffinity =
    geo.band === "mass" ? "wall" : geo.band === "mid" ? "wall" : decorCategory ? "scatter" : "cluster";

  return { classes: unique, solid, affinity };
}

/**
 * 把一条库条目分类成布局语义。返回 `excluded` 时表示规则判定不进自动目录
 * （车辆/吊机/船体/建筑本体、缺 footprint、超面数），调用方应跳过而非落位。
 */
export function classifyCatalogAsset(entry: CatalogAsset): ClassifiedAsset {
  const category = categoryOf(entry);
  const tags = [entry.domain ?? "", category, entry.subtype ?? ""].filter(Boolean);

  if (entry.scope && entry.scope !== "prop") {
    return excluded(entry, tags, "scope 非静态 prop");
  }
  if (hasPrefix(category, EXCLUDED_CATEGORY_PREFIXES)) {
    return excluded(entry, tags, "类别属车辆/吊机/船体/建筑本体");
  }
  if (EXCLUDED_ID_PATTERNS.some((pattern) => pattern.test(entry.id))) {
    return excluded(entry, tags, "战术爆炸物/地雷/信号杆，不进散件目录");
  }
  const triangles = entry.stats?.triangleCount ?? 0;
  if (triangles > DEFAULT_MAX_TRIANGLES) {
    return excluded(entry, tags, `面数 ${triangles} 超阈值 ${DEFAULT_MAX_TRIANGLES}`);
  }
  const geometry = geometryOf(entry);
  if (!geometry) {
    return excluded(entry, tags, "缺少有效 footprint");
  }
  if (geometry.height >= STRUCTURE_HEIGHT) {
    return excluded(entry, tags, `高度 ${geometry.height.toFixed(2)}m 属结构/杆架`);
  }
  const [sx, sz] = geometry.size;
  const thin = Math.min(sx, sz) < FENCE_PANEL_THIN && Math.max(sx, sz) > FENCE_PANEL_LONG;
  if (thin) {
    return excluded(entry, tags, "窄围栏板，属围墙构件而非散件");
  }

  const { classes, solid, affinity } = classifyClasses(entry, geometry);
  const weight = CATEGORY_WEIGHTS[category] ?? 1;
  const clearance = CLEARANCE_BY_SIZE[geometry.band];

  return {
    id: entry.id,
    kind: "model",
    name: entry.id,
    geometry,
    classes,
    solid,
    affinity,
    tags,
    weight,
    clearance,
    excluded: false,
  };
}

function excluded(entry: CatalogAsset, tags: readonly string[], reason: string): ClassifiedAsset {
  const geometry = geometryOf(entry);
  return {
    id: entry.id,
    kind: "model",
    name: entry.id,
    geometry: geometry ?? { size: [0.05, 0.05], height: 0.05, area: 0.0025, band: "small", tall: false },
    classes: [],
    solid: true,
    affinity: "scatter",
    tags,
    weight: 1,
    clearance: CLEARANCE_BY_SIZE.small,
    excluded: true,
    reason,
  };
}

// ─── 策略选择与窄覆写 ────────────────────────────────────────────

/** 使用层策略：只描述启用范围、排除与个别覆写，不逐件登记几何。 */
export interface CatalogSelection {
  /** 允许的 domain；缺省全部。 */
  readonly domains?: readonly string[];
  /** 额外排除的 category 前缀。 */
  readonly excludeCategoryPrefixes?: readonly string[];
  /** 额外排除的 id。 */
  readonly excludeIds?: readonly string[];
  /** 只收录这些 id（白名单；缺省按规则收录）。 */
  readonly includeIds?: readonly string[];
  /** 个别覆写：按 id 覆盖 solid / weight / 禁用 / 限制角色。 */
  readonly overrides?: readonly CatalogOverride[];
}

export interface CatalogOverride {
  readonly id: string;
  readonly solid?: boolean;
  readonly weight?: number;
  readonly disabled?: boolean;
  readonly roles?: readonly LayoutRole[];
  readonly classes?: readonly string[];
}

function matchesSelection(entry: CatalogAsset, selection: CatalogSelection): boolean {
  if (selection.includeIds) return selection.includeIds.includes(entry.id);
  if (selection.excludeIds?.includes(entry.id)) return false;
  if (selection.domains && entry.domain && !selection.domains.includes(entry.domain)) return false;
  const category = categoryOf(entry);
  if (selection.excludeCategoryPrefixes?.some((prefix) => category.startsWith(prefix))) return false;
  return true;
}

/** 覆写查表；返回命中的第一条。 */
function overrideFor(selection: CatalogSelection, id: string): CatalogOverride | undefined {
  return selection.overrides?.find((override) => override.id === id);
}

/**
 * 把分类结果转成框架目录条目（AssetSpec），几何全部取自库 footprint，
 * 覆写只碰 solid / weight / roles / classes 等策略字段，不改几何。
 */
export function toAssetSpec(classified: ClassifiedAsset, override?: CatalogOverride): CatalogAssetSpec {
  if (override?.disabled) {
    // 禁用条目仍产出但 classes 置空；调用方通常在选择阶段就跳过，这里双保险。
  }
  const solid = override?.solid ?? classified.solid;
  const weight = Math.max(0.0001, override?.weight ?? classified.weight);
  const classes = override?.classes ?? classified.classes;
  const [sizeX, sizeZ] = classified.geometry.size;

  return {
    id: classified.id,
    kind: classified.kind,
    name: classified.name,
    size: [sizeX, sizeZ],
    height: classified.geometry.height,
    clearance: classified.clearance,
    classes,
    ...(override?.roles ? { roles: override.roles } : {}),
    weight,
    solid,
    tags: classified.tags,
    params: { modelId: classified.id, solid },
  };
}

/** 一条库条目是否被策略选中并通过分类门禁。 */
export function selectCatalogAsset(entry: CatalogAsset, selection: CatalogSelection): ClassifiedAsset | null {
  if (!matchesSelection(entry, selection)) return null;
  const override = overrideFor(selection, entry.id);
  if (override?.disabled) return null;
  const classified = classifyCatalogAsset(entry);
  if (classified.excluded) return null;
  return classified;
}

/** 批量生成目录：读库条目数组 → 策略选择 → 分类 → 目录条目。 */
export function buildCatalogAssets(
  entries: readonly CatalogAsset[],
  selection: CatalogSelection = {},
): CatalogAssetSpec[] {
  const specs: CatalogAssetSpec[] = [];
  for (const entry of entries) {
    const classified = selectCatalogAsset(entry, selection);
    if (!classified) continue;
    specs.push(toAssetSpec(classified, overrideFor(selection, entry.id)));
  }
  return specs;
}

/** 诊断：把被规则排除的条目与原因列出来，供 M1 对拍与审计。 */
export function catalogRejections(
  entries: readonly CatalogAsset[],
  selection: CatalogSelection = {},
): readonly { readonly id: string; readonly reason: string }[] {
  const rejected: { id: string; reason: string }[] = [];
  for (const entry of entries) {
    if (!matchesSelection(entry, selection)) continue;
    if (overrideFor(selection, entry.id)?.disabled) continue;
    const classified = classifyCatalogAsset(entry);
    if (classified.excluded) rejected.push({ id: entry.id, reason: classified.reason ?? "未分类" });
  }
  return rejected;
}
