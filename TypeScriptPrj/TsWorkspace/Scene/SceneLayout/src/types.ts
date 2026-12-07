/**
 * 基础类型：只表达形状，不带默认值也不做校验。
 * 配置默认值与合法性在 config.ts，计划结构在 plan.ts。
 */

/** 二维元组，按调用处的语义解释为 (宽, 深) 或 (x, z)。 */
export type Vec2Tuple = readonly [number, number];

/** 三维元组，用于碰撞盒尺寸与偏移。 */
export type Vec3Tuple = readonly [number, number, number];

/** 闭区间整数范围。生成器只用它描述数量，不承载概率。 */
export interface CountRange {
  min: number;
  max: number;
}
