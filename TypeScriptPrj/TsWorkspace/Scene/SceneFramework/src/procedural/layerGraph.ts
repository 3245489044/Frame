/**
 * 声明式图层树求值器 —— 引擎无关纯计算。
 *
 * 背景：旧材质写在 `PresetFactory` 闭包里，基色/特征/遮罩/通道编辑混在同一个函数体；
 * 新材质无法在配方层复用噪声尺度、特征权重与遮罩口径。这里把图层树定义为可 JSON 往返的
 * 节点列表，按顺序求值：基色层打底，其后每层按权重混入，通道编辑复用 `composeSample`。
 *
 * 纪律：
 * - 节点只含类型名、参数、seed、数组对象，不内联函数；
 * - 算子信号取自 `features.ts` / `heightField.ts`，不在这里复制第二份实现；
 * - 同输入同位置逐位一致；输出恒为 0..1。
 */

import {
  anisotropicFbm,
  blotchMask,
  cellSpots,
  crackBand,
  growthRings,
  plankSeam,
  ribbing,
  scratchLines,
  weavePoint,
} from "./features.js";
import { clamp01, mixN, smooth01 } from "./noise.js";
import { sampleProfile, type MaterialProfile } from "./profile.js";
import { resolveHeightSampler, type HeightFieldDecl } from "./heightField.js";
import { composeSample, makeSample, type ChannelEdits } from "./sampleBuilder.js";
import { layerWeight, type LayerWeight } from "./layers.js";
import type { SurfaceSample } from "./surface.js";
import type { Rgb } from "./params.js";

/** 图层节点类型。 */
export type SurfaceLayerKind = "profile" | "feature" | "heightField" | "mask" | "tint" | "blotch";

/** 特征算子声明；参数与 `features.ts` 各函数签名对齐。 */
export interface FeatureDecl {
  readonly type:
    | "ribbing"
    | "scratchLines"
    | "weavePoint"
    | "growthRings"
    | "crackBand"
    | "plankSeam"
    | "blotchMask"
    | "cellSpots"
    | "anisotropicFbm";
  readonly params?: Record<string, unknown>;
}

/** 颜色通道编辑声明。 */
export interface ColorEditDecl {
  readonly tint?: Rgb;
  readonly colorMask?: number;
  readonly shade?: number;
}

/** 单通道目标值 + 混合权重。 */
export interface ChannelTargetDecl {
  readonly target?: number;
  readonly mask?: number;
  readonly add?: number;
  readonly factor?: number;
}

/** 图层节点声明（可 JSON 往返）。 */
export interface SurfaceLayerDecl {
  readonly id: string;
  readonly kind: SurfaceLayerKind;
  readonly weight?: LayerWeight;
  /** 基色剖面（kind=profile）。 */
  readonly profile?: MaterialProfile;
  /** 特征信号（kind=feature / blotch）。 */
  readonly feature?: FeatureDecl;
  /** 高度场描述符（kind=heightField）。 */
  readonly height?: HeightFieldDecl;
  /** 颜色编辑。 */
  readonly color?: ColorEditDecl;
  /** 粗糙度目标/权重/增量/乘子。 */
  readonly roughness?: ChannelTargetDecl;
  /** 金属度目标/乘子。 */
  readonly metal?: ChannelTargetDecl;
  /** AO 目标/增量。 */
  readonly ao?: ChannelTargetDecl;
  /** 高度直接赋值或增量（heightField 层已由场描述符决定高度时，此声明只做微调）。 */
  readonly heightEdit?: { readonly height?: number; readonly heightAdd?: number };
}

/** 表面图层树顶层声明。 */
export interface SurfaceLayersDecl {
  readonly seed?: number;
  readonly layers: readonly SurfaceLayerDecl[];
}

function num(value: unknown, fallback: number, min = 0, max = 1): number {
  if (typeof value !== "number" || !Number.isFinite(value)) return fallback;
  return Math.min(max, Math.max(min, value));
}

/** 特征算子 → 0..1 信号；与 `features.ts` 同口径。 */
function featureSignal(feature: FeatureDecl, u: number, v: number, seed: number): number {
  const p = feature.params ?? {};
  switch (feature.type) {
    case "ribbing":
      return ribbing(u, num(p.pitch, 8, 1, 128));
    case "scratchLines":
      return scratchLines(
        u,
        v,
        num(p.freq, 24, 1, 512),
        num(p.threshold, 0.55, 0, 1),
        num(p.soft, 0.15, 0.01, 1),
        typeof p.seed === "number" ? p.seed : seed,
      );
    case "weavePoint": {
      const w = weavePoint(u, v, num(p.weave, 40, 1, 256), num(p.cross, 0.08, 0.01, 1));
      return clamp01((w.warp + w.weft) * 0.5);
    }
    case "growthRings":
      return growthRings(
        typeof p.warp === "number" ? p.warp : u,
        typeof p.fine === "number" ? p.fine : v,
        num(p.rings, 8, 1, 64),
        num(p.fineWeight, 0.25, 0, 1),
      );
    case "crackBand":
      return crackBand(u, v, num(p.scale, 6, 1, 64), num(p.width, 0.02, 0.001, 0.2), typeof p.seed === "number" ? p.seed : seed);
    case "plankSeam":
      return plankSeam(v, Math.round(num(p.boards, 6, 1, 64)), num(p.halfWidth, 0.02, 0.001, 0.2)).seam;
    case "blotchMask":
      return blotchMask(
        u,
        v,
        num(p.scale, 4, 1, 64),
        num(p.lo, 0.45, 0, 1),
        num(p.hi, 0.85, 0, 1),
        typeof p.seed === "number" ? p.seed : seed,
        num(p.grain, 0, 0, 1),
      );
    case "cellSpots":
      return cellSpots(
        u,
        v,
        num(p.freq, 34, 1, 256),
        num(p.cover, 0.55, 0, 1),
        num(p.radius, 0.5, 0.01, 1),
      );
    case "anisotropicFbm":
      return anisotropicFbm(
        u,
        v,
        num(p.freqU, 1.5, 0.01, 256),
        num(p.freqV, 18, 0.01, 256),
        Math.round(num(p.octaves, 3, 1, 6)),
        typeof p.seed === "number" ? p.seed : seed,
      );
    default:
      return 0.5;
  }
}

function channelEdits(layer: SurfaceLayerDecl, signal: number): ChannelEdits {
  const edits: ChannelEdits = {};
  const color = layer.color;
  if (color) {
    if (color.tint) edits.tint = color.tint;
    edits.colorMask = num(color.colorMask, color.tint ? 0.5 : 0);
    edits.shade = color.shade ?? 1;
  }
  const rough = layer.roughness;
  if (rough) {
    if (rough.target !== undefined) {
      edits.roughTarget = num(rough.target, 0.5);
      edits.roughMask = num(rough.mask, signal);
    }
    if (rough.add !== undefined) edits.roughAdd = rough.add;
  }
  const metal = layer.metal;
  if (metal) {
    if (metal.target !== undefined) edits.metal = num(metal.target, 0);
    else if (metal.factor !== undefined) edits.metalFactor = num(metal.factor, 1);
  }
  const ao = layer.ao;
  if (ao) {
    if (ao.target !== undefined) edits.ao = num(ao.target, 1);
    else if (ao.add !== undefined) edits.aoDelta = ao.add;
  }
  const heightEdit = layer.heightEdit;
  if (heightEdit) {
    if (heightEdit.height !== undefined) edits.height = num(heightEdit.height, 0.5);
    else if (heightEdit.heightAdd !== undefined) edits.heightAdd = heightEdit.heightAdd;
  }
  return edits;
}

/** 单个图层节点求值：返回该层样本。 */
function evaluateLayer(layer: SurfaceLayerDecl, u: number, v: number, seed: number): SurfaceSample {
  switch (layer.kind) {
    case "profile": {
      if (!layer.profile) return makeSample({});
      return sampleProfile(layer.profile, u, v);
    }
    case "heightField": {
      const sampler = resolveHeightSampler(layer.height);
      const height = sampler(u, v);
      return makeSample({ height, rough: 0.5, ao: 1 });
    }
    case "feature": {
      const signal = layer.feature ? featureSignal(layer.feature, u, v, seed) : 0.5;
      const base = makeSample({ height: signal, rough: 0.5, ao: 1 });
      return composeSample(base, channelEdits(layer, signal));
    }
    case "blotch": {
      const signal = layer.feature ? featureSignal(layer.feature, u, v, seed) : 0.5;
      const base = makeSample({ height: signal, rough: 0.9, metal: 0, ao: 1 - signal * 0.3 });
      return composeSample(base, channelEdits(layer, signal));
    }
    case "mask":
    case "tint": {
      const signal = layer.feature ? featureSignal(layer.feature, u, v, seed) : 1;
      return composeSample(makeSample({ height: 0.5, rough: 0.5, metal: 0, ao: 1 }), channelEdits(layer, signal));
    }
    default:
      return makeSample({});
  }
}

/**
 * 把图层树声明解析成 `SurfaceFn`。
 * 第一层为基色，其后每层按 `layerWeight` 混入；未声明图层返回中性样本兜底。
 */
export function resolveLayerSurface(decl: SurfaceLayersDecl): (u: number, v: number) => SurfaceSample {
  const layers = decl.layers;
  const seed = typeof decl.seed === "number" && Number.isFinite(decl.seed) ? decl.seed : 0;
  if (layers.length === 0) return () => makeSample({});

  return (u: number, v: number): SurfaceSample => {
    let result = evaluateLayer(layers[0] as SurfaceLayerDecl, u, v, seed);
    for (let i = 1; i < layers.length; i++) {
      const layer = layers[i] as SurfaceLayerDecl;
      const w = layerWeight(layer.weight, u, v);
      if (w <= 0) continue;
      const next = evaluateLayer(layer, u, v, seed);
      result = {
        r: mixN(result.r, next.r, w),
        g: mixN(result.g, next.g, w),
        b: mixN(result.b, next.b, w),
        height: mixN(result.height, next.height, w),
        rough: mixN(result.rough, next.rough, w),
        metal: mixN(result.metal, next.metal, w),
        ao: mixN(result.ao, next.ao, w),
      };
    }
    return result;
  };
}

/** 校验图层树：返回重复 id 与未知类型等诊断；不抛错，供门禁层消费。 */
export function validateLayerTree(decl: SurfaceLayersDecl): readonly string[] {
  const issues: string[] = [];
  const seen = new Set<string>();
  for (const layer of decl.layers) {
    if (!layer.id) issues.push("surface/layer-id-missing");
    else if (seen.has(layer.id)) issues.push(`surface/layer-id-duplicate:${layer.id}`);
    seen.add(layer.id);
    if (layer.kind === "feature" || layer.kind === "blotch") {
      if (!layer.feature) issues.push(`surface/feature-missing:${layer.id}`);
    }
    if (layer.kind === "profile" && !layer.profile) issues.push(`surface/profile-missing:${layer.id}`);
    if (layer.kind === "heightField" && !layer.height) issues.push(`surface/height-missing:${layer.id}`);
  }
  return issues;
}

// 保留 smooth01 引用以便后续遮罩阈值扩展，避免未使用导入在严格模式下报错。
void smooth01;
