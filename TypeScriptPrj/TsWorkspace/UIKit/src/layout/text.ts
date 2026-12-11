/**
 * 文本宽度的**唯一算法**。
 *
 * 布局与门禁都要问"这行字有多宽"，但两边各写一遍是这个包最典型的重复：
 * `measure(text, font) + [...text].length * spacing` 在 layout 出现过四次、
 * 在 gates 又写了一遍。两处只要有一处忘了加 letter-spacing，门禁就会说
 * "文字没超宽"而预览里已经被裁掉。
 *
 * 这里只做一件事：把 `paint` 里的字体字段折成 `UiMeasureFont`，再给出带间距的宽度函数。
 * 谁要宽度就调这个，不许再自己乘。
 */

import type { UiMeasure, UiMeasureFont, UiPaintStyle } from '../spec/types.js';
import { DEFAULT_FONT_FAMILY, DEFAULT_FONT_SIZE, DEFAULT_FONT_WEIGHT } from '../spec/constants.js';

/** 帧上的字体字段 → 度量器要的字体描述。缺省值只有这一处。 */
export function fontOfPaint(paint: UiPaintStyle): UiMeasureFont {
  return {
    size: paint.fontSize ?? DEFAULT_FONT_SIZE,
    weight: paint.fontWeight ?? DEFAULT_FONT_WEIGHT,
    family: paint.fontFamily ?? DEFAULT_FONT_FAMILY,
    spacing: paint.letterSpacing ?? 0,
  };
}

/**
 * CSS 的 `letter-spacing` 在**每个**字符后都加一次（含行尾），所以是 字数 × 间距；
 * 少算这一挡，居中文字会整体左移然后被裁。
 */
export function textWidth(text: string, font: UiMeasureFont, measure: UiMeasure): number {
  const spacing = font.spacing * font.size;
  return measure(text, font) + [...text].length * spacing;
}

/** 固定字体下的宽度函数，给 `wrapText` 这类需要反复度量的调用方复用。 */
export function widthFn(font: UiMeasureFont, measure: UiMeasure): (text: string) => number {
  const spacing = font.spacing * font.size;
  return (text) => measure(text, font) + [...text].length * spacing;
}