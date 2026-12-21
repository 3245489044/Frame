/**
 * 光学表面配方（玻璃）：无高度起伏、无做旧、无噪声。
 *
 * 玻璃的反射 / 透射 / 清漆由 optical 类承载（materialBuilder），表面贴图不参与观感；
 * 本预设只保证"被引用时有合法采样器"，不产生拉丝 / 颗粒之类的微表面噪点。
 */

import { applyProfileOverrides, sampleProfile, type MaterialProfile } from "../profile.js";
import { readColor, type Params, type Rgb } from "../params.js";
import type { PresetFactory } from "./types.js";

const glassSmooth: PresetFactory = (params: Params) => {
  const base = readColor(params, "baseColor", [0.05, 0.085, 0.095] as Rgb);
  const profile: MaterialProfile = applyProfileOverrides({
    baseColor: base,
    roughRange: [0.04, 0.1],
    metalness: 0,
    grainScale: 1,
    patchScale: 1,
    macroScale: 1,
    colorVariation: 0,
    roughnessVar: 0.01,
    bumpAmp: 0,
    wear: 0,
    weathering: 0,
    seed: 71,
  }, params);
  return (u, v) => {
    const sample = sampleProfile(profile, u, v);
    return {
      r: sample.r,
      g: sample.g,
      b: sample.b,
      height: 0.5,
      rough: sample.rough,
      metal: 0,
      ao: 1,
    };
  };
};

export const GLASS_PRESETS: Readonly<Record<string, PresetFactory>> = {
  glass_smooth: glassSmooth,
};