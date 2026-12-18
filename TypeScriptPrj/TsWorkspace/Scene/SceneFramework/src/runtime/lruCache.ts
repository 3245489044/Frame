/**
 * 进程内 LRU 缓存（通用）：Map 迭代序即插入序，头部最旧、末尾最近使用。
 *
 * - `get` 命中后删除重插到末尾完成提升；
 * - `set` 超上限从头部淘汰最旧条目；
 * - `getOrProduce` 命中即返回，未命中跑 `produce` 并写穿缓存。
 *
 * 纯内存、不碰磁盘、不依赖时钟；条目形状由泛型 `T` 决定。
 */

export class LruCache<T> {
  private readonly entries = new Map<string, T>();
  private readonly maxEntries: number;

  constructor(maxEntries = 64) {
    this.maxEntries = Math.max(1, Math.floor(maxEntries));
  }

  /** 当前缓存条目数。 */
  get size(): number {
    return this.entries.size;
  }

  /** 读条目；命中即提升为最近使用，未命中返回 `undefined`。 */
  get(key: string): T | undefined {
    const entry = this.entries.get(key);
    if (entry === undefined) return undefined;
    this.entries.delete(key);
    this.entries.set(key, entry);
    return entry;
  }

  /** 写条目；已存在则覆盖并提升；超上限淘汰最旧条目。 */
  set(key: string, entry: T): void {
    if (this.entries.has(key)) this.entries.delete(key);
    this.entries.set(key, entry);
    while (this.entries.size > this.maxEntries) {
      const oldest = this.entries.keys().next().value;
      if (oldest === undefined) break;
      this.entries.delete(oldest);
    }
  }

  /** 是否存在条目（不提升使用顺序）。 */
  has(key: string): boolean {
    return this.entries.has(key);
  }

  /** 显式失效单键；不存在则空操作。 */
  invalidate(key: string): void {
    this.entries.delete(key);
  }

  /** 清空全部条目。 */
  clear(): void {
    this.entries.clear();
  }
}

/** 命中即返回；未命中跑 `produce` 生成并写穿缓存。 */
export function getOrProduce<T>(
  cache: LruCache<T>,
  key: string,
  produce: () => T,
): T {
  const hit = cache.get(key);
  if (hit !== undefined) return hit;
  const entry = produce();
  cache.set(key, entry);
  return entry;
}