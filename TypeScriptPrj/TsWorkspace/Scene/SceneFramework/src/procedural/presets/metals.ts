/**
 * 金属类配方：拉丝金属、锈蚀、划痕漆面、波纹板、镀锌、枪金属、旧漆钢板。
 */

import { clamp01, fbm2, mixN, noise2, smooth01, tileFbm } from "../noise.js";
import { applyProfileOverrides, sampleProfile, type MaterialProfile } from "../profile.js";
import { readColor, readNum, readInt, type Params, type Rgb } from "../params.js";
import { blotchMask, scratchLines } from "../features.js";
import { composeSample, rustLayer } from "../sampleBuilder.js";
import type { PresetFactory } from "./types.js";

/* ─── brushed_metal ─── */

const brushedMetal: PresetFactory = (params: Params) => {
  const base = readColor(params, "baseColor", [0.62, 0.64, 0.66] as Rgb);
  const stretch = readNum(params, "aniso", 18);
  const profile: MaterialProfile = applyProfileOverrides({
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
  }, params);
  const sd = readInt(params, "seed", 0);
  return (u, v) => {
    // 横向拉长：u 低频、v 高频 → 拉丝。
    const sample = sampleProfile(profile, u, v);
    const streak = tileFbm(u * 1.5, v * stretch, 4, 3, sd);
    const macro = tileFbm(u * 3, v * 3, 3, 2, sd);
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
};

/* ─── rust ─── */

const rust: PresetFactory = (params: Params) => {
  const base = readColor(params, "baseColor", [0.32, 0.2, 0.13] as Rgb);
  const rustAmount = readNum(params, "rustAmount", 0.6);
  const scale = readNum(params, "scale", 5);
  const profile: MaterialProfile = applyProfileOverrides({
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
  }, params);
  const sd = readInt(params, "seed", 0);
  return (u, v) => {
    const sample = sampleProfile(profile, u, v);
    const blotch = tileFbm(u * scale, v * scale, 3, 4, sd);
    const grain = tileFbm(u * 60, v * 60, 2, 3, sd);
    const rust = smooth01(0.45, 0.85, blotch * rustAmount + grain * 0.15);
    const iron = smooth01(0.4, 0.75, tileFbm(u * 3, v * 3, 2, 3, sd));
    const layer = rustLayer(grain);
    const shade = clamp01(0.75 + 0.25 * iron);
    const tint: Rgb = [
      mixN(sample.r * shade, layer.tint[0], rust),
      mixN(sample.g * shade, layer.tint[1], rust),
      mixN(sample.b * shade, layer.tint[2], rust),
    ];
    return composeSample(sample, {
      rawColor: tint,
      roughTarget: layer.rough,
      roughMask: rust,
      metal: 0.85 * (1 - rust),
      height: clamp01(0.4 * blotch + 0.6 * grain),
      ao: clamp01(0.7 + 0.25 * blotch),
    });
  };
};

/* ─── scratch_paint ─── */

const scratchPaint: PresetFactory = (params: Params) => {
  const base = readColor(params, "baseColor", [0.3, 0.32, 0.34] as Rgb);
  const scratch = readNum(params, "scratch", 24);
  const profile: MaterialProfile = applyProfileOverrides({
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
  }, params);
  const sd = readInt(params, "seed", 0);
  return (u, v) => {
    const sample = sampleProfile(profile, u, v);
    // v 高频、u 低频 → 纵向细线；阈值化挑出稀疏划痕。
    const scratches = scratchLines(u, v, scratch, 0.82, 0.16, sd);
    const undercoat = smooth01(0.5, 0.7, tileFbm(u * 4, v * 4, 2, 3, sd));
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
};

/* ─── corrugated ─── */

const corrugated: PresetFactory = (params: Params) => {
  const base = readColor(params, "baseColor", [0.43, 0.47, 0.52] as Rgb);
  const pitch = Math.max(2, readNum(params, "pitch", 10));
  const rustK = readNum(params, "rust", 1);
  const profile: MaterialProfile = applyProfileOverrides({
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
  }, params);
  const sd = readInt(params, "seed", 0);
  return (u, v) => {
    const sample = sampleProfile(profile, u, v);
    const TAU = Math.PI * 2;
    const w = u * pitch;
    const cz = 0.5 + 0.5 * Math.cos(w * TAU);
    const big = fbm2(u * 2, v * 2, 4, sd);
    const streak = fbm2(u * 40, v * 1, 3, sd);
    const streak2 = fbm2(u * 10, v * 1, 3, sd);
    const lapV = 1 - smooth01(0.0015, 0.004, Math.abs(v - 0.012) * 2.286);
    const lapZone = (1 - smooth01(0, 0.32, (v - 0.012) * 2.286)) * (v >= 0.012 ? 1 : 0);
    const fi = Math.floor(w + 0.5);
    const onC = ((fi % 5) + 5) % 5 === 0 ? 1 : 0;
    const fd = Math.hypot(((w - fi) / pitch) * 0.762, (v - 0.5) * 2.286);
    const fast = onC * (1 - smooth01(0.006, 0.008, fd));
    const washer = onC * (1 - smooth01(0.011, 0.014, fd)) * (1 - fast);
    const rg = fbm2(u * 90, v * 270, 3, sd);
    const which = smooth01(0.45, 0.7, fbm2(u * 3, v * 1, 3, sd));
    const rust = smooth01(0.5, 0.95, lapZone * which * (0.55 + 0.9 * streak) + (rg - 0.5) * 0.22) * (0.5 + 0.5 * rg) * rustK;

    const tone = (0.9 + 0.2 * (big - 0.5)) * (0.95 + 0.1 * (streak2 - 0.5));
    let r = sample.r * tone;
    let g = sample.g * tone;
    let b = sample.b * tone;
    const white = smooth01(0.6, 0.9, streak) * 0.12;
    r = mixN(r, 0.6, white);
    g = mixN(g, 0.62, white);
    b = mixN(b, 0.64, white);
    const dirtV = (1 - cz) * smooth01(0.4, 0.75, fbm2(u * 3, v * 2, 4, sd)) * 0.5;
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
    const height = cz * 0.9 + (noise2(u * 160, v * 480, 0, sd) - 0.5) * 0.008 + fast * 0.05 - lapV * 0.03;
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
};

/* ─── galvanized ─── */

const galvanized: PresetFactory = (params: Params) => {
  const base = readColor(params, "baseColor", [0.56, 0.58, 0.6] as Rgb);
  const rustK = readNum(params, "rust", 1);
  const profile: MaterialProfile = applyProfileOverrides({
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
  }, params);
  const sd = readInt(params, "seed", 0);
  return (u, v) => {
    const sample = sampleProfile(profile, u, v);
    const spangle = tileFbm(u, v, 22, 2, sd);
    const fineSp = tileFbm(u, v, 50, 2, sd);
    const big = tileFbm(u, v, 2, 4, sd);
    const fine = tileFbm(u, v, 200, 2, sd);
    const mid = tileFbm(u, v, 20, 4, sd);
    const sp = mixN(spangle, fineSp, 0.35);
    const whiteRust = smooth01(0.55, 0.85, tileFbm(u, v, 6, 5, sd)) * (0.4 + 0.6 * tileFbm(u, v, 90, 3, sd));
    const rust = blotchMask(u, v, 9, 0.62, 0.82, (31 ^ sd)) * rustK;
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
};

/* ─── gunmetal ─── */

const gunmetal: PresetFactory = (params: Params) => {
  const tone = readNum(params, "tone", 0.16);
  const profile: MaterialProfile = applyProfileOverrides({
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
  }, params);
  const sd = readInt(params, "seed", 0);
  return (u, v) => {
    const sample = sampleProfile(profile, u, v);
    const fine = tileFbm(u, v, 160, 3, sd);
    const mid = tileFbm(u, v, 12, 4, sd);
    const big = tileFbm(u, v, 2, 4, sd);
    const wear = smooth01(0.66, 0.92, tileFbm(u, v, 4, 5, sd) + (fine - 0.5) * 0.1);
    const line = (phase: number, freq: number, width: number): number =>
      1 - smooth01(width, width * 2.2, Math.abs(Math.sin((u * freq + v * 0.35 + phase) * Math.PI)));
    const scratches = Math.max(line(0.3, 26, 0.004), line(1.2, 57, 0.003) * 0.7);
    const oil = smooth01(0.4, 0.75, tileFbm(u, v, 3, 4, sd));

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
};

/* ─── painted_steel ─── */

const paintedSteel: PresetFactory = (params: Params) => {
  const base = readColor(params, "baseColor", [0.52, 0.53, 0.52] as Rgb);
  const profile: MaterialProfile = applyProfileOverrides({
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
  }, params);
  const sd = readInt(params, "seed", 0);
  return (u, v) => {
    const sample = sampleProfile(profile, u, v);
    const fine = tileFbm(u, v, 200, 2, sd);
    const mid = tileFbm(u, v, 14, 4, sd);
    const big = tileFbm(u, v, 2, 4, sd);
    const chip = smooth01(0.62, 0.82, tileFbm(u, v, 6, 4, sd) + (fine - 0.5) * 0.12);
    const grime = smooth01(0.45, 0.8, tileFbm(u, v, 3, 5, sd));
    const deep = smooth01(0.78, 0.9, tileFbm(u, v, 14, 4, sd));
    const streak = smooth01(0.55, 0.85, tileFbm(u, v, 8, 3, sd)) * smooth01(0.3, 0.8, tileFbm(u, v, 2, 3, sd));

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
};

export const METAL_PRESETS: Readonly<Record<string, PresetFactory>> = {
  brushed_metal: brushedMetal,
  rust,
  scratch_paint: scratchPaint,
  corrugated,
  galvanized,
  gunmetal,
  painted_steel: paintedSteel,
};
