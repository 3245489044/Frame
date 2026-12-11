import { qualityRank, type Quality } from '../quality.js';

export interface RenderTargetSizes {
  scene: { width: number; height: number };
  half: { width: number; height: number };
  bloom: { width: number; height: number }[];
  streak: { width: number; height: number };
  reflection: { width: number; height: number };
  sunVisibility: { width: 16; height: 9 };
  adaptation: { width: 1; height: 1 };
}

export function msaaSamples(quality: Quality, webgl2: boolean): number {
  if (!webgl2) return 0;
  const rank = qualityRank(quality);
  return rank >= 3 ? 4 : rank === 2 ? 2 : 0;
}

/**
 * 平面反射的分辨率倍率。
 *
 * 反射只被地面/水洼按扰动 UV 采样一次，且带菲涅尔衰减，1:1 分辨率带来的收益远小于
 * 一遍完整场景渲染的成本（见 Docs/性能瓶颈分析-2026-12-08.md B2）。
 * 因此 high 取 1/2、ultra 取 3/4：肉眼只在水线附近能看出差别。
 */
export function planarReflectionScale(quality: Quality): number {
  const rank = qualityRank(quality);
  return rank >= 4 ? 0.75 : rank === 3 ? 0.5 : rank === 2 ? 0.5 : 0;
}

/** SSAO 接触暗部参数：半径（米）越大覆盖越广，强度控制暗部压深。 */
export interface SsaoPolicy {
  readonly radius: number;
  readonly intensity: number;
}

/**
 * SSAO 半径/强度按档收敛。
 *
 * AO 采样核越大、模糊步幅越宽，低档位用更小半径与更弱强度压住填充与暗部脏污；
 * medium 起开启，high/ultra 略放大半径以贴合近景接缝与内角。半径单位为米，
 * 不改深度采样、不新增贴图。test/low 不开 SSAO（见 pipeline 开关），这里给兜底值。
 */
export function ssaoPolicy(quality: Quality): SsaoPolicy {
  const rank = qualityRank(quality);
  if (rank >= 4) return { radius: 1.1, intensity: 1.7 };
  if (rank === 3) return { radius: 1.0, intensity: 1.6 };
  if (rank === 2) return { radius: 0.85, intensity: 1.5 };
  return { radius: 0.7, intensity: 1.3 };
}

/** Pure size policy extracted from PostPipeline.setSize; values remain in drawing-buffer pixels. */
export function computeRenderTargetSizes(
  width: number,
  height: number,
  quality: Quality,
): RenderTargetSizes {
  const w = Math.max(2, Math.floor(width));
  const h = Math.max(2, Math.floor(height));
  const hw = Math.max(2, Math.ceil(w / 2));
  const hh = Math.max(2, Math.ceil(h / 2));
  const bloom: { width: number; height: number }[] = [];
  let dw = hw;
  let dh = hh;
  for (let i = 0; i < 6; i++) {
    bloom.push({ width: dw, height: dh });
    dw = Math.max(2, dw >> 1);
    dh = Math.max(2, dh >> 1);
  }

  const scale = planarReflectionScale(quality);
  return {
    scene: { width: w, height: h },
    half: { width: hw, height: hh },
    bloom,
    streak: { width: bloom[2].width, height: bloom[2].height },
    reflection: {
      width: Math.max(2, Math.round(w * scale)),
      height: Math.max(2, Math.round(h * scale)),
    },
    sunVisibility: { width: 16, height: 9 },
    adaptation: { width: 1, height: 1 },
  };
}
