/**
 * 表面预设：纯函数 (u,v) → SurfaceSample，逐像素可复现。
 *
 * 放在本包而不是烘焙器里，是为了让「烘焙」与「运行期重建」共用同一份图案定义：
 * 产品文件（.glb）只带走预设名与参数，运行期按同一函数重新生成贴图，
 * 于是同一份视觉既不需要内嵌图片，也不会在两端悄悄分叉。
 */

import { clamp01, fbm2, hash21, mixN, noise2, smooth01, tileFbm } from "./noise.js";
import { sampleProfile, type MaterialProfile } from "./profile.js";
import type { SurfaceSample } from "./surface.js";

export type Rgb = readonly [number, number, number];

export type SurfaceFn = (u: number, v: number) => SurfaceSample;

export type PresetFactory = (params: Readonly<Record<string, unknown>>) => SurfaceFn;

function num(params: Readonly<Record<string, unknown>>, key: string, fallback: number): number {
  const value = params[key];
  return typeof value === "number" && Number.isFinite(value) ? value : fallback;
}

function color(params: Readonly<Record<string, unknown>>, key: string, fallback: Rgb): Rgb {
  const value = params[key];
  if (Array.isArray(value) && value.length === 3 && value.every((item) => typeof item === "number")) {
    return [value[0] as number, value[1] as number, value[2] as number];
  }
  return fallback;
}

/** 表面预设：全部为纯函数，只依赖 (u,v) 与参数，逐像素可复现。 */
export const SURFACE_PRESETS: Readonly<Record<string, PresetFactory>> = {
  concrete: (params) => {
    const base = color(params, "baseColor", [0.36, 0.36, 0.36]);
    const profile: MaterialProfile = {
      baseColor: base,
      roughRange: [0.78, 0.9],
      metalness: 0,
      grainScale: 8,
      patchScale: 2,
      macroScale: 2,
      colorVariation: 0.18,
      roughnessVar: 0.08,
      bumpAmp: 0.3,
      wear: 0,
      weathering: 0.2,
      seed: 3,
    };
    return (u, v) => {
      const sample = sampleProfile(profile, u, v);
      const patches = tileFbm(u * 2, v * 2, 2, 3);
      return {
        r: sample.r,
        g: sample.g,
        b: sample.b,
        height: clamp01(0.55 * sample.height + 0.45 * patches),
        rough: sample.rough,
        metal: 0,
        ao: clamp01(0.72 + 0.24 * patches),
      };
    };
  },

  brushed_metal: (params) => {
    const base = color(params, "baseColor", [0.62, 0.64, 0.66]);
    const stretch = num(params, "aniso", 18);
    const profile: MaterialProfile = {
      baseColor: base,
      roughRange: [0.2, 0.34],
      metalness: 1,
      grainScale: 18,
      patchScale: 3,
      macroScale: 3,
      colorVariation: 0.1,
      roughnessVar: 0.08,
      bumpAmp: 0.2,
      wear: 0,
      weathering: 0,
      seed: 9,
    };
    return (u, v) => {
      // 横向拉长：u 低频、v 高频 → 拉丝。
      const sample = sampleProfile(profile, u, v);
      const streak = tileFbm(u * 1.5, v * stretch, 4, 3);
      const macro = tileFbm(u * 3, v * 3, 3, 2);
      const shade = clamp01(0.86 + 0.14 * streak);
      return {
        r: clamp01(sample.r * shade + 0.04 * macro),
        g: clamp01(sample.g * shade + 0.04 * macro),
        b: clamp01(sample.b * shade + 0.05 * macro),
        height: clamp01(0.7 * streak + 0.3 * macro),
        rough: clamp01(mixN(sample.rough, 0.4, streak)),
        metal: 1,
        ao: clamp01(0.8 + 0.15 * macro),
      };
    };
  },

  wood: (params) => {
    const base = color(params, "baseColor", [0.42, 0.28, 0.16]);
    const rings = num(params, "rings", 6);
    const profile: MaterialProfile = {
      baseColor: base,
      roughRange: [0.48, 0.62],
      metalness: 0,
      grainScale: 24,
      patchScale: 4,
      macroScale: 2,
      colorVariation: 0.16,
      roughnessVar: 0.08,
      bumpAmp: 0.35,
      wear: 0,
      weathering: 0.15,
      seed: 43,
    };
    return (u, v) => {
      const sample = sampleProfile(profile, u, v);
      const warp = tileFbm(u * 2, v * 4, 2, 3);
      const fine = tileFbm(u * 24, v * 6, 24, 3);
      const ring = 0.5 + 0.5 * Math.sin((warp * rings + fine * 0.25) * Math.PI * 2);
      const shade = clamp01(0.55 + 0.45 * ring) * (0.85 + 0.15 * fine);
      return {
        r: clamp01(sample.r * shade),
        g: clamp01(sample.g * shade),
        b: clamp01(sample.b * shade),
        height: clamp01(0.6 * ring + 0.4 * fine),
        rough: clamp01(mixN(sample.rough, 0.64, fine)),
        metal: 0,
        ao: clamp01(0.85 + 0.12 * fine),
      };
    };
  },

  fabric: (params) => {
    const base = color(params, "baseColor", [0.22, 0.24, 0.28]);
    const weave = num(params, "weave", 40);
    const profile: MaterialProfile = {
      baseColor: base,
      roughRange: [0.86, 0.95],
      metalness: 0,
      grainScale: 40,
      patchScale: 12,
      macroScale: 2,
      colorVariation: 0.12,
      roughnessVar: 0.05,
      bumpAmp: 0.2,
      wear: 0,
      weathering: 0,
      seed: 47,
    };
    return (u, v) => {
      const sample = sampleProfile(profile, u, v);
      const wu = noise2(u * weave, v * weave * 0.6);
      const wv = noise2(u * weave * 0.6, v * weave);
      const fuzz = fbm2(u * 12, v * 12, 3);
      const shade = clamp01(0.8 + 0.2 * ((wu + wv) * 0.5));
      return {
        r: clamp01(sample.r * shade),
        g: clamp01(sample.g * shade),
        b: clamp01(sample.b * shade),
        height: clamp01(0.45 * wu + 0.45 * wv + 0.1 * fuzz),
        rough: clamp01(mixN(sample.rough, 0.95, fuzz)),
        metal: 0,
        ao: clamp01(0.86 + 0.1 * fuzz),
      };
    };
  },

  /** 锈蚀金属：锈斑团块 + 氧化颗粒，金属度随锈覆盖下降。 */
  rust: (params) => {
    const base = color(params, "baseColor", [0.32, 0.2, 0.13]);
    const rustAmount = num(params, "rustAmount", 0.6);
    const scale = num(params, "scale", 5);
    const profile: MaterialProfile = {
      baseColor: base,
      roughRange: [0.35, 0.92],
      metalness: 0.85,
      grainScale: 60,
      patchScale: 5,
      macroScale: 3,
      colorVariation: 0.15,
      roughnessVar: 0.1,
      bumpAmp: 0.3,
      wear: 0.3,
      weathering: 0.4,
      seed: 37,
    };
    return (u, v) => {
      const sample = sampleProfile(profile, u, v);
      const blotch = tileFbm(u * scale, v * scale, 3, 4);
      const grain = tileFbm(u * 60, v * 60, 2, 3);
      const rust = smooth01(0.45, 0.85, blotch * rustAmount + grain * 0.15);
      const iron = smooth01(0.4, 0.75, tileFbm(u * 3, v * 3, 2, 3));
      const rustR = mixN(0.18, 0.45, grain);
      const rustG = mixN(0.1, 0.22, grain);
      const rustB = mixN(0.06, 0.1, grain);
      const shade = clamp01(0.75 + 0.25 * iron);
      return {
        r: clamp01(mixN(sample.r * shade, rustR, rust)),
        g: clamp01(mixN(sample.g * shade, rustG, rust)),
        b: clamp01(mixN(sample.b * shade, rustB, rust)),
        height: clamp01(0.4 * blotch + 0.6 * grain),
        rough: clamp01(mixN(sample.rough, 0.92, rust)),
        metal: clamp01(0.85 * (1 - rust)),
        ao: clamp01(0.7 + 0.25 * blotch),
      };
    };
  },

  /** 划痕漆面：清漆底色 + 沿单向的细划痕，局部露底。 */
  scratch_paint: (params) => {
    const base = color(params, "baseColor", [0.3, 0.32, 0.34]);
    const scratch = num(params, "scratch", 24);
    const profile: MaterialProfile = {
      baseColor: base,
      roughRange: [0.3, 0.5],
      metalness: 0.1,
      grainScale: 24,
      patchScale: 4,
      macroScale: 2,
      colorVariation: 0.1,
      roughnessVar: 0.08,
      bumpAmp: 0.15,
      wear: 0.15,
      weathering: 0.1,
      seed: 41,
    };
    return (u, v) => {
      const sample = sampleProfile(profile, u, v);
      // v 高频、u 低频 → 纵向细线；阈值化挑出稀疏划痕。
      const line = noise2(u * 2, v * scratch);
      const scratches = smooth01(0.82, 0.98, line);
      const undercoat = smooth01(0.5, 0.7, tileFbm(u * 4, v * 4, 2, 3));
      const shade = clamp01(0.9 + 0.1 * undercoat);
      return {
        r: clamp01(mixN(sample.r * shade, 0.5, scratches * 0.5)),
        g: clamp01(mixN(sample.g * shade, 0.5, scratches * 0.5)),
        b: clamp01(mixN(sample.b * shade, 0.5, scratches * 0.5)),
        height: clamp01(0.5 * undercoat - 0.25 * scratches),
        rough: clamp01(mixN(sample.rough, 0.7, scratches)),
        metal: 0.1,
        ao: clamp01(0.85 + 0.1 * undercoat),
      };
    };
  },

  /** 橡胶：粗颗粒 + 哑光，无金属感，高度起伏小。 */
  rubber: (params) => {
    const base = color(params, "baseColor", [0.07, 0.07, 0.08]);
    const profile: MaterialProfile = {
      baseColor: base,
      roughRange: [0.84, 0.96],
      metalness: 0,
      grainScale: 30,
      patchScale: 3,
      macroScale: 2,
      colorVariation: 0.16,
      roughnessVar: 0.08,
      bumpAmp: 0.18,
      wear: 0,
      weathering: 0,
      seed: 5,
    };
    return (u, v) => {
      const sample = sampleProfile(profile, u, v);
      const macro = tileFbm(u * 3, v * 3, 2, 2);
      return {
        r: clamp01(sample.r + 0.02 * macro),
        g: clamp01(sample.g + 0.02 * macro),
        b: clamp01(sample.b + 0.02 * macro),
        height: clamp01(0.35 * sample.height + 0.2 * macro),
        rough: sample.rough,
        metal: 0,
        ao: clamp01(0.8 + 0.15 * macro),
      };
    };
  },

  /** 旧木纹：比 wood 更粗的年轮 + 干湿色差斑块（户外风化木）。 */
  weathered_wood: (params) => {
    const base = color(params, "baseColor", [0.34, 0.29, 0.22]);
    const rings = num(params, "rings", 8);
    const profile: MaterialProfile = {
      baseColor: base,
      roughRange: [0.66, 0.82],
      metalness: 0,
      grainScale: 28,
      patchScale: 5,
      macroScale: 2,
      colorVariation: 0.18,
      roughnessVar: 0.1,
      bumpAmp: 0.35,
      wear: 0,
      weathering: 0.3,
      seed: 53,
    };
    return (u, v) => {
      const sample = sampleProfile(profile, u, v);
      const warp = tileFbm(u * 2, v * 5, 2, 3);
      const fine = tileFbm(u * 28, v * 8, 24, 3);
      const weather = tileFbm(u * 2, v * 2, 2, 3);
      const ring = 0.5 + 0.5 * Math.sin((warp * rings + fine * 0.2) * Math.PI * 2);
      const shade = clamp01(0.5 + 0.5 * ring) * (0.7 + 0.3 * weather);
      return {
        r: clamp01(sample.r * shade),
        g: clamp01(sample.g * shade),
        b: clamp01(sample.b * shade),
        height: clamp01(0.55 * ring + 0.45 * fine),
        rough: clamp01(mixN(sample.rough, 0.85, fine)),
        metal: 0,
        ao: clamp01(0.78 + 0.18 * weather),
      };
    };
  },

  /**
   * 波纹金属板（集装箱侧板）：肋条余弦起伏 + 纵向 streak + 锈斑 + 搭接缝。
   * pitch 为板宽方向上的肋数；rust 为锈斑强度倍率。
   */
  corrugated: (params) => {
    const base = color(params, "baseColor", [0.43, 0.47, 0.52]);
    const pitch = Math.max(2, num(params, "pitch", 10));
    const rustK = num(params, "rust", 1);
    const profile: MaterialProfile = {
      baseColor: base,
      roughRange: [0.42, 0.58],
      metalness: 0.72,
      grainScale: 160,
      patchScale: 10,
      macroScale: 2,
      colorVariation: 0.1,
      roughnessVar: 0.08,
      bumpAmp: 0.15,
      wear: 0.15,
      weathering: 0.25,
      seed: 59,
    };
    return (u, v) => {
      const sample = sampleProfile(profile, u, v);
      const TAU = Math.PI * 2;
      const w = u * pitch;
      const cz = 0.5 + 0.5 * Math.cos(w * TAU);
      const big = fbm2(u * 2, v * 2, 4);
      const streak = fbm2(u * 40, v * 1, 3);
      const streak2 = fbm2(u * 10, v * 1, 3);
      const lapV = 1 - smooth01(0.0015, 0.004, Math.abs(v - 0.012) * 2.286);
      const lapZone = (1 - smooth01(0, 0.32, (v - 0.012) * 2.286)) * (v >= 0.012 ? 1 : 0);
      const fi = Math.floor(w + 0.5);
      const onC = ((fi % 5) + 5) % 5 === 0 ? 1 : 0;
      const fd = Math.hypot(((w - fi) / pitch) * 0.762, (v - 0.5) * 2.286);
      const fast = onC * (1 - smooth01(0.006, 0.008, fd));
      const washer = onC * (1 - smooth01(0.011, 0.014, fd)) * (1 - fast);
      const rg = fbm2(u * 90, v * 270, 3);
      const which = smooth01(0.45, 0.7, fbm2(u * 3, v * 1, 3));
      const rust = smooth01(0.5, 0.95, lapZone * which * (0.55 + 0.9 * streak) + (rg - 0.5) * 0.22) * (0.5 + 0.5 * rg) * rustK;

      const tone = (0.9 + 0.2 * (big - 0.5)) * (0.95 + 0.1 * (streak2 - 0.5));
      let r = sample.r * tone;
      let g = sample.g * tone;
      let b = sample.b * tone;
      const white = smooth01(0.6, 0.9, streak) * 0.12;
      r = mixN(r, 0.6, white);
      g = mixN(g, 0.62, white);
      b = mixN(b, 0.64, white);
      const dirtV = (1 - cz) * smooth01(0.4, 0.75, fbm2(u * 3, v * 2, 4)) * 0.5;
      const dirtK = dirtV * 0.6;
      r = mixN(r, 0.25, dirtK);
      g = mixN(g, 0.24, dirtK);
      b = mixN(b, 0.22, dirtK);
      const rustR = mixN(0.24, 0.42, rg);
      const rustG = mixN(0.16, 0.28, rg);
      const rustB = mixN(0.12, 0.17, rg);
      r = mixN(r, rustR, rust);
      g = mixN(g, rustG, rust);
      b = mixN(b, rustB, rust);
      r = mixN(r, 0.5, fast);
      g = mixN(g, 0.52, fast);
      b = mixN(b, 0.54, fast);
      const shade = (1 - washer * 0.4) * (1 - lapV * 0.5);
      r *= shade;
      g *= shade;
      b *= shade;

      let rough = sample.rough + (streak2 - 0.5) * 0.14 + (big - 0.5) * 0.12;
      rough = mixN(rough, 0.8, dirtV);
      rough = mixN(rough, 0.92, rust);
      const metal = 0.72 * (1 - rust * 0.9) * (1 - dirtV * 0.6);
      const ao = mixN(0.72, 1.0, smooth01(0, 0.6, cz)) * (1 - lapV * 0.4);
      const height = cz * 0.9 + (noise2(u * 160, v * 480) - 0.5) * 0.008 + fast * 0.05 - lapV * 0.03;
      return {
        r: clamp01(r),
        g: clamp01(g),
        b: clamp01(b),
        height: clamp01(height),
        rough: clamp01(rough),
        metal: clamp01(metal),
        ao: clamp01(ao),
      };
    };
  },

  /** 沥青：0..1 无缝平铺，骨料 / 补丁 / 裂缝。darkness 为底色基准。 */
  asphalt: (params) => {
    const darkness = num(params, "darkness", 0.085);
    const profile: MaterialProfile = {
      baseColor: [darkness * 1.02, darkness, darkness * 0.97],
      roughRange: [0.84, 0.94],
      metalness: 0.02,
      grainScale: 160,
      patchScale: 4,
      macroScale: 2,
      colorVariation: 0.12,
      roughnessVar: 0.06,
      bumpAmp: 0.22,
      wear: 0,
      weathering: 0.3,
      seed: 13,
    };
    return (u, v) => {
      const sample = sampleProfile(profile, u, v);
      const agg = tileFbm(u, v, 160, 3) * 0.55 + tileFbm(u, v, 420, 2) * 0.45;
      const patch = smooth01(0.48, 0.62, tileFbm(u, v, 4, 4));
      const crack = 1 - smooth01(0, 0.02, Math.abs(tileFbm(u, v, 6, 5) - 0.5));
      let c = sample.r + 0.06 * agg;
      c *= 1 - 0.28 * patch;
      c *= 1 - 0.4 * crack;
      return {
        r: clamp01(c),
        g: clamp01(c * 0.98),
        b: clamp01(c * 0.95),
        height: clamp01(agg * 0.18 + patch * 0.25 - crack * 0.35),
        rough: clamp01(0.88 - agg * 0.08 + crack * 0.06),
        metal: 0.02,
        ao: clamp01(1 - crack * 0.4 - patch * 0.05),
      };
    };
  },

  /** 裸土：干泥土色块、细碎颗粒与零星草根杂色，用于场区边角与未硬化地面。 */
  dirt: (params) => {
    const base = color(params, "baseColor", [0.34, 0.28, 0.19]);
    const dry = num(params, "dry", 0.5);
    const profile: MaterialProfile = {
      baseColor: base,
      roughRange: [0.9, 0.98],
      metalness: 0.01,
      grainScale: 90,
      patchScale: 10,
      macroScale: 3,
      colorVariation: 0.18,
      roughnessVar: 0.06,
      bumpAmp: 0.2,
      wear: 0,
      weathering: 0.15,
      seed: 17,
    };
    return (u, v) => {
      const sample = sampleProfile(profile, u, v);
      const macro = tileFbm(u, v, 3, 4);
      const fine = tileFbm(u, v, 90, 3);
      const clump = tileFbm(u, v, 10, 4);
      const grassTint = smooth01(0.62, 0.85, tileFbm(u * 1.6, v * 1.6, 2, 3));
      const shade = clamp01(0.72 + 0.34 * macro - 0.18 * (1 - fine));
      let r = mixN(base[0] * shade, base[0] * 0.55, grassTint * 0.55);
      let g = mixN(base[1] * shade, base[1] * 0.72, grassTint * 0.55);
      let b = mixN(base[2] * shade, base[2] * 0.42, grassTint * 0.55);
      r = mixN(r, r * (0.8 + 0.3 * dry), 0.4);
      g = mixN(g, g * (0.8 + 0.3 * dry), 0.4);
      b = mixN(b, b * (0.8 + 0.3 * dry), 0.4);
      return {
        r: clamp01(r),
        g: clamp01(g),
        b: clamp01(b),
        height: clamp01(fine * 0.22 + clump * 0.2 - grassTint * 0.05),
        rough: clamp01(sample.rough),
        metal: 0.01,
        ao: clamp01(1 - clump * 0.12),
      };
    };
  },

  /** 碎石/砾石：离散石粒高度差与灰褐杂色，用于车道边缘与碎屑散布区。 */
  gravel: (params) => {
    const base = color(params, "baseColor", [0.38, 0.36, 0.33]);
    const profile: MaterialProfile = {
      baseColor: base,
      roughRange: [0.82, 0.92],
      metalness: 0.01,
      grainScale: 120,
      patchScale: 6,
      macroScale: 2,
      colorVariation: 0.15,
      roughnessVar: 0.06,
      bumpAmp: 0.3,
      wear: 0,
      weathering: 0.2,
      seed: 21,
    };
    return (u, v) => {
      const sample = sampleProfile(profile, u, v);
      const stones = cellSpots(u, v, 34, 0.55, 0.5);
      const fine = tileFbm(u, v, 120, 3);
      const dirt = tileFbm(u, v, 6, 3);
      const stoneShade = mixN(0.55, 1.05, stones);
      const shade = stoneShade * (0.8 + 0.3 * fine);
      let r = base[0] * shade;
      let g = base[1] * shade;
      let b = base[2] * shade;
      const dirtK = smooth01(0.55, 0.85, dirt) * 0.5;
      r = mixN(r, base[0] * 0.7 * (0.6 + 0.3 * fine), dirtK);
      g = mixN(g, base[1] * 0.62 * (0.6 + 0.3 * fine), dirtK);
      b = mixN(b, base[2] * 0.5 * (0.6 + 0.3 * fine), dirtK);
      return {
        r: clamp01(r),
        g: clamp01(g),
        b: clamp01(b),
        height: clamp01(sample.height * 0.6 + stones * 0.34 + fine * 0.12),
        rough: clamp01(0.9 - stones * 0.08),
        metal: 0.01,
        ao: clamp01(1 - stones * 0.25),
      };
    };
  },

  /** 混凝土板缝：骨料、气孔、裂缝与两块板之间的沉降缝。tone 为底色灰度。 */
  concrete_slab: (params) => {
    const tone = num(params, "tone", 0.53);
    const jointK = num(params, "joint", 1);
    const profile: MaterialProfile = {
      baseColor: [tone, tone, tone * 0.96],
      roughRange: [0.72, 0.92],
      metalness: 0,
      grainScale: 180,
      patchScale: 5,
      macroScale: 2,
      colorVariation: 0.13,
      roughnessVar: 0.1,
      bumpAmp: 0.25,
      wear: 0.1,
      weathering: 0.35,
      seed: 7,
    };
    return (u, v) => {
      const base = sampleProfile(profile, u, v);
      const mid = tileFbm(u, v, 12, 5);
      const fine = tileFbm(u, v, 180, 3);
      const pore = cellSpots(u, v, 70, 0.35, 0.3);
      const pore2 = cellSpots(u, v, 160, 0.5, 0.22);
      const crackBand = Math.abs(tileFbm(u, v, 6, 5) - 0.5);
      const crack =
        (1 - smooth01(0.004, 0.012, crackBand)) * smooth01(0.45, 0.62, tileFbm(u, v, 3, 2));
      const chip = smooth01(0.68, 0.86, tileFbm(u, v, 5, 4) + (fine - 0.5) * 0.12);
      const jd = Math.min(u, 1 - u, v, 1 - v);
      const joint = (1 - smooth01(0.0015, 0.003, jd)) * jointK;
      const jstain = smooth01(0, 0.06, jd) * (1 - smooth01(0.06, 0.09, jd));

      let c = base.r;
      c *= 1 - smooth01(0.55, 0.8, tileFbm(u, v, 4, 5)) * 0.3;
      c = mixN(c, 0.4 + 0.14 * fine, chip * 0.75);
      c *= 1 - pore * 0.5 - pore2 * 0.2 - crack * 0.6;
      c *= 1 - jstain * 0.25;
      c = mixN(c, 0.1, joint);

      let rough = base.rough;
      rough = mixN(rough, 0.95, chip);
      rough = mixN(rough, 0.62, smooth01(0.55, 0.8, tileFbm(u, v, 4, 5)) * 0.3);

      const height =
        base.height +
        (mid - 0.5) * 0.25 +
        (fine - 0.5) * 0.12 -
        pore * 0.35 -
        pore2 * 0.08 -
        crack * 0.2 -
        joint * 0.55;
      const ao = base.ao - pore * 0.5 - crack * 0.5 - joint * 0.6 - chip * 0.15;
      return {
        r: clamp01(c * 1.02),
        g: clamp01(c * 0.99),
        b: clamp01(c * 0.95),
        height: clamp01(height),
        rough: clamp01(rough),
        metal: 0,
        ao: clamp01(ao),
      };
    };
  },

  /** 镀锌钢：锌花结晶、白锈与锈斑。rust 为锈斑强度倍率。 */
  galvanized: (params) => {
    const base = color(params, "baseColor", [0.56, 0.58, 0.6]);
    const rustK = num(params, "rust", 1);
    const profile: MaterialProfile = {
      baseColor: base,
      roughRange: [0.28, 0.42],
      metalness: 1,
      grainScale: 200,
      patchScale: 20,
      macroScale: 2,
      colorVariation: 0.12,
      roughnessVar: 0.08,
      bumpAmp: 0.12,
      wear: 0.1,
      weathering: 0.2,
      seed: 31,
    };
    return (u, v) => {
      const sample = sampleProfile(profile, u, v);
      const spangle = tileFbm(u, v, 22, 2);
      const fineSp = tileFbm(u, v, 50, 2);
      const big = tileFbm(u, v, 2, 4);
      const fine = tileFbm(u, v, 200, 2);
      const mid = tileFbm(u, v, 20, 4);
      const sp = mixN(spangle, fineSp, 0.35);
      const whiteRust = smooth01(0.55, 0.85, tileFbm(u, v, 6, 5)) * (0.4 + 0.6 * tileFbm(u, v, 90, 3));
      const rust = smooth01(0.62, 0.82, tileFbm(u, v, 9, 4)) * rustK;
      const tone = (0.72 + 0.4 * sp) * (0.92 + 0.16 * big);

      let r = sample.r * tone;
      let g = sample.g * tone;
      let b = sample.b * tone;
      r = mixN(r, 0.74, whiteRust * 0.4);
      g = mixN(g, 0.74, whiteRust * 0.4);
      b = mixN(b, 0.72, whiteRust * 0.4);
      r = mixN(r, 0.42, rust);
      g = mixN(g, 0.27, rust);
      b = mixN(b, 0.16, rust);

      const rough = mixN(sample.rough + 0.28 * sp + (mid - 0.5) * 0.15 + whiteRust * 0.3, 0.9, rust);
      const metal = 1 - whiteRust * 0.45 - rust * 0.9;
      const height = 0.5 + (sp - 0.5) * 0.06 + (fine - 0.5) * 0.04 + whiteRust * 0.03;
      return {
        r: clamp01(r),
        g: clamp01(g),
        b: clamp01(b),
        height: clamp01(height),
        rough: clamp01(rough),
        metal: clamp01(metal),
        ao: clamp01(1 - rust * 0.2),
      };
    };
  },

  /** 枪金属：暗色氧化层、细划痕与油污。tone 为基体灰度。 */
  gunmetal: (params) => {
    const tone = num(params, "tone", 0.16);
    const profile: MaterialProfile = {
      baseColor: [tone, tone, tone * 1.04],
      roughRange: [0.45, 0.6],
      metalness: 0.92,
      grainScale: 160,
      patchScale: 12,
      macroScale: 2,
      colorVariation: 0.1,
      roughnessVar: 0.08,
      bumpAmp: 0.15,
      wear: 0.15,
      weathering: 0.1,
      seed: 23,
    };
    return (u, v) => {
      const sample = sampleProfile(profile, u, v);
      const fine = tileFbm(u, v, 160, 3);
      const mid = tileFbm(u, v, 12, 4);
      const big = tileFbm(u, v, 2, 4);
      const wear = smooth01(0.66, 0.92, tileFbm(u, v, 4, 5) + (fine - 0.5) * 0.1);
      const line = (phase: number, freq: number, width: number): number =>
        1 - smooth01(width, width * 2.2, Math.abs(Math.sin((u * freq + v * 0.35 + phase) * Math.PI)));
      const scratches = Math.max(line(0.3, 26, 0.004), line(1.2, 57, 0.003) * 0.7);
      const oil = smooth01(0.4, 0.75, tileFbm(u, v, 3, 4));

      let c = sample.r * (0.8 + 0.4 * big + 0.12 * (mid - 0.5));
      c *= 1 - oil * 0.35;
      c = mixN(c, 0.32, scratches * (0.3 + 0.4 * wear));
      const rough = sample.rough + (mid - 0.5) * 0.1 - oil * 0.14 - scratches * 0.25 - wear * 0.12;
      const metal = 0.92 - wear * 0.1;
      const height = sample.height + (fine - 0.5) * 0.08 - scratches * 0.12;
      return {
        r: clamp01(c * 1.01),
        g: clamp01(c),
        b: clamp01(c * 1.04),
        height: clamp01(height),
        rough: clamp01(rough),
        metal: clamp01(metal),
        ao: clamp01(1 - scratches * 0.08),
      };
    };
  },

  /** 旧漆钢板：漆面、掉漆、底漆与流挂。 */
  painted_steel: (params) => {
    const base = color(params, "baseColor", [0.52, 0.53, 0.52]);
    const profile: MaterialProfile = {
      baseColor: base,
      roughRange: [0.32, 0.44],
      metalness: 0,
      grainScale: 200,
      patchScale: 14,
      macroScale: 2,
      colorVariation: 0.1,
      roughnessVar: 0.06,
      bumpAmp: 0.12,
      wear: 0.2,
      weathering: 0.15,
      seed: 29,
    };
    return (u, v) => {
      const sample = sampleProfile(profile, u, v);
      const fine = tileFbm(u, v, 200, 2);
      const mid = tileFbm(u, v, 14, 4);
      const big = tileFbm(u, v, 2, 4);
      const chip = smooth01(0.62, 0.82, tileFbm(u, v, 6, 4) + (fine - 0.5) * 0.12);
      const grime = smooth01(0.45, 0.8, tileFbm(u, v, 3, 5));
      const deep = smooth01(0.78, 0.9, tileFbm(u, v, 14, 4));
      const streak = smooth01(0.55, 0.85, tileFbm(u, v, 8, 3)) * smooth01(0.3, 0.8, tileFbm(u, v, 2, 3));

      const shade = 0.86 + 0.2 * (mid - 0.5) + 0.12 * (big - 0.5);
      let r = sample.r * shade;
      let g = sample.g * shade;
      let b = sample.b * shade;
      r = mixN(r, 0.18, grime * 0.28);
      g = mixN(g, 0.18, grime * 0.28);
      b = mixN(b, 0.17, grime * 0.28);
      // 掉漆先露底漆，再深一点露钢
      r = mixN(r, 0.37, chip * 0.9);
      g = mixN(g, 0.36, chip * 0.9);
      b = mixN(b, 0.33, chip * 0.9);
      r = mixN(r, 0.45, deep * chip * 0.4);
      g = mixN(g, 0.44, deep * chip * 0.4);
      b = mixN(b, 0.42, deep * chip * 0.4);
      r = mixN(r, 0.2, streak * 0.18);
      g = mixN(g, 0.19, streak * 0.18);
      b = mixN(b, 0.17, streak * 0.18);

      let rough = sample.rough + grime * 0.12 + (mid - 0.5) * 0.06;
      rough = mixN(rough, 0.74, chip * 0.8);
      const metal = deep * chip * 0.35;
      const height = sample.height + (fine - 0.5) * 0.04 + (mid - 0.5) * 0.03 - chip * 0.09;
      const ao = 1 - chip * 0.12 - grime * 0.06;
      return {
        r: clamp01(r),
        g: clamp01(g),
        b: clamp01(b),
        height: clamp01(height),
        rough: clamp01(rough),
        metal: clamp01(metal),
        ao: clamp01(ao),
      };
    };
  },

  /** 木板拼板：板缝、年轮、钉眼与风化。boards 为拼板数，rings 为年轮频率。 */
  wood_boards: (params) => {
    const boards = Math.max(1, Math.round(num(params, "boards", 4)));
    const rings = num(params, "rings", 44);
    const profile: MaterialProfile = {
      baseColor: [0.58, 0.49, 0.38],
      roughRange: [0.7, 0.9],
      metalness: 0,
      grainScale: 26,
      patchScale: 3,
      macroScale: 1,
      colorVariation: 0.16,
      roughnessVar: 0.15,
      bumpAmp: 0.4,
      wear: 0.1,
      weathering: 0.2,
      seed: 11,
    };
    return (u, v) => {
      const base = sampleProfile(profile, u, v);
      const fv = v * boards;
      const frac = fv - Math.floor(fv);
      const seamD = Math.min(frac, 1 - frac);
      const seam = 1 - smooth01(0.008, 0.022, seamD);
      const wob = tileFbm(u, v, 3, 2);
      const ringRaw = (v * rings + (wob - 0.5) * 2.4) % 1;
      const ring = ((ringRaw % 1) + 1) % 1;
      const late = smooth01(0.5, 0.92, ring) * (1 - smooth01(0.92, 1, ring));
      const fib = tileFbm(u, v, 9, 3);
      const fib2 = tileFbm(u, v, 26, 3);
      const knot = cellSpots(u, v, 10, 0.12, 0.35);
      const grey = smooth01(0.2, 0.68, tileFbm(u, v, 2, 5));
      const dirt = smooth01(0.55, 0.85, tileFbm(u, v, 4, 5));
      const crack = smooth01(0.84, 0.87, tileFbm(u, v, 7, 3)) * smooth01(0.45, 0.65, tileFbm(u, v, 5, 3));

      const tone = (0.85 + 0.6 * (fib - 0.5) + 0.4 * (fib2 - 0.5)) * (0.78 + 0.44 * tileFbm(u, v, 1, 3));
      let r = mixN(0.58, 0.36, late * 0.9) * 1.02 * tone;
      let g = mixN(0.49, 0.28, late * 0.9) * tone;
      let b = mixN(0.38, 0.2, late * 0.9) * 0.94 * tone;
      r = mixN(r, 0.23, knot * 0.5);
      g = mixN(g, 0.15, knot * 0.5);
      b = mixN(b, 0.09, knot * 0.5);
      r = mixN(r, 0.47, grey * 0.7);
      g = mixN(g, 0.465, grey * 0.7);
      b = mixN(b, 0.45, grey * 0.7);
      r *= 1 - dirt * 0.35 - crack * 0.55 - seam * 0.55;
      g *= 1 - dirt * 0.35 - crack * 0.55 - seam * 0.55;
      b *= 1 - dirt * 0.35 - crack * 0.55 - seam * 0.55;

      const rough = base.rough + (fib - 0.5) * 0.15 + grey * 0.08 - knot * 0.15;
      const height =
        base.height + (fib - 0.5) * 0.4 + (late - 0.5) * 0.2 + (fib2 - 0.5) * 0.15 - seam * 0.35;
      const ao = base.ao - seam * 0.5 - crack * 0.5 - knot * 0.25;
      return {
        r: clamp01(r),
        g: clamp01(g),
        b: clamp01(b),
        height: clamp01(height),
        rough: clamp01(rough),
        metal: 0,
        ao: clamp01(ao),
      };
    };
  },

  /**
   * 皮肤：角色近景用。动漫脸的观感要求是「极低频色差 + 极细颗粒」，
   * 所以明度只做 ±4% 的颊部泛红与毛孔颗粒，粗糙度波动也很小——
   * 皮肤一旦做出强斑块就会变成「脏」，这是与建筑脏化面（concrete/rust）相反的取向。
   */
  skin: (params) => {
    const base = color(params, "baseColor", [0.86, 0.70, 0.62]);
    const flush = color(params, "flushColor", [0.92, 0.58, 0.54]);
    const scale = num(params, "scale", 3);
    const flushAmount = num(params, "flush", 0.35);
    const pores = num(params, "pores", 180);
    const profile: MaterialProfile = {
      baseColor: base,
      roughRange: [0.58, 0.66],
      metalness: 0,
      grainScale: 180,
      patchScale: 3,
      macroScale: 2,
      colorVariation: 0.04,
      roughnessVar: 0.03,
      bumpAmp: 0.06,
      wear: 0,
      weathering: 0,
      seed: 61,
    };
    return (u, v) => {
      const sample = sampleProfile(profile, u, v);
      const blush = smooth01(0.25, 0.85, tileFbm(u * scale, v * scale, 3, 3));
      const pore = noise2(u * pores, v * pores);
      const fine = fbm2(u * 40, v * 40, 2);
      const warm = blush * flushAmount;
      const shade = 0.98 + (fine - 0.5) * 0.05 + (pore - 0.5) * 0.035;
      return {
        r: clamp01(mixN(sample.r, flush[0], warm) * shade),
        g: clamp01(mixN(sample.g, flush[1], warm) * shade),
        b: clamp01(mixN(sample.b, flush[2], warm) * shade),
        // 高度只留毛孔级：皮肤不应有肉眼可见的起伏，否则会像皮革。
        height: clamp01(0.5 + (pore - 0.5) * 0.25),
        rough: clamp01(mixN(sample.rough, 0.58, warm * 0.5)),
        metal: 0,
        ao: clamp01(0.97 + (pore - 0.5) * 0.03),
      };
    };
  },

  /**
   * 发丝：沿 v 方向拉长的高频条纹，模拟束状走向。
   * 关键是各向异性比要足够大（u 高频、v 低频），否则会读成「布料」。
   */
  hair_strand: (params) => {
    const base = color(params, "baseColor", [0.13, 0.16, 0.28]);
    const tip = color(params, "tipColor", [0.30, 0.44, 0.72]);
    const strands = num(params, "strands", 26);
    const aniso = num(params, "aniso", 0.06);
    const profile: MaterialProfile = {
      baseColor: base,
      roughRange: [0.28, 0.46],
      metalness: 0,
      grainScale: 26,
      patchScale: 4,
      macroScale: 2,
      colorVariation: 0.18,
      roughnessVar: 0.08,
      bumpAmp: 0.4,
      wear: 0,
      weathering: 0,
      seed: 67,
    };
    return (u, v) => {
      const sample = sampleProfile(profile, u, v);
      // 拉丝：u 方向细分多、v 方向几乎不变 → 竖向发束。
      const fiber = tileFbm(u * strands, v * strands * aniso, 8, 3);
      const clump = tileFbm(u * 4, v * 2, 4, 2);
      const along = tileFbm(u * 2, v * 12, 2, 3);
      const t = clamp01(fiber * 0.6 + clump * 0.4);
      const shade = 0.72 + 0.5 * t;
      return {
        r: clamp01(mixN(sample.r, tip[0], t * 0.55) * shade),
        g: clamp01(mixN(sample.g, tip[1], t * 0.55) * shade),
        b: clamp01(mixN(sample.b, tip[2], t * 0.55) * shade),
        // 高度做成锯齿状沟槽 → 法线贴图给出各向异性高光。
        height: clamp01(0.5 + (fiber - 0.5) * 0.9 + (along - 0.5) * 0.2),
        rough: clamp01(mixN(sample.rough, 0.5, 1 - t)),
        metal: 0,
        ao: clamp01(0.88 + 0.1 * fiber),
      };
    };
  },

  /**
   * 布料：经纬压扁的平纹组织 + 起毛。比 fabric 更「平织、密、干净」，
   * 适合裙与衬衫这类二次元服装；fabric 保留给沙袋那种粗织物。
   */
  cloth_weave: (params) => {
    const base = color(params, "baseColor", [0.20, 0.23, 0.30]);
    const weave = num(params, "weave", 96);
    const slub = num(params, "slub", 0.35);
    const profile: MaterialProfile = {
      baseColor: base,
      roughRange: [0.8, 0.9],
      metalness: 0,
      grainScale: 96,
      patchScale: 8,
      macroScale: 2,
      colorVariation: 0.1,
      roughnessVar: 0.06,
      bumpAmp: 0.2,
      wear: 0,
      weathering: 0,
      seed: 71,
    };
    return (u, v) => {
      const sample = sampleProfile(profile, u, v);
      const warp = noise2(u * weave, v * weave * 0.08);
      const weft = noise2(u * weave * 0.08, v * weave);
      const fuzz = fbm2(u * 26, v * 26, 3);
      const yarn = tileFbm(u * 8, v * 8, 8, 2);
      // 经纬交织处压暗，形成可见的织点阵。
      const knot = Math.abs(warp - weft);
      const shade = clamp01(0.9 + 0.1 * (warp + weft - 1) - 0.05 * knot);
      const mottle = 1 + (yarn - 0.5) * slub;
      return {
        r: clamp01(sample.r * shade * mottle),
        g: clamp01(sample.g * shade * mottle),
        b: clamp01(sample.b * shade * mottle),
        height: clamp01(0.35 + 0.3 * warp + 0.3 * weft - 0.2 * knot),
        rough: clamp01(mixN(sample.rough, 0.94, fuzz)),
        metal: 0,
        ao: clamp01(0.9 + 0.08 * (1 - knot)),
      };
    };
  },

  /**
   * 机能面料：平纹底 + 加强筋网格 + 轻微涂层反光。
   * 同时给高频织纹与低频结构线，远看清爽、近看有信息——3A 服装近景的常见处理。
   */
  tech_weave: (params) => {
    const base = color(params, "baseColor", [0.16, 0.20, 0.28]);
    const rib = color(params, "ribColor", [0.30, 0.36, 0.46]);
    const weave = num(params, "weave", 110);
    const ribs = num(params, "ribs", 12);
    const ribWidth = num(params, "ribWidth", 0.16);
    const profile: MaterialProfile = {
      baseColor: base,
      roughRange: [0.5, 0.66],
      metalness: 0.04,
      grainScale: 110,
      patchScale: 12,
      macroScale: 2,
      colorVariation: 0.1,
      roughnessVar: 0.08,
      bumpAmp: 0.22,
      wear: 0,
      weathering: 0,
      seed: 73,
    };
    return (u, v) => {
      const sample = sampleProfile(profile, u, v);
      const warp = noise2(u * weave, v * weave * 0.08);
      const weft = noise2(u * weave * 0.08, v * weave);
      const micro = fbm2(u * 34, v * 34, 2);
      // 加强筋：两个方向各一组低频条纹，取最大值合成网格。
      const rv = Math.abs(((v * ribs) % 1) - 0.5) * 2;
      const ru = Math.abs(((u * ribs) % 1) - 0.5) * 2;
      const ribMask = Math.max(1 - clamp01(rv / ribWidth), 1 - clamp01(ru / ribWidth));
      const shade = clamp01(0.9 + 0.1 * (warp + weft - 1));
      return {
        r: clamp01(mixN(sample.r * shade, rib[0], ribMask * 0.8) * (0.97 + 0.06 * micro)),
        g: clamp01(mixN(sample.g * shade, rib[1], ribMask * 0.8) * (0.97 + 0.06 * micro)),
        b: clamp01(mixN(sample.b * shade, rib[2], ribMask * 0.8) * (0.97 + 0.06 * micro)),
        height: clamp01(0.3 + 0.25 * warp + 0.25 * weft + 0.25 * ribMask),
        rough: clamp01(0.58 + 0.16 * micro - 0.18 * ribMask),
        metal: clamp01(0.04 * ribMask),
        ao: clamp01(0.88 + 0.1 * (1 - ribMask)),
      };
    };
  },
};

/**
 * 网格随机斑点：气孔、锌花、钉眼、锈坑共用。
 * cover 为命中概率，radius 为格内半径；结果按 3×3 邻格取最大值，接缝处不会断。
 */
function cellSpots(u: number, v: number, freq: number, cover: number, radius: number): number {
  const x = u * freq;
  const y = v * freq;
  const ix = Math.floor(x);
  const iy = Math.floor(y);
  let acc = 0;
  for (let oy = -1; oy <= 1; oy++) {
    for (let ox = -1; ox <= 1; ox++) {
      const cx = ix + ox;
      const cy = iy + oy;
      if (hash21(cx, cy) > cover) continue;
      const jx = hash21(cx + 17, cy + 31);
      const jy = hash21(cx + 53, cy + 7);
      const dx = x - (cx + 0.5 + (jx - 0.5) * 0.7);
      const dy = y - (cy + 0.5 + (jy - 0.5) * 0.7);
      const d = Math.hypot(dx, dy);
      acc = Math.max(acc, 1 - smooth01(radius * 0.55, radius, d));
    }
  }
  return acc;
}

export const SURFACE_PRESET_NAMES: readonly string[] = Object.keys(SURFACE_PRESETS).sort();

/**
 * 表面档位表：每份预设"该怎么用"的唯一出处。
 *
 * 为什么要有这张表：`normalStrength` 曾经是各使用方随手填的数字（地面类填到 16–26、
 * 集装箱填 8），没有单位也没有基准，结果同一块沥青在不同分辨率下凹凸差一倍，
 * 近景还会糊成"揉皱的锡纸"/"电视雪花"。把"强度、平铺物理尺寸、像素边长、各向异性"
 * 收进框架，使用方只查表，就不再有第二处口径。
 *
 * - `normalStrength`：UV 空间坡度（`bakeMapPixels` 内部按 256px 归一，跨分辨率等效）；
 * - `tileMeters`：一张图块对应多少米 —— 贴图按**物理尺寸**平铺，不再按物体自身 UV，
 *   于是 6m 集装箱与 12m 集装箱的波纹节距一致，不会一个大一个小；
 * - `size`：烘焙边长。256 是"近景够看 + 启动时间可接受"的折中（512 的成本是 4 倍）；
 * - `anisotropy`：侧看长墙时的各向异性档位（默认 8 在掠射角下会把波纹糊成一片）。
 */
export interface SurfaceProfile {
  readonly normalStrength: number;
  readonly tileMeters: number;
  readonly size: number;
  readonly anisotropy: number;
}

export const SURFACE_PROFILES: Readonly<Record<string, SurfaceProfile>> = {
  // 侧板波纹：节距 0.24m × 10 肋 = 2.44m 一块，与集装箱实际板宽对齐。
  corrugated: { normalStrength: 6, tileMeters: 2.44, size: 256, anisotropy: 16 },
  asphalt: { normalStrength: 4, tileMeters: 3, size: 256, anisotropy: 16 },
  concrete_slab: { normalStrength: 3, tileMeters: 2.5, size: 512, anisotropy: 16 },
  concrete: { normalStrength: 3, tileMeters: 2, size: 512, anisotropy: 16 },
  gravel: { normalStrength: 4, tileMeters: 2, size: 512, anisotropy: 16 },
  dirt: { normalStrength: 3, tileMeters: 3, size: 512, anisotropy: 16 },
  galvanized: { normalStrength: 4, tileMeters: 2, size: 512, anisotropy: 16 },
  painted_steel: { normalStrength: 4, tileMeters: 2, size: 512, anisotropy: 16 },
  gunmetal: { normalStrength: 3, tileMeters: 1, size: 512, anisotropy: 16 },
  wood_boards: { normalStrength: 6, tileMeters: 2, size: 512, anisotropy: 16 },
  wood: { normalStrength: 5, tileMeters: 1.5, size: 256, anisotropy: 8 },
  weathered_wood: { normalStrength: 5, tileMeters: 1.5, size: 256, anisotropy: 8 },
  rust: { normalStrength: 4, tileMeters: 1.5, size: 256, anisotropy: 8 },
  brushed_metal: { normalStrength: 2, tileMeters: 1, size: 256, anisotropy: 16 },
  scratch_paint: { normalStrength: 2, tileMeters: 1, size: 256, anisotropy: 8 },
  rubber: { normalStrength: 3, tileMeters: 1, size: 256, anisotropy: 8 },
  fabric: { normalStrength: 1, tileMeters: 0.5, size: 256, anisotropy: 8 },
};

/** 未知预设的兜底档位：宁可平一点，也不要糊成噪点。 */
export const DEFAULT_SURFACE_PROFILE: SurfaceProfile = {
  normalStrength: 3,
  tileMeters: 2,
  size: 256,
  anisotropy: 8,
};

/**
 * 按画质档的贴图边长倍率（乘在 profile 基准 `size` 上）。
 *
 * 低档/test 保持 256 不动；high/ultra 提到 512，只提高清档烘焙分辨率，不新增贴图通道。
 * 512 相对 256 的显存/烘焙成本是 4 倍，所以倍率只在高档放开，中档仍压在基准。
 * 倍率归这张表一份，产品侧不写 256/512 这种第二组常数。
 */
export const SURFACE_SIZE_SCALE: Readonly<Record<string, number>> = {
  test: 1,
  low: 1,
  medium: 1.5,
  high: 2,
  ultra: 2,
};

/** 取某画质档下、某预设的烘焙边长（夹在 16 与 1024 之间，对齐 2 的幂）。 */
export function surfaceSizeFor(profile: SurfaceProfile, quality?: string): number {
  const scale = SURFACE_SIZE_SCALE[quality ?? 'medium'] ?? 1;
  const raw = profile.size * scale;
  const pow = Math.pow(2, Math.round(Math.log2(Math.max(16, Math.min(1024, raw)))));
  return Math.round(pow);
}

export function surfaceProfileOf(preset: string): SurfaceProfile {
  return SURFACE_PROFILES[preset] ?? DEFAULT_SURFACE_PROFILE;
}


/** 便捷采样器：corrugated / asphalt 预设的默认参数实例，供无参直采样 (u,v)。 */
export const corrugatedSample: SurfaceFn = SURFACE_PRESETS.corrugated({});
export const asphaltSample: SurfaceFn = SURFACE_PRESETS.asphalt({});
