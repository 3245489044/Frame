/**
 * 石材岩种库：6 种城堡/石垣常用石材的线性基色、粗糙度带与结构特征。
 *
 * 口径：
 * - `hex` 只作 sRGB 参考色（给策划/文档看）；`baseColor` 是**线性空间**基色，
 *   与 `SurfaceSample` / 烘焙 albedo 的线性颜色口径一致，不再做二次 gamma。
 * - 岩种只描述"石头本身"：基色、粗糙带、亮度离散、颗粒尺度与特征标签；
 *   砌法（乱石/错缝/切石/石板）与状态（苔/湿/烟/剥落/磨光/地衣/水痕/崩边）属于预设参数。
 * - 预设可只传 `lithology: "granite"` 走单岩种，也可传 `assortment: [...]` 做块间混料。
 */

import type { Rgb } from "./params.js";

export type LithologyName =
  | "granite"
  | "andesite"
  | "sandstone"
  | "tuff"
  | "bluestone"
  | "limestone";

export type LithologyTexture = "mica" | "vesicles" | "strata" | "pores" | "fine" | "fossils";

export interface LithologyProfile {
  readonly id: LithologyName;
  readonly label: string;
  /** sRGB 参考色，仅文档与 UI 展示用。 */
  readonly hex: string;
  /** 线性空间基色（0..1，线性）。 */
  readonly baseColor: Rgb;
  /** 单块石头的粗糙度带 [低, 高]。 */
  readonly roughRange: readonly [number, number];
  /** 单岩种默认的块间亮度离散（±，相对比例）。 */
  readonly lumSpread: number;
  /** 微结构主特征，决定预设里叠加哪一路矿物/孔隙信号。 */
  readonly texture: LithologyTexture;
  /** 微结构强度 0..1（预设可再乘状态参数）。 */
  readonly textureStrength: number;
  readonly note: string;
}

/** sRGB 通道 → 线性空间（IEC 61966-2-1 精确分段）。 */
export function srgbToLinear(c: number): number {
  return c <= 0.04045 ? c / 12.92 : Math.pow((c + 0.055) / 1.055, 2.4);
}

/** `#rrggbb` sRGB 参考色 → 线性三元组。 */
export function hexToLinear(hex: string): Rgb {
  const raw = hex.replace("#", "");
  const r = parseInt(raw.slice(0, 2), 16) / 255;
  const g = parseInt(raw.slice(2, 4), 16) / 255;
  const b = parseInt(raw.slice(4, 6), 16) / 255;
  return [srgbToLinear(r), srgbToLinear(g), srgbToLinear(b)];
}

export const LITHOLOGIES: Readonly<Record<LithologyName, LithologyProfile>> = {
  granite: {
    id: "granite",
    label: "花岗岩",
    hex: "#8f8a7e",
    baseColor: hexToLinear("#8f8a7e"),
    roughRange: [0.66, 0.82],
    lumSpread: 0.10,
    texture: "mica",
    textureStrength: 0.55,
    note: "石垣主料：中粗粒、云母/石英散点、硬度高，磨光处粗糙度明显下降。",
  },
  andesite: {
    id: "andesite",
    label: "安山岩",
    hex: "#55595b",
    baseColor: hexToLinear("#55595b"),
    roughRange: [0.74, 0.88],
    lumSpread: 0.09,
    texture: "vesicles",
    textureStrength: 0.5,
    note: "深灰致密，夹气孔与流纹；常用于角石/压顶石。",
  },
  sandstone: {
    id: "sandstone",
    label: "砂岩",
    hex: "#95856a",
    baseColor: hexToLinear("#95856a"),
    roughRange: [0.78, 0.92],
    lumSpread: 0.12,
    texture: "strata",
    textureStrength: 0.55,
    note: "暖黄褐、层理明显、颗粒感强；抗风化弱，易崩边。",
  },
  tuff: {
    id: "tuff",
    label: "凝灰岩",
    hex: "#a8a292",
    baseColor: hexToLinear("#a8a292"),
    roughRange: [0.80, 0.94],
    lumSpread: 0.11,
    texture: "pores",
    textureStrength: 0.7,
    note: "浅灰米色、孔隙多而软，吸水后色差大；适合做旧/烟熏墙面。",
  },
  bluestone: {
    id: "bluestone",
    label: "青石",
    hex: "#565d63",
    baseColor: hexToLinear("#565d63"),
    roughRange: [0.62, 0.80],
    lumSpread: 0.08,
    texture: "fine",
    textureStrength: 0.4,
    note: "青灰细密、磨光后偏冷亮，适合台阶/铺地/井圈。",
  },
  limestone: {
    id: "limestone",
    label: "石灰岩",
    hex: "#b3ad9f",
    baseColor: hexToLinear("#b3ad9f"),
    roughRange: [0.76, 0.90],
    lumSpread: 0.10,
    texture: "fossils",
    textureStrength: 0.55,
    note: "浅米色、含化石/生物碎屑点，耐候性好；适合作勾石/装饰石。",
  },
};

export const LITHOLOGY_NAMES: readonly LithologyName[] = [
  "granite",
  "andesite",
  "sandstone",
  "tuff",
  "bluestone",
  "limestone",
];

export function isLithologyName(name: string): name is LithologyName {
  return Object.prototype.hasOwnProperty.call(LITHOLOGIES, name);
}

/** 取岩种档案；未知名回退花岗岩（预设侧另有白名单校验，不会静默混入未知岩种）。 */
export function lithologyOf(name: string | undefined): LithologyProfile {
  if (name && isLithologyName(name)) return LITHOLOGIES[name];
  return LITHOLOGIES.granite;
}