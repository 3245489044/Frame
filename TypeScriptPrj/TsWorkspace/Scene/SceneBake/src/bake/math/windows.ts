/**
 * 一维窗函数与浮雕核（纯函数，无 three 依赖、无业务语义）。
 *
 * 收编自：`mapFormulas.ts`（cos² 角向窗 / 正面衰减）、`relief.ts`（高斯 / compact 核）。
 * 所有函数只接收标量、返回标量；角度环绕与归一化由调用方按口径传入。
 */

/**
 * 角度环绕距离：把两角之差归一到 [0, 180]。
 *
 * @param deg 角度（度）。
 * @param center 中心角（度）。
 */
export function angularDistance(deg: number, center: number): number {
  let d = Math.abs(deg - center);
  if (d > 180) d = 360 - d;
  return d;
}

/**
 * 以 `center` 为中心、半宽 `half`（度）的 cos² 窗；±half 处值与一阶导同时归零。
 *
 * 硬约束（来自产品侧实测结论，不要换成 smoothstep）：窗在边界 C¹ 连续，
 * 否则窗边出现曲率峰，硬光下一圈亮环。
 */
export function cosSquaredWindow(deg: number, center: number, half: number): number {
  const d = angularDistance(deg, center);
  if (d >= half) return 0;
  const c = Math.cos((Math.PI / 2) * (d / half));
  return c * c;
}

/**
 * 以正面（90°）为中心的 cos² 衰减；半宽 `sigma`（度）随高度变化。
 * 只作用正面：背面不加肉。
 */
export function frontLateralWindow(deg: number, sigma: number): number {
  const a = deg > 180 ? 360 - deg : deg;
  const dphi = Math.abs(a - 90);
  if (dphi >= sigma) return 0;
  const c = Math.cos((Math.PI / 2) * (dphi / sigma));
  return c * c;
}

/** 浮雕核形状：高斯（无限支撑，自然融合）/ compact（紧支撑，局部特征）。 */
export type ReliefKernelShape = "gaussian" | "compact";

/**
 * 浮雕核权重 `w(t, θ)`。
 *
 * - gaussian：`w = exp(−axial² − lateral²)`，C∞ 各向同性，多浮雕叠加不留折痕。
 * - compact：`w = (1−u²)³`，`u = hypot(axial, lateral)`；支撑外严格为 0，
 *   边界处值与一二阶导都为 0，仍 C² 平滑。
 *
 * @param axial 归一化轴向偏移（0→1，与 `bump.at` 同单位）。
 * @param lateral 归一化环向偏移（与 `bump.degSpan` 同单位）。
 */
export function reliefKernel(shape: ReliefKernelShape, axial: number, lateral: number): number {
  if (shape === "compact") {
    const u = Math.hypot(axial, lateral);
    if (u < 1) {
      const inner = 1 - u * u;
      return inner * inner * inner;
    }
    return 0;
  }
  return Math.exp(-(axial * axial) - (lateral * lateral));
}
