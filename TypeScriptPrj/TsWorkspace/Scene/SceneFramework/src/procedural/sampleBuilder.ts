/**
 * 通道合成器：在 `sampleProfile` 打底样本之上，按 mask 逐通道微调。
 *
 * 预设闭包原本重复手写"shade 提亮/压暗 → mixN 叠色 → height 加权 →
 * rough/metal/ao 混合"样板；这里把单层内的通道微调收敛成一份声明式编辑，
 * 多层叠加（锈层/尘层/扣件层）仍走 `layers.ts` 的 `blendLayers`。
 *
 * 纯函数：不依赖 Canvas/THREE/DOM，同输入同位置逐位一致。
 */

import { clamp01, mixN } from "./noise.js";
import type { SurfaceSample } from "./surface.js";
import type { Rgb } from "./params.js";

/** 单层内对打底样本的通道编辑声明。所有权重 0..1。 */
export interface ChannelEdits {
  /** 叠到底色的目标色（与 albedo 按 colorMask 混合）。 */
  tint?: Rgb;
  /** 叠色权重 0..1；缺省 0。 */
  colorMask?: number;
  /** 整体明暗倍率（在叠色后作用于 RGB）；缺省 1。 */
  shade?: number;
  /** 粗糙度目标值。 */
  roughTarget?: number;
  /** 粗糙度混合权重 0..1。 */
  roughMask?: number;
  /** 粗糙度相对增减量（叠加到打底/混合后的 roughness）。 */
  roughAdd?: number;
  /** 金属度乘子（随覆盖 mask 下降）；如 0.85*(1-rust)。 */
  metalFactor?: number;
  /** 金属度直接赋值；给出则覆盖 metalFactor。 */
  metal?: number;
  /** AO 增减量（可正可负，夹到 0..1）。 */
  aoDelta?: number;
  /** AO 直接赋值；给出则覆盖 aoDelta。 */
  ao?: number;
  /** AO 目标值 + 遮罩（显式 mask 时按遮罩混入打底 AO）。 */
  aoTarget?: number;
  /** AO 目标值的混合权重 0..1；缺省 0。 */
  aoMask?: number;
  /** 高度增量（按 heightAddMask 缩放后叠加到打底高度）。 */
  heightAdd?: number;
  /** 高度增量的权重 0..1（缺省 1）。 */
  heightAddMask?: number;
  /** 高度直接赋值；给出则覆盖 heightAdd。 */
  height?: number;
  /** 已在闭包内自行合成的最终 RGB；给出则跳过 tint/shade 叠色，直接采用。 */
  rawColor?: Rgb;
}

/** 一段叠色：目标色按权重混入当前 RGB。 */
export interface TintStep {
  readonly tint: Rgb;
  readonly mask: number;
}

/**
 * 在打底样本上应用一组通道编辑，返回新的 `SurfaceSample`。
 * 未声明的通道保持打底值；所有输出夹到 0..1。
 */
export function composeSample(base: SurfaceSample, edits: ChannelEdits): SurfaceSample {
  const colorMask = clamp01(edits.colorMask ?? 0);
  const shade = edits.shade ?? 1;

  let r: number;
  let g: number;
  let b: number;
  if (edits.rawColor) {
    [r, g, b] = edits.rawColor;
  } else {
    r = base.r;
    g = base.g;
    b = base.b;
    if (edits.tint && colorMask > 0) {
      r = mixN(r, edits.tint[0], colorMask);
      g = mixN(g, edits.tint[1], colorMask);
      b = mixN(b, edits.tint[2], colorMask);
    }
    r = clamp01(r * shade);
    g = clamp01(g * shade);
    b = clamp01(b * shade);
  }

  let rough = base.rough;
  if (edits.roughTarget !== undefined && edits.roughMask !== undefined) {
    rough = mixN(rough, edits.roughTarget, clamp01(edits.roughMask));
  }
  if (edits.roughAdd !== undefined) rough = clamp01(rough + edits.roughAdd);

  const metal =
    edits.metal !== undefined
      ? clamp01(edits.metal)
      : edits.metalFactor !== undefined
        ? clamp01(base.metal * edits.metalFactor)
        : base.metal;
  const ao =
    edits.ao !== undefined
      ? clamp01(edits.ao)
      : edits.aoTarget !== undefined
        ? clamp01(mixN(base.ao, edits.aoTarget, clamp01(edits.aoMask ?? 0)) + (edits.aoDelta ?? 0))
        : clamp01(base.ao + (edits.aoDelta ?? 0));
  const height =
    edits.height !== undefined
      ? clamp01(edits.height)
      : clamp01(base.height + (edits.heightAdd ?? 0) * (edits.heightAddMask ?? 1));

  return { r, g, b, height, rough, metal, ao };
}

/** 顺序叠加多段叠色（每段把目标色按 mask 混入当前 RGB），返回新的 RGB 三元组。 */
export function applyTints(rgb: Rgb, steps: readonly TintStep[]): Rgb {
  let [r, g, b] = rgb;
  for (const step of steps) {
    const mask = clamp01(step.mask);
    if (mask <= 0) continue;
    r = mixN(r, step.tint[0], mask);
    g = mixN(g, step.tint[1], mask);
    b = mixN(b, step.tint[2], mask);
  }
  return [r, g, b];
}

/**
 * 锈层片段：返回锈色三段（R/G/B 各自在两档锈色间插值）与粗糙度目标值。
 * 基准金属度由各预设的 profile 决定，片段不写死乘子。
 */
export interface RustLayer {
  readonly tint: Rgb;
  readonly rough: number;
}

export function rustLayer(grain: number): RustLayer {
  return {
    tint: [mixN(0.18, 0.45, grain), mixN(0.1, 0.22, grain), mixN(0.06, 0.1, grain)],
    rough: 0.92,
  };
}

/**
 * 直接构造一个完整样本（用于不依赖打底剖面的算子型预设）。
 * 各通道缺省 0.5 / 中性值；输出夹到 0..1。
 */
export function makeSample(parts: Partial<SurfaceSample>): SurfaceSample {
  return {
    r: clamp01(parts.r ?? 0),
    g: clamp01(parts.g ?? 0),
    b: clamp01(parts.b ?? 0),
    height: clamp01(parts.height ?? 0.5),
    rough: clamp01(parts.rough ?? 0.5),
    metal: clamp01(parts.metal ?? 0),
    ao: clamp01(parts.ao ?? 1),
  };
}
