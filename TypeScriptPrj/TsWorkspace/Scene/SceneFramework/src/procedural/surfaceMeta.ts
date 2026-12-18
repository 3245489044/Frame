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