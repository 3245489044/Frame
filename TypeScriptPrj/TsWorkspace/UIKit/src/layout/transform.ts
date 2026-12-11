/**
 * 变换的**几何**部分：把一个矩形绕锚点旋转/缩放，求出轴对齐包围盒（AABB）。
 *
 * 为什么放在布局层而不是渲染层：`ui/overflow`、`ui/offscreen`、`ui/overlap` 全都拿矩形
 * 做判据。如果只给 DOM 写 `transform` 而布局仍用原矩形，就会出现"旋转 45° 的图标压在
 * 面板外，门禁说 pass"——门禁就不再是判据了。
 *
 * 所以约定：**帧上的 `bounds` 是唯一可信的几何**，门禁读它；`rect` 只表示"变换前的位置"，
 * 绘制层用它摆盒子，再用同一个变换把视觉转过去。
 */

import type { UiRect, UiResolvedTransform, UiTransformOrigin } from '../spec/types.js';
import { DEFAULT_TRANSFORM_ORIGIN } from '../spec/constants.js';

/** 九宫格/比例锚点 → 0..1 的比例；未知值落到中心。 */
export function originRatio(origin: UiTransformOrigin | undefined): { ox: number; oy: number } {
  if (origin === undefined) return DEFAULT_TRANSFORM_ORIGIN;
  if (typeof origin === 'string') {
    switch (origin) {
      case 'top-left': return { ox: 0, oy: 0 };
      case 'top': return { ox: 0.5, oy: 0 };
      case 'bottom': return { ox: 0.5, oy: 1 };
      default: return { ox: 0.5, oy: 0.5 };
    }
  }
  return { ox: clamp01(origin.x), oy: clamp01(origin.y) };
}

function clamp01(value: number): number {
  if (!Number.isFinite(value)) return 0.5;
  return Math.min(1, Math.max(0, value));
}

/** 绕锚点先缩放再旋转（等比缩放下与"先旋转再缩放"结果相同）。*/
export function transformBounds(rect: UiRect, transform: UiResolvedTransform): UiRect {
  const { rotate, scale, ox, oy } = transform;
  if (rotate === 0 && scale === 1) return rect;

  const rad = (rotate * Math.PI) / 180;
  const cos = Math.cos(rad);
  const sin = Math.sin(rad);
  const pivotX = rect.x + rect.w * ox;
  const pivotY = rect.y + rect.h * oy;

  let minX = Infinity;
  let minY = Infinity;
  let maxX = -Infinity;
  let maxY = -Infinity;
  for (const [px, py] of corners(rect)) {
    const dx = (px - pivotX) * scale;
    const dy = (py - pivotY) * scale;
    const x = pivotX + dx * cos - dy * sin;
    const y = pivotY + dx * sin + dy * cos;
    minX = Math.min(minX, x);
    minY = Math.min(minY, y);
    maxX = Math.max(maxX, x);
    maxY = Math.max(maxY, y);
  }
  return { x: minX, y: minY, w: maxX - minX, h: maxY - minY };
}

function corners(rect: UiRect): readonly (readonly [number, number])[] {
  return [
    [rect.x, rect.y],
    [rect.x + rect.w, rect.y],
    [rect.x, rect.y + rect.h],
    [rect.x + rect.w, rect.y + rect.h],
  ];
}

/** 帧的判定矩形：有变换时是 AABB，否则就是原矩形。 */
export function boundsOf(frame: { readonly rect: UiRect; readonly bounds?: UiRect }): UiRect {
  return frame.bounds ?? frame.rect;
}