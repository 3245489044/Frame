/**
 * 引擎兜底常量：**主题没给值时**才用的缺省度量。
 *
 * 这些东西原先是散的——`14` 在 gates 出现三次、layout 两次、tokens 一次，
 * `1.4` 在 layout 出现两次，`0.6` 在 measure 与 dom 各写一份。同一含义写六遍，
 * 改一处必然漏五处，所以收到这里一处。
 *
 * 边界：这里只放"引擎自己兜底"的数；能从主题 token 得到的（字号、行高、间距、
 * 圆角、描边）一律走 `tokens.ts`，不许往这里加。
 */

/** 未指定 `type` token 时的字级（px）。 */
export const DEFAULT_FONT_SIZE = 14;
/** 未指定字重时的缺省字重。 */
export const DEFAULT_FONT_WEIGHT = 400;
/** 未指定字体族时的缺省族名——必须是等宽，估算器才对得上。 */
export const DEFAULT_FONT_FAMILY = 'monospace';
/** 行高系数：没有 `line` 时按字级 × 1.4。 */
export const LINE_HEIGHT_RATIO = 1.4;

/** 行高缺省值（保留两位小数；主题 token 与帧字段都用这一档精度）。 */
export function lineHeightOf(size: number): number {
  return Math.round(size * LINE_HEIGHT_RATIO * 100) / 100;
}

/** 行高缺省值（不取整）：布局内部算高度时用，和浏览器盒模型对得更紧。 */
export function lineHeightRaw(size: number): number {
  return size * LINE_HEIGHT_RATIO;
}

/** 没有字体引擎时的半角字符宽度系数（em）。 */
export const FALLBACK_CHAR_RATIO = 0.6;

/** 可点区域：到位线（warn）与硬线（fail）。 */
export const TAP_TARGET_MIN = 44;
export const TAP_TARGET_HARD = 28;

/** 溢出判定容差：亚像素误差不算越界。 */
export const OVERFLOW_EPSILON = 0.75;
/** 溢出超过这个像素数直接 fail，否则只 warn。 */
export const OVERFLOW_FAIL_PX = 8;

/** 对比度门禁：大字号阈值（WCAG 的 18.66px/24px 两档）。 */
export const LARGE_TEXT_SIZE = 24;
export const LARGE_TEXT_BOLD_SIZE = 18.66;
export const LARGE_TEXT_WEIGHT = 700;
export const CONTRAST_LARGE = 3;
export const CONTRAST_BODY = 4.5;

/** 变换锚点缺省值：几何中心（九宫格 `center`）。 */
export const DEFAULT_TRANSFORM_ORIGIN = { ox: 0.5, oy: 0.5 } as const;
/** 变换缺省倍数：1 = 不缩放。 */
export const DEFAULT_TRANSFORM_SCALE = 1;