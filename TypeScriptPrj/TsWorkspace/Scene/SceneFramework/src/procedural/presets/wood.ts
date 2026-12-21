/**
 * 木质类配方：原木、风化木、拼板木板。
 */

import { clamp01, mixN, smooth01, tileFbm } from "../noise.js";
import { applyProfileOverrides, sampleProfile, type MaterialProfile } from "../profile.js";
import { readColor, readInt, readNum, type Params, type Rgb } from "../params.js";
import { cellSpots, growthRings, plankSeam } from "../features.js";
import { composeSample } from "../sampleBuilder.js";
import type { PresetFactory } from "./types.js";

/* ─── wood ─── */

const wood: PresetFactory = (params: Params) => {
  const base = readColor(params, "baseColor", [0.42, 0.28, 0.16] as Rgb);
  const rings = readNum(params, "rings", 6);
  const profile: MaterialProfile = applyProfileOverrides({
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
  }, params);
  return (u, v) => {
    const sample = sampleProfile(profile, u, v);
    const warp = tileFbm(u * 2, v * 4, 2, 3);
    const fine = tileFbm(u * 24, v * 6, 24, 3);
    const ring = growthRings(warp, fine, rings, 0.25);
    const shade = clamp01(0.55 + 0.45 * ring) * (0.85 + 0.15 * fine);
    return composeSample(sample, {
      shade,
      roughTarget: 0.64,
      roughMask: fine,
      metal: 0,
      height: clamp01(0.6 * ring + 0.4 * fine),
      ao: clamp01(0.85 + 0.12 * fine),
    });
  };
};

/* ─── weathered_wood ─── */

const weatheredWood: PresetFactory = (params: Params) => {
  const base = readColor(params, "baseColor", [0.34, 0.29, 0.22] as Rgb);
  const rings = readNum(params, "rings", 8);
  const profile: MaterialProfile = applyProfileOverrides({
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
  }, params);
  return (u, v) => {
    const sample = sampleProfile(profile, u, v);
    const warp = tileFbm(u * 2, v * 5, 2, 3);
    const fine = tileFbm(u * 28, v * 8, 24, 3);
    const weather = tileFbm(u * 2, v * 2, 2, 3);
    const ring = growthRings(warp, fine, rings, 0.2);
    const shade = clamp01(0.5 + 0.5 * ring) * (0.7 + 0.3 * weather);
    return composeSample(sample, {
      shade,
      roughTarget: 0.85,
      roughMask: fine,
      metal: 0,
      height: clamp01(0.55 * ring + 0.45 * fine),
      ao: clamp01(0.78 + 0.18 * weather),
    });
  };
};

/* ─── wood_boards ─── */

const woodBoards: PresetFactory = (params: Params) => {
  const boards = readInt(params, "boards", 4, 1);
  const rings = readNum(params, "rings", 44);
  const profile: MaterialProfile = applyProfileOverrides({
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
  }, params);
  return (u, v) => {
    const base = sampleProfile(profile, u, v);
    const { seam } = plankSeam(v, boards, 0.008);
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
};

export const WOOD_PRESETS: Readonly<Record<string, PresetFactory>> = {
  wood,
  weathered_wood: weatheredWood,
  wood_boards: woodBoards,
};
