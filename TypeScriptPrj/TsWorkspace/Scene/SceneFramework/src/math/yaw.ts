/**
 * 平面（XZ）朝向换轴与占地换算（纯函数，零 THREE / 零 DOM 依赖）。
 *
 * 口径：|cos(yaw)| < 0.5 判定 90°/270° 换轴；不再各处各自写 sin/round/cos。
 * 坐标系约定：u → (cos, sin)，v → (−sin, cos)，与 `frame2d` 一致。
 */

/** 是否发生 90° 换轴：局部 u 轴落到世界 z 轴。 */
export function isQuarterTurn(yaw: number): boolean {
  return Math.abs(Math.cos(yaw)) < 0.5;
}

/** 未旋转尺寸 [w, d] → 世界轴占地 [x, z]。 */
export function footprintAtYaw(size: readonly [number, number], yaw: number): [number, number] {
  return isQuarterTurn(yaw) ? [size[1], size[0]] : [size[0], size[1]];
}

/** 世界轴尺寸在边界朝向下，局部 u / v 可用长度。 */
export function axisExtent(
  world: { readonly w: number; readonly d: number },
  yaw: number,
): { readonly u: number; readonly v: number } {
  return isQuarterTurn(yaw) ? { u: world.d, v: world.w } : { u: world.w, v: world.d };
}

/** 未旋转尺寸对应的局部半尺寸（Hu 沿 u，Hv 沿 v）。 */
export function halfAtYaw(
  size: readonly [number, number],
  yaw: number,
): { readonly hu: number; readonly hv: number } {
  return isQuarterTurn(yaw)
    ? { hu: size[1] / 2, hv: size[0] / 2 }
    : { hu: size[0] / 2, hv: size[1] / 2 };
}
