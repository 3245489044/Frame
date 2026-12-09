/**
 * 表面采样与贴图烘焙。输出原始 RGBA 字节，不创建 Canvas；
 * Three 适配层用 DataTexture 消费，便于在 Node 中测试。
 */

import { clamp01, toSRGB } from "./noise.js";

/** 逐像素表面采样结果。颜色为线性空间，其余为 0..1。 */
export interface SurfaceSample {
  r: number;
  g: number;
  b: number;
  height: number;
  rough: number;
  metal: number;
  ao: number;
}

export interface BakedPixels {
  albedo: Uint8ClampedArray;
  normal: Uint8ClampedArray;
  orm: Uint8ClampedArray;
}

/**
 * 逐像素烘焙 albedo / normal / ORM；保持原采样顺序与法线方向。
 *
 * 法线强度是**分辨率无关**的：`normalStrength` 按 UV 空间真实坡度解释，
 * 内部乘 `size / 256` 归一。历史实现直接用相邻像素差当导数，导致同一份预设
 * 在 256px 与 512px 下凹凸强度差一倍——"提分辨率反而更平"就是这么来的，
 * 谁都调不出稳定手感。现在 256px 下与旧行为逐字节一致，更高分辨率只会更锐。
 *
 * @param size 边长（像素）
 * @param sample (u, v) → SurfaceSample，v 向上
 * @param wrapNormals 法线求导是否环绕（平铺贴图**必须** true，否则每块拼缝处出现一条平法线带）
 * @param normalStrength 高度导数缩放（UV 空间坡度；256px 下 8 与旧版等效）
 */
export function bakeMapPixels(
  size: number,
  sample: (u: number, v: number) => SurfaceSample,
  wrapNormals = false,
  normalStrength = 1,
): BakedPixels {
  const count = size * size;
  const height = new Float32Array(count);
  const albedo = new Uint8ClampedArray(count * 4);
  const orm = new Uint8ClampedArray(count * 4);

  for (let y = 0; y < size; y++) {
    for (let x = 0; x < size; x++) {
      const s = sample((x + 0.5) / size, 1 - (y + 0.5) / size);
      const i = y * size + x;
      height[i] = s.height;
      albedo[i * 4] = toSRGB(clamp01(s.r)) * 255;
      albedo[i * 4 + 1] = toSRGB(clamp01(s.g)) * 255;
      albedo[i * 4 + 2] = toSRGB(clamp01(s.b)) * 255;
      albedo[i * 4 + 3] = 255;
      orm[i * 4] = clamp01(s.ao) * 255;
      orm[i * 4 + 1] = clamp01(s.rough) * 255;
      orm[i * 4 + 2] = clamp01(s.metal) * 255;
      orm[i * 4 + 3] = 255;
    }
  }

  // 分辨率归一系数：基准 256px。相邻像素差 Δh ≈ (2/size)·(dh/du)，
  // 乘 size/256 之后正好还原成"与分辨率无关的坡度"，而 256px 时系数为 1（不改旧观感）。
  const slopeScale = (normalStrength * size) / 256;
  const normal = new Uint8ClampedArray(count * 4);
  for (let y = 0; y < size; y++) {
    for (let x = 0; x < size; x++) {
      const xm = wrapNormals ? (x + size - 1) % size : Math.max(0, x - 1);
      const xp = wrapNormals ? (x + 1) % size : Math.min(size - 1, x + 1);
      const ym = wrapNormals ? (y + size - 1) % size : Math.max(0, y - 1);
      const yp = wrapNormals ? (y + 1) % size : Math.min(size - 1, y + 1);
      const dx = height[y * size + xp] - height[y * size + xm];
      const dy = height[yp * size + x] - height[ym * size + x];
      // uv.v 随 canvas 行号递减，因此 ny 取 +dy
      let nx = -dx * slopeScale;
      let ny = dy * slopeScale;
      let nz = 1;
      const length = Math.hypot(nx, ny, nz) || 1;
      nx /= length;
      ny /= length;
      nz /= length;
      const i = y * size + x;
      normal[i * 4] = (nx * 0.5 + 0.5) * 255;
      normal[i * 4 + 1] = (ny * 0.5 + 0.5) * 255;
      normal[i * 4 + 2] = (nz * 0.5 + 0.5) * 255;
      normal[i * 4 + 3] = 255;
    }
  }

  return { albedo, normal, orm };
}
