/**
 * 高度场（高度/深度场）描述符与求值 —— 引擎无关纯计算。
 *
 * 同一份描述符有两个消费点：
 * - 贴图链路：采样值写入 `SurfaceSample.height`，由法线烘焙算子求梯度；
 * - 几何置换链路：直接作为 `HeightSampler` 喂给 `computeDisplacement`。
 *
 * 纪律：
 * - 描述符只含类型名、参数、seed、数组对象，可 JSON 往返；不内联函数；
 * - 输出恒为 0..1；非法幅值/基线/mask 收敛到确定兜底；
 * - 周期噪声保证平铺无缝；几何置换的米制振幅由调用方 `DisplaceOptions.amplitude` 控制，
 *   与本文件的相对视觉幅值解耦。
 */

import { clamp01, smooth01, tileFbm, voronoi2 } from "./noise.js";
import { clamp, lerp, uvEdgeFade } from "../math/num.js";
import type { HeightSampler } from "../geometry/displace.js";
import { resolveNoiseDomain, sampleNoise, type NoiseDomainDecl } from "./noiseDomain.js";
import { readWoodFieldOptions, woodFieldSignal, woodSpeciesOf } from "./fields/grainField.js";

/** 高度场基底来源类型。 */
export type HeightSource = "noise" | "feature" | "bitmap" | "constant" | "compose";

/** 特征信号类型；与 `features.ts` 算子表对齐。 */
export type HeightFeatureType =
  | "ribbing"
  | "scratchLines"
  | "weavePoint"
  | "growthRings"
  | "woodField"
  | "crackBand"
  | "plankSeam"
  | "blotchMask"
  | "cellSpots"
  | "anisotropicFbm";

/** 特征叠加项：一个结构信号按权重混入高度场。 */
export interface HeightFeatureDecl {
  readonly type: HeightFeatureType;
  readonly params?: Record<string, unknown>;
  /** 混入权重 0..1；缺省 1。 */
  readonly weight?: number;
}

/** 场遮罩：边缘衰减 / 区域裁剪 / 斑块阈值。 */
export interface HeightMaskDecl {
  readonly type: "edgeFade" | "region" | "blotch" | "none";
  /** edgeFade：UV 边缘衰减宽度 0..0.5；region：[u0,u1,v0,v1]；blotch：噪声尺度。 */
  readonly width?: number;
  readonly region?: readonly [number, number, number, number];
  readonly scale?: number;
  readonly lo?: number;
  readonly hi?: number;
  readonly seed?: number;
}

/** 混合方式：特征/遮罩与基底的合并规则。 */
export type HeightBlend = "add" | "multiply" | "min" | "max";

/** 位图高度场参数：行主序灰度 0..1。 */
export interface HeightBitmapParams {
  readonly pixels: readonly number[];
  readonly width: number;
  readonly height: number;
  readonly wrap?: "clamp" | "repeat" | "mirror";
}

/** 高度场描述符：贴图与几何置换共用。 */
export interface HeightFieldDecl {
  readonly source?: HeightSource;
  /** 基底噪声域；source=noise/compose 时使用。 */
  readonly noise?: NoiseDomainDecl;
  /** 基底常数（source=constant）；0..1。 */
  readonly constant?: number;
  /** 叠加结构特征。 */
  readonly features?: readonly HeightFeatureDecl[];
  /** 位图参数（source=bitmap）。 */
  readonly bitmap?: HeightBitmapParams;
  /** 高度基线 0..1；缺省 0.5。 */
  readonly baseline?: number;
  /** 相对起伏幅值 0..1；峰谷总高 ≈ 2×amplitude；缺省 0.25。 */
  readonly amplitude?: number;
  /** 场遮罩。 */
  readonly mask?: HeightMaskDecl;
  /** 混合方式；缺省 add。 */
  readonly blend?: HeightBlend;
  /** 输出 clamp 区间 [lo, hi]；缺省 [0,1]。 */
  readonly clamp?: readonly [number, number];
  /** 常数基底（source=constant）的兜底值。 */
  readonly seed?: number;
}

/** 解析后的高度场参数；所有越界值已收敛。 */
export interface ResolvedHeightField {
  readonly source: HeightSource;
  readonly constant: number;
  readonly features: readonly HeightFeatureDecl[];
  readonly baseline: number;
  readonly amplitude: number;
  readonly mask: HeightMaskDecl | undefined;
  readonly blend: HeightBlend;
  readonly clampLo: number;
  readonly clampHi: number;
  readonly bitmap: HeightBitmapParams | undefined;
  readonly seed: number;
}

function finite(value: unknown, fallback: number, min: number, max: number): number {
  if (typeof value !== "number" || !Number.isFinite(value)) return fallback;
  return Math.min(max, Math.max(min, value));
}

function readFeatureParams(feature: HeightFeatureDecl): Record<string, unknown> {
  return feature.params ?? {};
}

/** 解析高度场描述符；非法输入不抛 NaN，统一夹到确定区间。 */
export function resolveHeightField(decl: HeightFieldDecl | undefined): ResolvedHeightField {
  const d = decl ?? {};
  const source: HeightSource =
    d.source === "feature" || d.source === "bitmap" || d.source === "constant" || d.source === "compose"
      ? d.source
      : "noise";
  const clampRange = Array.isArray(d.clamp) && d.clamp.length === 2 ? d.clamp : [0, 1];
  const rawLo = finite(clampRange[0], 0, 0, 1);
  const rawHi = finite(clampRange[1], 1, 0, 1);
  const clampLo = Math.min(rawLo, rawHi);
  const clampHi = Math.max(rawLo, rawHi);
  const blend: HeightBlend =
    d.blend === "multiply" || d.blend === "min" || d.blend === "max" ? d.blend : "add";

  let bitmap: HeightBitmapParams | undefined;
  if (source === "bitmap") {
    const b = d.bitmap;
    if (
      b &&
      Array.isArray(b.pixels) &&
      typeof b.width === "number" &&
      Number.isInteger(b.width) &&
      b.width > 0 &&
      typeof b.height === "number" &&
      Number.isInteger(b.height) &&
      b.height > 0 &&
      b.pixels.length === b.width * b.height
    ) {
      bitmap = b;
    }
  }

  return {
    source,
    constant: finite(d.constant, 0.5, 0, 1),
    features: d.features ?? [],
    baseline: finite(d.baseline, 0.5, 0, 1),
    amplitude: finite(d.amplitude, 0.25, 0, 1),
    mask: d.mask,
    blend,
    clampLo,
    clampHi,
    bitmap,
    seed: typeof d.seed === "number" && Number.isFinite(d.seed) ? d.seed : 0,
  };
}

function featureScalar(type: HeightFeatureType, params: Record<string, unknown>, u: number, v: number): number {
  switch (type) {
    case "ribbing": {
      const pitch = finite(params.pitch, 8, 1, 128);
      return 0.5 + 0.5 * Math.cos(u * pitch * Math.PI * 2);
    }
    case "scratchLines": {
      const freq = finite(params.freq, 24, 1, 512);
      const threshold = finite(params.threshold, 0.55, 0, 1);
      const soft = finite(params.soft, 0.15, 0.01, 1);
      const seed = typeof params.seed === "number" ? params.seed : 0;
      // 与 features.ts 同语义：v 高频、u 低频阈值化。
      const line = tileFbm(u * 2, v * freq, Math.max(1, Math.min(freq, 8)), 3, seed);
      return smooth01(threshold, Math.min(1, threshold + soft), line);
    }
    case "weavePoint": {
      const weave = finite(params.weave, 40, 1, 256);
      const cross = finite(params.cross, 0.08, 0.01, 1);
      const warp = tileFbm(u * weave, v * weave * cross, Math.max(1, Math.min(weave, 8)), 2);
      const weft = tileFbm(u * weave * cross, v * weave, Math.max(1, Math.min(weave, 8)), 2);
      return clamp01((warp + weft) * 0.5);
    }
    case "growthRings": {
      const rings = finite(params.rings, 8, 1, 64);
      const warp = finite(params.warp ?? u, 0, 0, 1);
      const fine = finite(params.fine ?? v, 0, 0, 1);
      const fineWeight = finite(params.fineWeight, 0.25, 0, 1);
      return 0.5 + 0.5 * Math.sin((warp * rings + fine * fineWeight) * Math.PI * 2);
    }
    case "woodField": {
      // 与 presets/wood.ts 同一份方向场（fields/grainField.ts）。
      const speciesName = typeof params.species === "string" && params.species.length > 0 ? params.species : "hinoki";
      const opts = readWoodFieldOptions(woodSpeciesOf(speciesName), {
        ...params,
        ...(typeof params.seed === "number" ? {} : { seed: 0 }),
      });
      return woodFieldSignal(u, v, opts);
    }
    case "crackBand": {
      const scale = finite(params.scale, 6, 1, 64);
      const width = finite(params.width, 0.02, 0.001, 0.2);
      const seed = typeof params.seed === "number" ? params.seed : 0;
      const band = Math.abs(tileFbm(u, v, scale, 5, seed) - 0.5);
      return 1 - smooth01(0, width, band);
    }
    case "plankSeam": {
      const boards = Math.round(finite(params.boards, 6, 1, 64));
      const halfWidth = finite(params.halfWidth, 0.02, 0.001, 0.2);
      const fv = v * boards;
      const frac = fv - Math.floor(fv);
      const seamD = Math.min(frac, 1 - frac);
      return 1 - smooth01(halfWidth, halfWidth * 2.75, seamD);
    }
    case "blotchMask": {
      const scale = finite(params.scale, 4, 1, 64);
      const lo = finite(params.lo, 0.45, 0, 1);
      const hi = finite(params.hi, 0.85, lo, 1);
      const seed = typeof params.seed === "number" ? params.seed : 0;
      return smooth01(lo, hi, tileFbm(u * scale, v * scale, 3, 4, seed));
    }
    case "cellSpots": {
      const freq = finite(params.freq, 34, 1, 256);
      const cover = finite(params.cover, 0.55, 0, 1);
      const radius = finite(params.radius, 0.5, 0.01, 1);
      // 与 features.ts 同口径：3×3 邻格取最大，接缝不断。
      let acc = 0;
      for (let oy = -1; oy <= 1; oy++) {
        for (let ox = -1; ox <= 1; ox++) {
          const cx = Math.floor(u * freq) + ox;
          const cy = Math.floor(v * freq) + oy;
          const hx = ((cx * 374761393 + cy * 668265263) >>> 0) / 4294967296;
          if (hx > cover) continue;
          const jx = (((cx + 17) * 2246822519) >>> 0) / 4294967296;
          const jy = (((cy + 31) * 3266489917) >>> 0) / 4294967296;
          const dx = u * freq - (cx + 0.5 + (jx - 0.5) * 0.7);
          const dy = v * freq - (cy + 0.5 + (jy - 0.5) * 0.7);
          const d = Math.hypot(dx, dy);
          acc = Math.max(acc, 1 - smooth01(radius * 0.55, radius, d));
        }
      }
      return clamp01(acc);
    }
    case "anisotropicFbm": {
      const freqU = finite(params.freqU, 1.5, 0.01, 256);
      const freqV = finite(params.freqV, 18, 0.01, 256);
      const octaves = Math.round(finite(params.octaves, 3, 1, 6));
      const seed = typeof params.seed === "number" ? params.seed : 0;
      return tileFbm(u * freqU, v * freqV, Math.max(1, Math.min(freqU, freqV)), octaves, seed);
    }
    default:
      return 0.5;
  }
}

function maskWeight(mask: HeightMaskDecl | undefined, u: number, v: number): number {
  if (!mask) return 1;
  switch (mask.type) {
    case "none":
      return 1;
    case "edgeFade":
      return uvEdgeFade(u, v, finite(mask.width, 0, 0, 0.5));
    case "region": {
      const r = mask.region;
      if (!r || r.length !== 4) return 1;
      const inside = u >= r[0] && u <= r[1] && v >= r[2] && v <= r[3];
      return inside ? 1 : 0;
    }
    case "blotch": {
      const scale = finite(mask.scale, 4, 1, 64);
      const lo = finite(mask.lo, 0.4, 0, 1);
      const hi = finite(mask.hi, 0.8, lo, 1);
      const seed = typeof mask.seed === "number" ? mask.seed : 0;
      return smooth01(lo, hi, tileFbm(u * scale, v * scale, 3, 4, seed));
    }
    default:
      return 1;
  }
}

function bitmapSample(bitmap: HeightBitmapParams, u: number, v: number): number {
  const wrap = bitmap.wrap ?? "clamp";
  let x = u;
  let y = v;
  if (wrap === "repeat") {
    x = x - Math.floor(x);
    y = y - Math.floor(y);
  } else if (wrap === "mirror") {
    const px = Math.abs(x) % 2;
    const py = Math.abs(y) % 2;
    x = px > 1 ? 2 - px : px;
    y = py > 1 ? 2 - py : py;
  } else {
    x = clamp01(x);
    y = clamp01(y);
  }
  const ix = Math.min(bitmap.width - 1, Math.floor(x * bitmap.width));
  const iy = Math.min(bitmap.height - 1, Math.floor(y * bitmap.height));
  const value = bitmap.pixels[iy * bitmap.width + ix];
  return typeof value === "number" && Number.isFinite(value) ? clamp01(value) : 0.5;
}

function blendValue(a: number, b: number, blend: HeightBlend): number {
  switch (blend) {
    case "multiply":
      return a * b;
    case "min":
      return Math.min(a, b);
    case "max":
      return Math.max(a, b);
    default:
      return clamp01(a + b);
  }
}

/**
 * 把高度场描述符解析成采样器。
 * 返回 `(u, v) => 0..1`，同时满足框架 `HeightSampler` 签名；几何置换可直接复用。
 */
export function resolveHeightSampler(decl: HeightFieldDecl | undefined): HeightSampler {
  const field = resolveHeightField(decl);
  const noise = resolveNoiseDomain(decl?.noise);

  return (u: number, v: number): number => {
    let base: number;
    switch (field.source) {
      case "constant":
        base = field.constant;
        break;
      case "bitmap":
        base = field.bitmap ? bitmapSample(field.bitmap, u, v) : 0.5;
        break;
      case "feature":
        base = 0.5;
        break;
      case "noise":
      case "compose":
      default:
        base = sampleNoise(noise, u, v);
        break;
    }

    let height = base;
    for (const feature of field.features) {
      const weight = finite(feature.weight, 1, 0, 1);
      const scalar = featureScalar(feature.type, readFeatureParams(feature), u, v);
      const mixed = blendValue(height, scalar, field.blend);
      height = lerp(height, mixed, weight);
    }

    const mask = maskWeight(field.mask, u, v);
    // 遮罩先把 relief 权重压到基线中性面：未命中处 relief=0.5，幅值不向外顶；
    // 再按基线展开，边界不会留下硬切条或向外翘边。
    const relief = clamp((height - field.baseline) / Math.max(1 - field.baseline, 1e-6), 0, 1);
    const maskedRelief = lerp(0.5, relief, mask);
    const shaped = field.baseline + (maskedRelief - 0.5) * 2 * field.amplitude;
    return clamp(shaped, field.clampLo, field.clampHi);
  };
}

/** 便捷采样：直接对描述符求值一次，供图层树/测试使用。 */
export function sampleHeightField(decl: HeightFieldDecl | undefined, u: number, v: number): number {
  return resolveHeightSampler(decl)(u, v);
}

/** 保留 voronoi 域入口，供图层树直接取胞元距离。 */
export function spotDistance(u: number, v: number, scale: number, seed = 0, jitter = 0.75): number {
  return voronoi2(u * scale, v * scale, 0, seed, jitter).f1;
}
