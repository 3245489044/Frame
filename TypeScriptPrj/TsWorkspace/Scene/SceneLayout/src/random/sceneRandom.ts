/**
 * 场景随机服务：一个 seed + 一棵**路径树**。
 *
 * 核心约束：`at(path)` 是**纯函数派生**——
 *
 *   rng(path) = createRng(hashSeed(path, encodeSeed(seed)))
 *
 * 因此同一路径在任何时刻取到的都是同一条序列，与"谁先抽、谁后抽、抽了几次"无关。
 * 这解决了旧模型最大的问题：一条流按序喂 5 个模块时，往中间插一次抽样会让后面全部顺移
 * （实测：`groups.ts` 插一次 `float` → 全图房间重排，`structureDigest` 全变）。
 *
 * 为什么不用 `rng.fork(salt)`：fork 依赖当前 state，天然带顺序；路径派生是纯函数，
 * 跨进程/跨机器一致，新增功能不动旧种子。
 *
 * 与历史的兼容：根路径名字与老 5 条流完全相同，且 hash 参数顺序一致
 * （`hashSeed(path, seedKey)`），所以 `at('layout')` 与老的 `layout` 序列**逐位相同**。
 * 迁移 S0 是零漂移的；只有把结构拆成 per-entity 路径（S1）时才会漂，且那是刻意的。
 */

import { createRng, hashSeed, parkMiller, type Rng } from "scene-framework";

import { isRegisteredStreamPath, streamRootOf } from "./registry.js";

export type SceneSeed = string | number;

/** 同一路径可换算法：`mulberry32`（默认，统计质量好）；`lcg`（便宜，只求可复现）。 */
export type RandomAlgorithm = "mulberry32" | "lcg";

/**
 * seed 编码：数字与字符串分开，避免 `seed=1` 与 `seed="1"` 撞同一序列。
 * 老 `streams.ts` 用的是 `n:` / `s:` 前缀；这里是唯一实现，产品侧不要再自己拼字符串。
 */
export function encodeSceneSeed(seed: SceneSeed): string {
  return typeof seed === "number" ? `n:${seed}` : `s:${seed}`;
}

/**
 * 拼接子路径：忽略空段，统一用 `/`。
 * 规则：**根作用域**可以传整条路径（`at("layout/room.3")`）；已有父路径时，
 * 子段不能再带 `/`（否则 `a` 与 `a/b` 会拼出两条不同的路径却指向同一对象）。
 */
export function joinStreamPath(parent: string, child: string | number): string {
  const text = String(child);
  if (!text) return parent;
  if (parent && text.includes("/")) throw new Error(`子路径段不能包含 "/"：${text}（父路径 ${parent}）`);
  return parent ? `${parent}/${text}` : text;
}

export interface RandomScope {
  /** 规范化后的 seed 文本（`n:x` / `s:x`）。 */
  readonly seed: string;
  /** 当前作用域路径（根为空串）。 */
  readonly path: string;
  /**
   * 取该路径的序列。**同一路径返回同一实例**（缓存），所以反复取用不会重置序列。
   * 不传 child 时取当前作用域的路径本身。
   */
  at(child?: string | number, algorithm?: RandomAlgorithm): Rng;
  /** 派生子作用域；等价于把 child 拼进路径后再取。 */
  scope(child: string | number): RandomScope;
}

/**
 * 观测日志：所有走过的路径（用于"路径是否都登记了"的断言）。
 * 它只是记录，不参与生成；换 seed / 重跑不影响结果。
 */
const observed = new Set<string>();

export function observedStreamPaths(): string[] {
  return [...observed].sort();
}

export function unregisteredStreamPaths(): string[] {
  return observedStreamPaths().filter((path) => !isRegisteredStreamPath(path));
}

export function resetStreamObservation(): void {
  observed.clear();
}

/** parkMiller 只有 `next()`，这里补齐与 `Rng` 相同的取整/取概率语义。 */
function lcgRng(seed: number): Rng {
  const next = parkMiller(seed === 0 ? 1 : seed);
  const float = (min: number, max: number): number => min + next() * (max - min);
  return {
    next,
    float,
    range: float,
    int(min: number, max: number) {
      const low = Math.ceil(Math.min(min, max));
      const high = Math.floor(Math.max(min, max));
      if (high < low) return low;
      return low + Math.floor(next() * (high - low + 1));
    },
    chance(p: number) {
      return next() < p;
    },
    pick(items) {
      if (items.length === 0) throw new Error("Rng.pick: 不能从空数组取值");
      return items[Math.floor(next() * items.length)];
    },
    fork(salt = 0) {
      return lcgRng((hashSeed(seed, salt) ^ 0x9e3779b9) >>> 0);
    },
  };
}

function createStreamRng(seed: string, path: string, algorithm: RandomAlgorithm): Rng {
  if (algorithm === "lcg") return lcgRng(hashSeed(path, seed, "lcg"));
  return createRng(hashSeed(path, seed));
}

class SceneRandomScope implements RandomScope {
  private readonly cache = new Map<string, Rng>();

  constructor(
    readonly seed: string,
    readonly path: string,
  ) {}

  at(child?: string | number, algorithm: RandomAlgorithm = "mulberry32"): Rng {
    const path = child === undefined ? this.path : joinStreamPath(this.path, child);
    observed.add(path);
    const key = `${algorithm}#${path}`;
    let rng = this.cache.get(key);
    if (!rng) {
      rng = createStreamRng(this.seed, path, algorithm);
      this.cache.set(key, rng);
    }
    return rng;
  }

  scope(child: string | number): RandomScope {
    const path = joinStreamPath(this.path, child);
    // 子作用域的缓存独立：同一路径在两个 scope 里取到的是同一条序列（因为派生只看 path+seed）。
    return new SceneRandomScope(this.seed, path);
  }
}

export function createSceneRandom(seed: SceneSeed): RandomScope {
  return new SceneRandomScope(encodeSceneSeed(seed), "");
}

/** 直接拿一条路径（不经过作用域），等价于 `createSceneRandom(seed).at(path)`。 */
export function createSceneStream(seed: SceneSeed, path: string, algorithm: RandomAlgorithm = "mulberry32"): Rng {
  return createSceneRandom(seed).at(path, algorithm);
}

/** 仅供诊断：路径是否登记。 */
export function streamRoot(path: string): string | undefined {
  return streamRootOf(path);
}
