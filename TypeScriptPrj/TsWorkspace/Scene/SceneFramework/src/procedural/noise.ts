/**
 * 纯 JS 噪声与颜色工具。与 shader 中的 sl_* 函数保持同一套值噪声语义，
 * 供贴图烘焙、过程化散布使用；不依赖 Canvas/WebGL。
 *
 * 数值原语一律取自 math/num，本文件只保留语义别名（历史调用点不迁就改名）。
 *
 * 噪声域约定：
 * - 2D/3D 值噪声、fbm 统一接受可选 `seed`（哈希盐值）；seed 为 0 时与历史输出逐值一致。
 * - `period > 0` 时在 period 个格子上无缝循环；周期必须是整数倍频，烘焙贴图才不出现接缝。
 * - Voronoi 以胞元距离给出离散结构（石粒、锈坑、锌花、钉眼），格点按 seed 抖动。
 * - `domainWarp` 用低频 fbm 推开采样坐标，打断规则栅格与镜像重复。
 */

import { clamp, lerp, smoothstep } from "../math/num.js";

export const clamp01 = (value: number): number => clamp(value, 0, 1);

export const smooth01 = (edge0: number, edge1: number, value: number): number =>
  smoothstep(edge0, edge1, value);

export const mixN = lerp;

/** 线性空间 → sRGB，用于把采样颜色写入 8bit albedo。 */
export const toSRGB = (c: number): number =>
  c <= 0.0031308 ? c * 12.92 : 1.055 * Math.pow(c, 1 / 2.4) - 0.055;

export function hash21(x: number, y: number): number {
  let h = Math.imul(x | 0, 374761393) + Math.imul(y | 0, 668265263);
  h = Math.imul(h ^ (h >>> 13), 1274126177);
  h ^= h >>> 16;
  return (h >>> 0) / 4294967296;
}

/** 带盐值的 2D 哈希；seed 为 0 时退化为历史 `hash21`，保证逐值兼容。 */
function hash21Seed(x: number, y: number, seed: number): number {
  if (seed === 0) return hash21(x, y);
  let h =
    Math.imul(x | 0, 374761393) +
    Math.imul(y | 0, 668265263) +
    Math.imul(seed | 0, 2246822519);
  h = Math.imul(h ^ (h >>> 13), 1274126177);
  h ^= h >>> 16;
  return (h >>> 0) / 4294967296;
}

/** 3D 哈希：[0,1)，seed 作为盐值混入。 */
export function hash31(x: number, y: number, z: number, seed = 0): number {
  let h =
    Math.imul(x | 0, 374761393) ^
    Math.imul(y | 0, 668265263) ^
    Math.imul(z | 0, 2246822519);
  h = Math.imul(h ^ (seed | 0), 3266489917);
  h = Math.imul(h ^ (h >>> 13), 1274126177);
  h ^= h >>> 16;
  return (h >>> 0) / 4294967296;
}

/** 值噪声；period > 0 时在 period 个格子上无缝循环，seed 为哈希盐值。 */
export function noise2(x: number, y: number, period = 0, seed = 0): number {
  const xi = Math.floor(x);
  const yi = Math.floor(y);
  const xf = x - xi;
  const yf = y - yi;
  const u = xf * xf * (3 - 2 * xf);
  const v = yf * yf * (3 - 2 * yf);
  const wrap = (n: number): number => (period > 0 ? ((n % period) + period) % period : n);
  const a = hash21Seed(wrap(xi), wrap(yi), seed);
  const b = hash21Seed(wrap(xi + 1), wrap(yi), seed);
  const c = hash21Seed(wrap(xi), wrap(yi + 1), seed);
  const d = hash21Seed(wrap(xi + 1), wrap(yi + 1), seed);
  return a + (b - a) * u + (c - a) * v + (a - b - c + d) * u * v;
}

/**
 * 双轴独立周期的值噪声（W1）：x 在 periodX 个格子、y 在 periodY 个格子上各自无缝循环。
 * 用于各向异性纹理（木纹/雨痕/拉丝）：两个方向波长可以相差一个量级，单标量周期做不到无缝。
 */
export function noise2Periodic(x: number, y: number, periodX: number, periodY: number, seed = 0): number {
  const xi = Math.floor(x);
  const yi = Math.floor(y);
  const xf = x - xi;
  const yf = y - yi;
  const u = xf * xf * (3 - 2 * xf);
  const v = yf * yf * (3 - 2 * yf);
  const wrap = (n: number, p: number): number => (p > 0 ? ((n % p) + p) % p : n);
  const wx = (i: number): number => wrap(i, periodX);
  const wy = (j: number): number => wrap(j, periodY);
  const a = hash21Seed(wx(xi), wy(yi), seed);
  const b = hash21Seed(wx(xi + 1), wy(yi), seed);
  const c = hash21Seed(wx(xi), wy(yi + 1), seed);
  const d = hash21Seed(wx(xi + 1), wy(yi + 1), seed);
  return a + (b - a) * u + (c - a) * v + (a - b - c + d) * u * v;
}

/** 3D 值噪声；供三平面采样、竖面不拉伸与域扭曲使用。 */
export function noise3(x: number, y: number, z: number, period = 0, seed = 0): number {
  const xi = Math.floor(x);
  const yi = Math.floor(y);
  const zi = Math.floor(z);
  const xf = x - xi;
  const yf = y - yi;
  const zf = z - zi;
  const u = xf * xf * (3 - 2 * xf);
  const v = yf * yf * (3 - 2 * yf);
  const w = zf * zf * (3 - 2 * zf);
  const wrap = (n: number): number => (period > 0 ? ((n % period) + period) % period : n);
  const corner = (i: number, j: number, k: number): number =>
    hash31(wrap(xi + i), wrap(yi + j), wrap(zi + k), seed);
  const c000 = corner(0, 0, 0);
  const c100 = corner(1, 0, 0);
  const c010 = corner(0, 1, 0);
  const c110 = corner(1, 1, 0);
  const c001 = corner(0, 0, 1);
  const c101 = corner(1, 0, 1);
  const c011 = corner(0, 1, 1);
  const c111 = corner(1, 1, 1);
  const x00 = lerp(c000, c100, u);
  const x10 = lerp(c010, c110, u);
  const x01 = lerp(c001, c101, u);
  const x11 = lerp(c011, c111, u);
  const y0 = lerp(x00, x10, v);
  const y1 = lerp(x01, x11, v);
  return lerp(y0, y1, w);
}

/** 非平铺 fbm（与 shader 里的剪切矩阵一致）。 */
export function fbm2(x: number, y: number, octaves = 4, seed = 0): number {
  let amp = 0.5;
  let sum = 0;
  let norm = 0;
  for (let i = 0; i < octaves; i++) {
    sum += amp * noise2(x, y, 0, seed);
    norm += amp;
    const nx = 1.6 * x + 1.2 * y + 17.3;
    const ny = -1.2 * x + 1.6 * y + 9.1;
    x = nx;
    y = ny;
    amp *= 0.5;
  }
  return sum / norm;
}

/** 3D fbm；剪切矩阵在三个轴上旋转，避免倍频排成平面条纹。 */
export function fbm3(x: number, y: number, z: number, octaves = 4, seed = 0): number {
  let amp = 0.5;
  let sum = 0;
  let norm = 0;
  for (let i = 0; i < octaves; i++) {
    sum += amp * noise3(x, y, z, 0, seed);
    norm += amp;
    const nx = 1.6 * x + 1.2 * y + 0.8 * z + 17.3;
    const ny = -1.2 * x + 1.6 * y + 0.6 * z + 9.1;
    const nz = 0.6 * x - 0.8 * y + 1.6 * z + 3.7;
    x = nx;
    y = ny;
    z = nz;
    amp *= 0.5;
  }
  return sum / norm;
}

/** 平铺 fbm：每个倍频使用整数周期，保证 0..1 无缝；seed 为哈希盐值。 */
export function tileFbm(u: number, v: number, base: number, octaves = 4, seed = 0): number {
  let amp = 0.5;
  let sum = 0;
  let norm = 0;
  let frequency = base;
  for (let i = 0; i < octaves; i++) {
    sum += amp * noise2(u * frequency, v * frequency, frequency, seed);
    norm += amp;
    frequency *= 2;
    amp *= 0.5;
  }
  return sum / norm;
}

/** Voronoi 胞元采样结果：f1/f2 为最近/次近胞元距离（胞元单位），id 为胞元索引。 */
export interface VoronoiSample {
  f1: number;
  f2: number;
  id: number;
}

/**
 * 2D Voronoi：格点按 seed 抖动，返回最近/次近距离。
 * period > 0 时胞元索引环绕，保证无缝平铺。
 */
export function voronoi2(
  x: number,
  y: number,
  period = 0,
  seed = 0,
  jitter = 0.75,
): VoronoiSample {
  const xi = Math.floor(x);
  const yi = Math.floor(y);
  let f1 = Infinity;
  let f2 = Infinity;
  let id = -1;
  const wrap = (n: number): number => (period > 0 ? ((n % period) + period) % period : n);
  for (let oy = -1; oy <= 1; oy++) {
    for (let ox = -1; ox <= 1; ox++) {
      const cx = xi + ox;
      const cy = yi + oy;
      const wx = wrap(cx);
      const wy = wrap(cy);
      const hx = hash21Seed(wx, wy, seed);
      const hy = hash21Seed(wx + 17, wy + 31, seed);
      const px = cx + 0.5 + (hx - 0.5) * jitter;
      const py = cy + 0.5 + (hy - 0.5) * jitter;
      const dx = x - px;
      const dy = y - py;
      const d = Math.hypot(dx, dy);
      if (d < f1) {
        f2 = f1;
        f1 = d;
        id = (hash21Seed(wx, wy, seed) * 1000003) | 0;
      } else if (d < f2) {
        f2 = d;
      }
    }
  }
  return { f1, f2, id };
}

/** 3D Voronoi：供体积颗粒与三平面胞元结构使用。 */
export function voronoi3(
  x: number,
  y: number,
  z: number,
  period = 0,
  seed = 0,
  jitter = 0.75,
): VoronoiSample {
  const xi = Math.floor(x);
  const yi = Math.floor(y);
  const zi = Math.floor(z);
  let f1 = Infinity;
  let f2 = Infinity;
  let id = -1;
  const wrap = (n: number): number => (period > 0 ? ((n % period) + period) % period : n);
  for (let oz = -1; oz <= 1; oz++) {
    for (let oy = -1; oy <= 1; oy++) {
      for (let ox = -1; ox <= 1; ox++) {
        const cx = xi + ox;
        const cy = yi + oy;
        const cz = zi + oz;
        const wx = wrap(cx);
        const wy = wrap(cy);
        const wz = wrap(cz);
        const hx = hash31(wx, wy, wz, seed);
        const hy = hash31(wx + 17, wy + 31, wz + 7, seed);
        const hz = hash31(wx + 53, wy + 7, wz + 29, seed);
        const px = cx + 0.5 + (hx - 0.5) * jitter;
        const py = cy + 0.5 + (hy - 0.5) * jitter;
        const pz = cz + 0.5 + (hz - 0.5) * jitter;
        const dx = x - px;
        const dy = y - py;
        const dz = z - pz;
        const d = Math.hypot(dx, dy, dz);
        if (d < f1) {
          f2 = f1;
          f1 = d;
          id = (hash31(wx, wy, wz, seed) * 1000003) | 0;
        } else if (d < f2) {
          f2 = d;
        }
      }
    }
  }
  return { f1, f2, id };
}

/**
 * 域扭曲：用两路低频 fbm 把采样坐标推开，返回扭曲后的新坐标。
 * 规则栅格与镜像重复会被低频位移打散；strength 为位移幅度（坐标单位）。
 */
export function domainWarp(
  x: number,
  y: number,
  scale: number,
  strength: number,
  seed = 0,
): [number, number] {
  const nx = fbm2(x * scale, y * scale, 3, seed) - 0.5;
  const ny = fbm2(x * scale + 5.2, y * scale + 1.3, 3, seed) - 0.5;
  return [x + nx * strength, y + ny * strength];
}
