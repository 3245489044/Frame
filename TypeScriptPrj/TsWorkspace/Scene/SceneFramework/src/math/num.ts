/**
 * 标量数值原语：全 Frame 唯一一份 clamp / clampInt / lerp / damp / smoothstep。
 *
 * 纯函数、零依赖、不引入 THREE。ThreeRig 与 SceneFramework 的过程化模块都从这里取，
 * 不再各自维护一份实现体。
 */

/** 夹在 [min, max]：NaN 不参与比较、原样返回（与 Math.min/max 同义）。 */
export const clamp = (value: number, min: number, max: number): number =>
  value < min ? min : value > max ? max : value;

/** 先 clamp 再四舍五入：用于格栅坐标、弹匣容量这类整数量。 */
export const clampInt = (value: number, min: number, max: number): number =>
  Math.round(clamp(value, min, max));

export const lerp = (a: number, b: number, t: number): number => a + (b - a) * t;

/** 指数趋近（与 THREE.MathUtils.damp 同义）：结果只与总时长有关，与帧率无关。 */
export const damp = (current: number, target: number, lambda: number, dt: number): number =>
  target + (current - target) * Math.exp(-lambda * dt);

/** 区间平滑过渡：edge0 → 0，edge1 → 1，中间为三次曲线。 */
export const smoothstep = (edge0: number, edge1: number, value: number): number => {
  const t = clamp((value - edge0) / (edge1 - edge0), 0, 1);
  return t * t * (3 - 2 * t);
};

/** 单位区间平滑，等价于 smoothstep(0, 1, t)。 */
export const smoothstep01 = (t: number): number => smoothstep(0, 1, t);
