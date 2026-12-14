/**
 * 参数域网格内核兼容转发壳（M5 拆分后保留既有导入路径）。
 *
 * 实际实现已按职责迁入 `shape/paramGrid/`：
 * - 类型契约 → `shape/paramGrid/types.ts`
 * - 映射构建（net/profile）→ `shape/paramGrid/maps.ts`
 * - 域内形变合成 → `shape/paramGrid/field.ts`
 * - 平域栅格 / 孔环带 / 统计 → `shape/paramGrid/topology.ts`
 *
 * 新代码请直接从 `./shape/paramGrid/index.js` 导入；本壳仅为避免散落的引用点同步改写。
 */

export {
  type ParamPoint,
  type ParamMapSample,
  type ParamMap,
  type ParamHoleSpec,
  type ParamGridSpec,
  type ParamGridStats,
  type ParamGridResult,
  type ProfileStation,
  type ProfileMapSpec,
  type NetStation,
  type NetMapSpec,
} from "./shape/paramGrid/index.js";
export { createNetMap, createProfileMap } from "./shape/paramGrid/index.js";
export { composeFieldMap, type FieldBump, type ParamFieldSpec } from "./shape/paramGrid/index.js";
export { buildParamGrid } from "./shape/paramGrid/index.js";
