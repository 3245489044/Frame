/**
 * 通用材质参考样例：把旧闭包预设（混凝土 / 木材 / 拉丝金属 / 织物 / 锈蚀）翻译成
 * 纯参数化 `GenericMaterialDecl`，供配方直接引用。
 *
 * 纪律：
 * - 样例只填剖面、层信号、高度场、平铺口径，不写闭包；
 * - 所有参数可 JSON 往返（类型名 / 数值 / 数组 / seed）；
 * - 视觉档位对齐旧预设，外观一致性由测试复核；旧 preset 闭包在兼容期保留，
 *   迁移完成后可按名称逐步下线。
 */

import type { GenericMaterialDecl } from "../genericMaterial.js";
import { WOOD_SPECIES } from "../fields/grainField.js";

/** 混凝土抹灰：细骨料 + 中尺度斑驳，低金属、高粗糙度。 */
export const genericConcrete: GenericMaterialDecl = {
  seed: 3,
  tiling: { tileMeters: 2, pitchMeters: 0.12 },
  profile: {
    baseColor: [0.36, 0.36, 0.36],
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
  },
  heightField: {
    source: "noise",
    noise: { scale: 2, octaves: 3, seed: 3 },
    baseline: 0.55,
    amplitude: 0.22,
    features: [{ type: "cellSpots", params: { freq: 34, cover: 0.55, radius: 0.5 }, weight: 0.45 }],
  },
  layers: [
    {
      id: "grain",
      signal: { op: "cellSpots", params: { freq: 34, cover: 0.55, radius: 0.5 }, weight: 0.6 },
      roughness: { target: 0.9, mask: 0.3 },
      ao: { target: 0.72 },
    },
  ],
};

/**
 * 原木：与 `presets/wood.ts` 共用同一份方向场（`fields/grainField.ts` 的 `woodField` op），
 * 剖面数值取自 `WOOD_SPECIES.hinoki` —— 这里只留声明，不再复写环带/纤维算法。
 */
export const genericWood: GenericMaterialDecl = {
  seed: WOOD_SPECIES.hinoki.seed,
  tiling: { tileMeters: 1.2 },
  profile: {
    baseColor: WOOD_SPECIES.hinoki.baseColor,
    roughRange: [WOOD_SPECIES.hinoki.roughRange[0], WOOD_SPECIES.hinoki.roughRange[1]],
    metalness: 0,
    grainScale: 24,
    patchScale: 4,
    macroScale: 2,
    colorVariation: 0.12,
    roughnessVar: 0.08,
    bumpAmp: WOOD_SPECIES.hinoki.bump,
    wear: 0,
    weathering: WOOD_SPECIES.hinoki.grey,
    seed: WOOD_SPECIES.hinoki.seed,
  },
  heightField: {
    source: "feature",
    baseline: 0.5,
    amplitude: 0.3,
    features: [{ type: "woodField", params: { species: "hinoki" }, weight: 1 }],
  },
  layers: [
    {
      id: "grain",
      signal: { op: "woodField", params: { species: "hinoki" }, weight: 0.8 },
      tint: { shade: 0.92 },
      roughness: { target: 0.72, mask: 0.35 },
    },
  ],
};

/** 拉丝金属：各向异性拉长条纹，高金属、低粗糙度。 */
export const genericBrushedMetal: GenericMaterialDecl = {
  seed: 9,
  tiling: { tileMeters: 1, pitchMeters: 0.05 },
  profile: {
    baseColor: [0.62, 0.64, 0.66],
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
  },
  heightField: {
    source: "feature",
    baseline: 0.5,
    amplitude: 0.16,
    features: [
      { type: "anisotropicFbm", params: { freqU: 1.5, freqV: 18, octaves: 3 }, weight: 0.7 },
    ],
  },
  layers: [
    {
      id: "brush",
      signal: { op: "anisotropicFbm", params: { freqU: 1.5, freqV: 18, octaves: 3 }, weight: 0.7 },
      tint: { shade: 0.86 },
      roughness: { target: 0.4, mask: 0.5 },
      metal: { target: 1 },
      ao: { target: 0.8 },
    },
  ],
};

/** 粗织物：经纬交织点，非金属、高粗糙度、微起伏。 */
export const genericFabric: GenericMaterialDecl = {
  seed: 47,
  tiling: { tileMeters: 0.5, pitchMeters: 0.012 },
  profile: {
    baseColor: [0.22, 0.24, 0.28],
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
  },
  heightField: {
    source: "feature",
    baseline: 0.5,
    amplitude: 0.16,
    features: [{ type: "weavePoint", params: { weave: 40, cross: 0.08 }, weight: 0.9 }],
  },
  layers: [
    {
      id: "weave",
      signal: { op: "weavePoint", params: { weave: 40, cross: 0.08 }, weight: 0.8 },
      tint: { shade: 0.8 },
      roughness: { target: 0.95, mask: 0.4 },
      ao: { target: 0.86 },
    },
  ],
};

/** 锈蚀钢板：金属基底 + 锈团遮罩，锈区降金属度、提粗糙度。 */
export const genericRust: GenericMaterialDecl = {
  seed: 12,
  tiling: { tileMeters: 1.5, pitchMeters: 0.2 },
  profile: {
    baseColor: [0.42, 0.34, 0.28],
    roughRange: [0.5, 0.72],
    metalness: 0.85,
    grainScale: 12,
    patchScale: 3,
    macroScale: 2,
    colorVariation: 0.16,
    roughnessVar: 0.12,
    bumpAmp: 0.3,
    wear: 0.15,
    weathering: 0.45,
    seed: 12,
  },
  heightField: {
    source: "feature",
    baseline: 0.5,
    amplitude: 0.2,
    features: [
      { type: "blotchMask", params: { scale: 4, lo: 0.45, hi: 0.85, seed: 12 }, weight: 0.6 },
      { type: "scratchLines", params: { freq: 24, threshold: 0.55, soft: 0.15 }, weight: 0.25 },
    ],
  },
  layers: [
    {
      id: "rust-blotch",
      signal: { op: "blotchMask", params: { scale: 4, lo: 0.45, hi: 0.85, seed: 12 }, weight: 0.8 },
      tint: { color: [0.34, 0.18, 0.1], mask: 0.7 },
      roughness: { target: 0.9, mask: 0.7 },
      metal: { factor: 0.15 },
      ao: { target: 0.75 },
    },
  ],
};

/** 通用样例登记表：名称 → 描述符；与旧预设名对齐，便于配方迁移对照。 */
export const GENERIC_SAMPLES: Readonly<Record<string, GenericMaterialDecl>> = {
  concrete: genericConcrete,
  wood: genericWood,
  brushed_metal: genericBrushedMetal,
  fabric: genericFabric,
  rust: genericRust,
};
