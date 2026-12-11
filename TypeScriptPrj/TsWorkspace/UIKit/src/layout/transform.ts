/**
 * 变换的**几何**部分：旋转/缩放的矩阵累积、包围盒、以及"哪个矩形才是可信几何"。
 *
 * 布局是纯算术的，所有 `rect` 都在同一个布局坐标系里（不管节点有多少层祖先）。
 * 变换也按这个坐标系表达：每个节点的变换绕自己的矩形算出一个仿射矩阵，
 * 再乘到祖先矩阵上——等价于 CSS 的嵌套 `transform`（祖先作用于整个子树）。
 *
 * 于是帧上有两个不同的盒子，用途不能混：
 * - `localBounds`：**只含自身变换**的 AABB，用来判"有没有溢出父容器"。
 *   CSS 的 `overflow:hidden` 就是在父的局部坐标系里剪的，所以这个判断才和肉眼一致。
 * - `bounds`：**含全部祖先变换**的 AABB，用来判"有没有出屏 / 和兄弟压在一起"，
 *   因为视口和兄弟都在世界坐标系里。
 *
 * 只给 DOM 写 CSS、不给门禁算这两个盒子，就会出现"旋转 45° 压到面板外，门禁说 pass"。
 */

import type { UiRect, UiResolvedTransform, UiTransformOrigin } from '../spec/types.js';
import { DEFAULT_TRANSFORM_ORIGIN } from '../spec/constants.js';

/** 2D 仿射矩阵（与 canvas `setTransform(a,b,c,d,e,f)` 同序）。 */
export interface Mat2D {
  readonly a: number;
  readonly b: number;
  readonly c: number;
  readonly d: number;
  readonly e: number;
  readonly f: number;
}

export const IDENTITY: Mat2D = { a: 1, b: 0, c: 0, d: 1, e: 0, f: 0 };

/** `m1 ∘ m2`：先应用 m2，再应用 m1（与 CSS 父子嵌套同序）。 */
export function multiply(m1: Mat2D, m2: Mat2D): Mat2D {
  return {
    a: m1.a * m2.a + m1.c * m2.b,
    b: m1.b * m2.a + m1.d * m2.b,
    c: m1.a * m2.c + m1.c * m2.d,
    d: m1.b * m2.c + m1.d * m2.d,
    e: m1.a * m2.e + m1.c * m2.f + m1.e,
    f: m1.b * m2.e + m1.d * m2.f + m1.f,
  };
}

/** 绕矩形内锚点先缩放再旋转（等比缩放下与"先转后缩"等价）。 */
export function matrixOf(rect: UiRect, transform: UiResolvedTransform): Mat2D {
  const rad = (transform.rotate * Math.PI) / 180;
  const cos = Math.cos(rad) * transform.scale;
  const sin = Math.sin(rad) * transform.scale;
  const pivotX = rect.x + rect.w * transform.ox;
  const pivotY = rect.y + rect.h * transform.oy;
  return {
    a: cos,
    b: sin,
    c: -sin,
    d: cos,
    e: pivotX - cos * pivotX + sin * pivotY,
    f: pivotY - sin * pivotX - cos * pivotY,
  };
}

export function isIdentity(m: Mat2D): boolean {
  return m.a === 1 && m.b === 0 && m.c === 0 && m.d === 1 && m.e === 0 && m.f === 0;
}

/** 矩形经矩阵变换后的轴对齐包围盒。 */
export function aabb(rect: UiRect, m: Mat2D): UiRect {
  if (isIdentity(m)) return rect;
  const xs: number[] = [];
  const ys: number[] = [];
  for (const [px, py] of [
    [rect.x, rect.y],
    [rect.x + rect.w, rect.y],
    [rect.x, rect.y + rect.h],
    [rect.x + rect.w, rect.y + rect.h],
  ] as const) {
    xs.push(m.a * px + m.c * py + m.e);
    ys.push(m.b * px + m.d * py + m.f);
  }
  const minX = Math.min(...xs);
  const minY = Math.min(...ys);
  return { x: minX, y: minY, w: Math.max(...xs) - minX, h: Math.max(...ys) - minY };
}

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

/** 世界坐标 AABB（含祖先变换）：出屏、兄弟重叠用它。 */
export function boundsOf(frame: { readonly rect: UiRect; readonly bounds?: UiRect }): UiRect {
  return frame.bounds ?? frame.rect;
}

/** 父局部坐标 AABB（只含自身变换）：溢出父容器用它。 */
export function localBoundsOf(frame: { readonly rect: UiRect; readonly localBounds?: UiRect }): UiRect {
  return frame.localBounds ?? frame.rect;
}