/**
 * 贴图通道管线与质量指标 —— 引擎无关纯计算。
 *
 * 在现有 `bakeMapPixels`（albedo/normal/ORM）之上补：
 * - 可选高度/深度灰度通道（R=height，G=坡度，B=AO）；
 * - 确定性质量指标（法线能量、高度有效范围、零法线占比、ORM 区间、接缝一致性）。
 *
 * 不创建 Canvas/THREE/DOM；输出字节与指标均可在 Node 单测中复核。
 */

import { clamp01, toSRGB } from "./noise.js";
import { bakeMapPixels, bumpSlopeScale, type MetricBumpDecl, type SurfaceSample } from "./surface.js";

/** 通道开关：与配方 `channels` 声明对齐。 */
export interface SurfaceChannelsDecl {
  readonly albedo?: boolean;
  readonly normal?: boolean;
  readonly orm?: boolean;
  readonly depth?: boolean;
}

/** 烘焙产物：在旧三通道基础上可选 depth 灰度图。 */
export interface BakedTexture extends ReturnType<typeof bakeMapPixels> {
  depth: Uint8ClampedArray | null;
}

/** 贴图质量门禁指标。 */
export interface TextureQualityReport {
  /** 法线偏离 Z 轴的平均能量 0..1。 */
  normalEnergy: number;
  /** 高度有效范围 max-min；0 表示高度场为常数。 */
  heightRange: number;
  /** 近似平法线（nz≈1）像素占比 0..1。 */
  flatNormalRatio: number;
  /** 粗糙度均值。 */
  roughMean: number;
  /** 金属度均值。 */
  metalMean: number;
  /** AO 均值。 */
  aoMean: number;
  /** 平铺接缝左右/上下边界法线差（0..1，越小越无缝）。 */
  seamNormalDelta: number;
  /** 高度缓冲 min/max 供门禁告警。 */
  heightMin: number;
  heightMax: number;
}

const DEFAULT_CHANNELS: Required<SurfaceChannelsDecl> = {
  albedo: true,
  normal: true,
  orm: true,
  depth: false,
};

/** 解析通道开关；未声明项默认开启 albedo/normal/orm。 */
export function resolveChannels(channels: SurfaceChannelsDecl | undefined): Required<SurfaceChannelsDecl> {
  return {
    albedo: channels?.albedo ?? true,
    normal: channels?.normal ?? true,
    orm: channels?.orm ?? true,
    depth: channels?.depth ?? false,
  };
}

/** 采样高度缓冲；供深度通道与质量指标复用。 */
function sampleHeightBuffer(
  size: number,
  sample: (u: number, v: number) => SurfaceSample,
): { height: Float32Array; rough: Float32Array; metal: Float32Array; ao: Float32Array } {
  const count = size * size;
  const height = new Float32Array(count);
  const rough = new Float32Array(count);
  const metal = new Float32Array(count);
  const ao = new Float32Array(count);
  for (let y = 0; y < size; y++) {
    for (let x = 0; x < size; x++) {
      const s = sample((x + 0.5) / size, 1 - (y + 0.5) / size);
      const i = y * size + x;
      height[i] = clamp01(s.height);
      rough[i] = clamp01(s.rough);
      metal[i] = clamp01(s.metal);
      ao[i] = clamp01(s.ao);
    }
  }
  return { height, rough, metal, ao };
}

/**
 * 深度/高度灰度通道：
 * R = height（0.5 中性面）；G = 坡度幅值（可选，供预览识别陡坡）；B = AO。
 * 分辨率与 albedo/normal 一致；不做 sRGB 编码（线性高度场）。
 */
export function bakeDepthPixels(
  size: number,
  height: Float32Array,
  ao: Float32Array,
  slopeScale: number,
): Uint8ClampedArray {
  const count = size * size;
  const depth = new Uint8ClampedArray(count * 4);
  for (let y = 0; y < size; y++) {
    for (let x = 0; x < size; x++) {
      const xm = Math.max(0, x - 1);
      const xp = Math.min(size - 1, x + 1);
      const ym = Math.max(0, y - 1);
      const yp = Math.min(size - 1, y + 1);
      const dx = height[y * size + xp] - height[y * size + xm];
      const dy = height[yp * size + x] - height[ym * size + x];
      const slope = Math.min(1, Math.hypot(dx * slopeScale, dy * slopeScale));
      const i = y * size + x;
      depth[i * 4] = height[i] * 255;
      depth[i * 4 + 1] = slope * 255;
      depth[i * 4 + 2] = ao[i] * 255;
      depth[i * 4 + 3] = 255;
    }
  }
  return depth;
}

/** 计算贴图质量指标；输入为烘焙前高度缓冲与法线像素。 */
export function measureTextureQuality(
  size: number,
  height: Float32Array,
  rough: Float32Array,
  metal: Float32Array,
  ao: Float32Array,
  normal: Uint8ClampedArray,
  wrapNormals: boolean,
): TextureQualityReport {
  const count = size * size;
  let normalEnergy = 0;
  let flat = 0;
  let roughSum = 0;
  let metalSum = 0;
  let aoSum = 0;
  let heightMin = 1;
  let heightMax = 0;

  for (let i = 0; i < count; i++) {
    const h = height[i];
    heightMin = Math.min(heightMin, h);
    heightMax = Math.max(heightMax, h);
    roughSum += rough[i];
    metalSum += metal[i];
    aoSum += ao[i];

    const nx = (normal[i * 4] / 255) * 2 - 1;
    const ny = (normal[i * 4 + 1] / 255) * 2 - 1;
    const nz = (normal[i * 4 + 2] / 255) * 2 - 1;
    normalEnergy += Math.hypot(nx, ny);
    if (nz > 0.999) flat += 1;
  }

  // 接缝一致性：左右/上下边界法线分量差均值。平铺材质应接近 0。
  let seamDelta = 0;
  let seamSamples = 0;
  if (size > 1) {
    for (let y = 0; y < size; y++) {
      const left = y * size;
      const right = y * size + size - 1;
      seamDelta += Math.abs(normal[left * 4] - normal[right * 4]);
      seamDelta += Math.abs(normal[left * 4 + 1] - normal[right * 4 + 1]);
      seamSamples += 2;
    }
    for (let x = 0; x < size; x++) {
      const top = x;
      const bottom = (size - 1) * size + x;
      seamDelta += Math.abs(normal[top * 4] - normal[bottom * 4]);
      seamDelta += Math.abs(normal[top * 4 + 1] - normal[bottom * 4 + 1]);
      seamSamples += 2;
    }
  }
  // 非平铺模式下边界 clamp 不要求无缝，接缝指标只在 wrapNormals 时纳入门禁告警。
  const seamNormalDelta = wrapNormals && seamSamples > 0 ? seamDelta / seamSamples / 255 : 0;

  return {
    normalEnergy: normalEnergy / count,
    heightRange: heightMax - heightMin,
    flatNormalRatio: flat / count,
    roughMean: roughSum / count,
    metalMean: metalSum / count,
    aoMean: aoSum / count,
    seamNormalDelta,
    heightMin,
    heightMax,
  };
}

/**
 * 统一贴图烘焙入口：按通道开关产出 albedo/normal/ORM/可选 depth。
 *
 * 兼容旧 `bakeMapPixels` 调用：默认三通道不变；`channels.depth=true` 时附加灰度深度图。
 */
export function bakeTexture(
  size: number,
  sample: (u: number, v: number) => SurfaceSample,
  wrapNormals = false,
  normalStrength = 1,
  channels?: SurfaceChannelsDecl,
  bump?: MetricBumpDecl,
): BakedTexture {
  const active = resolveChannels(channels);
  const baked = bakeMapPixels(size, sample, wrapNormals, normalStrength, bump);
  const { height, rough, metal, ao } = sampleHeightBuffer(size, sample);

  let depth: Uint8ClampedArray | null = null;
  if (active.depth) {
    const slopeScale = bumpSlopeScale(size, normalStrength, bump);
    depth = bakeDepthPixels(size, height, ao, slopeScale);
  }

  // 旧产物字段保持原名；未启用通道时调用方不得消费对应数组。
  return { ...baked, depth };
}

/** 便捷：从烘焙产物与采样缓冲算质量报告。 */
export function textureQuality(
  size: number,
  sample: (u: number, v: number) => SurfaceSample,
  normal: Uint8ClampedArray,
  wrapNormals: boolean,
): TextureQualityReport {
  const { height, rough, metal, ao } = sampleHeightBuffer(size, sample);
  return measureTextureQuality(size, height, rough, metal, ao, normal, wrapNormals);
}

// 保留 toSRGB 引用：后续 albedo 通道开关扩展时复用，避免未使用导入。
void toSRGB;
