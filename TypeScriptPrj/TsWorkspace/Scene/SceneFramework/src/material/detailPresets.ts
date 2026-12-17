/**
 * D5 · 第二层细节法线 / 近景纹理密度声明档（纯值层，零 THREE、零 GLSL）。
 *
 * 口径：
 * - 贴图内嵌法线给骨料 / 板缝的宏观起伏；本档声明叠加的**第二层微观法线强度**与
 *   **近景纹理平铺密度**（世界米尺度），补近景才看得见的毛孔 / 颗粒 / 木纹细丝；
 * - 与运行时 `SurfaceDetailOptions` 字段对齐，但本层只持有可序列化数值与纯函数合并，不注入 shader、不构造纹理；
 * - 平铺密度用"世界米 / 平铺单元"口径：6m 墙与 30m 墙不被同一张图拉成两种尺度，
 *   近景 2m 内表面仍可读毛孔 / 板缝 / 颗粒。
 *
 * 边界：本层不计算 fbm、不烘焙贴图；构建期烘焙 / 运行期采样属实例通道落地后的环节。
 */

import { clamp } from '../math/num.js';
import type { MaterialFamily } from './familyPresets.js';

/** 第二层细节档位（按 D5 五族给默认微观法线与密度）。 */
export interface DetailPreset {
  /** 对齐的 D5 材质族。 */
  readonly family: MaterialFamily;
  /** 第二层微观法线强度 0..1（0 = 不扰动法线）；与贴图内嵌法线解耦叠加。 */
  readonly microNormal: number;
  /** 微观平铺单元世界尺寸（米）：越小近景颗粒越密。 */
  readonly tileMeters: number;
  /** 宏观色差平铺单元世界尺寸（米）：打断大面纯色。 */
  readonly macroMeters: number;
  /** 宏观色差强度 0..1。 */
  readonly variation: number;
  /** 第三尺度斑驳单元世界尺寸（米）：比宏观细、比颗粒粗，打断平铺重复节奏。 */
  readonly patchMeters: number;
  /** 斑驳强度 0..1。 */
  readonly patch: number;
}

/** 局部覆写项：全部可选，缺省取族档。 */
export interface DetailOverride {
  readonly microNormal?: number;
  readonly tileMeters?: number;
  readonly macroMeters?: number;
  readonly variation?: number;
  readonly patchMeters?: number;
  readonly patch?: number;
}

/** 五族细节默认档。数值为 3A 常规区间缺省，美术可在 spec 覆写。 */
export const DETAIL_PRESETS: Readonly<Record<MaterialFamily, DetailPreset>> = {
  metal: {
    family: 'metal',
    microNormal: 0.18,
    tileMeters: 0.18,
    macroMeters: 2.5,
    variation: 0.1,
    patchMeters: 0.7,
    patch: 0.09,
  },
  polymer: {
    family: 'polymer',
    microNormal: 0.14,
    tileMeters: 0.26,
    macroMeters: 4.0,
    variation: 0.16,
    patchMeters: 1.1,
    patch: 0.13,
  },
  textile: {
    family: 'textile',
    microNormal: 0.26,
    tileMeters: 0.12,
    macroMeters: 2.5,
    variation: 0.16,
    patchMeters: 0.6,
    patch: 0.12,
  },
  energy: {
    family: 'energy',
    microNormal: 0.05,
    tileMeters: 0.5,
    macroMeters: 3.0,
    variation: 0.05,
    patchMeters: 1.0,
    patch: 0.04,
  },
  colloid: {
    family: 'colloid',
    microNormal: 0.08,
    tileMeters: 0.3,
    macroMeters: 3.5,
    variation: 0.08,
    patchMeters: 1.2,
    patch: 0.06,
  },
};

/** 数值夹取区间（与 normalize 口径一致，不越界）。 */
const RANGE = {
  microNormal: { min: 0, max: 1 },
  variation: { min: 0, max: 1 },
  patch: { min: 0, max: 1 },
  meters: { min: 0.02, max: 64 },
} as const;

/** 取族细节档；未知族回退 polymer 档（高粗糙低反射的中性口径）。 */
export function detailPreset(family: MaterialFamily): DetailPreset {
  return DETAIL_PRESETS[family] ?? DETAIL_PRESETS.polymer;
}

/**
 * 合并族档与局部覆写：族值打底，覆写逐项覆盖；数值夹取到合法区间。
 * 纯函数：不修改入参，返回新档位；不构造 THREE / 纹理。
 */
export function applyDetailPreset(family: MaterialFamily, override: DetailOverride = {}): DetailPreset {
  const base = detailPreset(family);
  return {
    family,
    microNormal: clamp(override.microNormal ?? base.microNormal, RANGE.microNormal.min, RANGE.microNormal.max),
    tileMeters: clamp(override.tileMeters ?? base.tileMeters, RANGE.meters.min, RANGE.meters.max),
    macroMeters: clamp(override.macroMeters ?? base.macroMeters, RANGE.meters.min, RANGE.meters.max),
    variation: clamp(override.variation ?? base.variation, RANGE.variation.min, RANGE.variation.max),
    patchMeters: clamp(override.patchMeters ?? base.patchMeters, RANGE.meters.min, RANGE.meters.max),
    patch: clamp(override.patch ?? base.patch, RANGE.patch.min, RANGE.patch.max),
  };
}

/**
 * 近景纹理密度判据：微观平铺单元在近景 2m 视距内应仍可读（单元尺度 ≤ 阈值）。
 * 返回 true = 该档近景不"一片糊"；供门禁 / 诊断对照，不参与着色。
 */
export function nearFieldReadable(preset: DetailPreset, nearMeters = 2): boolean {
  // 近景视距内至少应容纳约 6 个微观单元；单元越密越可读。
  return nearMeters / Math.max(preset.tileMeters, 0.02) >= 6;
}
