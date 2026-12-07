/**
 * 表面预设：纯函数 (u,v) → SurfaceSample，逐像素可复现。
 *
 * 放在本包而不是烘焙器里，是为了让「烘焙」与「运行期重建」共用同一份图案定义：
 * 产品文件（.glb）只带走预设名与参数，运行期按同一函数重新生成贴图，
 * 于是同一份视觉既不需要内嵌图片，也不会在两端悄悄分叉。
 */

import { clamp01, fbm2, mixN, noise2, tileFbm } from "./noise.js";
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
};

export const SURFACE_PRESET_NAMES: readonly string[] = Object.keys(SURFACE_PRESETS).sort();
