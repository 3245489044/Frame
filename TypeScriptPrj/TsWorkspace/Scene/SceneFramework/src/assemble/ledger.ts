/**
 * 装配会计台账（通用）：出件用量账、按原因归集的拒绝账本、闭合问题清单、自定义标记表。
 *
 * 装配纪律「只能通过统一出件入口落件」由调用方保证；本台账只提供记账与读取：
 * - 用量：件 id → 次数（写入时累加，读取时返回只读视图）；
 * - 拒绝：按原因键分桶，同桶内件 id 去重；
 * - 闭合问题 / 标记：按记录顺序保留（是否去重由调用方决定）。
 *
 * 不认角色、不认包、不碰几何；原因键与问题/标记类型由调用方以泛型指定。
 */

export class PlacementLedger<K extends string = string, TClosure = unknown, TMark = unknown> {
  private readonly tally = new Map<string, number>();
  private readonly rejected = new Map<K, Set<string>>();
  private readonly closures: TClosure[] = [];
  private readonly marks: TMark[] = [];

  /** 记一次出件用量。 */
  recordUsage(id: string): void {
    this.tally.set(id, (this.tally.get(id) ?? 0) + 1);
  }

  /** 该件是否已出场过（用量 > 0）。 */
  hasUsed(id: string): boolean {
    return this.tally.has(id);
  }

  /** 用量账（件 id → 次数）只读视图。 */
  usage(): ReadonlyMap<string, number> {
    return this.tally;
  }

  /** 记一条拒绝记录（按原因分桶，同桶内去重）。 */
  reject(reason: K, id: string): void {
    let set = this.rejected.get(reason);
    if (!set) {
      set = new Set();
      this.rejected.set(reason, set);
    }
    set.add(id);
  }

  /** 某原因下被拒件 id（去重后的快照）。 */
  rejectedBy(reason: K): readonly string[] {
    return [...(this.rejected.get(reason) ?? [])];
  }

  /** 全部拒绝账本（按原因归集的只读快照）。 */
  rejectionLedger(): ReadonlyMap<K, readonly string[]> {
    const out = new Map<K, readonly string[]>();
    for (const [reason, ids] of this.rejected) out.set(reason, [...ids]);
    return out;
  }

  /** 记一条闭合问题（按出件顺序保留）。 */
  recordClosure(issue: TClosure): void {
    this.closures.push(issue);
  }

  /** 闭合问题清单（只读视图）。 */
  closureIssues(): readonly TClosure[] {
    return this.closures;
  }

  /** 登记一条自定义标记（按登记顺序保留）。 */
  recordMark(mark: TMark): void {
    this.marks.push(mark);
  }

  /** 全部标记（只读视图）。 */
  marksList(): readonly TMark[] {
    return this.marks;
  }
}