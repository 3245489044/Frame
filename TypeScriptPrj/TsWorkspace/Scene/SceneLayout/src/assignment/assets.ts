/**
 * 资产目录桶入口：模型无关的排布元数据。
 *
 * 纯数据、可序列化、可做哈希：拆分到 `assets/` 子模块后，本文件只做类型与函数再导出，
 * 对外路径 `./assignment/assets.js` 保持不变。
 *
 * 子模块分工：
 * - `types.ts`：类型契约与共享常量；
 * - `normalize.ts`：规范化与校验；
 * - `geometry.ts`：朝向/变体/占地/面积/碰撞盒/角色权重；
 * - `weight.ts`：加权抽取与 Fenwick 权重索引；
 * - `pool.ts`：房间级候选池缓存。
 */

export type {
  AssetSpec,
  AssetVariantSpec,
  ColliderSpec,
  NormalizedAssetSpec,
  NormalizedVariantSpec,
  PropAffinity,
  WeightIndex,
  AssetPoolSlot,
  AssetPoolCache,
} from "./assets/types.js";

export { PROP_CLASS, DEFAULT_CLEARANCE, MIN_SIZE, EMPTY_USES } from "./assets/types.js";

export { areaOf, assetWeightForRole, colliderOf, extentOf, variantOf, yawOptionsOf } from "./assets/geometry.js";

export { normalizeAsset, normalizeAssets, validateAssets } from "./assets/normalize.js";

export {
  createWeightIndex,
  groupAssetsByClass,
  pickAssetForClass,
  pickAssetFromPool,
  poolFromGroup,
  weightedPick,
} from "./assets/weight.js";

export { createAssetPoolCache } from "./assets/pool.js";
