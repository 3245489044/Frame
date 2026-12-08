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
