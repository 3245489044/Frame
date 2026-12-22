/**
 * 表面预设元数据：族×表面相容表与烘焙输出的唯一出处（框架侧）。
 *
 * - `appliesTo`：允许挂该预设的材质族白名单（`other` = 未归类兜底族；光学专用预设只挂 glass）；
 * - `outputs`：该预设烘焙产出的通道（光学表面不烘 PBR 三件套）；
 * - `optical`：是否为光学专用表面（SceneBake / 运行时跳过程序化 PBR 贴图管线）。
 *
 * Mudules `tools/contract/material-optical.mjs` 的 `FAMILY_SURFACES` 与本表互为投影，
 * 由 decl-material test/contract.test.mjs 对照校验，防止两侧漂移。
 */

export interface SurfacePresetMeta {
  readonly appliesTo: readonly string[];
  readonly outputs: readonly string[];
  readonly optical?: boolean;
}

import { STONE_PARAM_KEYS } from "./presets/stone.js";
import { PROFILE_OVERRIDE_KEYS } from "./profile.js";

const PBR_OUTPUTS = ["albedo", "normal", "orm"] as const;

export const SURFACE_PRESET_META: Readonly<Record<string, SurfacePresetMeta>> = {
  corrugated: { appliesTo: ["metal", "other"], outputs: PBR_OUTPUTS },
  asphalt: { appliesTo: ["stone", "other"], outputs: PBR_OUTPUTS },
  concrete_slab: { appliesTo: ["stone", "other"], outputs: PBR_OUTPUTS },
  concrete: { appliesTo: ["stone", "other"], outputs: PBR_OUTPUTS },
  gravel: { appliesTo: ["stone", "other"], outputs: PBR_OUTPUTS },
  dirt: { appliesTo: ["stone", "other"], outputs: PBR_OUTPUTS },
  galvanized: { appliesTo: ["metal", "other"], outputs: PBR_OUTPUTS },
  painted_steel: { appliesTo: ["metal", "polymer", "other"], outputs: PBR_OUTPUTS },
  gunmetal: { appliesTo: ["metal", "other"], outputs: PBR_OUTPUTS },
  wood_boards: { appliesTo: ["wood", "other"], outputs: PBR_OUTPUTS },
  wood: { appliesTo: ["wood", "other"], outputs: PBR_OUTPUTS },
  weathered_wood: { appliesTo: ["wood", "other"], outputs: PBR_OUTPUTS },
  rust: { appliesTo: ["metal", "other"], outputs: PBR_OUTPUTS },
  brushed_metal: { appliesTo: ["metal", "other"], outputs: PBR_OUTPUTS },
  scratch_paint: { appliesTo: ["polymer", "metal", "other"], outputs: PBR_OUTPUTS },
  rubber: { appliesTo: ["polymer", "other"], outputs: PBR_OUTPUTS },
  fabric: { appliesTo: ["textile", "other"], outputs: PBR_OUTPUTS },
  cloth_weave: { appliesTo: ["textile", "other"], outputs: PBR_OUTPUTS },
  tech_weave: { appliesTo: ["textile", "other"], outputs: PBR_OUTPUTS },
  stone_masonry: { appliesTo: ["stone", "other"], outputs: PBR_OUTPUTS },
  stone_dressed: { appliesTo: ["stone", "other"], outputs: PBR_OUTPUTS },
  natural_rock: { appliesTo: ["stone", "other"], outputs: PBR_OUTPUTS },
  gravel_bed: { appliesTo: ["stone", "other"], outputs: PBR_OUTPUTS },
  skin: { appliesTo: ["other"], outputs: PBR_OUTPUTS },
  hair_strand: { appliesTo: ["other"], outputs: PBR_OUTPUTS },
  // 光学专用表面（玻璃）：无 PBR 贴图输出，只允许 glass 族。
  glass_smooth: { appliesTo: ["glass"], outputs: [], optical: true },
};

/** 取预设元数据；未登记返回 null（调用方按"不拦截"处理，保持旧数据兼容）。 */
export function surfaceMetaOf(preset: string | null | undefined): SurfacePresetMeta | null {
  if (!preset) return null;
  return SURFACE_PRESET_META[preset] ?? null;
}

/** 族×预设相容判定；预设为空或未登记时返回 true（旧数据不拦截）。 */
export function surfacePresetAllowedForFamily(family: string | null | undefined, preset: string | null | undefined): boolean {
  if (!preset || !family) return true;
  const meta = SURFACE_PRESET_META[preset];
  if (!meta) return true;
  return meta.appliesTo.includes(family);
}

/** 是否为光学专用预设（跳过程序化 PBR 贴图管线）。 */
export function isOpticalSurfacePreset(preset: string | null | undefined): boolean {
  if (!preset) return false;
  return SURFACE_PRESET_META[preset]?.optical === true;
}

/**
 * 预设参数白名单：每个预设**实际读取**的参数键（唯一出处）。
 *
 * 与 `STONE_PARAM_KEYS`（石材侧已内置 assertKnownParams 硬校验）同口径；
 * 其余族在此登记，供 SceneBake / 质量门禁 / 运行时校验共用，避免"声明了不读"的
 * 死参数混进配方（死参数审计 `unknownSurfaceParams` 的真源）。
 *
 * 剖面覆盖键（`PROFILE_OVERRIDE_KEYS`：colorVariation / roughnessVar / bumpAmp / wear /
 * weathering / seed）由 `applyProfileOverrides` 在预设工厂入口统一消费，凡走剖面采样的
 * 预设都可挂，故统一展开追加；石材族另走 `STONE_PARAM_KEYS` 自带剖面口径，不在其中。
 */
export const SURFACE_PRESET_PARAM_KEYS: Readonly<Record<string, readonly string[]>> = {
  brushed_metal: ["baseColor", "aniso", ...PROFILE_OVERRIDE_KEYS],
  rust: ["baseColor", "rustAmount", "scale", ...PROFILE_OVERRIDE_KEYS],
  scratch_paint: ["baseColor", "scratch", ...PROFILE_OVERRIDE_KEYS],
  corrugated: ["baseColor", "pitch", "rust", ...PROFILE_OVERRIDE_KEYS],
  galvanized: ["baseColor", "rust", ...PROFILE_OVERRIDE_KEYS],
  gunmetal: ["tone", ...PROFILE_OVERRIDE_KEYS],
  painted_steel: ["baseColor", ...PROFILE_OVERRIDE_KEYS],
  wood: ["baseColor", "rings", "species", "contrast", "meander", "grey", "knotDensity", ...PROFILE_OVERRIDE_KEYS],
  weathered_wood: ["baseColor", "rings", "species", "contrast", "meander", "grey", "knotDensity", ...PROFILE_OVERRIDE_KEYS],
  wood_boards: ["boards", "rings", "species", "contrast", "meander", "grey", "knotDensity", ...PROFILE_OVERRIDE_KEYS],
  concrete: ["baseColor", ...PROFILE_OVERRIDE_KEYS],
  concrete_slab: ["tone", "joint", ...PROFILE_OVERRIDE_KEYS],
  asphalt: ["darkness", ...PROFILE_OVERRIDE_KEYS],
  dirt: ["baseColor", "dry", ...PROFILE_OVERRIDE_KEYS],
  gravel: ["baseColor", ...PROFILE_OVERRIDE_KEYS],
  fabric: ["baseColor", "weave", ...PROFILE_OVERRIDE_KEYS],
  rubber: ["baseColor", ...PROFILE_OVERRIDE_KEYS],
  cloth_weave: ["baseColor", "weave", "slub", ...PROFILE_OVERRIDE_KEYS],
  tech_weave: ["baseColor", "ribColor", "weave", "ribs", "ribWidth", ...PROFILE_OVERRIDE_KEYS],
  skin: ["baseColor", "flushColor", "scale", "flush", "pores", ...PROFILE_OVERRIDE_KEYS],
  hair_strand: ["baseColor", "tipColor", "strands", "aniso", ...PROFILE_OVERRIDE_KEYS],
  glass_smooth: ["baseColor"],
  ...STONE_PARAM_KEYS,
};

/** 某预设声明的参数白名单；未登记返回 null（调用方按"不拦截"处理，兼容旧数据）。 */
export function surfaceParamKeysOf(preset: string | null | undefined): readonly string[] | null {
  if (!preset) return null;
  return SURFACE_PRESET_PARAM_KEYS[preset] ?? null;
}

/**
 * 死参数检测：返回 `params` 中不在该预设白名单内的键（有序、去重）。
 * 预设未登记 / 未传 params 时返回空数组（不拦截）。
 */
export function unknownSurfaceParams(
  preset: string | null | undefined,
  params: Readonly<Record<string, unknown>> | null | undefined,
): string[] {
  const allowed = surfaceParamKeysOf(preset);
  if (!allowed || !params) return [];
  const known = new Set(allowed);
  return Object.keys(params).filter((key) => !known.has(key)).sort();
}