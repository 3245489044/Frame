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
  const microCap =
    typeof p.microMaxCycles === "number" && Number.isFinite(p.microMaxCycles) && p.microMaxCycles > 0
      ? Math.min(320, Math.max(2, p.microMaxCycles))
      : 320;
  const microScale = Math.round(Math.min(microCap, Math.max(2, Math.max(2, p.grainScale) * 10)));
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
  const microShade = 1 + (d.micro - 0.5) * 2 * (0.05 + p.colorVariation * 0.8) * microGainOf(p);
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
  rough += (d.micro - 0.5) * 2 * (0.07 + p.roughnessVar * 0.9) * microGainOf(p);
  // 风化表面更哑，磨损处略抛光；3A：保留更大粗糙对比，避免整片顶到 0.95+ 饱和。
  rough = lerp(rough, Math.min(1, rough + 0.10), p.weathering * 0.6);
  rough = lerp(rough, Math.max(0.1, rough - 0.16), p.wear * 0.5);
  return clamp01(rough);
}

/** 高度合成：细颗粒为主，中尺度斑块次之，胞元凹陷给离散坑点。 */
export function profileHeight(p: MaterialProfile, d: ProfileDomain): number {
  const microAmp = p.bumpAmp > 0 ? (0.3 + p.bumpAmp * 2.2) * microGainOf(p) : 0;
  const h =
    0.5 +
    p.bumpAmp * (0.6 * (d.grain - 0.5) + 0.3 * (d.patch - 0.5)) -
    p.bumpAmp * 0.5 * Math.max(0, 1 - d.spot) +
    (d.micro - 0.5) * 2 * microAmp;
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
