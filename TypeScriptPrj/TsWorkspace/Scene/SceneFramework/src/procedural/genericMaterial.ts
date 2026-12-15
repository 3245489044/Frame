/**
 * 通用材质描述符与单一求值管线 —— 引擎无关纯计算。
 *
 * 目标：所有模型共用一份贴图逻辑，材质差异只体现在参数表上。
 * 不再为混凝土/金属/木材/织物/锈蚀各写一个闭包；模型配方只声明：
 * - 基色剖面（颜色、粗糙度、金属度、噪声尺度、磨损）；
 * - 通用效果层（噪声/结构信号 + 遮罩 + 通道编辑）；
 * - 高度场（与几何置换共用）；
 * - 通道开关与烘焙口径。
 *
 * 纪律：
 * - 描述符只含类型名、数值、数组、seed，可 JSON 往返；不内联函数；
 * - 算子信号全部取自 `features.ts` / `noiseDomain.ts`，本文件不复制第二份实现；
 * - 同参数同位置逐位一致；输出恒为 0..1。
 */

import { clamp01, mixN, smooth01, tileFbm } from "./noise.js";
import { sampleProfile, type MaterialProfile } from "./profile.js";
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
import { resolveHeightSampler, type HeightFieldDecl } from "./heightField.js";
import { resolveNoiseDomain, sampleNoise, type NoiseDomainDecl } from "./noiseDomain.js";
import { layerWeight, type LayerWeight } from "./layers.js";
import { composeSample, type ChannelEdits } from "./sampleBuilder.js";
import type { SurfaceSample } from "./surface.js";
import type { Rgb } from "./params.js";

/* ───────────────────────── 描述符类型 ───────────────────────── */

/** 通用信号算子名；新增算子只在此表登记，不改求值管线。 */
export type SignalOperator =
  | "noise"
  | "tileFbm"
  | "voronoi"
  | "ribbing"
  | "scratchLines"
  | "weavePoint"
  | "growthRings"
  | "crackBand"
  | "plankSeam"
  | "blotchMask"
  | "cellSpots"
  | "anisotropicFbm";

/** 单个信号：算子 + 参数 + 可选域描述。 */
export interface SignalDecl {
  readonly op: SignalOperator;
  readonly params?: Record<string, unknown>;
  readonly domain?: NoiseDomainDecl;
  /** 信号权重 0..1；缺省 1。 */
  readonly weight?: number;
}

/** 通道目标值编辑（粗糙度/金属度/AO）。 */
export interface ChannelTargetDecl {
  readonly target?: number;
  readonly mask?: number;
  readonly add?: number;
  readonly factor?: number;
}

/** 通用效果层：一个信号源 + 遮罩 + 通道编辑。 */
export interface MaterialLayerDecl {
  readonly id: string;
  /** 信号算子；缺省 noise 时按 domain 采样基底噪声。 */
  signal?: SignalDecl;
  /** 遮罩：区域/朝向/边缘/强度。 */
  weight?: LayerWeight;
  /** 颜色叠色与明暗。 */
  tint?: { readonly color?: Rgb; readonly mask?: number; readonly shade?: number };
  readonly roughness?: ChannelTargetDecl;
  readonly metal?: ChannelTargetDecl;
  readonly ao?: ChannelTargetDecl;
  /** 高度直接赋值或增量；未声明时高度由基底剖面/高度场决定。 */
  height?: { readonly value?: number; readonly add?: number };
}

/** 投影方式：v1 只启用 uv；triplanar 为预留接口，待 3D 噪声接入后启用。 */
export type ProjectionMode = "uv" | "triplanar";

/** 三平面投影预留参数；当前 2D 链路不消费。 */
export interface TriplanarDecl {
  /** 混合锐度 0..1；缺省 0.5。 */
  blendSharpness?: number;
  /** 米制尺度（每米噪声周期）；缺省 1。 */
  scaleMeters?: number;
}

/** 米制平铺口径：一张贴图覆盖的物理尺寸与特征米制节距。 */
export interface TilingDecl {
  /** 一块贴图对应的物理边长（米）；缺省 1（等价 UV 0..1）。 */
  tileMeters?: number;
  /** 特征米制节距（米/周期）；如肋条间距 0.24 m。 */
  pitchMeters?: number;
}

/** 通用材质描述符：模型之间只替换这一份参数。 */
export interface GenericMaterialDecl {
  /** 基色剖面；不填则用中性默认值。 */
  profile?: MaterialProfile;
  /** 通用效果层（按顺序叠加，第一层可作为基色信号层）。 */
  layers?: readonly MaterialLayerDecl[];
  /** 高度场描述符；给出则覆盖剖面高度，供贴图法线与几何置换共用。 */
  heightField?: HeightFieldDecl;
  /** 全局噪声域（缺省时各信号自带 domain 或用默认域）。 */
  domain?: NoiseDomainDecl;
  /** 米制平铺换算；缺省按 UV 0..1。 */
  tiling?: TilingDecl;
  /** 投影方式；缺省 uv。 */
  projection?: ProjectionMode;
  /** 三平面预留参数；projection=triplanar 时使用。 */
  triplanar?: TriplanarDecl;
  /** 随机种子；缺省 0。 */
  seed?: number;
}

/* ───────────────────────── 算子求值 ───────────────────────── */

function num(value: unknown, fallback: number, min = 0, max = 1): number {
  if (typeof value !== "number" || !Number.isFinite(value)) return fallback;
  return Math.min(max, Math.max(min, value));
}

/**
 * 米制周期换算：参数写米制节距（pitchMeters），算子需要 UV 周期数。
 * frequency = tileMeters / pitchMeters；缺省口径下直接返回 UV 周期数。
 */
function resolvePitch(
  signal: SignalDecl,
  tiling: TilingDecl | undefined,
  fallback: number,
): number {
  const p = signal.params ?? {};
  const pitchMeters = typeof p.pitchMeters === "number" ? p.pitchMeters : undefined;
  const tileMeters = tiling?.tileMeters ?? 1;
  if (pitchMeters !== undefined && Number.isFinite(pitchMeters) && pitchMeters > 0) {
    return num(pitchMeters <= 0 ? fallback : tileMeters / pitchMeters, fallback, 1, 512);
  }
  return num(p.pitch ?? fallback, fallback, 1, 128);
}

/** 单一算子入口：新增算子只补这里的 case，管线其余部分不动。 */
export function evaluateSignal(
  signal: SignalDecl,
  u: number,
  v: number,
  seed: number,
  tiling?: TilingDecl,
): number {
  const p = signal.params ?? {};
  const op = signal.op;
  switch (op) {
    case "noise":
    case "tileFbm":
      return sampleNoise(resolveNoiseDomain(signal.domain), u, v);
    case "voronoi":
      return sampleNoise({ ...resolveNoiseDomain(signal.domain), type: "voronoi" }, u, v);
    case "ribbing":
      return ribbing(u, resolvePitch(signal, tiling, 8));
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
      return crackBand(
        u,
        v,
        num(p.scale, 6, 1, 64),
        num(p.width, 0.02, 0.001, 0.2),
        typeof p.seed === "number" ? p.seed : seed,
      );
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

/** 层信号：支持单信号或多信号加权叠加。 */
function evaluateLayerSignal(
  layer: MaterialLayerDecl,
  u: number,
  v: number,
  seed: number,
  tiling?: TilingDecl,
): number {
  if (!layer.signal) return 0.5;
  const weight = num(layer.signal.weight, 1);
  return evaluateSignal(layer.signal, u, v, seed, tiling) * weight + 0.5 * (1 - weight);
}

/** 层通道编辑 → composeSample 声明。 */
function layerEdits(layer: MaterialLayerDecl, signal: number): ChannelEdits {
  const edits: ChannelEdits = {};
  if (layer.tint) {
    if (layer.tint.color) edits.tint = layer.tint.color;
    edits.colorMask = num(layer.tint.mask, layer.tint.color ? signal : 0);
    edits.shade = layer.tint.shade ?? 1;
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
  if (layer.height) {
    if (layer.height.value !== undefined) edits.height = num(layer.height.value, 0.5);
    else if (layer.height.add !== undefined) edits.heightAdd = layer.height.add;
  }
  return edits;
}

/** 中性基色剖面：未填 profile 时的确定兜底。 */
const FALLBACK_PROFILE: MaterialProfile = {
  baseColor: [0.5, 0.5, 0.5],
  roughRange: [0.5, 0.7],
  metalness: 0,
  grainScale: 20,
  patchScale: 4,
  macroScale: 2,
  colorVariation: 0.1,
  roughnessVar: 0.08,
  bumpAmp: 0.25,
  wear: 0,
  weathering: 0,
  seed: 0,
};

/* ───────────────────────── 通用求值入口 ───────────────────────── */

/**
 * 通用材质采样器：一份逻辑吃任意 `GenericMaterialDecl`。
 *
 * 求值顺序：
 * 1. 基色剖面打底（或中性兜底）；
 * 2. 若声明 `heightField`，高度场覆盖剖面高度；
 * 3. 逐层按遮罩权重混入信号与通道编辑。
 */
export function resolveGenericMaterial(decl: GenericMaterialDecl | undefined) {
  const seed = typeof decl?.seed === "number" && Number.isFinite(decl.seed) ? decl.seed : 0;
  const profile: MaterialProfile = decl?.profile ?? FALLBACK_PROFILE;
  const layers = decl?.layers ?? [];
  const tiling = decl?.tiling;
  const projection = decl?.projection ?? "uv";
  const heightSampler = decl?.heightField ? resolveHeightSampler(decl.heightField) : null;

  // 三平面为预留接口：当前 2D UV 链路只记录口径，不做投影加权；接入 noise3 后在此扩展。
  if (projection === "triplanar") {
    // v1 兜底回退 uv，避免无 UV 件直接崩溃；triplanar 混合权重待 3D 噪声算子落地。
  }

  return (u: number, v: number): SurfaceSample => {
    let result = sampleProfile(profile, u, v);
    if (heightSampler) {
      result = { ...result, height: heightSampler(u, v) };
    }

    for (const layer of layers) {
      const w = layerWeight(layer.weight, u, v);
      if (w <= 0) continue;
      const signal = evaluateLayerSignal(layer, u, v, seed, tiling);
      const edited = composeSample(result, layerEdits(layer, signal));
      result = {
        r: mixN(result.r, edited.r, w),
        g: mixN(result.g, edited.g, w),
        b: mixN(result.b, edited.b, w),
        height: mixN(result.height, edited.height, w),
        rough: mixN(result.rough, edited.rough, w),
        metal: mixN(result.metal, edited.metal, w),
        ao: mixN(result.ao, edited.ao, w),
      };
    }
    return result;
  };
}

/** 校验通用描述符：返回稳定诊断码，供门禁消费。 */
export function validateGenericMaterial(decl: GenericMaterialDecl | undefined): readonly string[] {
  const issues: string[] = [];
  if (!decl) return ["surface/decl-missing"];
  const seen = new Set<string>();
  for (const layer of decl.layers ?? []) {
    if (!layer.id) issues.push("surface/layer-id-missing");
    else if (seen.has(layer.id)) issues.push(`surface/layer-id-duplicate:${layer.id}`);
    seen.add(layer.id);
    if (layer.signal === undefined) {
      // 无信号层允许作为纯遮罩/颜色编辑层；只有声明了 signal 却缺 op 才报错。
    } else if (!layer.signal.op) {
      issues.push(`surface/signal-op-missing:${layer.id}`);
    }
  }
  return issues;
}

// 保留 tileFbm / smooth01 引用：后续基底信号扩展与阈值遮罩复用，避免未使用导入。
void tileFbm;
void smooth01;
