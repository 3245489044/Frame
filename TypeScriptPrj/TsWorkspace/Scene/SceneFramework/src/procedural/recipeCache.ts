/**
 * 程序化产物的稳定缓存键。纯计算、无 DOM / Three 依赖。
 *
 * 缓存键必须由「内容决定」：同一配方字节换目录也应得到同一串键，
 * 因此不拼构建机路径、不对象枚举顺序敏感、不读当前时间或 Math.random。
 *
 * 适用对象：表面样本、贴图、几何批处理、关卡规划等可复现生成物。
 */

import { hashSeed } from "./rng.js";

/** 可进入缓存键的标量值类型。 */
export type CacheScalar = string | number | boolean | null;

/** 可序列化的缓存参数结构：对象/数组/标量，不允许函数、类实例、undefined。 */
export type CacheParams =
  | CacheScalar
  | CacheParams[]
  | { [key: string]: CacheParams };

/** 缓存键组成要素。缺省字段按空处理，保证同语义输入同键。 */
export interface RecipeKeyInput {
  /** 配方/产物标识，例如表面预设名 "concrete"。 */
  recipeId: string;
  /** 配方版本；改参数语义必须升版本，避免旧缓存命中新逻辑。 */
  version: number;
  /** 产物尺寸（贴图边长 / 几何细分等），无则省略。 */
  size?: number;
  /** 色彩空间或产物编码标识，例如 "sRGB" / "linear" / "ORM"。 */
  colorSpace?: string;
  /** 其余相关参数（颜色、粗糙度、倍频数等），按内容稳定排序后入键。 */
  params?: CacheParams;
}

/**
 * 递归归一化为稳定字符串：对象按键名字典序排列，数组保序，
 * undefined 被剔除，布尔/null 显式标注，避免 0/"0"/false 混淆。
 */
function normalize(value: CacheParams | undefined, seen: Set<object>): string {
  if (value === undefined) return "";
  if (value === null) return "n:null";
  if (typeof value === "boolean") return `b:${value}`;
  if (typeof value === "number") return `d:${value}`;
  if (typeof value === "string") return `s:${value}`;

  if (Array.isArray(value)) {
    if (seen.has(value)) throw new Error("RecipeCache: 参数存在循环引用");
    seen.add(value);
    const items = value.map((item) => normalize(item, seen));
    seen.delete(value);
    return `[${items.join(",")}]`;
  }

  if (typeof value === "object") {
    if (seen.has(value)) throw new Error("RecipeCache: 参数存在循环引用");
    seen.add(value);
    const entries = Object.keys(value)
      .sort()
      .map((key) => `${key}=${normalize(value[key] as CacheParams, seen)}`);
    seen.delete(value);
    return `{${entries.join(",")}}`;
  }

  throw new Error(`RecipeCache: 不支持的参数类型 ${typeof value}`);
}

/** 生成稳定字符串键与派生 32 位哈希（可复现，可用于表索引）。 */
export interface RecipeKey {
  /** 人类可读的归一化键，可直接作为 Map / 持久化缓存键。 */
  key: string;
  /** 由 key 派生的无符号 32 位哈希。 */
  hash: number;
}

/**
 * 计算缓存键。输出只取决于输入内容；同输入多次调用结果一致。
 *
 * @example
 * recipeKey({ recipeId: "concrete", version: 1, size: 256, params: { baseColor: [0.36,0.36,0.36] } })
 */
export function recipeKey(input: RecipeKeyInput): RecipeKey {
  const seen = new Set<object>();
  const parts = [
    `recipe=${normalize(input.recipeId, seen)}`,
    `version=${normalize(input.version, seen)}`,
    `size=${input.size === undefined ? "n" : normalize(input.size, seen)}`,
    `space=${input.colorSpace === undefined ? "n" : normalize(input.colorSpace, seen)}`,
    `params=${normalize(input.params, seen)}`,
  ];
  const key = parts.join("|");
  return { key, hash: hashSeed(key) };
}

/**
 * 轻量确定性缓存：键 → 值。不做 LRU 淘汰；共享资源的引用计数由上层 Library 负责。
 * 值类型由调用方指定，缓存不感知其生命周期。
 */
export class RecipeCache<T> {
  private readonly entries = new Map<string, T>();

  /** 命中返回值；未命中调用 factory 生成并存入。 */
  getOrSet(key: string, factory: () => T): T {
    const existing = this.entries.get(key);
    if (existing !== undefined) return existing;
    const value = factory();
    this.entries.set(key, value);
    return value;
  }

  has(key: string): boolean {
    return this.entries.has(key);
  }

  /** 直接写入（用于外部已构造的共享资源）。 */
  set(key: string, value: T): void {
    this.entries.set(key, value);
  }

  delete(key: string): boolean {
    return this.entries.delete(key);
  }

  clear(): void {
    this.entries.clear();
  }

  get size(): number {
    return this.entries.size;
  }
}
