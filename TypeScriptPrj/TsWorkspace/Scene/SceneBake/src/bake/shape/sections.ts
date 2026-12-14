/**
 * 截面轮廓求值（C 层）：超椭圆径向分量 + 环向谐波波数。
 *
 * 从 `geometry.ts` 与 `mapFormulas.ts` 两处内联实现上收：超椭圆指数 `sign(c)·|c|^(2/p)`
 * 与谐波 `cos(k·(φ−phase))` 是同一套公式，原 sweep 路径与参数域映射路径各写一份，容易漂移。
 * 幅度沿站的展开仍由调用方完成（两条路径的幅度系数形态不同），本模块只负责：
 * - 由角度与指数算出截面平面内的径向单位分量 (u, v)；
 * - 由谐波表与相位算出该角度的环向波数权重。
 *
 * 纯数值、不碰 three、不读配方原始参数。
 */

/** 超椭圆径向分量：`u = sign(cos φ)·|cos φ|^(2/p)`，`v` 同理。p=2 退化为椭圆。 */
export function superellipseRadial(phi: number, power: number): { readonly u: number; readonly v: number } {
  const cos = Math.cos(phi);
  const sin = Math.sin(phi);
  if (power === 2) return { u: cos, v: sin };
  const exponent = 2 / power;
  return {
    u: Math.sign(cos) * Math.pow(Math.abs(cos), exponent),
    v: Math.sign(sin) * Math.pow(Math.abs(sin), exponent),
  };
}

/** 环向谐波波数：`cos(k·(φ−phase))`，phase 以弧度传入。 */
export function harmonicWave(k: number, phi: number, phase: number): number {
  return Math.cos(k * (phi - phase));
}
