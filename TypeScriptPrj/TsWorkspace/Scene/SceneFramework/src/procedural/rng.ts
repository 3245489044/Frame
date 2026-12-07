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
  /** 以概率 p 返回 true。 */
  chance(p: number): boolean;
  /** 非空数组随机取一项；空数组抛出错误，禁止静默兜底。 */
  pick<T>(items: readonly T[]): T;
  /** 派生独立子序列，salt 不同则序列不同。 */
  fork(salt?: number): Rng;
}

/** FNV-1a 字符串哈希，用于把稳定名称变成 seed。 */
export function hashSeed(...parts: Array<string | number>): number {
  let hash = 0x811c9dc5;
  for (const part of parts) {
    const text = String(part);
    for (let index = 0; index < text.length; index++) {
      hash ^= text.charCodeAt(index);
      hash = Math.imul(hash, 0x01000193);
    }
    hash ^= 0x9e;
    hash = Math.imul(hash, 0x01000193);
  }
  return hash >>> 0;
}

/** mulberry32：小、快、可复现。 */
export function createRng(seed = 1): Rng {
  let state = seed >>> 0;

  const next = (): number => {
    state = (state + 0x6d2b79f5) >>> 0;
    let value = state;
    value = Math.imul(value ^ (value >>> 15), value | 1);
    value ^= value + Math.imul(value ^ (value >>> 7), value | 61);
    return ((value ^ (value >>> 14)) >>> 0) / 4294967296;
  };

  return {
    next,
    int(min, max) {
      const low = Math.ceil(Math.min(min, max));
      const high = Math.floor(Math.max(min, max));
      if (high < low) return low;
      return low + Math.floor(next() * (high - low + 1));
    },
    float(min, max) {
      return min + next() * (max - min);
    },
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
