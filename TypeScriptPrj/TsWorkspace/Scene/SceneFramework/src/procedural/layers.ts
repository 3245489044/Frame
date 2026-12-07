/**
 * 多图层材质混合 —— 引擎无关纯计算协议。
 *
 * 单件材质此前只有「一个预设出一张图」。磨损、污渍、漆面这类细节本质是多层叠加：
 * 基色层打底，磨损层按朝向/边角露出，污渍层按位置成团。这里把图层定义为可组合的纯函数，
 * 混合权重由位置 / 法线朝向 / 曲率衰减给出，输出仍是统一的 SurfaceSample。
 *
 * 纪律：图层与混合器都不依赖 Canvas/THREE/DOM；权重 0..1，逐通道线性混合，
 * 同参数同位置逐位一致。
 */

import { clamp01, mixN, smooth01 } from "./noise.js";
import type { SurfaceSample } from "./surface.js";

/** 图层采样：给定归一化位置 (u,v) 与该点法线，返回该层样本。 */
export type LayerSampleFn = (u: number, v: number, normal?: readonly [number, number, number]) => SurfaceSample;

/** 权重衰减条件：可按 UV 区间、法线朝向、边缘距离开关；缺省权重恒为 1。 */
export interface LayerWeight {
  /** 图层基础强度 0..1（缺省 1）；与衰减权重相乘。 */
  readonly strength?: number;
  /** 只在该 UV 矩形内生效 [u0,u1,v0,v1]；缺省全域。 */
  readonly region?: readonly [number, number, number, number];
  /** 法线与该方向点积超过阈值才生效（朝向磨损，如棱边/顶面）。 */
  readonly normalAligned?: readonly [readonly [number, number, number], number];
  /** 距 UV 边缘的衰减宽度（0..0.5）；边缘处权重收到 0。 */
  readonly edgeFade?: number;
}

export interface MaterialLayer {
  readonly sample: LayerSampleFn;
  readonly weight?: LayerWeight;
}

function inRegion(u: number, v: number, region: readonly [number, number, number, number]): boolean {
  return u >= region[0] && u <= region[1] && v >= region[2] && v <= region[3];
}

/** 计算某层在 (u,v,normal) 处的混合权重 0..1。 */
export function layerWeight(weight: LayerWeight | undefined, u: number, v: number, normal?: readonly [number, number, number]): number {
  let w = clamp01(weight?.strength ?? 1);
  if (!weight) return w;
  if (weight.region && !inRegion(u, v, weight.region)) return 0;
  if (weight.normalAligned && normal) {
    const [dir, threshold] = weight.normalAligned;
    const dot = normal[0] * dir[0] + normal[1] * dir[1] + normal[2] * dir[2];
    w *= smooth01(threshold, Math.min(1, threshold + 0.25), dot);
  }
  if (weight.edgeFade && weight.edgeFade > 0) {
    const du = Math.min(u, 1 - u);
    const dv = Math.min(v, 1 - v);
    const d = Math.min(du, dv);
    w *= clamp01(d / weight.edgeFade);
  }
  return clamp01(w);
}

function mixSample(a: SurfaceSample, b: SurfaceSample, t: number): SurfaceSample {
  return {
    r: mixN(a.r, b.r, t),
    g: mixN(a.g, b.g, t),
    b: mixN(a.b, b.b, t),
    height: mixN(a.height, b.height, t),
    rough: mixN(a.rough, b.rough, t),
    metal: mixN(a.metal, b.metal, t),
    ao: mixN(a.ao, b.ao, t),
  };
}

/**
 * 逐层叠加：第一层为基色，其后每层按权重混入。
 * 权重之和不做归一化——基色层始终垫底，上层按权重覆盖，避免低权重层把基色冲淡到灰。
 */
export function blendLayers(
  layers: readonly MaterialLayer[],
  u: number,
  v: number,
  normal?: readonly [number, number, number],
): SurfaceSample | null {
  if (layers.length === 0) return null;
  const base = layers[0] as MaterialLayer;
  let result = base.sample(u, v, normal);
  for (let i = 1; i < layers.length; i++) {
    const layer = layers[i] as MaterialLayer;
    const w = layerWeight(layer.weight, u, v, normal);
    if (w <= 0) continue;
    result = mixSample(result, layer.sample(u, v, normal), w);
  }
  return result;
}
