import { NameRegistry } from "../core/registry.js";
import type { InteractionEntry } from "./types.js";

/**
 * 场景里"可交互物"的登记表。
 *
 * 约定由同一个生产者（关卡/场景同步器）每帧 put 相同的 entry 对象；
 * 对象身份不变时不做任何索引操作，`list()` 也就不必每帧重建数组。
 */
export class InteractionRegistry<P> extends NameRegistry<InteractionEntry<P>> {
  put(entry: InteractionEntry<P>): void {
    if (this.get(entry.spec.id) === entry) return;
    this.override(entry.spec.id, entry);
  }

  remove(id: string): boolean {
    return this.delete(id);
  }

  /** 条目快照（按 id 排序）；保留原 `list()` 返回条目数组的行为。 */
  list(): readonly InteractionEntry<P>[] {
    return this.listEntries().map(([, entry]) => entry);
  }
}
