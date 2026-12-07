/**
 * 表面预设：纯函数 (u,v) → SurfaceSample，逐像素可复现。
 *
 * 放在本包而不是烘焙器里，是为了让「烘焙」与「运行期重建」共用同一份图案定义：
 * 产品文件（.glb）只带走预设名与参数，运行期按同一函数重新生成贴图，
 * 于是同一份视觉既不需要内嵌图片，也不会在两端悄悄分叉。
 */

import { clamp01, fbm2, mixN, noise2, smooth01, tileFbm } from "./noise.js";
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
    const scale = num(params, "scale", 6);
    const contrast = num(params, "contrast", 1);
    return (u, v) => {
      const grain = tileFbm(u * scale, v * scale, 8, 4);
      const patches = tileFbm(u * 2, v * 2, 2, 3);
      const shade = clamp01(0.78 + 0.22 * mixN(grain, patches, 0.35) * contrast);
      return {
        r: base[0] * shade,
        g: base[1] * shade,
        b: base[2] * shade,
        height: clamp01(0.55 * grain + 0.45 * patches),
        rough: clamp01(0.84 + 0.08 * grain),
        metal: 0,
        ao: clamp01(0.72 + 0.24 * patches),
      };
    };
  },

  brushed_metal: (params) => {
    const base = color(params, "baseColor", [0.62, 0.64, 0.66]);
    const stretch = num(params, "aniso", 18);
    return (u, v) => {
      // 横向拉长：u 低频、v 高频 → 拉丝。
      const streak = tileFbm(u * 1.5, v * stretch, 4, 3);
      const macro = tileFbm(u * 3, v * 3, 3, 2);
      const shade = clamp01(0.86 + 0.14 * streak);
      return {
        r: base[0] * shade + 0.04 * macro,
        g: base[1] * shade + 0.04 * macro,
        b: base[2] * shade + 0.05 * macro,
        height: clamp01(0.7 * streak + 0.3 * macro),
        rough: clamp01(0.26 + 0.14 * streak),
        metal: 1,
        ao: clamp01(0.8 + 0.15 * macro),
      };
    };
  },

  wood: (params) => {
    const base = color(params, "baseColor", [0.42, 0.28, 0.16]);
    const rings = num(params, "rings", 6);
    return (u, v) => {
      const warp = tileFbm(u * 2, v * 4, 2, 3);
      const fine = tileFbm(u * 24, v * 6, 24, 3);
      const ring = 0.5 + 0.5 * Math.sin((warp * rings + fine * 0.25) * Math.PI * 2);
      const shade = clamp01(0.55 + 0.45 * ring) * (0.85 + 0.15 * fine);
      return {
        r: base[0] * shade,
        g: base[1] * shade,
        b: base[2] * shade,
        height: clamp01(0.6 * ring + 0.4 * fine),
        rough: clamp01(0.52 + 0.12 * fine),
        metal: 0,
        ao: clamp01(0.85 + 0.12 * fine),
      };
    };
  },

  fabric: (params) => {
    const base = color(params, "baseColor", [0.22, 0.24, 0.28]);
    const weave = num(params, "weave", 40);
    return (u, v) => {
      const wu = noise2(u * weave, v * weave * 0.6);
      const wv = noise2(u * weave * 0.6, v * weave);
      const fuzz = fbm2(u * 12, v * 12, 3);
      const shade = clamp01(0.8 + 0.2 * ((wu + wv) * 0.5));
      return {
        r: base[0] * shade,
        g: base[1] * shade,
        b: base[2] * shade,
        height: clamp01(0.45 * wu + 0.45 * wv + 0.1 * fuzz),
        rough: clamp01(0.9 + 0.05 * fuzz),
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
    return (u, v) => {
      const blotch = tileFbm(u * scale, v * scale, 3, 4);
      const grain = tileFbm(u * 60, v * 60, 2, 3);
      const rust = smooth01(0.45, 0.85, blotch * rustAmount + grain * 0.15);
      const iron = smooth01(0.4, 0.75, tileFbm(u * 3, v * 3, 2, 3));
      const rustR = mixN(0.18, 0.45, grain);
      const rustG = mixN(0.1, 0.22, grain);
      const rustB = mixN(0.06, 0.1, grain);
      const shade = clamp01(0.75 + 0.25 * iron);
      return {
        r: mixN(base[0] * shade, rustR, rust),
        g: mixN(base[1] * shade, rustG, rust),
        b: mixN(base[2] * shade, rustB, rust),
        height: clamp01(0.4 * blotch + 0.6 * grain),
        rough: clamp01(mixN(0.35, 0.92, rust)),
        metal: clamp01(0.85 * (1 - rust)),
        ao: clamp01(0.7 + 0.25 * blotch),
      };
    };
  },

  /** 划痕漆面：清漆底色 + 沿单向的细划痕，局部露底。 */
  scratch_paint: (params) => {
    const base = color(params, "baseColor", [0.3, 0.32, 0.34]);
    const scratch = num(params, "scratch", 24);
    return (u, v) => {
      // v 高频、u 低频 → 纵向细线；阈值化挑出稀疏划痕。
      const line = noise2(u * 2, v * scratch);
      const scratches = smooth01(0.82, 0.98, line);
      const undercoat = smooth01(0.5, 0.7, tileFbm(u * 4, v * 4, 2, 3));
      const shade = clamp01(0.9 + 0.1 * undercoat);
      return {
        r: mixN(base[0] * shade, 0.5, scratches * 0.5),
        g: mixN(base[1] * shade, 0.5, scratches * 0.5),
        b: mixN(base[2] * shade, 0.5, scratches * 0.5),
        height: clamp01(0.5 * undercoat - 0.25 * scratches),
        rough: clamp01(mixN(0.32, 0.7, scratches)),
        metal: 0.1,
        ao: clamp01(0.85 + 0.1 * undercoat),
      };
    };
  },

  /** 橡胶：粗颗粒 + 哑光，无金属感，高度起伏小。 */
  rubber: (params) => {
    const base = color(params, "baseColor", [0.07, 0.07, 0.08]);
    const scale = num(params, "scale", 30);
    return (u, v) => {
      const grain = tileFbm(u * scale, v * scale, 2, 3);
      const macro = tileFbm(u * 3, v * 3, 2, 2);
      const shade = clamp01(0.82 + 0.18 * grain);
      return {
        r: base[0] * shade + 0.02 * macro,
        g: base[1] * shade + 0.02 * macro,
        b: base[2] * shade + 0.02 * macro,
        height: clamp01(0.35 * grain + 0.2 * macro),
        rough: clamp01(0.88 + 0.08 * grain),
        metal: 0,
        ao: clamp01(0.8 + 0.15 * macro),
      };
    };
  },

  /** 旧木纹：比 wood 更粗的年轮 + 干湿色差斑块（户外风化木）。 */
  weathered_wood: (params) => {
    const base = color(params, "baseColor", [0.34, 0.29, 0.22]);
    const rings = num(params, "rings", 8);
    return (u, v) => {
      const warp = tileFbm(u * 2, v * 5, 2, 3);
      const fine = tileFbm(u * 28, v * 8, 24, 3);
      const weather = tileFbm(u * 2, v * 2, 2, 3);
      const ring = 0.5 + 0.5 * Math.sin((warp * rings + fine * 0.2) * Math.PI * 2);
      const shade = clamp01(0.5 + 0.5 * ring) * (0.7 + 0.3 * weather);
      return {
        r: base[0] * shade,
        g: base[1] * shade,
        b: base[2] * shade,
        height: clamp01(0.55 * ring + 0.45 * fine),
        rough: clamp01(0.7 + 0.15 * fine),
        metal: 0,
        ao: clamp01(0.78 + 0.18 * weather),
      };
    };
  },
};

/* ─── 内容级纯采样（Saltline 场景迁入）──────────────────────────
 * 这些函数 (u,v) → SurfaceSample，只依赖本包噪声工具，不碰 Canvas/THREE/DOM。
 * 它们是 content 侧的表面配方示例；框架只提供采样管线与噪声，色板/纹路归属内容层。
 */

/** 波纹金属板：肋条余弦起伏 + 纵向 streaks + 锈斑 + 搭接缝。 */
export function corrugatedSample(u: number, v: number): SurfaceSample {
  const TAU = Math.PI * 2;
  const w = u * 10;
  const cz = 0.5 + 0.5 * Math.cos(w * TAU);
  const big = fbm2(u * 2, v * 2, 4);
  const streak = fbm2(u * 40, v * 1, 3);
  const streak2 = fbm2(u * 10, v * 1, 3);
  const lapV = 1 - smooth01(0.0015, 0.004, Math.abs(v - 0.012) * 2.286);
  const lapZone = (1 - smooth01(0, 0.32, (v - 0.012) * 2.286)) * (v >= 0.012 ? 1 : 0);
  const fi = Math.floor(w + 0.5);
  const onC = ((fi % 5) + 5) % 5 === 0 ? 1 : 0;
  const fd = Math.hypot(((w - fi) / 10) * 0.762, (v - 0.5) * 2.286);
  const fast = onC * (1 - smooth01(0.006, 0.008, fd));
  const washer = onC * (1 - smooth01(0.011, 0.014, fd)) * (1 - fast);
  const rg = fbm2(u * 90, v * 270, 3);
  const which = smooth01(0.45, 0.7, fbm2(u * 3, v * 1, 3));
  const rust = smooth01(0.5, 0.95, lapZone * which * (0.55 + 0.9 * streak) + (rg - 0.5) * 0.22) * (0.5 + 0.5 * rg);

  const tone = (0.9 + 0.2 * (big - 0.5)) * (0.95 + 0.1 * (streak2 - 0.5));
  let r = 0.43 * tone;
  let g = 0.47 * tone;
  let b = 0.52 * tone;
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

  let rough = 0.5 + (streak2 - 0.5) * 0.14 + (big - 0.5) * 0.12;
  rough = mixN(rough, 0.8, dirtV);
  rough = mixN(rough, 0.92, rust);
  const metal = 0.72 * (1 - rust * 0.9) * (1 - dirtV * 0.6);
  const ao = mixN(0.72, 1.0, smooth01(0, 0.6, cz)) * (1 - lapV * 0.4);
  const height = cz * 0.9 + (noise2(u * 160, v * 480) - 0.5) * 0.008 + fast * 0.05 - lapV * 0.03;
  return { r, g, b, height, rough, metal, ao };
}

/** 沥青：0..1 无缝平铺，骨料 / 补丁 / 裂缝。 */
export function asphaltSample(u: number, v: number): SurfaceSample {
  const agg = tileFbm(u, v, 160, 3) * 0.55 + tileFbm(u, v, 420, 2) * 0.45;
  const patch = smooth01(0.48, 0.62, tileFbm(u, v, 4, 4));
  const crack = 1 - smooth01(0, 0.02, Math.abs(tileFbm(u, v, 6, 5) - 0.5));
  let c = 0.085 + 0.06 * agg;
  c *= 1 - 0.28 * patch;
  c *= 1 - 0.4 * crack;
  return {
    r: c * 1.02,
    g: c,
    b: c * 0.97,
    height: agg * 0.18 + patch * 0.25 - crack * 0.35,
    rough: 0.88 - agg * 0.08 + crack * 0.06,
    metal: 0.02,
    ao: 1 - crack * 0.4 - patch * 0.05,
  };
}

export const SURFACE_PRESET_NAMES: readonly string[] = Object.keys(SURFACE_PRESETS).sort();
