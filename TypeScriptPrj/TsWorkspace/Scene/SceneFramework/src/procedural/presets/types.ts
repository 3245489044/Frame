/**
 * 表面预设公共类型与剖面快捷构造。
 *
 * `SurfaceFn` 为逐像素采样函数；`PresetFactory` 为配方工厂：吃参数表，返回 `SurfaceFn`。
 * 剖面（`MaterialProfile`）由各配方填好后交给 `sampleProfile` 打底。
 */

import type { MaterialProfile } from "../profile.js";
import type { SurfaceSample } from "../surface.js";
import type { Rgb } from "../params.js";

export type { Rgb } from "../params.js";
export type { MaterialProfile } from "../profile.js";

/** 逐像素表面采样函数。 */
export type SurfaceFn = (u: number, v: number) => SurfaceSample;

/** 配方工厂：参数表 → 采样函数。 */
export type PresetFactory = (params: Readonly<Record<string, unknown>>) => SurfaceFn;

/** 构造一份材质剖面的快捷默认值（各配方按需覆盖字段）。 */
export function baseProfile(overrides: Partial<MaterialProfile> & { baseColor: Rgb }): MaterialProfile {
  return {
    roughRange: [0.5, 0.7],
    metalness: 0,
    grainScale: 20,
    patchScale: 4,
    macroScale: 2,
    colorVariation: 0.12,
    roughnessVar: 0.08,
    bumpAmp: 0.25,
    wear: 0,
    weathering: 0,
    seed: 1,
    ...overrides,
  };
}
