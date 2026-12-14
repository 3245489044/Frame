/**
 * 名称注册表基类 —— 引擎无关纯协议。
 *
 * 收敛此前 sampler / interaction / propRegistry 各写一份 Map 登记逻辑的重复：
 * 统一 `register / override / get / has / list / entries`，并按脏标记惰性重建有序名称快照。
 *
 * 纪律：
 * - 键为字符串；值类型由子类泛型决定。
 * - `list()` 只在增删后重建，帧内多次调用返回同一数组，避免每帧 `Object.keys`。
 * - 重复登记策略：默认抛错防静默覆盖；需要覆写时显式 `override`。
 */

export type DuplicatePolicy = "throw" | "override";

export class NameRegistry<T> {
  private readonly map = new Map<string, T>();
  private cached: readonly string[] | null = null;

  /** 登记条目；重复键按 `onDuplicate` 处理（默认抛错）。 */
  register(name: string, item: T, onDuplicate: DuplicatePolicy = "throw"): void {
    if (this.map.has(name)) {
      if (onDuplicate === "throw") {
        throw new Error(`registry/duplicate-name: 名称 "${name}" 已注册`);
      }
    }
    this.map.set(name, item);
    this.cached = null;
  }

  /** 显式覆盖已存在条目；不存在则登记。 */
  override(name: string, item: T): void {
    this.map.set(name, item);
    this.cached = null;
  }

  get(name: string): T | undefined {
    return this.map.get(name);
  }

  has(name: string): boolean {
    return this.map.has(name);
  }

  /** 稳定排序的名称快照；dirty 时重建，否则返回缓存。 */
  listNames(): readonly string[] {
    if (this.cached === null) {
      this.cached = [...this.map.keys()].sort();
    }
    return this.cached;
  }

  /** 条目快照（按键名排序）；与 `listNames()` 同序。 */
  listEntries(): readonly (readonly [string, T])[] {
    return this.listNames().map((name) => [name, this.map.get(name)!] as const);
  }

  /** 条目快照（按名称排序）；子类可直接继承，无需覆写返回类型。 */
  list(): readonly T[] {
    return this.listEntries().map(([, entry]) => entry);
  }

  /** 条目快照（插入顺序）。 */
  entries(): readonly (readonly [string, T])[] {
    return [...this.map.entries()];
  }

  get size(): number {
    return this.map.size;
  }

  /** 移除单条；返回是否原本存在。 */
  delete(name: string): boolean {
    const existed = this.map.delete(name);
    if (existed) this.cached = null;
    return existed;
  }

  clear(): void {
    this.map.clear();
    this.cached = null;
  }
}
