/**
 * 层级排版聚合与违规收集（通用）。
 *
 * - `LevelLayoutAggregator`：按 level 分组累积任意计数槽，同时合并同层房间的 baseY / ceilingY 区间；
 * - `ViolationCollector`：按作用域收集结构化违规记录并汇总。
 * 规则本身（每层必须有墙/楼板、屋面层级等）由调用方判断后调用这两个基础类型。
 */

export interface LevelBounds {
  readonly baseY: number;
  readonly ceilingY: number;
}

export interface LevelLayoutEntry<TCounts extends Record<string, number>> {
  readonly level: number;
  readonly counts: TCounts;
  readonly baseY?: number;
  readonly height?: number;
}

export class LevelLayoutAggregator<TCounts extends Record<string, number>> {
  private readonly levels = new Map<number, TCounts>();
  private readonly roomBounds = new Map<number, LevelBounds>();

  constructor(private readonly emptyCounts: () => TCounts) {}

  /** 取某层计数槽（不存在则按工厂创建）。 */
  ensure(level: number): TCounts {
    let counts = this.levels.get(level);
    if (!counts) {
      counts = this.emptyCounts();
      this.levels.set(level, counts);
    }
    return counts;
  }

  /** 某层某计数槽加一（或加 n）。 */
  add(level: number, key: keyof TCounts & string, n = 1): void {
    const counts = this.ensure(level);
    counts[key as keyof TCounts] = ((counts[key] ?? 0) + n) as TCounts[keyof TCounts];
  }

  /** 合并某层房间的竖向区间：baseY 取最小、ceilingY 取最大。 */
  includeRoom(level: number, bounds: LevelBounds): void {
    const prev = this.roomBounds.get(level);
    this.roomBounds.set(
      level,
      prev
        ? { baseY: Math.min(prev.baseY, bounds.baseY), ceilingY: Math.max(prev.ceilingY, bounds.ceilingY) }
        : bounds,
    );
  }

  hasRoomBounds(level: number): boolean {
    return this.roomBounds.has(level);
  }

  /** 按 level 升序输出条目；有房间基准时写入 baseY 与 height（ceilingY - baseY，下限 0）。 */
  entries(): readonly LevelLayoutEntry<TCounts>[] {
    return [...this.levels.entries()]
      .sort((a, b) => a[0] - b[0])
      .map(([level, counts]) => {
        const bounds = this.roomBounds.get(level);
        return {
          level,
          counts,
          ...(bounds
            ? { baseY: bounds.baseY, height: Math.max(0, bounds.ceilingY - bounds.baseY) }
            : {}),
        };
      });
  }
}

export interface ViolationRecord<TScope extends string, TKind extends string> {
  readonly lotId: TScope;
  readonly kind: TKind;
  readonly detail: string;
  readonly level?: number;
}

export class ViolationCollector<TScope extends string, TKind extends string> {
  private readonly records: ViolationRecord<TScope, TKind>[] = [];

  push(scopeId: TScope, kind: TKind, detail: string, level?: number): void {
    this.records.push({ lotId: scopeId, kind, detail, ...(level !== undefined ? { level } : {}) });
  }

  get length(): number {
    return this.records.length;
  }

  all(): readonly ViolationRecord<TScope, TKind>[] {
    return this.records;
  }

  byScope(scopeId: TScope): readonly ViolationRecord<TScope, TKind>[] {
    return this.records.filter((record) => record.lotId === scopeId);
  }
}
