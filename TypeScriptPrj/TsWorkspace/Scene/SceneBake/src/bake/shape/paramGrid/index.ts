/**
 * 参数域网格内核统一出口（C 层）。
 *
 * 子模块分工：
 * - `types.ts`：点 / 映射 / 孔 / 网格规格与统计的类型契约；
 * - `maps.ts`：控制点网（net）/ 截面站表（profile）→ `ParamMap`；
 * - `field.ts`：域内形变基元（椭圆衰减区）合成到映射；
 * - `topology.ts`：平域栅格、孔环带、顶点合并、朝向与统计。
 *
 * 拓扑在平的 (u,v) 域里定义，形状交给映射函数；换映射就换风格，拓扑一行不用改。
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
} from "./types.js";
export { createNetMap, createProfileMap } from "./maps.js";
export { composeFieldMap, type FieldBump, type ParamFieldSpec } from "./field.js";
export { buildParamGrid } from "./topology.js";
