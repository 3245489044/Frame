/**
 * Archetype 签名：组件 id 的有序集合。
 *
 * C# 侧是 `BitArray` + 逐位比较（`ArchetypeSignature`）。TS 里位集合有两条路：
 * 32 位整数（组件数上限 32）或 bigint（每次结构变更都分配）。
 * 这里选**有序 id 数组**：组件类型只有几十个、结构变更每帧几十次量级，
 * 有序数组的 key/hash 都能算一次就缓存，子集判定是双指针 O(n+m)，
 * 且没有 32 个组件的硬上限。真正的热路径（每帧查询）走"匹配 archetype 列表缓存"，
 * 不做签名计算。
 */

function fnv1a(ids: readonly number[]): number {
  let hash = 0x811c9dc5;
  for (let i = 0; i < ids.length; i++) {
    hash ^= ids[i];
    hash = Math.imul(hash, 0x01000193);
  }
  return hash >>> 0;
}

export class Signature {
  readonly ids: readonly number[];
  /** 稳定字符串键，用作 archetype map 的 key（同时也是查询缓存键的组成）。 */
  readonly key: string;
  readonly hash: number;

  constructor(ids: readonly number[]) {
    const sorted = Array.from(ids).sort((a, b) => a - b);
    // 去重：调用方可能重复传同一组件
    let write = 0;
    for (let read = 0; read < sorted.length; read++) {
      if (read === 0 || sorted[read] !== sorted[write - 1]) sorted[write++] = sorted[read];
    }
    sorted.length = write;
    this.ids = sorted;
    this.key = sorted.join(',');
    this.hash = fnv1a(sorted);
  }

  get size(): number {
    return this.ids.length;
  }

  has(id: number): boolean {
    return this.indexOf(id) >= 0;
  }

  /** 返回首个 `>= id` 的下标；不存在时等于"应当插入的位置"。 */
  lowerBound(id: number): number {
    let lo = 0;
    let hi = this.ids.length;
    while (lo < hi) {
      const mid = (lo + hi) >>> 1;
      if (this.ids[mid] < id) lo = mid + 1;
      else hi = mid;
    }
    return lo;
  }

  indexOf(id: number): number {
    const at = this.lowerBound(id);
    return at < this.ids.length && this.ids[at] === id ? at : -1;
  }

  with(id: number): Signature {
    const at = this.lowerBound(id);
    if (at < this.ids.length && this.ids[at] === id) return this;
    const next = this.ids.slice();
    next.splice(at, 0, id);
    return new Signature(next);
  }

  without(id: number): Signature {
    const index = this.indexOf(id);
    if (index < 0) return this;
    const next = this.ids.slice();
    next.splice(index, 1);
    return new Signature(next);
  }

  /** 本签名（含全部 id）是否为 other 的子集——即 other 是否满足 `WithAll`。 */
  isSubsetOf(other: Signature): boolean {
    const mine = this.ids;
    const theirs = other.ids;
    if (mine.length > theirs.length) return false;
    let i = 0;
    let j = 0;
    while (i < mine.length && j < theirs.length) {
      if (mine[i] === theirs[j]) {
        i++;
        j++;
      } else if (mine[i] > theirs[j]) {
        j++;
      } else {
        return false;
      }
    }
    return i === mine.length;
  }

  /** 与 other 至少共享一个 id（`WithAny` 判定）。 */
  intersects(other: Signature): boolean {
    const mine = this.ids;
    const theirs = other.ids;
    let i = 0;
    let j = 0;
    while (i < mine.length && j < theirs.length) {
      if (mine[i] === theirs[j]) return true;
      if (mine[i] < theirs[j]) i++;
      else j++;
    }
    return false;
  }

  equals(other: Signature): boolean {
    return this.key === other.key;
  }

  toString(): string {
    return this.key || '[empty]';
  }
}

/** 空签名（没有任何组件的裸实体）。 */
export const EMPTY_SIGNATURE = new Signature([]);
