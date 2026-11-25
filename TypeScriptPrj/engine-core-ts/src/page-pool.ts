/**
 * GPU 区块页池与 page table（方案 §2.3 T4）。
 * 页池 = 固定容量槽位（0..capacity-1）；页表 = key(bigint) → 槽位的 GPU 纹理数据。
 *
 * 记账口径（stats 与行为一致）：
 * - hits/misses 只统计 `acquire`：key 常驻 ⇒ hit；否则 ⇒ miss（需分配或淘汰）。
 * - `get` 是纯查询，不改变 LRU 次序、不计账。
 * - used = 常驻页数；evictions = 因容量不足被淘汰的页数。
 * 越界（容量非法、全 pin 无法淘汰、操作不存在的 key）一律显式抛错，不静默兜底。
 */

export interface PagePoolStats {
  used: number;
  capacity: number;
  evictions: number;
  hits: number;
  misses: number;
}

interface PageEntry<K> {
  key: K;
  slot: number;
  pinned: boolean;
}

export class PagePool<K> {
  private readonly capacityValue: number;

  /** 迭代顺序即 LRU 顺序：首位最久未 acquire。 */
  private readonly pages = new Map<K, PageEntry<K>>();
  private readonly freeSlots: number[] = [];

  private hitCount = 0;
  private missCount = 0;
  private evictionCount = 0;

  constructor(capacity: number) {
    if (!Number.isInteger(capacity) || capacity <= 0) {
      throw new RangeError(`PagePool capacity must be a positive integer, got ${String(capacity)}`);
    }
    this.capacityValue = capacity;
    for (let slot = capacity - 1; slot >= 0; slot--) this.freeSlots.push(slot);
  }

  /** 返回 key 的槽位；key 不常驻时分配空闲槽位，否则淘汰最久未使用且未 pin 的页。 */
  acquire(key: K): number {
    const resident = this.pages.get(key);
    if (resident !== undefined) {
      this.hitCount++;
      this.pages.delete(key);
      this.pages.set(key, resident);
      return resident.slot;
    }

    const slot = this.freeSlots.length > 0 ? this.freeSlots.pop()! : this.evictLru();
    this.missCount++; // 只有真正落位才记账：全 pin 抛错属拒绝分配，不计 miss
    this.pages.set(key, { key, slot, pinned: false });
    return slot;
  }

  pin(key: K): void {
    this.require(key).pinned = true;
  }

  unpin(key: K): void {
    const entry = this.require(key);
    if (!entry.pinned) {
      throw new Error(`PagePool.unpin: key ${String(key)} is not pinned`);
    }
    entry.pinned = false;
  }

  release(key: K): void {
    const entry = this.require(key);
    this.pages.delete(key);
    this.freeSlots.push(entry.slot);
  }

  get(key: K): number | undefined {
    return this.pages.get(key)?.slot;
  }

  get stats(): PagePoolStats {
    return {
      used: this.pages.size,
      capacity: this.capacityValue,
      evictions: this.evictionCount,
      hits: this.hitCount,
      misses: this.missCount,
    };
  }

  private require(key: K): PageEntry<K> {
    const entry = this.pages.get(key);
    if (entry === undefined) {
      throw new Error(`PagePool: key ${String(key)} is not resident`);
    }
    return entry;
  }

  /** 淘汰 LRU 序首个未 pin 页，返回其槽位（不进入 freeSlots，直接交给新页复用）。 */
  private evictLru(): number {
    for (const entry of this.pages.values()) {
      if (entry.pinned) continue;
      this.pages.delete(entry.key);
      this.evictionCount++;
      return entry.slot;
    }
    throw new Error(`PagePool: capacity ${this.capacityValue} exhausted and every page is pinned`);
  }
}

/** page table：key(bigint) → 槽位，导出为 GPU 纹理数据。 */
export class PageTable {
  private readonly slots = new Map<bigint, number>();

  set(key: bigint, slot: number): void {
    if (!Number.isInteger(slot) || slot < 0 || slot > 0xffffffff) {
      throw new RangeError(`PageTable slot must be a uint32 integer, got ${String(slot)}`);
    }
    this.slots.set(key, slot);
  }

  /** 删除 key；返回该 key 是否原本存在（驻留释放/淘汰时同步页表）。 */
  delete(key: bigint): boolean {
    return this.slots.delete(key);
  }

  /** 每项 4×u32：keyLow, keyHigh, slot, 0；顺序为首次写入序。 */
  toTextureData(): Uint32Array {
    const data = new Uint32Array(this.slots.size * 4);
    let offset = 0;
    for (const [key, slot] of this.slots) {
      data[offset] = Number(key & 0xffffffffn);
      data[offset + 1] = Number((key >> 32n) & 0xffffffffn);
      data[offset + 2] = slot;
      data[offset + 3] = 0;
      offset += 4;
    }
    return data;
  }
}
