/**
 * SceneBridge 公共入口。
 *
 * 典型用法（上层脚本 / 动作层）：
 *   const snapshot = snapshotFromLayout(layoutPlan);
 *   const result = buildBridgeRecipe(snapshot, DEFAULT_BRIDGE_MAPPING, { id: "raid_yard" });
 *   const issues = validateBridgeRecipe(snapshot, mapping, result.recipe);
 *   if (hasError(issues)) { ... 拒绝送烘 ... }
 *   writeJson(recipePath, result.recipe);   // 再走 scene-item / scene-batch 烘焙
 */

export { DEFAULT_BRIDGE_MAPPING, DEFAULT_BRIDGE_MATERIALS } from "./mapping.js";
export { buildBridgeRecipe, type BridgeRecipe, type BridgeResult } from "./generate.js";
export { snapshotFromLayout, type LayoutPlanLike } from "./fromLayout.js";
export { validateBridgeRecipe, hasError } from "./validate.js";

export type {
  BridgeAnchor,
  BridgeDoor,
  BridgeKindRule,
  BridgeLayoutSnapshot,
  BridgeMapping,
  BridgeMaterial,
  BridgeProp,
  BridgeRect,
  BridgeRole,
  BridgeRoom,
  BridgeVec3,
  BridgeWall,
  BridgeDiagnostic,
  BridgePrimitiveKind,
} from "./types.js";
