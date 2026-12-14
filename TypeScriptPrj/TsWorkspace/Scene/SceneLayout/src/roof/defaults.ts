/**
 * 屋顶缺省值：风格 → 坡高 / 女儿墙高的唯一口径，供外壳构造与屋顶规划器共用。
 *
 * 纪律：纯函数、零 THREE、零 DOM、零随机；同输入逐位一致。
 */

import type { RoofStyle } from "../plan.js";

/** 规格未给 `rise` 时的兜底坡高（米）。 */
export const DEFAULT_ROOF_RISE = 1.2;

/**
 * 各屋顶风格缺省坡高（米）。
 * `flat/none` 无坡；`gable/hip` 对称双坡；`shed` 单坡坡度略缓。
 */
export const ROOF_RISE_BY_STYLE: Readonly<Record<RoofStyle, number>> = {
  flat: 0,
  gable: 1.2,
  shed: 0.9,
  hip: 1.2,
  none: 0,
};

/** 各屋顶风格缺省女儿墙高（米）：仅平屋顶出女儿墙，坡顶为 0。 */
export const ROOF_PARAPET_BY_STYLE: Readonly<Record<RoofStyle, number>> = {
  flat: 0.3,
  gable: 0,
  shed: 0,
  hip: 0,
  none: 0,
};
