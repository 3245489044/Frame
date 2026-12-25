/**
 * 表面结构算子库：纯函数 (u, v, opts) → 0..1 mask / 高度贡献。
 *
 * 纪律：
 * - 算子只出**形状信号**（肋条、划痕、织点、年轮、裂缝、斑块、各向异性噪声），
 *   不写死材质色、金属度、粗糙度；观感常数属于配方层。
 * - 全部走周期/可平铺噪声，保证烘焙贴图 0..1 无缝；不依赖 Canvas/THREE/DOM。
 * - 同参数同位置逐位可复现。
 */

import { clamp01, hash21, hash31, noise2, noise2Periodic, smooth01, tileFbm } from "./noise.js";

/** 各向异性拉长 fbm：u/v 频率独立，用于拉丝、发丝、织物走向。 */
export function anisotropicFbm(
  u: number,
  v: number,
  freqU: number,
  freqV: number,
  octaves = 3,
  seed = 0,
): number {
  return tileFbm(u * freqU, v * freqV, Math.max(1, Math.min(freqU, freqV)), octaves, seed);
}

/**
 * W1 · 无缝各向异性 fbm：u/v 各自按整数周期循环（periodU / periodV = 基频每 tile 的格数）。
 * `freqU/freqV` 为基频每坐标单位周期数，须满足 `freq * span = period`（span 为 tile 在该坐标下的长度），
 * 由调用方按「period = round(freq × span)」取整后回填，保证两个方向都无缝。
 */
export function anisotropicFbmPeriodic(
  u: number,
  v: number,
  freqU: number,
  freqV: number,
  octaves: number,
  seed: number,
  periodU: number,
  periodV: number,
): number {
  let amp = 0.5;
  let sum = 0;
  let norm = 0;
  let fu = freqU;
  let fv = freqV;
  let pu = periodU;
  let pv = periodV;
  for (let i = 0; i < octaves; i++) {
    sum += amp * noise2Periodic(u * fu, v * fv, pu, pv, seed);
    norm += amp;
    amp *= 0.5;
    fu *= 2;
    fv *= 2;
    pu *= 2;
    pv *= 2;
  }
  return sum / norm;
}

/**
 * 周期余弦肋条：沿 u 方向重复的肋峰，返回 0..1 起伏（峰=1，谷=0）。
 * pitch 为一张贴图内的肋数；对应集装箱侧板波纹。
 */
export function ribbing(u: number, pitch: number): number {
  const TAU = Math.PI * 2;
  return 0.5 + 0.5 * Math.cos(u * pitch * TAU);
}

/**
 * 定向细划痕：沿 v 高频、u 低频的阈值化条纹。
 * freq 为 v 方向频率；threshold/soft 控制稀疏度与过渡宽度；返回 0..1 划痕 mask。
 */
export function scratchLines(
  u: number,
  v: number,
  freq: number,
  threshold: number,
  soft: number,
  seed = 0,
): number {
  const line = noise2(u * 2, v * freq, 0, seed);
  return smooth01(threshold, Math.min(1, threshold + soft), line);
}

/**
 * 经纬交织点：两路正交噪声之差，交织处压暗。
 * 返回 { warp, weft, knot }：warp/weft 为两向纱线值，knot 为交织强度（0..1）。
 */
export function weavePoint(
  u: number,
  v: number,
  weave: number,
  cross = 0.08,
): { warp: number; weft: number; knot: number } {
  const warp = noise2(u * weave, v * weave * cross);
  const weft = noise2(u * weave * cross, v * weave);
  const knot = Math.abs(warp - weft);
  return { warp, weft, knot };
}

/**
 * 年轮环带：扭曲坐标上的正弦周期环，返回 0..1。
 * rings 为环数；warp 为扭曲量（0..1 的噪声值）；fine 为细纤维扰动。
 */
export function growthRings(
  warp: number,
  fine: number,
  rings: number,
  fineWeight = 0.25,
): number {
  const TAU = Math.PI * 2;
  return 0.5 + 0.5 * Math.sin((warp * rings + fine * fineWeight) * TAU);
}

/**
 * 裂缝/缝带：距 fbm 中值线的距离阈值，返回 0..1 裂缝 mask。
 * scale 为噪声尺度；width 为缝带半宽（UV 单位）；seed 为哈希盐值。
 */
export function crackBand(u: number, v: number, scale: number, width: number, seed = 0): number {
  const band = Math.abs(tileFbm(u, v, scale, 5, seed) - 0.5);
  return 1 - smooth01(0, width, band);
}

/**
 * 拼板分割缝：沿 v 方向把贴图切成 boards 等份，返回 0..1 缝 mask。
 * 返回 { seam, frac }：seam 为缝带强度，frac 为板内局部坐标 0..1。
 */
export function plankSeam(v: number, boards: number, halfWidth: number): { seam: number; frac: number } {
  const fv = v * boards;
  const frac = fv - Math.floor(fv);
  const seamD = Math.min(frac, 1 - frac);
  const seam = 1 - smooth01(halfWidth, halfWidth * 2.75, seamD);
  return { seam, frac };
}

/**
 * 锈/氧化团块：fbm 阈值化的团块 mask，返回 0..1。
 * scale 为团块尺度；lo/hi 为 smooth01 上下边缘；grain 为叠加的细颗粒扰动权重。
 */
export function blotchMask(
  u: number,
  v: number,
  scale: number,
  lo: number,
  hi: number,
  seed = 0,
  grain = 0,
): number {
  const base = tileFbm(u * scale, v * scale, 3, 4, seed);
  const g = grain > 0 ? tileFbm(u * 60, v * 60, 2, 3, seed) * grain : 0;
  return smooth01(lo, hi, base + g);
}

/**
 * 米制团块：按「每 tile 周期数」直接采样的 blotchMask（W0-1）。
 * 与旧 `blotchMask(u, v, scale, …)` 的区别：不再乘隐式基准 3，周期数 = 声明的
 * `span / pitchMeters`（取整保证 tile 无缝），团块物理尺度 = pitchMeters。
 * 供 `genericMaterial` 在层声明 `pitchMeters` 时消费；未声明时仍走旧 `blotchMask` 逐位不变。
 */
export function blotchMaskAt(
  u: number,
  v: number,
  freq: number,
  lo: number,
  hi: number,
  seed = 0,
  grain = 0,
): number {
  const base = tileFbm(u, v, Math.max(1, Math.round(freq)), 4, seed);
  const g = grain > 0 ? tileFbm(u, v, 60, 3, seed) * grain : 0;
  return smooth01(lo, hi, base + g);
}

/**
 * 网格随机斑点：气孔、锌花、钉眼、锈坑共用。
 * cover 为命中概率，radius 为格内半径；结果按 3×3 邻格取最大值，接缝处不会断。
 */
export function cellSpots(u: number, v: number, freq: number, cover: number, radius: number, seed = 0): number {
  const x = u * freq;
  const y = v * freq;
  const ix = Math.floor(x);
  const iy = Math.floor(y);
  let acc = 0;
  for (let oy = -1; oy <= 1; oy++) {
    for (let ox = -1; ox <= 1; ox++) {
      const cx = ix + ox;
      const cy = iy + oy;
      // 贴图随机化 P1：seed=0 走历史 hash21（canonical 逐值不变）；seed!=0 用带盐 hash31。
      const hit = seed === 0 ? hash21(cx, cy) : hash31(cx, cy, 11, seed);
      if (hit > cover) continue;
      const jx = seed === 0 ? hash21(cx + 17, cy + 31) : hash31(cx + 17, cy + 31, 23, seed);
      const jy = seed === 0 ? hash21(cx + 53, cy + 7) : hash31(cx + 53, cy + 7, 37, seed);
      const dx = x - (cx + 0.5 + (jx - 0.5) * 0.7);
      const dy = y - (cy + 0.5 + (jy - 0.5) * 0.7);
      const d = Math.hypot(dx, dy);
      acc = Math.max(acc, 1 - smooth01(radius * 0.55, radius, d));
    }
  }
  return clamp01(acc);
}

/**
 * 结构分缝网格：u/v 方向各按频率切格，格里返回 1、缝内衰减到 0 的缝线 mask。
 * 用于砖缝 / 混凝土板缝 / 地砖缝；stagger 为奇数行错缝比例（0..1）。
 */
export function gridSeam(
  u: number,
  v: number,
  freqU: number,
  freqV: number,
  halfWidthU: number,
  halfWidthV: number,
  stagger = 0,
): number {
  // B1（E1/E2）：周期网格必须整数周期；stagger>0 时行数取偶数，保证行奇偶在 v 回绕处连续
  //   （奇数行时最后一行与首行同相 → 贴图上下拼出两行顺缝）。
  const st = clamp01(stagger);
  const fU = Math.max(1, Math.round(freqU));
  let fV = Math.max(1, Math.round(freqV));
  if (st > 0) fV = Math.max(2, 2 * Math.round(fV / 2));
  const fv = v * fV;
  const row = Math.floor(fv);
  const vFrac = fv - row;
  const seamV = 1 - smooth01(halfWidthV, halfWidthV * 2.75, Math.min(vFrac, 1 - vFrac));
  const fu = u * fU + (row & 1) * 0.5 * st;
  const uFrac = fu - Math.floor(fu);
  const seamU = 1 - smooth01(halfWidthU, halfWidthU * 2.75, Math.min(uFrac, 1 - uFrac));
  return clamp01(Math.max(seamU, seamV));
}

/**
 * 分块随机值：每格返回一个稳定的 0..1 随机数（砖块明度/色相抖动、板块差异）。
 * B1：频率取正整数，保证跨 tile 边界块 id 连续环绕。
 */
export function tileJitter(u: number, v: number, freqU: number, freqV: number, seed = 0): number {
  const fU = Math.max(1, Math.round(freqU));
  const fV = Math.max(1, Math.round(freqV));
  return clamp01(hash31(Math.floor(u * fU), Math.floor(v * fV), 0, seed));
}

/**
 * 通行磨损：低频 fbm 阈值化的磨损遮罩；intensity 越高覆盖越宽。
 * 位置相关的边缘衰减由调用方权重层负责，本算子只出噪声形状。
 */
export function trafficWear(u: number, v: number, freq: number, seed = 0, intensity = 0.4): number {
  const base = tileFbm(u * freq, v * freq, 3, 4, seed);
  const lo = 1 - clamp01(intensity) * 0.9;
  return clamp01(smooth01(lo, lo + 0.35, base));
}

/**
 * UV 边界积灰带：距贴图边缘越近越强；band 为带宽（UV 0..0.5），falloff 为衰减指数。
 */
export function edgeGrime(u: number, v: number, band: number, falloff = 1.6): number {
  const d = Math.min(u, 1 - u, v, 1 - v);
  const t = clamp01(1 - d / Math.max(1e-4, band));
  return clamp01(Math.pow(t, falloff));
}

/**
 * 潮湿斑块：fbm 阈值化出低洼积水/潮斑 mask；coverage 越高湿区面积越大。
 */
export function wetness(u: number, v: number, freq: number, seed = 0, coverage = 0.2): number {
  const base = tileFbm(u * freq, v * freq, 3, 4, seed);
  const lo = 0.5 + (0.5 - clamp01(coverage)) * 0.6;
  return clamp01(smooth01(lo, lo + 0.08, base));
}
