/**
 * 角色类配方：皮肤、发丝。
 */

import { clamp01, fbm2, mixN, noise2, smooth01, tileFbm } from "../noise.js";
import { sampleProfile, type MaterialProfile } from "../profile.js";
import { readColor, readNum, type Params, type Rgb } from "../params.js";
import type { PresetFactory } from "./types.js";

/* ─── skin ─── */

const skin: PresetFactory = (params: Params) => {
  const base = readColor(params, "baseColor", [0.86, 0.70, 0.62] as Rgb);
  const flush = readColor(params, "flushColor", [0.92, 0.58, 0.54] as Rgb);
  const scale = readNum(params, "scale", 3);
  const flushAmount = readNum(params, "flush", 0.35);
  const pores = readNum(params, "pores", 180);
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
};

/* ─── hair_strand ─── */

const hairStrand: PresetFactory = (params: Params) => {
  const base = readColor(params, "baseColor", [0.13, 0.16, 0.28] as Rgb);
  const tip = readColor(params, "tipColor", [0.30, 0.44, 0.72] as Rgb);
  const strands = readNum(params, "strands", 26);
  const aniso = readNum(params, "aniso", 0.06);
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
};

export const CHARACTER_PRESETS: Readonly<Record<string, PresetFactory>> = {
  skin,
  hair_strand: hairStrand,
};
