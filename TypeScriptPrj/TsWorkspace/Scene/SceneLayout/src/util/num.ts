/**
 * 数值原语：布局包内唯一一份标量工具。
 *
 * `clamp / clampInt / clamp01 / roundTo` 直接复用 `scene-framework/math/num`，本地不再各写副本；
 * `LAYOUT_EPS` 是布局几何（区间为空、包含判定）共享的容差，避免各模块各写一个 1e-6。
 *
 * 纪律：纯函数、零 THREE、零 DOM、零随机；同输入逐位一致。
 */

import { clamp, clampInt, clamp01, roundTo } from "scene-framework";

/** 布局几何容差（米）：区间为空、包含/重叠判定的兜底阈值。 */
export const LAYOUT_EPS = 1e-6;

export { clamp, clampInt, clamp01, roundTo };
