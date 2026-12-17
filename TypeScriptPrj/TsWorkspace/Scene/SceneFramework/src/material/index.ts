/**
 * 材质声明体系出口：类型、预设合并、规范化、缓存键、族/做旧/贴花/天空/Uber 通道契约。
 *
 * 本子层零 THREE、零场景坐标；内核层经本出口消费声明，不直接读各子模块。
 */

export type {
  MaterialSpec,
  MaterialKind,
  PbrChannel,
  PhysicalSpec,
  FxProgramRef,
  NamedSlotRef,
} from './types.js';

export {
  SURFACE_DEFAULTS,
  STANDARD_MATERIAL_DEFAULTS,
  KIND_PBR_PRESET,
  surfaceDefaults,
  resolveSpec,
  resolveEnvIntensity,
} from './presets.js';
export type { SurfaceKind, SurfaceResponse, ResolvedMaterial } from './presets.js';

export { normalizeMaterial, validateMaterial } from './normalize.js';
export type { NormalizedMaterial } from './normalize.js';

export { materialKey } from './keys.js';

export { resolveMaterialSpec } from './resolve.js';
export type { ResolvedMaterialSpec } from './resolve.js';

export {
  FAMILY_PRESETS,
  FAMILY_TO_SURFACE_KIND,
  familyPreset,
  applyFamilyPreset,
} from './familyPresets.js';
export type { MaterialFamily, FamilyPreset } from './familyPresets.js';

export {
  AGING_LEXICON,
  agingLexiconEntry,
  agingLexiconForFamily,
  isValidAgingId,
} from './agingLexicon.js';
export type { AgingLexiconEntry, AgingSurface } from './agingLexicon.js';

export { AGING_BRIDGE, bridgeFamily, bridgeDefaultAging, agingForFamily } from './agingBridge.js';
export type { LegacyAgingKind, AgingBridgeEntry } from './agingBridge.js';

export {
  DETAIL_PRESETS,
  detailPreset,
  applyDetailPreset,
  nearFieldReadable,
} from './detailPresets.js';
export type { DetailPreset, DetailOverride } from './detailPresets.js';

export {
  DECAL_CATALOG,
  DECAL_ATLAS_GRID,
  decalCatalogEntry,
  decalCatalogForFamily,
  isValidDecalId,
  decalAtlasCell,
  decalAtlasCapacity,
} from './decalCatalog.js';
export type { DecalCatalogEntry, DecalKind, DecalAtlasGrid } from './decalCatalog.js';

export {
  SKY_PROFILES,
  FOG_PROFILES,
  SUN_GLARE,
  ENVIRONMENT_DEFAULTS,
  skyProfile,
  fogProfile,
  sunGlare,
  applySkyProfile,
  applyFogProfile,
  validateSkyProfile,
  validateFogSpec,
} from './skyPresets.js';
export type {
  SkyMood,
  SkyProfileSpec,
  FogSpec,
  SunGlareSpec,
  EnvironmentSpec,
} from './skyPresets.js';

export {
  UBER_ATTRIBUTE_CHANNELS,
  surfaceDetailToAttributes,
  tintChannelDeclared,
  uvChannelDeclared,
} from './uberAttributes.js';
export type { UberChannelKey, UberInstanceValues, UberSurfaceDetail } from './uberAttributes.js';
