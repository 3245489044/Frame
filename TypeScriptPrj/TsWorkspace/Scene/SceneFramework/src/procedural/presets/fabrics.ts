/**
 * 织物与橡胶类配方：粗织物、平织面料、机能面料、橡胶。
 */

import { clamp01, fbm2, mixN, noise2, tileFbm } from "../noise.js";
import { applyProfileOverrides, sampleProfile, type MaterialProfile } from "../profile.js";
import { readColor, readNum, type Params, type Rgb } from "../params.js";
import { weavePoint } from "../features.js";
import { composeSample } from "../sampleBuilder.js";
import type { PresetFactory } from "./types.js";

/* ─── fabric ─── */

const fabric: PresetFactory = (params: Params) => {
  const base = readColor(params, "baseColor", [0.22, 0.24, 0.28] as Rgb);
  const weave = readNum(params, "weave", 40);
  const profile: MaterialProfile = applyProfileOverrides({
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
  }, params);
  return (u, v) => {
    const sample = sampleProfile(profile, u, v);
    const wu = noise2(u * weave, v * weave * 0.6);
    const wv = noise2(u * weave * 0.6, v * weave);
    const fuzz = fbm2(u * 12, v * 12, 3);
    const shade = clamp01(0.8 + 0.2 * ((wu + wv) * 0.5));
    return composeSample(sample, {
      shade,
      roughTarget: 0.95,
      roughMask: fuzz,
      metal: 0,
      height: clamp01(0.45 * wu + 0.45 * wv + 0.1 * fuzz),
      ao: clamp01(0.86 + 0.1 * fuzz),
    });
  };
};

/* ─── rubber ─── */

const rubber: PresetFactory = (params: Params) => {
  const base = readColor(params, "baseColor", [0.07, 0.07, 0.08] as Rgb);
  const profile: MaterialProfile = applyProfileOverrides({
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
  }, params);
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
};

/* ─── cloth_weave ─── */

const clothWeave: PresetFactory = (params: Params) => {
  const base = readColor(params, "baseColor", [0.20, 0.23, 0.30] as Rgb);
  const weave = readNum(params, "weave", 96);
  const slub = readNum(params, "slub", 0.35);
  const profile: MaterialProfile = applyProfileOverrides({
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
  }, params);
  return (u, v) => {
    const sample = sampleProfile(profile, u, v);
    const { warp, weft, knot } = weavePoint(u, v, weave, 0.08);
    const fuzz = fbm2(u * 26, v * 26, 3);
    const yarn = tileFbm(u * 8, v * 8, 8, 2);
    // 经纬交织处压暗，形成可见的织点阵。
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
};

/* ─── tech_weave ─── */

const techWeave: PresetFactory = (params: Params) => {
  const base = readColor(params, "baseColor", [0.16, 0.20, 0.28] as Rgb);
  const rib = readColor(params, "ribColor", [0.30, 0.36, 0.46] as Rgb);
  const weave = readNum(params, "weave", 110);
  const ribs = readNum(params, "ribs", 12);
  const ribWidth = readNum(params, "ribWidth", 0.16);
  const profile: MaterialProfile = applyProfileOverrides({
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
  }, params);
  return (u, v) => {
    const sample = sampleProfile(profile, u, v);
    const { warp, weft } = weavePoint(u, v, weave, 0.08);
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
};

export const FABRIC_PRESETS: Readonly<Record<string, PresetFactory>> = {
  fabric,
  rubber,
  cloth_weave: clothWeave,
  tech_weave: techWeave,
};
