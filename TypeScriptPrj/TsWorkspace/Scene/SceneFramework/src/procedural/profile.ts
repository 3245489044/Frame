/**
 * 材质剖面模型：把一类材料的光学、尺度与变化幅度收进一份参数，
 * 通道（albedo / normal / ORM）由通用算子合成，预设只负责填剖面，不再各写一遍系数。
 *
 * 尺度单位约定：烘焙阶段输入是 0..1 面片坐标，这里的 `*Scale` 表示“每块贴图内的周期数”；
 * 米制尺度（grain/patch/macro 对应多少米）由表面档位在渲染层映射，见 surface profile 的 tileMeters。
 */

import { lerp } from "../math/num.js";
import { clamp01, fbm2, tileFbm, voronoi2 } from "./noise.js";
import type { SurfaceSample } from "./surface.js";
import type { Rgb } from "./params.js";

/** 微表面独立分量（P1a）：与 bumpAmp 解耦，`microStrength` 只缩放这些分量。 */
export interface MaterialMicroDecl {
  /** micro 每 tile 周期数（缺省沿用 grainScale×10，并受 microMaxCycles 封顶）。 */
  cycles?: number;
  /** micro 对 albedo 的幅度（缺省 0.05 + colorVariation×0.8）。 */
  albedo?: number;
  /** micro 对粗糙度的幅度（缺省 0.07 + roughnessVar×0.9）。 */
  roughness?: number;
  /** micro 对高度的绝对幅度；声明后不再乘 (0.3 + bumpAmp×2.2)（缺省沿用旧公式）。 */
  height?: number;
}

/**
 * 新路径（声明 profile.micro）的“基础高度下限保护”：基础结构高度幅度取 max(bumpAmp, FLOOR)。
 * 依据（实测 128² 采样）：基础项 0.6·grain + 0.3·patch − 0.5·spot 的 heightRange ≈ 0.805×baseAmp，
 * FLOOR=0.32 → 基础高度范围 ≈ 0.258 ≥ 0.25：低 microStrength/低 bumpAmp 不再把整张高度场压到 0.25 以下。
 * 旧路径（未声明 micro）不启用，逐字节不变。
 */
export const PROFILE_BASE_BUMP_FLOOR = 0.32;
/** weathering 抬升的上沿余量：最多抬到 roughRange 上沿 + 0.03（防整片顶到 1.0 饱和）。 */
export const PROFILE_WEATHER_TOP_MARGIN = 0.03;

/**
 * B2（E3）微表面周期口径单一出处：desired = 物理请求周期数（micro.cycles ?? grainScale×10），
 * effective = 按实际烘焙尺寸 cap（floor(size/6)，保证波长 ≥6px）截断后的整数周期。
 */
export function microScaleInfoOf(p: MaterialProfile): { desired: number; effective: number; capExplicit: boolean } {
  const capExplicit = typeof p.microMaxCycles === "number" && Number.isFinite(p.microMaxCycles) && p.microMaxCycles > 0;
  const cap = capExplicit ? Math.min(320, Math.max(2, p.microMaxCycles as number)) : 320;
  const desired =
    p.micro && typeof p.micro.cycles === "number" && Number.isFinite(p.micro.cycles) && p.micro.cycles > 0
      ? p.micro.cycles
      : Math.max(2, p.grainScale) * 10;
  const effective = Math.round(Math.min(cap, Math.max(2, desired)));
  return { desired, effective, capExplicit };
}

/*
 * 斜率补偿上限（高度余量守护）：height 通道被 clamp 到 [0,1]，micro 高度幅度本身已接近/超过半量程；
 * 无上限等比补偿（如 grainScale×10=500 → cap 42 → ×12）会把高度场压成大片 0/1 平台，flatNormalRatio 反升。
 * 实测 256²：concrete/asphalt 类 desired/effective≈2.2 时仅需 ×1.11~1.13 即回线，×1.3 足够且不压平台；
 * P1-6 的 tile1/tile2 截断比 1.08/1.07 在 1.3 内 → 仍为精确斜率守恒（能量极差 0.33%）。
 */
export const MICRO_SLOPE_COMP_MAX = 1.45;

/**
 * B2（E3）：band-limit 斜率补偿（有上限）。micro 周期被实际尺寸 cap 压低后，按 desired/effective（≤1.3）抬高 micro
 * 高度幅度，抵消低分辨率下的法线坡度衰减（256² 与 1024² 在可表达波段内一致、3A 审计不掉档）。
 * 未显式声明 cap 或未触发截断时为 1（旧路径零变化）。
 */
export function microSlopeCompOf(p: MaterialProfile): number {
  const info = microScaleInfoOf(p);
  if (!info.capExplicit || !(info.desired > info.effective) || info.effective <= 0) return 1;
  return Math.min(MICRO_SLOPE_COMP_MAX, info.desired / info.effective);
}

/** 光学与几何变化幅度剖面。 */
export interface MaterialProfile {
  /** 固有色（线性空间 0..1）。 */
  baseColor: Rgb;
  /** 粗糙度区间 [低, 高]，由噪声插值。 */
  roughRange: [number, number];
  /** 基础金属度。 */
  metalness: number;
  /** 细颗粒周期数（毛孔/骨料/晶粒）。 */
  grainScale: number;
  /** 中尺度斑驳周期数（斑块/掉漆/锈团）。 */
  patchScale: number;
  /** 大面色差周期数。 */
  macroScale: number;
  /** 明暗/色差幅度（0 = 不变色）。 */
  colorVariation: number;
  /** 粗糙度随噪声起伏的幅度。 */
  roughnessVar: number;
  /** 高度起伏幅度（0..1 相对值）。 */
  bumpAmp: number;
  /** 磨损/掉漆强度（0..1）。 */
  wear: number;
  /** 风化/积灰/氧化强度（0..1）。 */
  weathering: number;
  /** 哈希盐值：同剖面不同 seed 出统计一致的变体，不改贴图缓存。 */
  seed: number;
  /**
   * W0-3 · 微表面噪声强度倍率（0..1，缺省 1 = 旧行为）。
   * `micro` 是高频砂粒/橘皮项：它只该是“颗粒感”，不该压过缝线/木纹等真实结构。
   * 声明 0 可完全关闭该项；建议 0.1–0.3 保留轻微颗粒。
   */
  microStrength?: number;
  /**
   * W0-3 · micro 项的最高周期数上限（缺省 320）。由烘焙侧按“奈奎斯特下限”写入：
   * `microMaxCycles = floor(bakeSize / 6)`，保证 micro 波长 ≥ 6 px，不再生成低于奈奎斯特的噪点。
   */
  microMaxCycles?: number;
  /** P1a：micro 独立分量；缺省走旧公式（旧默认逐字节不变）。 */
  micro?: MaterialMicroDecl;
}

/** micro 项强度倍率（缺省 1 = 旧行为）。 */
export function microGainOf(p: MaterialProfile): number {
  const raw = p.microStrength;
  return typeof raw === "number" && Number.isFinite(raw) ? Math.min(1, Math.max(0, raw)) : 1;
}

/** 采样域结果：四档尺度的噪声值，供各通道算子复用。 */
export interface ProfileDomain {
  macro: number;
  patch: number;
  grain: number;
  /** 3A 微表面：grainScale 的倍频高频骨料/砂粒（48..180 周期/贴图）。 */
  micro: number;
  /** 胞元最近距离（离散颗粒/锈坑用），无离散结构时为 1。 */
  spot: number;
}

/** 按剖面采样三档尺度噪声；全部走周期噪声，保证烘焙贴图 0..1 无缝。 */
export function sampleProfileDomain(p: MaterialProfile, u: number, v: number, scale = 1): ProfileDomain {
  // 噪声以米制坐标为基准：scale=1/tileMeters 时，特征波长（米）与贴图物理尺寸解耦。
  const x = u * scale;
  const y = v * scale;
  const macro = tileFbm(x, y, Math.max(1, p.macroScale), 4, p.seed);
  const patch = tileFbm(x, y, Math.max(1, p.patchScale), 3, p.seed);
  const grain = tileFbm(x, y, Math.max(2, p.grainScale), 3, p.seed);
  // 3A 微表面：物理波长 = tileMeters / (grainScale×10) = grainMeters/10（随米制节距等比缩放，跨 tile/size 法线能量一致）。
  // W0-3：再受 microMaxCycles 封顶（烘焙侧按 6 px 奈奎斯特下限写入），缺省 320 与旧行为一致。
  // B2：desired/effective 统一由 microScaleInfoOf 给出（含显式 micro.cycles）。
  const microScale = microScaleInfoOf(p).effective;
  const micro = tileFbm(x, y, microScale, 2, (p.seed + 0x51ed27) >>> 0);
  const spot = voronoi2(x * p.patchScale, y * p.patchScale, 0, p.seed, 0.75).f1;
  return { macro, patch, grain, micro, spot };
}

/** 颜色合成：宏观色差 × 中尺度斑驳 × 细颗粒抖动，幅度由剖面派生。 */
export function profileAlbedo(
  p: MaterialProfile,
  d: ProfileDomain,
): Rgb {
  const macroTint = (d.macro - 0.5) * 2 * p.colorVariation;
  const patchTint = (d.patch - 0.5) * 2 * p.colorVariation * 0.7;
  const grainShade = 1 + (d.grain - 0.5) * p.colorVariation;
  // P1a：micro.albedo 可独立声明；缺省沿用旧公式（数值与旧路径逐字节一致）。
  const microAmp =
    p.micro && typeof p.micro.albedo === "number" && Number.isFinite(p.micro.albedo)
      ? Math.max(0, p.micro.albedo)
      : 0.05 + p.colorVariation * 0.8;
  const microShade = 1 + (d.micro - 0.5) * 2 * microAmp * microGainOf(p);
  const shade = (1 + macroTint) * (1 + patchTint) * grainShade * microShade;
  return [
    clamp01(p.baseColor[0] * shade),
    clamp01(p.baseColor[1] * shade),
    clamp01(p.baseColor[2] * shade),
  ];
}

/** 粗糙度合成：区间噪声插值，叠加细颗粒起伏与风化增哑。 */
export function profileRoughness(
  p: MaterialProfile,
  d: ProfileDomain,
): number {
  const mix = fbm2(u01(d.macro), u01(d.grain), 3, p.seed);
  let rough = lerp(p.roughRange[0], p.roughRange[1], mix);
  rough += (d.grain - 0.5) * p.roughnessVar;
  // 3A：高频微表面粗糙起伏（与微法线同源），保证 P95−P5 粗糙跨度 ≥ 0.12。
  // P1a：micro.roughness 可独立声明；缺省沿用旧公式（数值逐字节一致）。
  const microRoughAmp =
    p.micro && typeof p.micro.roughness === "number" && Number.isFinite(p.micro.roughness)
      ? Math.max(0, p.micro.roughness)
      : 0.07 + p.roughnessVar * 0.9;
  rough += (d.micro - 0.5) * 2 * microRoughAmp * microGainOf(p);
  // 风化表面更哑，磨损处略抛光；3A：保留更大粗糙对比，避免整片顶到 0.95+ 饱和。
  // P1a：抬升目标夹在 (roughRange 上沿 + 0.03) 以内（且不低于当前 rough）——高上沿材质不再被 weathering 顶到 1.0 饱和。
  const weatherTarget = Math.min(rough + 0.10, Math.min(1, Math.max(rough, p.roughRange[1] + PROFILE_WEATHER_TOP_MARGIN)));
  rough = lerp(rough, weatherTarget, p.weathering * 0.6);
  rough = lerp(rough, Math.max(0.1, rough - 0.16), p.wear * 0.5);
  return clamp01(rough);
}

/** 高度合成：细颗粒为主，中尺度斑块次之，胞元凹陷给离散坑点。 */
export function profileHeight(p: MaterialProfile, d: ProfileDomain): number {
  const gain = microGainOf(p);
  const legacyMicroAmp = p.bumpAmp > 0 ? 0.3 + p.bumpAmp * 2.2 : 0;
  const micro = p.micro;
  // P1a 解耦：声明 micro 时，micro.height 是独立绝对幅度（只乘 microStrength）；基础结构高度取 bumpAmp 的保底幅度。
  // 未声明 micro 时两处都走旧公式，逐字节不变。
  const baseAmp = micro ? Math.max(p.bumpAmp, PROFILE_BASE_BUMP_FLOOR) : p.bumpAmp;
  const microAmp = micro
    ? (typeof micro.height === "number" && Number.isFinite(micro.height) ? Math.max(0, micro.height) : legacyMicroAmp) * gain
    : legacyMicroAmp * gain;
  // B2（E3）：band-limit 斜率补偿（仅显式 cap 且触发截断时 >1；未触发时 =1，旧路径零变化）。
  const microAmpComp = microAmp * microSlopeCompOf(p);
  const h =
    0.5 +
    baseAmp * (0.6 * (d.grain - 0.5) + 0.3 * (d.patch - 0.5)) -
    baseAmp * 0.5 * Math.max(0, 1 - d.spot) +
    (d.micro - 0.5) * 2 * microAmpComp;
  return clamp01(h);
}

/** 一次性合成完整表面采样；预设拿到剖面后直接用它填通道。 */
export function sampleProfile(p: MaterialProfile, u: number, v: number, scale = 1): SurfaceSample {
  const d = sampleProfileDomain(p, u, v, scale);
  const color = profileAlbedo(p, d);
  const rough = profileRoughness(p, d);
  const height = profileHeight(p, d);
  // 金属度随磨损/风化下降（露底、氧化），与粗糙度方向一致。
  const metal = clamp01(p.metalness * (1 - p.wear * 0.4 - p.weathering * 0.3));
  const ao = clamp01(1 - Math.max(0, 1 - d.spot) * 0.25 - (1 - d.patch) * 0.08);
  return {
    r: color[0],
    g: color[1],
    b: color[2],
    height,
    rough,
    metal,
    ao,
  };
}

function u01(value: number): number {
  return clamp01(value);
}

/**
 * 剖面可覆盖键 → 允许区间。预设工厂先用 `applyProfileOverrides` 把 `surface.params`
 * 里的剖面键覆盖到默认剖面上，再交给采样管线：配方只写想改的幅度，不复制整份剖面。
 * `seed` 影响噪声哈希盐（整数化），其余为 0..1 幅度。
 */
export const PROFILE_OVERRIDE_RANGES: Readonly<Record<string, readonly [number, number]>> = Object.freeze({
  colorVariation: [0, 1],
  roughnessVar: [0, 1],
  bumpAmp: [0, 1],
  wear: [0, 1],
  weathering: [0, 1],
  /** W0-3：micro 高频项强度倍率（0 = 关闭）。 */
  microStrength: [0, 1],
  seed: [0, 100000],
});

/** 剖面覆盖键清单（surfaceMeta 白名单与预设工厂共用同一真源）。 */
export const PROFILE_OVERRIDE_KEYS: readonly string[] = Object.freeze(Object.keys(PROFILE_OVERRIDE_RANGES));

/**
 * 把表面参数里的剖面键叠加到预设默认剖面。
 *
 * 只认 `PROFILE_OVERRIDE_RANGES` 里列出的键；非有限数忽略，越界夹回区间；
 * 未写任何剖面键时原样返回默认对象（零开销，存量输出逐位不变）。
 */
export function applyProfileOverrides(
  base: MaterialProfile,
  params: Readonly<Record<string, unknown>>,
): MaterialProfile {
  let out = base;
  for (const key of PROFILE_OVERRIDE_KEYS) {
    const raw = params[key];
    if (typeof raw !== "number" || !Number.isFinite(raw)) continue;
    const [min, max] = PROFILE_OVERRIDE_RANGES[key] as readonly [number, number];
    const value = key === "seed" ? Math.round(Math.min(max, Math.max(min, raw))) : Math.min(max, Math.max(min, raw));
    if (value !== (base as unknown as Record<string, number>)[key]) {
      if (out === base) out = { ...base };
      (out as unknown as Record<string, number>)[key] = value;
    }
  }
  return out;
}
