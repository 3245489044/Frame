/**
 * 布局随机流：一个 seed 派生四条互不干扰的序列。
 *
 * layout 只决定房间图与门，loot 只决定搜刮点，spawn 只决定刷怪点，decor 只决定
 * 模板抖动与散件。改内容预算不会挪动空间结构，这是“同一种子可复现”的前提。
 *
 * 不使用 Math.random，也不持有全局状态；每个 Rng 都是独立 mulberry32 实例。
 */

import { createRng, hashSeed, type Rng } from "scene-framework";

export type LayoutStreamName = "layout" | "loot" | "spawn" | "decor" | "building";

export interface LayoutStreams {
  readonly layout: Rng;
  readonly loot: Rng;
  readonly spawn: Rng;
  readonly decor: Rng;
  readonly building: Rng;
}

/** 数字与字符串分开编码，避免 seed=1 与 seed="1" 撞同一序列。 */
function seedKey(seed: string | number): string {
  return typeof seed === "number" ? `n:${seed}` : `s:${seed}`;
}

export function createLayoutStreams(seed: string | number): LayoutStreams {
  const key = seedKey(seed);
  return {
    layout: createRng(hashSeed("layout", key)),
    loot: createRng(hashSeed("loot", key)),
    spawn: createRng(hashSeed("spawn", key)),
    decor: createRng(hashSeed("decor", key)),
    building: createRng(hashSeed("building", key)),
  };
}

/** 单条命名流，供只需要一条序列的调用方使用（如工具链按流名重放）。 */
export function createLayoutStream(name: LayoutStreamName, seed: string | number): Rng {
  return createRng(hashSeed(name, seedKey(seed)));
}
