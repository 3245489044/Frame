/**
 * 局部坐标系（可旋转矩形）：把「沿 u / 沿 v」的局部落位换算到世界轴。
 *
 * 模件建筑只允许四个正交朝向（0 / ±π/2 / π）——碰撞全是轴向 AABB，斜放会失真。
 * 这里只算几何：不认识地块、风格、部件或模型 id；`yaw` 由调用方给。
 *
 * 坐标口径（2026-12-21 统一，唯一真源在 `scene-framework/math/frame2d`）：
 * - `yaw` 的正方向 ≡ three.js `Object3D.rotation.y` 正方向；件局部 `+Z` 是外法线；
 *   `u → (cos, −sin)`，`v → (sin, cos)`；局部 (u,v) → 世界 `x = u·c + v·s`，`z = −u·s + v·c`。
 * - 本文件只保留 SceneLayout 自己的类型与 `frameOfRect` / 四向常量；
 *   换轴与坐标换算全部从 `scene-framework` 再导出，禁止在此另抄一份公式。
 *
 * 两条容易搞混的口径，这里各只留一份：
 * - 世界尺寸 `(w, d)` 是**世界轴**长度。quarter 时局部 u 轴落在世界 z 上，
 *   所以可用长度必须过 `axisExtent()` 换轴；取错轴会把 12 m 的边长塞进 9 m 的地块。
 * - 件的 `size` 是**未旋转**的 `[沿 u, 沿 v]`；占地要按 yaw 过 `footprintAtYaw()`。
 */

export type Size2 = readonly [number, number];

export {
  axisExtent,
  fitsLocal,
  footprintAtYaw,
  halfAtYaw,
  isQuarterTurn,
  localAxisDirection,
  localToWorld,
  worldToLocal,
} from "scene-framework";

/** 可旋转矩形的局部框架：原点在矩形中心，u 沿长边、v 沿短边。 */
export interface LocalFrame {
  readonly cx: number;
  readonly cz: number;
  readonly yaw: number;
}

export interface LocalPoint {
  readonly u: number;
  readonly v: number;
}

export interface WorldPoint {
  readonly x: number;
  readonly z: number;
}

/** 四个正交朝向：0 / +90° / 180° / −90°。 */
export const QUARTER_TURNS: readonly number[] = [0, Math.PI / 2, Math.PI, -Math.PI / 2];

/** 由世界轴矩形（左下角 + 尺寸 + 朝向）取局部框架。 */
export function frameOfRect(rect: {
  readonly x: number;
  readonly z: number;
  readonly w: number;
  readonly d: number;
  readonly yaw: number;
}): LocalFrame {
  return { cx: rect.x + rect.w / 2, cz: rect.z + rect.d / 2, yaw: rect.yaw };
}

export interface LocalFitQuery {
  /** 边界的世界轴尺寸。 */
  readonly world: { readonly w: number; readonly d: number };
  /** 边界朝向。 */
  readonly yaw: number;
  /** 件在边界局部系里的中心。 */
  readonly point: LocalPoint;
  /** 件未旋转尺寸 `[沿 u, 沿 v]`。 */
  readonly size: Size2;
  /** 件自身相对边界局部系的朝向。 */
  readonly localYaw: number;
  /** 容差（米），默认 0.05：贴边不算出界。 */
  readonly pad?: number;
}