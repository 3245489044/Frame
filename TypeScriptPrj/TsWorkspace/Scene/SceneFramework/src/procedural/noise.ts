/**
 * 纯 JS 噪声与颜色工具。与 shader 中的 sl_* 函数保持同一套值噪声语义，
 * 供贴图烘焙、过程化散布使用；不依赖 Canvas/WebGL。
 */

export const clamp01 = (value: number): number => (value < 0 ? 0 : value > 1 ? 1 : value);

export const smooth01 = (edge0: number, edge1: number, value: number): number => {
  const t = clamp01((value - edge0) / (edge1 - edge0));
  return t * t * (3 - 2 * t);
};

export const mixN = (a: number, b: number, t: number): number => a + (b - a) * t;

/** 线性空间 → sRGB，用于把采样颜色写入 8bit albedo。 */
export const toSRGB = (c: number): number =>
  c <= 0.0031308 ? c * 12.92 : 1.055 * Math.pow(c, 1 / 2.4) - 0.055;

export function hash21(x: number, y: number): number {
  let h = Math.imul(x | 0, 374761393) + Math.imul(y | 0, 668265263);
  h = Math.imul(h ^ (h >>> 13), 1274126177);
  h ^= h >>> 16;
  return (h >>> 0) / 4294967296;
}

/** 值噪声；period > 0 时在 period 个格子上无缝循环。 */
export function noise2(x: number, y: number, period = 0): number {
  const xi = Math.floor(x);
  const yi = Math.floor(y);
  const xf = x - xi;
  const yf = y - yi;
  const u = xf * xf * (3 - 2 * xf);
  const v = yf * yf * (3 - 2 * yf);
  const wrap = (n: number): number => (period > 0 ? ((n % period) + period) % period : n);
  const a = hash21(wrap(xi), wrap(yi));
  const b = hash21(wrap(xi + 1), wrap(yi));
  const c = hash21(wrap(xi), wrap(yi + 1));
  const d = hash21(wrap(xi + 1), wrap(yi + 1));
  return a + (b - a) * u + (c - a) * v + (a - b - c + d) * u * v;
}

/** 非平铺 fbm（与 shader 里的剪切矩阵一致）。 */
export function fbm2(x: number, y: number, octaves = 4): number {
  let amp = 0.5;
  let sum = 0;
  let norm = 0;
  for (let i = 0; i < octaves; i++) {
    sum += amp * noise2(x, y);
    norm += amp;
    const nx = 1.6 * x + 1.2 * y + 17.3;
    const ny = -1.2 * x + 1.6 * y + 9.1;
    x = nx;
    y = ny;
    amp *= 0.5;
  }
  return sum / norm;
}

/** 平铺 fbm：每个倍频使用整数周期，保证 0..1 无缝。 */
export function tileFbm(u: number, v: number, base: number, octaves = 4): number {
  let amp = 0.5;
  let sum = 0;
  let norm = 0;
  let frequency = base;
  for (let i = 0; i < octaves; i++) {
    sum += amp * noise2(u * frequency, v * frequency, frequency);
    norm += amp;
    frequency *= 2;
    amp *= 0.5;
  }
  return sum / norm;
}
