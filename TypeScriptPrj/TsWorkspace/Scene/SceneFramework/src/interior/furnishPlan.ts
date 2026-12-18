/**
 * 室内摆场编排原语（通用）：房间三角预算分摊、落件预算门禁、组语式降档批次循环。
 *
 * 只做预算与批次编排的纯机制；件池数据、语式布局求解器、世界坐标换算与账本记录由调用方注入。
 */

/** 单间房落件时的全局计数快照（由调用方维护并在落件成功后更新）。 */
export interface FurnishBudgetState {
  /** 整栋已落件数（对应 maxParts 上限）。 */
  readonly placedCount: number;
  /** 整栋已花三角面。 */
  readonly triangles: number;
  /** 本房间已花三角面。 */
  readonly roomSpent: number;
  /** 本房间已落件数（> 0 时房间预算开始生效）。 */
  readonly placedHere: number;
}

/** 落件预算上限（件数与三角数）。 */
export interface FurnishBudgetLimits {
  readonly maxParts: number;
  readonly maxTriangles: number;
}

/**
 * 本房间三角预算分摊：剩余总预算按剩余房间均分，与面积密度上限取小，再夹到地板上。
 * 保证「每间至少一件」不被前面的大件吃光全局预算。
 */
export function roomTriangleAllowance(
  remainingTriangles: number,
  roomsLeft: number,
  area: number,
  triPerM2: number,
  floor: number,
): number {
  const left = Math.max(1, roomsLeft);
  return Math.max(floor, Math.min(remainingTriangles / left, area * triPerM2));
}

/**
 * 落件预算门禁：整栋件数上限、整栋三角上限、房间预算（首件例外放行）。
 * 返回 false 表示预算不够，调用方跳过该件 / 该批次。
 */
export function canEmitWithinFurnishBudget(
  state: FurnishBudgetState,
  itemTriangles: number,
  limits: FurnishBudgetLimits,
  roomAllowance: number,
): boolean {
  if (state.placedCount >= limits.maxParts) return false;
  if (state.triangles + itemTriangles > limits.maxTriangles) return false;
  if (state.placedHere > 0 && state.roomSpent + itemTriangles > roomAllowance) return false;
  return true;
}

/** 已选中的一个组内件（id + 件数据，件数据至少带尺寸三元组）。 */
export interface PickedFurnishEntry<TItem extends { readonly size: readonly [number, number, number] }> {
  readonly id: string;
  readonly item: TItem;
}

/** 语式布局求解结果最小形状。 */
export interface FurnishGroupLayout<TSlot, TRelation> {
  readonly slots: readonly TSlot[];
  readonly relation: TRelation;
}

export interface PlacePickedGroupsOptions<
  TItem extends { readonly size: readonly [number, number, number] },
  TSlot,
  TRelation,
> {
  readonly picked: readonly PickedFurnishEntry<TItem>[];
  readonly relation: TRelation;
  /** 本房间目标件数（含组下限与面积容量）。 */
  readonly wanted: number;
  /** 读取当前已落件数（用于判断批次是否有落成与是否达到 wanted）。 */
  readonly placedHere: () => number;
  /** 该关系是否只允许单一顺序（如顺排不区分主副反过来）。 */
  readonly singleOrder: (relation: TRelation) => boolean;
  /** 用候选尺寸与关系求一次布局；放不下返回 null。 */
  readonly solveLayout: (
    sizes: readonly (readonly [number, number])[],
    relation: TRelation,
  ) => FurnishGroupLayout<TSlot, TRelation> | null;
  /** 落一件；预算 / 通行判定失败返回 false。 */
  readonly emit: (
    entry: PickedFurnishEntry<TItem>,
    slot: TSlot,
    slotIndex: number,
    relation: TRelation,
  ) => boolean;
}

/**
 * 组语式降档落位循环：
 * - 从当前游标取尽可能长的一批，先按原顺序试排，非顺排关系再按占地降序试第二顺序；
 * - 一批里只要落成了至少一件即算出队（按实际落成件数推进游标），并停止本轮降档；
 * - 整批一件都没落成则降到更短一批继续试；全部长度都失败则跳过一个条目（避免烧死名额）。
 */
export function placePickedGroups<
  TItem extends { readonly size: readonly [number, number, number] },
  TSlot,
  TRelation,
>(
  options: PlacePickedGroupsOptions<TItem, TSlot, TRelation>,
): void {
  const { picked, relation, wanted, placedHere, singleOrder, solveLayout, emit } = options;
  let cursor = 0;
  let stalled = 0;
  while (cursor < picked.length && placedHere() < wanted) {
    let placedBatch = false;
    for (let size = picked.length - cursor; size >= 1; size--) {
      const pickedBatch = picked.slice(cursor, cursor + size);
      const orders =
        singleOrder(relation) || pickedBatch.length < 2
          ? [pickedBatch]
          : [
              pickedBatch,
              [...pickedBatch].sort(
                (a, b) => b.item.size[0] * b.item.size[1] - a.item.size[0] * a.item.size[1],
              ),
            ];
      let batchOk = false;
      for (const batch of orders) {
        const sizes = batch.map((entry) => [entry.item.size[0], entry.item.size[1]] as const);
        const layout = solveLayout(sizes, relation);
        if (!layout) continue;
        const before = placedHere();
        for (const [index, slot] of layout.slots.entries()) {
          const entry = batch[index];
          if (!entry) break;
          if (!emit(entry, slot, index, layout.relation)) break;
        }
        if (placedHere() === before) continue;
        cursor += placedHere() - before;
        placedBatch = true;
        batchOk = true;
        break;
      }
      if (batchOk) break;
    }
    if (!placedBatch) {
      cursor += 1;
      stalled += 1;
      if (stalled > picked.length) break;
    }
  }
}