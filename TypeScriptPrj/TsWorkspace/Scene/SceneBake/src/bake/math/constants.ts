/**
 * 全局数值常量与容限阈值（唯一来源）。
 *
 * 此前 `DEG = Math.PI / 180` 在 panel / cap / shellHoles / relief 各写一份，长度平方、
 * 长度、面积等退化阈值也散落各处。这里集中收编，避免同一阈值在多处漂移。
 *
 * 注意：局部算法特有的判据（如车削极点半径 1e-6、壳窗采样步长）仍留在对应模块，
 * 不属于跨模块共享常量。
 */

/** 角度 → 弧度换算系数：`radians = degrees * DEG`。 */
export const DEG = Math.PI / 180;

/** 长度平方退化阈值：`v.lengthSq() < EPS_SQ` 视为零向量。 */
export const EPS_SQ = 1e-12;

/** 长度退化阈值：`v.length() < EPS_LENGTH` 视为零向量。 */
export const EPS_LENGTH = 1e-6;

/** Newell 法线面积退化阈值（闭环围出的面积平方）。 */
export const NEWELL_EPS_SQ = 1e-20;
