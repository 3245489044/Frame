/**
 * 数值原语：布局包内唯一一份标量工具。
 *
 * `clamp / clampInt / clamp01` 复用 `scene-framework/math/num`；`roundTo` 按同一公式在本地补一份
 * （当前安装的框架 build 尚未导出 roundTo）。`LAYOUT_EPS` 是布局几何共享的容差，避免各模块各写一个 1e-6。
 *
 * 纪律：纯函数、零 THREE、零 DOM、零随机；同输入逐位一致。
 */

import { clamp, clampInt, clamp01 } from "scene-framework";

/** 布局几何容差（米）：区间为空、包含/重叠判定的兜底阈值。 */
export const LAYOUT_EPS = 1e-6;

export { clamp, clampInt, clamp01 };

/** 取整到固定小数位（四舍五入）：digits ≥ 0，默认 4 位。 */
export function roundTo(value: number, digits = 4): number {
  const scale = 10 ** digits;
  return Math.round(value * scale) / scale;
}
