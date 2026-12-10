/**
 * 确定性随机：同种子 → 同序列，跨平台逐位一致。
 *
 * 音乐框架比场景更怕 Math.random：一次烘焙与下一次烘焙只要差一个样本，
 * 哈希账本就对不上，diff 也就失去意义。所以这里只提供"种子 → 流"，
 * 并且按命名通道派生：`createChannelRng(root, "track:stem:pattern:bar")`，
 * 新增一层不会扰动其它层的序列。
 */

export interface Rng {
  /** [0, 1) */
  next(): number;
  /** [-1, 1) */
  signed(): number;
  /** 整数 [0, max) */
  int(max: number): number;
  fork(salt: string): Rng;
}

/** FNV-1a 32 位：把任意字符串折成种子，够用且无依赖。 */
export function hashSeed(seed: string): number {
  let h = 0x811c9dc5;
  for (let i = 0; i < seed.length; i++) {
    h ^= seed.charCodeAt(i);
    h = Math.imul(h, 0x01000193);
  }
  return h >>> 0;
}

export function createRng(seed: string | number): Rng {
  let state = (typeof seed === "number" ? seed : hashSeed(seed)) >>> 0;
  if (state === 0) state = 0x9e3779b9;

  const next = (): number => {
    // mulberry32
    state = (state + 0x6d2b79f5) >>> 0;
    let t = state;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };

  const rng: Rng = {
    next,
    signed: () => next() * 2 - 1,
    int: (max) => Math.floor(next() * max),
    fork: (salt) => createRng(`${state >>> 0}:${salt}`),
  };
  return rng;
}

/** 命名通道：同一根种子下，不同名字得到互不干扰的序列。 */
export function createChannelRng(root: string, name: string): Rng {
  return createRng(`${root}::${name}`);
}
