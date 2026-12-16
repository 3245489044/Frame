/**
 * 确定性散列原语：无状态坐标 / 实例混合、加权噪声、可续 FNV-1a 摘要。
 *
 * 与 `procedural/rng.ts` 的分工：rng 产出一条可步进的随机流；本模块只做
 * **无状态散列**——不持序列、不产随机数，同一输入永远散出同一取值。
 * 引擎无关：零 THREE、零 DOM 依赖。
 */

/** imul 混合常数 A（第一分量乘子）。 */
export const HASH_MIX_A = 374761393;
/** imul 混合常数 B（第二分量乘子）。 */
export const HASH_MIX_B = 668265263;

/**
 * 两个分量按固定乘子 imul 后异或，返回 int32（可能为负；需要非负由调用方
 * 自行 `Math.abs` / `>>> 0`）。第三分量及以上的混合由调用方继续异或 / imul。
 */
export function imulMix(a: number, b: number): number {
  return Math.imul(a, HASH_MIX_A) ^ Math.imul(b, HASH_MIX_B);
}

/**
 * sin 确定性噪声：加权和 → [0, 1)，取小数部分。
 * 加权系数（127.1 / 311.7 / 74.7 / 269.5…）由调用方在拼加权和时声明，
 * 本函数只收口"sin × 43758.5453 取小数部分"这一段重复实现。
 */
export function sinHash01(weightedSum: number): number {
  const v = Math.sin(weightedSum) * 43758.5453;
  return v - Math.floor(v);
}

/** FNV-1a 起始偏移（offset basis）。 */
export const FNV_OFFSET = 0x811c9dc5;
/** FNV-1a 素数。 */
export const FNV_PRIME = 0x01000193;

/**
 * 31 倍累进字符串散列（旧外观相位口径保留）。
 *
 * 散列质量弱于 `hashSeed`（xmur3），只用于贴图 UV 相位这类不要求均匀性的外观
 * 派生；新代码不要选用它。返回非负整数，便于调用方直接取模。
 */
export function hashString31(text: string): number {
  let h = 0;
  for (let i = 0; i < text.length; i += 1) h = (h * 31 + text.charCodeAt(i)) | 0;
  return Math.abs(h);
}

/**
 * FNV-1a 可续摘要：逐项喂入文本增量混合，避免为上千个对象拼一个巨大的中间字符串。
 * 以既有摘要值作为 `seed` 即可在上一轮结果上继续混合。
 */
export class Fnv1aHasher {
  private state: number;

  constructor(seed: number = FNV_OFFSET) {
    this.state = seed >>> 0;
  }

  /** 喂入一段文本，续接混合；返回 this 便于链式调用。 */
  mix(text: string): this {
    let h = this.state;
    for (let i = 0; i < text.length; i++) {
      h ^= text.charCodeAt(i);
      h = Math.imul(h, FNV_PRIME);
    }
    this.state = h >>> 0;
    return this;
  }

  /** 当前 32 位摘要值。 */
  digest(): number {
    return this.state >>> 0;
  }
}
