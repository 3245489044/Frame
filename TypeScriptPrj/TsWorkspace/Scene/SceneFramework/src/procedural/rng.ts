/**
 * 确定性随机源。过程化 loc / 程序化内容只依赖 seed，不读全局 Math.random，
 * 保证同一 (seed, 输入) 的结果可复现（L-2）。
 */

export interface Rng {
  /** [0, 1) */
  next(): number;
  /** [min, max] 整数。 */
  int(min: number, max: number): number;
  /** [min, max) 浮点。 */
  float(min: number, max: number): number;
  /** [min, max) 浮点（`range` 是 Saltline 侧别名，同一语义）。 */
  range(min: number, max: number): number;
  /** 以概率 p 返回 true。 */
  chance(p: number): boolean;
  /** 非空数组随机取一项；空数组抛出错误，禁止静默兜底。 */
  pick<T>(items: readonly T[]): T;
  /** 派生独立子序列，salt 不同则序列不同。 */
  fork(salt?: number | string): Rng;
}

/** xmur3 字符串哈希：把稳定名称变成 32 位种子，避免不同串仅因低 32 位相同而撞值。 */
export function hashSeed(...parts: Array<string | number>): number {
  const text = parts.map((p) => String(p)).join("");
  let hash = 1779033703 ^ text.length;
  for (let i = 0; i < text.length; i++) {
    hash = Math.imul(hash ^ text.charCodeAt(i), 3432918353);
    hash = (hash << 13) | (hash >>> 19);
  }
  hash = Math.imul(hash ^ (hash >>> 16), 2246822507);
  hash = Math.imul(hash ^ (hash >>> 13), 3266489909);
  return (hash ^ (hash >>> 16)) >>> 0;
}

/** mulberry32：小、快、可复现。 */
export function createRng(seed: number | string = 1): Rng {
  let state = typeof seed === "number" ? seed >>> 0 : hashSeed(seed);

  const next = (): number => {
    state = (state + 0x6d2b79f5) >>> 0;
    let value = state;
    value = Math.imul(value ^ (value >>> 15), value | 1);
    value ^= value + Math.imul(value ^ (value >>> 7), value | 61);
    return ((value ^ (value >>> 14)) >>> 0) / 4294967296;
  };

  const float = (min: number, max: number): number => min + next() * (max - min);

  return {
    next,
    int(min, max) {
      const low = Math.ceil(Math.min(min, max));
      const high = Math.floor(Math.max(min, max));
      if (high < low) return low;
      return low + Math.floor(next() * (high - low + 1));
    },
    float,
    range: float,
    chance(p) {
      return next() < p;
    },
    pick(items) {
      if (items.length === 0) throw new Error("Rng.pick: 不能从空数组取值");
      return items[Math.floor(next() * items.length)];
    },
    fork(salt = 0) {
      return createRng((state ^ hashSeed(salt, 0x9e3779b9)) >>> 0);
    },
  };
}

/**
 * Park–Miller LCG（16807 / 2^31−1）。
 *
 * 程序化布点（雨丝、纸箱堆）用它而不是 createRng：只要求"同输入同结果"，
 * 不追求统计质量。它与 createRng 的序列不通用，两者不能互相替换。
 */
export function parkMiller(seed: number): () => number {
  let state = seed;
  return () => {
    state = (state * 16807) % 2147483647;
    return state / 2147483647;
  };
}

/**
 * Numerical Recipes LCG（1664525 / 1013904223）。
 *
 * 与 `createRng`（mulberry32）、`parkMiller` 序列互不通用；这是兼容旧产品
 * 私造步进口径的廉价线性同余源，只要求逐位可复现，不追求统计质量。
 */
export function numericalRecipesLcg(seed: number): () => number {
  let state = seed >>> 0;
  return () => {
    state = (state * 1664525 + 1013904223) >>> 0;
    return state / 4294967296;
  };
}
