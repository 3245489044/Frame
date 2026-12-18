/**
 * 预算账本（通用）：多桶预算 + 组共享上限 + 预留份额 + 按实体封顶 + 预算降级。
 *
 * - 每个桶有独立上限；桶可归属一个组，组内合计不得超过组上限（组上限 = 所有桶合计）；
 * - 桶可分项占组内子份额（`shareOfGroup`），散件不得挤占同组的其它分项；
 * - 桶可声明 `reservedFloor`：主单元只能用 `cap - reservedFloor`，非主单元可用到 `cap`；
 * - 按实体键（如楼栋 id）维护封顶账，`hasFor / commitFor` 同时计入总账与实体账。
 */

export interface BucketSpec {
  readonly cap: number;
  /** 共享组名；缺省无组。 */
  readonly group?: string;
  /** 组内子份额上限；缺省不限。 */
  readonly shareOfGroup?: number;
  /** 预留份额：主单元可用上限 = cap - reservedFloor。 */
  readonly reservedFloor?: number;
}

export interface LedgerSpec {
  readonly buckets: Readonly<Record<string, BucketSpec>>;
  /** 组上限表；桶声明了 group 时必须给出对应上限。 */
  readonly groups?: Readonly<Record<string, number>>;
}

export interface HasOptions {
  /** 是否为主单元（受 reservedFloor 约束）。 */
  readonly primary?: boolean;
}

export class BudgetLedger {
  private readonly totals = new Map<string, number>();
  private readonly perKey = new Map<string, Map<string, number>>();

  constructor(private readonly spec: LedgerSpec) {}

  private bucketOf(bucket: string): BucketSpec {
    const found = this.spec.buckets[bucket];
    if (!found) throw new Error(`预算账本未登记桶：${bucket}`);
    return found;
  }

  private usedOf(bucket: string): number {
    return this.totals.get(bucket) ?? 0;
  }

  private groupUsed(group: string): number {
    let sum = 0;
    for (const [name, bucketSpec] of Object.entries(this.spec.buckets)) {
      if (bucketSpec.group === group) sum += this.usedOf(name);
    }
    return sum;
  }

  used(bucket: string): number {
    return this.usedOf(bucket);
  }

  groupUsedOf(group: string): number {
    return this.groupUsed(group);
  }

  /** 桶（及其所在组）是否还有余量。 */
  has(bucket: string, options: HasOptions = {}): boolean {
    const def = this.bucketOf(bucket);
    const cap = options.primary ? def.cap - (def.reservedFloor ?? 0) : def.cap;
    if (this.usedOf(bucket) >= cap) return false;
    if (def.shareOfGroup !== undefined && this.usedOf(bucket) >= def.shareOfGroup) return false;
    if (def.group !== undefined) {
      const groupCap = this.spec.groups?.[def.group];
      if (groupCap !== undefined && this.groupUsed(def.group) >= groupCap) return false;
    }
    return true;
  }

  /** 桶内占用一个名额。 */
  commit(bucket: string): void {
    this.bucketOf(bucket);
    this.totals.set(bucket, this.usedOf(bucket) + 1);
  }

  /** 某实体键在桶内的占用数。 */
  keyUsed(key: string, bucket: string): number {
    return this.perKey.get(key)?.get(bucket) ?? 0;
  }

  /** 实体键在该桶是否仍可落：先判实体封顶，再判桶/组余量。 */
  hasFor(key: string, bucket: string, entityCap: number, options: HasOptions = {}): boolean {
    if (this.keyUsed(key, bucket) >= entityCap) return false;
    return this.has(bucket, options);
  }

  /** 实体键登记一件：同时进桶总账与实体账。 */
  commitFor(key: string, bucket: string): void {
    this.commit(bucket);
    const map = this.perKey.get(key) ?? new Map<string, number>();
    map.set(bucket, (map.get(bucket) ?? 0) + 1);
    this.perKey.set(key, map);
  }

  /** 全量桶占用读数（只读快照）。 */
  usage(): Readonly<Record<string, number>> {
    const out: Record<string, number> = {};
    for (const bucket of Object.keys(this.spec.buckets)) out[bucket] = this.usedOf(bucket);
    return out;
  }
}
