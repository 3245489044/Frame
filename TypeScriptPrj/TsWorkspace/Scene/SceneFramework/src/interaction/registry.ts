import type { InteractionEntry } from "./types.js";

/**
 * 场景里"可交互物"的登记表。
 *
 * 约定由同一个生产者（关卡/场景同步器）每帧 put 相同的 entry 对象；
 * 对象身份不变时不做任何索引操作，`list()` 也就不必每帧重建数组。
 */
export class InteractionRegistry<P> {
  private readonly entries = new Map<string, InteractionEntry<P>>();
  private cached: readonly InteractionEntry<P>[] = [];
  private dirty = true;

  put(entry: InteractionEntry<P>): void {
    if (this.entries.get(entry.spec.id) === entry) return;
    this.entries.set(entry.spec.id, entry);
    this.dirty = true;
  }

  remove(id: string): boolean {
    const removed = this.entries.delete(id);
    if (removed) this.dirty = true;
    return removed;
  }

  get(id: string): InteractionEntry<P> | undefined {
    return this.entries.get(id);
  }

  has(id: string): boolean {
    return this.entries.has(id);
  }

  get size(): number {
    return this.entries.size;
  }

  clear(): void {
    this.entries.clear();
    this.dirty = true;
  }

  /** 稳定顺序的快照；只在增删时重建，帧内多次调用返回同一数组。 */
  list(): readonly InteractionEntry<P>[] {
    if (this.dirty) {
      this.cached = [...this.entries.values()];
      this.dirty = false;
    }
    return this.cached;
  }
}
