/**
 * 噪声域描述与求值 —— 引擎无关纯计算。
 *
 * 背景：`profile.ts` 与各预设闭包此前各自按 macro/patch/grain/spot 调用 tileFbm / voronoi2，
 * 尺度、倍频、seed、域扭曲散落在闭包里。这里把「一张坐标上采哪几档噪声」收成一份可 JSON
 * 往返的描述符；剖面、图层树、高度场共用同一套域采样，避免同一种颗粒在两边频率不一致。
 *
 * 纪律：
 * - 只输出 0..1 标量/胞元距离，不写颜色、粗糙度等材质结论；
 * - 默认走周期平铺噪声，保证烘焙贴图 0..1 无缝；
 * - 同描述符同坐标逐位一致，不读时间、随机数或 DOM。
 */

import { clamp01, domainWarp, tileFbm, voronoi2 } from "./noise.js";

/** 基底噪声类型。v1 只保留可平铺的周期噪声；非平铺 fbm 留作后续三平面扩展。 */
export type NoiseDomainType = "tileFbm" | "voronoi" | "none";

/** 噪声域描述符：可 JSON 往返，scale 为一块贴图内的周期数。 */
export interface NoiseDomainDecl {
  readonly type?: NoiseDomainType;
  /** 基底周期数（一块贴图内）；缺省 4。 */
  readonly scale?: number;
  /** fbm 倍频数；缺省 4。 */
  readonly octaves?: number;
  /** 哈希盐值；缺省 0（与历史噪声语义一致）。 */
  readonly seed?: number;
  /** 域扭曲幅度（坐标单位）；0 = 不扭曲。 */
  readonly warp?: number;
  /** 扭曲尺度；缺省 1。 */
  readonly warpScale?: number;
  /** Voronoi 胞元抖动 0..1；缺省 0.75。 */
  readonly jitter?: number;
}

/** 三档尺度域采样结果，口径与 `ProfileDomain` 对齐。 */
export interface DomainSample {
  readonly macro: number;
  readonly patch: number;
  readonly grain: number;
  /** 胞元最近距离；无离散结构时为 1。 */
  readonly spot: number;
}

/** 归一化噪声描述参数；非法值收敛到确定兜底，不抛 NaN。 */
export interface ResolvedNoiseDomain {
  readonly type: NoiseDomainType;
  readonly scale: number;
  readonly octaves: number;
  readonly seed: number;
  readonly warp: number;
  readonly warpScale: number;
  readonly jitter: number;
}

const DEFAULTS: ResolvedNoiseDomain = {
  type: "tileFbm",
  scale: 4,
  octaves: 4,
  seed: 0,
  warp: 0,
  warpScale: 1,
  jitter: 0.75,
};

function finiteNum(value: unknown, fallback: number, min: number, max: number): number {
  if (typeof value !== "number" || !Number.isFinite(value)) return fallback;
  return Math.min(max, Math.max(min, value));
}

/** 解析噪声描述符；缺省字段给确定兜底，尺度夹到正区间。 */
export function resolveNoiseDomain(decl: NoiseDomainDecl | undefined): ResolvedNoiseDomain {
  if (!decl) return { ...DEFAULTS };
  const type = decl.type === "voronoi" || decl.type === "none" ? decl.type : DEFAULTS.type;
  return {
    type,
    scale: finiteNum(decl.scale, DEFAULTS.scale, 0.01, 1024),
    octaves: Math.round(finiteNum(decl.octaves, DEFAULTS.octaves, 1, 8)),
    seed: typeof decl.seed === "number" && Number.isFinite(decl.seed) ? decl.seed : DEFAULTS.seed,
    warp: finiteNum(decl.warp, DEFAULTS.warp, 0, 1),
    warpScale: finiteNum(decl.warpScale, DEFAULTS.warpScale, 0.01, 1024),
    jitter: finiteNum(decl.jitter, DEFAULTS.jitter, 0, 1),
  };
}

/** 按域扭曲规则取采样坐标；warp=0 时原样返回，不引入额外噪声调用。 */
function warpedCoordinates(u: number, v: number, domain: ResolvedNoiseDomain): [number, number] {
  if (domain.warp <= 0) return [u, v];
  return domainWarp(u, v, domain.warpScale, domain.warp, domain.seed);
}

/** 单档周期噪声采样；type=none 时返回中性 0.5。 */
export function sampleNoise(domain: ResolvedNoiseDomain, u: number, v: number): number {
  if (domain.type === "none") return 0.5;
  const [wu, wv] = warpedCoordinates(u, v, domain);
  if (domain.type === "voronoi") {
    return voronoi2(wu * domain.scale, wv * domain.scale, 0, domain.seed, domain.jitter).f1;
  }
  return tileFbm(wu, wv, domain.scale, domain.octaves, domain.seed);
}

/**
 * 三档尺度域采样。
 *
 * - macro：低频大面色差；
 * - patch：中尺度斑驳/团块；
 * - grain：细颗粒/毛孔/骨料；
 * - spot：Voronoi 胞元距离，供坑点/颗粒/锈坑使用。
 *
 * 三档共用同一 seed 与扭曲规则；频率按 1 : 1/scale : scale 派生，避免各档各写一份频率。
 */
export function sampleDomain(decl: NoiseDomainDecl | undefined, u: number, v: number): DomainSample {
  const base = resolveNoiseDomain(decl);
  const macro = sampleNoise({ ...base, scale: Math.max(1, base.scale * 0.5), octaves: Math.min(base.octaves, 3) }, u, v);
  const patch = sampleNoise(base, u, v);
  const grain = sampleNoise({ ...base, scale: Math.max(2, base.scale * 4), octaves: Math.min(base.octaves, 3) }, u, v);
  const spot =
    base.type === "voronoi"
      ? grain
      : voronoi2(u * base.scale, v * base.scale, 0, base.seed, base.jitter).f1;
  return {
    macro: clamp01(macro),
    patch: clamp01(patch),
    grain: clamp01(grain),
    spot: clamp01(spot),
  };
}
