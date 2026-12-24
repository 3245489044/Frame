/**
 * 砖石土工类配方：混凝土、混凝土板、沥青、裸土、碎石。
 */

import { clamp01, mixN, smooth01, tileFbm } from "../noise.js";
import { applyProfileOverrides, sampleProfile, type MaterialProfile } from "../profile.js";
import { readColor, readNum, readInt, type Params, type Rgb } from "../params.js";
import { cellSpots, crackBand } from "../features.js";
import { composeSample } from "../sampleBuilder.js";
import type { PresetFactory } from "./types.js";

/* ─── concrete ─── */

const concrete: PresetFactory = (params: Params) => {
  const base = readColor(params, "baseColor", [0.36, 0.36, 0.36] as Rgb);
  const profile: MaterialProfile = applyProfileOverrides({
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
  }, params);
  const sd = readInt(params, "seed", 0);
  return (u, v) => {
    const sample = sampleProfile(profile, u, v);
    const patches = tileFbm(u * 2, v * 2, 2, 3, sd);
    return composeSample(sample, {
      metal: 0,
      height: clamp01(0.55 * sample.height + 0.45 * patches),
      ao: clamp01(0.72 + 0.24 * patches),
    });
  };
};

/* ─── asphalt ─── */

const asphalt: PresetFactory = (params: Params) => {
  const darkness = readNum(params, "darkness", 0.085);
  const profile: MaterialProfile = applyProfileOverrides({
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
  }, params);
  const sd = readInt(params, "seed", 0);
  return (u, v) => {
    const sample = sampleProfile(profile, u, v);
    const agg = tileFbm(u, v, 160, 3, sd) * 0.55 + tileFbm(u, v, 420, 2, sd) * 0.45;
    const patch = smooth01(0.48, 0.62, tileFbm(u, v, 4, 4, sd));
    const crack = crackBand(u, v, 6, 0.02, (13 ^ sd));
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
};

/* ─── dirt ─── */

const dirt: PresetFactory = (params: Params) => {
  const base = readColor(params, "baseColor", [0.34, 0.28, 0.19] as Rgb);
  const dry = readNum(params, "dry", 0.5);
  const profile: MaterialProfile = applyProfileOverrides({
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
  }, params);
  const sd = readInt(params, "seed", 0);
  return (u, v) => {
    const sample = sampleProfile(profile, u, v);
    const macro = tileFbm(u, v, 3, 4, sd);
    const fine = tileFbm(u, v, 90, 3, sd);
    const clump = tileFbm(u, v, 10, 4, sd);
    const grassTint = smooth01(0.62, 0.85, tileFbm(u * 1.6, v * 1.6, 2, 3, sd));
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
};

/* ─── gravel ─── */

const gravel: PresetFactory = (params: Params) => {
  const base = readColor(params, "baseColor", [0.38, 0.36, 0.33] as Rgb);
  const profile: MaterialProfile = applyProfileOverrides({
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
  }, params);
  const sd = readInt(params, "seed", 0);
  return (u, v) => {
    const sample = sampleProfile(profile, u, v);
    const stones = cellSpots(u, v, 34, 0.55, 0.5, sd);
    const fine = tileFbm(u, v, 120, 3, sd);
    const dirtMask = tileFbm(u, v, 6, 3, sd);
    const stoneShade = mixN(0.55, 1.05, stones);
    const shade = stoneShade * (0.8 + 0.3 * fine);
    let r = base[0] * shade;
    let g = base[1] * shade;
    let b = base[2] * shade;
    const dirtK = smooth01(0.55, 0.85, dirtMask) * 0.5;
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
};

/* ─── concrete_slab ─── */

const concreteSlab: PresetFactory = (params: Params) => {
  const tone = readNum(params, "tone", 0.53);
  const jointK = readNum(params, "joint", 1);
  const profile: MaterialProfile = applyProfileOverrides({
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
  }, params);
  const sd = readInt(params, "seed", 0);
  return (u, v) => {
    const base = sampleProfile(profile, u, v);
    const mid = tileFbm(u, v, 12, 5, sd);
    const fine = tileFbm(u, v, 180, 3, sd);
    const pore = cellSpots(u, v, 70, 0.35, 0.3, sd);
    const pore2 = cellSpots(u, v, 160, 0.5, 0.22, sd);
    const crack = crackBand(u, v, 6, 0.012, (7 ^ sd)) * smooth01(0.45, 0.62, tileFbm(u, v, 3, 2, (7 ^ sd)));
    const chip = smooth01(0.68, 0.86, tileFbm(u, v, 5, 4, sd) + (fine - 0.5) * 0.12);
    const jd = Math.min(u, 1 - u, v, 1 - v);
    const joint = (1 - smooth01(0.0015, 0.003, jd)) * jointK;
    const jstain = smooth01(0, 0.06, jd) * (1 - smooth01(0.06, 0.09, jd));

    let c = base.r;
    c *= 1 - smooth01(0.55, 0.8, tileFbm(u, v, 4, 5, sd)) * 0.3;
    c = mixN(c, 0.4 + 0.14 * fine, chip * 0.75);
    c *= 1 - pore * 0.5 - pore2 * 0.2 - crack * 0.6;
    c *= 1 - jstain * 0.25;
    c = mixN(c, 0.1, joint);

    let rough = base.rough;
    rough = mixN(rough, 0.95, chip);
    rough = mixN(rough, 0.62, smooth01(0.55, 0.8, tileFbm(u, v, 4, 5, sd)) * 0.3);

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
};

export const MASONRY_PRESETS: Readonly<Record<string, PresetFactory>> = {
  concrete,
  concrete_slab: concreteSlab,
  asphalt,
  dirt,
  gravel,
};
