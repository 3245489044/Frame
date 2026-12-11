/**
 * 变换的**渲染**部分：把解析后的变换落成 CSS 字符串。
 *
 * DOM 与静态预览页必须用同一段 CSS——两份各写一遍，就会出现"预览转 15°、
 * 实机转 15deg 但锚点不同"这种最难查的差异。所以这里返回字符串，两边都只是赋值。
 */

import type { UiResolvedTransform } from '../spec/types.js';

/**
 * `rotate(Xdeg) scale(Y)`，锚点为 `transform-origin: 50% 50%` 这类百分比。
 * 返回 null 表示无需变换（等价于不动），调用方应清空该属性。
 */
export function transformCss(transform: UiResolvedTransform | undefined): string | null {
  if (!transform) return null;
  const parts: string[] = [];
  if (transform.rotate !== 0) parts.push(`rotate(${round(transform.rotate)}deg)`);
  if (transform.scale !== 1) parts.push(`scale(${round(transform.scale)})`);
  return parts.length === 0 ? null : parts.join(' ');
}

/** 锚点百分比。缺省中心。 */
export function transformOriginCss(transform: UiResolvedTransform | undefined): string | null {
  if (!transform) return null;
  return `${round(transform.ox * 100)}% ${round(transform.oy * 100)}%`;
}

function round(value: number): number {
  return Math.round(value * 1000) / 1000;
}