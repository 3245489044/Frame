/**
 * 局部坐标系（可旋转矩形）：把「沿 u / 沿 v」的局部落位换算到世界轴。
 *
 * 模件建筑只允许四个正交朝向（0 / ±π/2 / π）——碰撞全是轴向 AABB，斜放会失真。
 * 这里只算几何：不认识地块、风格、部件或模型 id；`yaw` 由调用方给。
 *
 * 两条容易搞混的口径，这里各只留一份：
 * - 世界尺寸 `(w, d)` 是**世界轴**长度。quarter 时局部 u 轴落在世界 z 上，
 *   所以可用长度必须过 `axisExtent()` 换轴；取错轴会把 12 m 的边长塞进 9 m 的地块。
 * - 件的 `size` 是**未旋转**的 `[沿 u, 沿 v]`；占地要按 yaw 过 `footprintAtYaw()`。
 */

export type Size2 = readonly [number, number];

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

/**
 * 是否发生"换轴"（局部 u 轴落在世界 z 上）。
 *
 * 用 `|cos| < 0.5` 而不是 `sin > 0.5`：两者在四个正交角上等价，但 cos 版对
 * `yaw = π`（sin ≈ 0）也稳定判为不换轴，不会因为浮点噪声翻转。
 */
export function isQuarterTurn(yaw: number): boolean {
  return Math.abs(Math.cos(yaw)) < 0.5;
}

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

/** 局部 (u, v) → 世界 (x, z)。真旋转，不是"两轴换一下"。 */
export function localToWorld(frame: LocalFrame, local: LocalPoint): WorldPoint {
  const c = Math.cos(frame.yaw);
  const s = Math.sin(frame.yaw);
  return {
    x: frame.cx + local.u * c - local.v * s,
    z: frame.cz + local.u * s + local.v * c,
  };
}

/** 世界 (x, z) → 局部 (u, v)：`localToWorld` 的逆，同一个旋转，转回来。 */
export function worldToLocal(frame: LocalFrame, world: WorldPoint): LocalPoint {
  const c = Math.cos(frame.yaw);
  const s = Math.sin(frame.yaw);
  const dx = world.x - frame.cx;
  const dz = world.z - frame.cz;
  return {
    u: dx * c + dz * s,
    v: -dx * s + dz * c,
  };
}

/** 世界轴尺寸 (w, d) 在给定朝向下，局部 u / v 方向的可用长度。 */
export function axisExtent(
  world: { readonly w: number; readonly d: number },
  yaw: number,
): { readonly u: number; readonly v: number } {
  return isQuarterTurn(yaw) ? { u: world.d, v: world.w } : { u: world.w, v: world.d };
}

/** 件未旋转尺寸 `[沿 u, 沿 v]` → 世界轴占地 `[沿 x, 沿 z]`。 */
export function footprintAtYaw(size: Size2, yaw: number): [number, number] {
  return isQuarterTurn(yaw) ? [size[1], size[0]] : [size[0], size[1]];
}

/** 件的局部半尺寸（`hu` 沿 u、`hv` 沿 v），坐标口径与 `footprintAtYaw` 相反。 */
export function halfAtYaw(size: Size2, yaw: number): { readonly hu: number; readonly hv: number } {
  return isQuarterTurn(yaw)
    ? { hu: size[1] / 2, hv: size[0] / 2 }
    : { hu: size[0] / 2, hv: size[1] / 2 };
}

/** 局部某条轴在世界里的单位方向（u → (cos, sin)，v → (−sin, cos)）。 */
export function localAxisDirection(yaw: number, axis: "u" | "v"): WorldPoint {
  const c = Math.cos(yaw);
  const s = Math.sin(yaw);
  return axis === "u" ? { x: c, z: s } : { x: -s, z: c };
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

/**
 * 件是否完整落在可旋转矩形边界内。
 *
 * 判据是"中心 + 半尺寸 ≤ 半可用长度"，不是"中心在内"：中心在内但半边探出去的件
 * 一样会读成"纸片贴在墙外"。
 */
export function fitsLocal(query: LocalFitQuery): boolean {
  const spans = axisExtent(query.world, query.yaw);
  const half = halfAtYaw(query.size, query.localYaw);
  const pad = query.pad ?? 0.05;
  return (
    Math.abs(query.point.u) + half.hu <= spans.u / 2 + pad &&
    Math.abs(query.point.v) + half.hv <= spans.v / 2 + pad
  );
}
