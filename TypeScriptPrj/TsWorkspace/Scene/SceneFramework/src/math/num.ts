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

/** 几何计算容差：退化长度/面积判定（共享同一出处，避免各模块各写一个 1e-9）。 */
export const GEOM_EPS = 1e-9;

/** 向量长度归一兜底：长度小于该值视为零向量（避免除零），与退化面积分档。 */
export const NORMALIZE_EPS = 1e-12;

/** 叉积近零双精度兜底：分量平方和极小才判退化，用于法线/方向向量。 */
export const CROSS_ZERO_EPS = 1e-20;

/** 取整到固定小数位（四舍五入）：digits ≥ 0，默认 4 位。 */
export function roundTo(value: number, digits = 4): number {
  const scale = 10 ** digits;
  return Math.round(value * scale) / scale;
}

/** 取整到固定步长（四舍五入）：step > 0；用于几何量化键等按步长对齐的场景。 */
export function roundToStep(value: number, step: number): number {
  return step > 0 ? Math.round(value / step) * step : value;
}

/** 物理/数值容差：与几何容差分档，供物理世界等需要更宽阈值的模块使用。 */
export const PHYS_EPS = 1e-4;

/**
 * UV 边界一圈衰减：距离边缘小于 fade 时按比例收至 0，返回 0..1。
 * 供几何置换与图层混合共用同一口径；fade ≤ 0 时不衰减。
 */
export function uvEdgeFade(u: number, v: number, fade: number): number {
  if (fade <= 0) return 1;
  const du = Math.min(u, 1 - u);
  const dv = Math.min(v, 1 - v);
  return clamp(Math.min(du, dv) / fade, 0, 1);
}
