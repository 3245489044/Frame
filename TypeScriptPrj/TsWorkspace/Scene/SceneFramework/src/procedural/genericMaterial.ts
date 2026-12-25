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
  anisotropicFbmPeriodic,
  blotchMask,
  blotchMaskAt,
  cellSpots,
  crackBand,
  edgeGrime,
  gridSeam,
  growthRings,
  plankSeam,
  ribbing,
  scratchLines,
  tileJitter,
  trafficWear,
  weavePoint,
  wetness,
} from "./features.js";
import { resolveHeightSampler, type HeightFieldDecl } from "./heightField.js";
import { resolveNoiseDomain, sampleNoise, type NoiseDomainDecl } from "./noiseDomain.js";
import { layerWeight, type LayerWeight } from "./layers.js";
import { composeSample, type ChannelEdits } from "./sampleBuilder.js";
import { readWoodFieldOptions, woodFieldSignal, woodSpeciesOf } from "./fields/grainField.js";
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
  | "woodField"
  | "crackBand"
  | "plankSeam"
  | "blotchMask"
  | "cellSpots"
  | "anisotropicFbm"
  | "gridSeam"
  | "tileJitter"
  | "trafficWear"
  | "edgeGrime"
  | "wetness";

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
  /** 高度直接赋值或增量；未声明时按 `heightMode` 决定是否写入信号高度。 */
  height?: { readonly value?: number; readonly add?: number };
  /**
   * R5 高度写入模式（显式声明，取消调用方 `height:{add:0}` 占位）：
   * - `signal`：把层信号写入高度（旧默认，未声明 height 时的行为）；
   * - `none`：本层不改高度（声明层无 height 编辑时使用）；
   * - `add` / `value`：消费 `height.add` / `height.value`（缺省同旧行为）。
   * 缺省（undefined）保持历史语义：有 `height` 走 value/add，否则写 signal。
   */
  readonly heightMode?: "signal" | "none" | "add" | "value";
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
  /** 贴图随机化 P1：表面变体序号；0 = canonical（缺省）；>0 时由编译层完成字面量盐混合。 */
  variant?: number;
  /**
   * 米制坐标归一化：信号算子在 [0, tileMeters) 米制区间内采样；
   * 缺省 true（算子频率按 UV 0..1 口径）；置 false 时算子直接吃米制坐标。
   */
  normalizeMeters?: boolean;
}

/* ───────────────────────── 算子求值 ───────────────────────── */

function num(value: unknown, fallback: number, min = 0, max = 1): number {
  if (typeof value !== "number" || !Number.isFinite(value)) return fallback;
  return Math.min(max, Math.max(min, value));
}

/**
 * 米制周期换算：参数写米制节距（pitchMeters），算子需要 UV 周期数。
 * 信号坐标已是 UV（normalizeMeters=true）时 frequency = tileMeters / pitchMeters；
 * 信号坐标已是米制（normalizeMeters=false）时 frequency = 1 / pitchMeters。
 */
function resolvePitch(
  signal: SignalDecl,
  tiling: TilingDecl | undefined,
  fallback: number,
  normalizeMeters: boolean,
): number {
  const p = signal.params ?? {};
  const pitchMeters = typeof p.pitchMeters === "number" ? p.pitchMeters : undefined;
  if (pitchMeters !== undefined && Number.isFinite(pitchMeters) && pitchMeters > 0) {
    const scale = normalizeMeters ? tiling?.tileMeters ?? 1 : 1;
    return num(scale / pitchMeters, fallback, 1, 512);
  }
  return num(p.pitch ?? fallback, fallback, 1, 128);
}

/**
 * 米制频率换算：与 `resolvePitch` 同口径，供直接传 freq 的算子（斑点 / 各向异性 / 织点）使用。
 * 优先 `pitchMeters`（节距 → 频率）；否则用 `freqMeters`（每米周期数）。
 */
function resolveFrequency(
  signal: SignalDecl,
  tiling: TilingDecl | undefined,
  fallback: number,
  normalizeMeters: boolean,
  min = 1,
  max = 256,
): number {
  const p = signal.params ?? {};
  const scale = normalizeMeters ? tiling?.tileMeters ?? 1 : 1;
  const pitchMeters = typeof p.pitchMeters === "number" ? p.pitchMeters : undefined;
  if (pitchMeters !== undefined && Number.isFinite(pitchMeters) && pitchMeters > 0) {
    return num(scale / pitchMeters, fallback, min, max);
  }
  const freqMeters = typeof p.freqMeters === "number" ? p.freqMeters : undefined;
  if (freqMeters !== undefined && Number.isFinite(freqMeters) && freqMeters > 0) {
    return num(freqMeters * scale, fallback, min, max);
  }
  return num(p.freq ?? fallback, fallback, min, max);
}

/**
 * 双轴米制节距换算：支持 `pitchMeters` 为 [pitchU, pitchV] 数组或单值。
 * 返回 [freqU, freqV]（当前坐标口径下的周期数）。
 * B1（周期正确性）：烘焙贴图按 tile 无缝拼接要求整数周期；不取整会让 tileJitter 边界跳变、
 * gridSeam 末行被截断、cellSpots 3×3 邻格无法环绕。取最近整数（下限 1），声明偏差由配方侧校准。
 */
function resolvePitchPair(
  signal: SignalDecl,
  tiling: TilingDecl | undefined,
  normalizeMeters: boolean,
  fallback = 1,
): [number, number] {
  const p = signal.params ?? {};
  const raw = p.pitchMeters;
  const scale = normalizeMeters ? tiling?.tileMeters ?? 1 : 1;
  let pu = fallback;
  let pv = fallback;
  if (Array.isArray(raw)) {
    pu = num(raw[0], fallback, 1e-4, 1024);
    pv = num(raw[1], pu, 1e-4, 1024);
  } else if (typeof raw === "number") {
    pu = num(raw, fallback, 1e-4, 1024);
    pv = pu;
  }
  return [
    Math.max(1, Math.round(num(scale / pu, fallback, 1e-4, 1024))),
    Math.max(1, Math.round(num(scale / pv, fallback, 1e-4, 1024))),
  ];
}

/** 双轴节距（米）原值，用于把宽度米数换算成格子内比例。 */
function pitchMetersPair(signal: SignalDecl, fallback = 1): [number, number] {
  const raw = signal.params?.pitchMeters;
  if (Array.isArray(raw)) {
    const pu = num(raw[0], fallback, 1e-4, 1024);
    return [pu, num(raw[1], pu, 1e-4, 1024)];
  }
  const pu = num(raw, fallback, 1e-4, 1024);
  return [pu, pu];
}

/** 单一算子入口：新增算子只补这里的 case，管线其余部分不动。 */
export function evaluateSignal(
  signal: SignalDecl,
  u: number,
  v: number,
  seed: number,
  tiling?: TilingDecl,
  normalizeMeters = true,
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
      return ribbing(u, resolvePitch(signal, tiling, 8, normalizeMeters));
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
      const w = weavePoint(u, v, resolveFrequency(signal, tiling, 40, normalizeMeters, 1, 256), num(p.cross, 0.08, 0.01, 1));
      return clamp01((w.warp + w.weft) * 0.5);
    }
    case "growthRings":
      return growthRings(
        typeof p.warp === "number" ? p.warp : u,
        typeof p.fine === "number" ? p.fine : v,
        num(p.rings, 8, 1, 64),
        num(p.fineWeight, 0.25, 0, 1),
      );
    case "woodField": {
      // 与 presets/wood.ts 同一份方向场（fields/grainField.ts）；坐标口径为 UV tile 单位。
      const speciesName = typeof p.species === "string" && p.species.length > 0 ? p.species : "hinoki";
      const opts = readWoodFieldOptions(woodSpeciesOf(speciesName), {
        ...p,
        ...(typeof p.seed === "number" ? {} : { seed }),
      });
      return woodFieldSignal(u, v, opts);
    }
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
    case "blotchMask": {
      // W0-1：声明 pitchMeters 时按物理节距采样（周期数 = span / pitchMeters，整数保证无缝）；
      // 未声明 pitchMeters 时保持旧 scale 口径逐位不变。
      const seedOfMask = typeof p.seed === "number" ? p.seed : seed;
      const lo = num(p.lo, 0.45, 0, 1);
      const hi = num(p.hi, 0.85, 0, 1);
      const grain = num(p.grain, 0, 0, 1);
      const pitch = typeof p.pitchMeters === "number" && Number.isFinite(p.pitchMeters) ? p.pitchMeters : NaN;
      if (pitch > 0) {
        // u 的口径随 normalizeMeters 变：true = 0..1 tile 坐标；false = 米制坐标（0..tileMeters）。
        // 先归一到 0..1 tile，再按「每 tile 周期数 = round(tileMeters / pitchMeters)」取整数周期（无缝）。
        const spanMeters = tiling?.tileMeters ?? 1;
        const freq = Math.max(1, Math.min(64, Math.round(spanMeters / pitch)));
        const tileU = normalizeMeters ? u : u / spanMeters;
        const tileV = normalizeMeters ? v : v / spanMeters;
        return blotchMaskAt(tileU, tileV, freq, lo, hi, seedOfMask, grain);
      }
      return blotchMask(u, v, num(p.scale, 4, 1, 64), lo, hi, seedOfMask, grain);
    }
    case "cellSpots": {
      // W0-2：cover 显式声明优先；否则消费声明层常用的 density（命中概率）；都缺省回落 0.55。
      const cover = typeof p.cover === "number" ? p.cover : typeof p.density === "number" ? p.density : 0.55;
      return cellSpots(
        u,
        v,
        // B1：3×3 邻格 hash 需整数周期才能跨 tile 环绕（注释承诺"接缝处不会断"）。
        Math.max(1, Math.round(resolveFrequency(signal, tiling, 34, normalizeMeters))),
        num(cover, 0.55, 0, 1),
        num(p.radius, 0.5, 0.01, 1),
        // P1：无字面量 seed 时保持 0（canonical 逐值不变）；变体由编译层注入 params.seed。
        typeof p.seed === "number" && Number.isFinite(p.seed) ? p.seed : 0,
      );
    }
    case "anisotropicFbm": {
      // 横向频率可由 pitchMeters（节距）统一换算；纵向由 freqV 单独给。
      // W1：两轴各自取整数周期（period = round(freq × span)）走无缝各向异性 fbm；
      // 旧单标量周期在低频轴上非整数 → u 向接缝，已弃用。
      const freqU = resolveFrequency(signal, tiling, num(p.freqU, 1.5, 0.01, 256), normalizeMeters, 0.01, 256);
      const freqV = num(p.freqV, 18, 0.01, 256);
      const octaves = Math.round(num(p.octaves, 3, 1, 6));
      const seedOfAniso = typeof p.seed === "number" ? p.seed : seed;
      const spanMeters = tiling?.tileMeters ?? 1;
      // 坐标口径：normalizeMeters=true → u∈[0,1] 为 1 个 tile（span=1）；false → u 为米制（span=tileMeters）。
      // 注意 normalizeMeters=true 时 freqU 已由 resolveFrequency 按「每 tile 周期数」给出。
      const spanUnits = normalizeMeters ? 1 : spanMeters;
      const periodU = Math.max(1, Math.min(512, Math.round(freqU * spanUnits)));
      const periodV = Math.max(1, Math.min(512, Math.round(freqV * spanUnits)));
      return anisotropicFbmPeriodic(
        u,
        v,
        periodU / spanUnits,
        periodV / spanUnits,
        octaves,
        seedOfAniso,
        periodU,
        periodV,
      );
    }
    case "gridSeam": {
      const [freqU, freqV] = resolvePitchPair(signal, tiling, normalizeMeters, 1);
      const [pu, pv] = pitchMetersPair(signal, 1);
      const width = num(p.widthMeters, 0.004, 1e-4, 1);
      const halfU = num((width * 0.5) / pu, 0.002, 1e-4, 0.2);
      const halfV = num((width * 0.5) / pv, 0.002, 1e-4, 0.2);
      return gridSeam(u, v, freqU, freqV, halfU, halfV, num(p.stagger, 0, 0, 1));
    }
    case "tileJitter": {
      const [freqU, freqV] = resolvePitchPair(signal, tiling, normalizeMeters, 1);
      return tileJitter(u, v, freqU, freqV, typeof p.seed === "number" ? p.seed : seed);
    }
    case "trafficWear": {
      const scale = normalizeMeters ? tiling?.tileMeters ?? 1 : 1;
      const raw = num((p.noiseScale as number | undefined) ?? 2, 2, 0.01, 128) * scale;
      // B1：烘焙坐标（米制，normalizeMeters=false）下 tileFbm 需整数周期；UV 口径（预设）保持旧值零漂移。
      const freq = normalizeMeters ? raw : Math.max(1, Math.round(raw));
      return trafficWear(u, v, freq, seed, num(p.intensity, 0.4, 0, 1));
    }
    case "edgeGrime": {
      const tileMeters = tiling?.tileMeters ?? 1;
      const uvU = normalizeMeters ? u : u / tileMeters;
      const uvV = normalizeMeters ? v : v / tileMeters;
      const bandUv = num(p.bandMeters, tileMeters * 0.2, 1e-4, tileMeters * 0.5) / tileMeters;
      return edgeGrime(uvU, uvV, bandUv, num(p.falloff, 1.6, 0.2, 8));
    }
    case "wetness": {
      const scale = normalizeMeters ? tiling?.tileMeters ?? 1 : 1;
      const raw = num((p.noiseScale as number | undefined) ?? 2, 2, 0.01, 128) * scale;
      // B1：烘焙坐标（米制）下整数周期；UV 口径保持旧值零漂移。
      const freq = normalizeMeters ? raw : Math.max(1, Math.round(raw));
      return wetness(u, v, freq, seed, num(p.coverage, 0.2, 0, 1));
    }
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
  normalizeMeters = true,
): number {
  if (!layer.signal) return 0.5;
  const weight = num(layer.signal.weight, 1);
  return evaluateSignal(layer.signal, u, v, seed, tiling, normalizeMeters) * weight + 0.5 * (1 - weight);
}

/** 层通道编辑 → composeSample 声明。 */
function layerEdits(layer: MaterialLayerDecl, signal: number): ChannelEdits {
  const edits: ChannelEdits = {};
  if (layer.tint) {
    // tint.mask 口径：强度系数（实际遮罩 = signal × clamp01(mask)），与 decl-material 契约一致。
    // - { color, mask? }：mix(albedo, color, signal × mask)
    // - { mask }（无 color / shade）：默认压暗 albedo × (1 − signal × mask)
    // - { shade }（无 mask）：常数倍率（保持旧语义）
    // - { shade, mask }：albedo × (1 + (shade − 1) × signal × mask)
    const strength = clamp01(num(layer.tint.mask, 1));
    const hasMask = layer.tint.mask !== undefined;
    if (layer.tint.color) {
      edits.tint = layer.tint.color;
      edits.colorMask = signal * strength;
    }
    if (layer.tint.shade !== undefined) {
      edits.shade = layer.tint.color || !hasMask
        ? layer.tint.shade
        : 1 - (1 - layer.tint.shade) * signal * strength;
    } else if (!layer.tint.color && hasMask) {
      edits.shade = 1 - signal * strength;
    } else {
      edits.shade = 1;
    }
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
    if (ao.target !== undefined) {
      // 与 roughness.target 同口径：mask 缺省由本层信号承担，AO 只压在被信号命中的区域。
      edits.aoTarget = num(ao.target, 1);
      edits.aoMask = num(ao.mask, signal);
    } else if (ao.add !== undefined) edits.aoDelta = ao.add;
  }
  if (layer.heightMode === "none") {
    // R5：显式声明本层不写高度（替代旧 `height:{add:0}` 占位；与 add:0 结果逐位一致）。
  } else if (layer.heightMode === "signal") {
    edits.height = signal;
  } else if (layer.height) {
    if (layer.height.value !== undefined) edits.height = num(layer.height.value, 0.5);
    else if (layer.height.add !== undefined) {
      // 高度增量按本层信号加权：缝线/凹槽只在下压命中处生效，不能整片压低。
      edits.heightAdd = layer.height.add;
      edits.heightAddMask = signal;
    }
  } else {
    // 信号本身就是微表面起伏：缺省写入高度通道，供贴图法线与几何置换共用同一高度场。
    edits.height = signal;
  }
  return edits;
}

/**
 * 剖面三档尺度米制换算：profile 若带 `pitchMeters`（米/周期），
 * 则周期数 = tileMeters / pitchMeters；否则保留声明的 UV 周期数。
 * 注意：换算只改尺度声明，不改变噪声坐标口径；这是尺度档位换算，不是坐标平移。
 */
export function profilePitch(profile: MaterialProfile, tiling: TilingDecl | undefined): MaterialProfile {
  const p = profile as MaterialProfile & { pitchMeters?: unknown };
  if (typeof p.pitchMeters !== "number" || !Number.isFinite(p.pitchMeters) || p.pitchMeters <= 0) {
    return profile;
  }
  const tileMeters = tiling?.tileMeters ?? 1;
  const ratio = tileMeters / p.pitchMeters;
  const scale = (base: number) => Math.max(1, Math.round(base * ratio));
  return {
    ...profile,
    grainScale: scale(profile.grainScale),
    patchScale: scale(profile.patchScale),
    macroScale: scale(profile.macroScale),
  };
}

/** 中性基色剖面：未填 profile 时的确定兜底。 */
export const FALLBACK_PROFILE: MaterialProfile = {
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
  // 米制节距：profile 三档尺度可由 pitchMeters 换算；缺省保留声明的周期数。
  const profileTiling = profilePitch(profile, tiling);
  /** 米制平铺：剖面三档尺度按米制节距换算（周期数 = tileMeters / pitchMeters）。 */
  const normalizeMeters = decl?.normalizeMeters ?? true;
  const heightSampler = decl?.heightField ? resolveHeightSampler(decl.heightField) : null;

  // 三平面为预留接口：当前 2D UV 链路只记录口径，不做投影加权；接入 noise3 后在此扩展。
  if (projection === "triplanar") {
    // v1 兜底回退 uv，避免无 UV 件直接崩溃；triplanar 混合权重待 3D 噪声算子落地。
  }

  return (u: number, v: number): SurfaceSample => {
    let result = sampleProfile(profileTiling, u, v);
    if (heightSampler) {
      result = { ...result, height: heightSampler(u, v) };
    }

    for (const layer of layers) {
      const w = layerWeight(layer.weight, u, v);
      if (w <= 0) continue;
      const meterU = u * (tiling?.tileMeters ?? 1);
      const meterV = v * (tiling?.tileMeters ?? 1);
      const lu = normalizeMeters ? u : meterU;
      const lv = normalizeMeters ? v : meterV;
      const signal = evaluateLayerSignal(layer, lu, lv, seed, tiling, normalizeMeters);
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
