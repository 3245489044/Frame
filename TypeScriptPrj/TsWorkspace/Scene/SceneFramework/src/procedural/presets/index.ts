/**
 * 表面预设注册表：聚合各分组配方，对外暴露 `SURFACE_PRESETS` 与名称表。
 *
 * 配方按材质分组放在同目录文件里；本文件只做合并与名称排序，不写具体采样逻辑。
 */

import type { PresetFactory, SurfaceFn } from "./types.js";
import { sortedKeys } from "../../core/collection.js";
import { METAL_PRESETS } from "./metals.js";
import { WOOD_PRESETS } from "./wood.js";
import { MASONRY_PRESETS } from "./masonry.js";
import { STONE_PRESETS, STONE_PARAM_KEYS } from "./stone.js";
import { FABRIC_PRESETS } from "./fabrics.js";
import { CHARACTER_PRESETS } from "./character.js";
import { GLASS_PRESETS } from "./glass.js";

export type { PresetFactory, SurfaceFn, Rgb, MaterialProfile } from "./types.js";
export { STONE_PARAM_KEYS };

/** 全部表面预设工厂表。 */
export const SURFACE_PRESETS: Readonly<Record<string, PresetFactory>> = {
  ...METAL_PRESETS,
  ...WOOD_PRESETS,
  ...MASONRY_PRESETS,
  ...STONE_PRESETS,
  ...FABRIC_PRESETS,
  ...CHARACTER_PRESETS,
  ...GLASS_PRESETS,
};

/** 预设名排序表。 */
export const SURFACE_PRESET_NAMES: readonly string[] = sortedKeys(SURFACE_PRESETS);

/** 便捷采样器：corrugated / asphalt 预设的默认参数实例，供无参直采样 (u,v)。 */
export const corrugatedSample: SurfaceFn = SURFACE_PRESETS.corrugated({});
export const asphaltSample: SurfaceFn = SURFACE_PRESETS.asphalt({});
