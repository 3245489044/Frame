/**
 * 格栅持久化：存档形态 ↔ 格栅，以及"入库 / 整理"两个跨存档操作。
 *
 * 口径：
 * - 存档只存"哪件、多少、朝哪、在哪格"；uid 是运行期标识，不入档，由调用方的工厂重发。
 * - 整理必须保留 uid：搬运既有实例，不再经 `addStack` 重新造堆——否则每整理一次全仓 uid 换新，
 *   任何按 uid 记住的选择 / 装备 / 揭示状态都会瞬间失效。
 * - 目录缺失的物品不静默丢弃：进 `dropped`，由宿主决定折现还是记日志。
 */

import { defaultItemCatalog, GridInventory, itemSize } from './grid.js';
import type { GridOptions } from './grid.js';
import type { ItemCatalog, ItemInstance, LootItemDef, LootStack } from './items.js';

/** 存档里的最小形态。 */
export interface StoredGridItem {
  itemId: string;
  quantity: number;
  rotated: boolean;
  x: number;
  y: number;
}

export function serializeGrid(grid: GridInventory): StoredGridItem[] {
  return grid.entries().map((entry) => ({
    itemId: entry.instance.itemId,
    quantity: entry.instance.quantity,
    rotated: entry.placement.rotated,
    x: entry.placement.x,
    y: entry.placement.y,
  }));
}

export interface HydrateGridOptions extends GridOptions {
  readonly columns: number;
  readonly rows: number;
}

export interface HydrateGridResult {
  readonly grid: GridInventory;
  /** 连自动找位都放不下的部分。 */
  readonly overflow: LootStack[];
  /** 目录里查不到、被跳过的条目（不静默丢）。 */
  readonly dropped: StoredGridItem[];
}

/**
 * 从存档形态还原格栅。坐标失效（版本差异、尺寸变更）时退化为自动找位，
 * 自动找位也放不下的进 `overflow`。一堆超过当前堆叠上限时先切开。
 */
export function hydrateGrid(
  items: readonly StoredGridItem[],
  options: HydrateGridOptions,
): HydrateGridResult {
  const catalog = options.catalog ?? defaultItemCatalog();
  const grid = new GridInventory(options.columns, options.rows, options);
  const overflow: LootStack[] = [];
  const dropped: StoredGridItem[] = [];

  for (const item of items) {
    const def = catalog[item.itemId];
    if (!def) {
      dropped.push({ ...item });
      continue;
    }
    let remaining = Math.floor(item.quantity);
    if (remaining <= 0) continue;

    const first = Math.min(def.stackMax, remaining);
    remaining -= first;
    const instance: ItemInstance = {
      uid: grid.nextUid(item.itemId),
      itemId: item.itemId,
      quantity: first,
      rotated: false,
    };
    if (!grid.place(instance, { x: item.x, y: item.y, rotated: Boolean(item.rotated) })) {
      const fallback = grid.addStack(item.itemId, first);
      if (fallback.remainder > 0) overflow.push({ itemId: item.itemId, quantity: fallback.remainder });
    }
    if (remaining > 0) {
      const rest = grid.addStack(item.itemId, remaining);
      if (rest.remainder > 0) overflow.push({ itemId: item.itemId, quantity: rest.remainder });
    }
  }

  return { grid, overflow, dropped };
}

export interface GridDeposit {
  readonly deposited: LootStack[];
  readonly overflow: LootStack[];
}

/** 把一堆物资塞进格栅；返回真正入库的部分与装不下的部分（不折算，币值由宿主定价）。 */
export function depositGrid(grid: GridInventory, stacks: readonly LootStack[]): GridDeposit {
  const deposited: LootStack[] = [];
  const overflow: LootStack[] = [];
  for (const stack of stacks) {
    const result = grid.addStack(stack.itemId, stack.quantity);
    if (result.added > 0) deposited.push({ itemId: stack.itemId, quantity: result.added });
    if (result.remainder > 0) overflow.push({ itemId: stack.itemId, quantity: result.remainder });
  }
  return { deposited, overflow };
}

/** 按目录定价汇总一堆物资的价值；目录缺失的物品按 0 计。 */
export function stackValue(stacks: readonly LootStack[], catalog?: ItemCatalog): number {
  const table = catalog ?? defaultItemCatalog();
  let total = 0;
  for (const stack of stacks) total += (table[stack.itemId]?.value ?? 0) * stack.quantity;
  return total;
}

/** 汇总成 {itemId: quantity}；给只关心总数的界面与统计用。 */
export function stacksFromStored(items: readonly StoredGridItem[], catalog?: ItemCatalog): LootStack[] {
  const table = catalog ?? defaultItemCatalog();
  const totals = new Map<string, number>();
  for (const item of items) {
    if (!table[item.itemId] || item.quantity <= 0) continue;
    totals.set(item.itemId, (totals.get(item.itemId) ?? 0) + item.quantity);
  }
  return [...totals.entries()].map(([itemId, quantity]) => ({ itemId, quantity }));
}

/**
 * 整仓重排（大件优先，按行优先落位）。成功返回 true；任何一堆放不下就整体放弃、原仓不动。
 *
 * 关键点：搬运的是 `grid.entries()` 的克隆实例（uid 不变），不再 `addStack(itemId, quantity)`。
 * 失败回滚也用同一批实例原坐标 `place` 回去，回滚同样保 uid。
 */
export function arrangeGrid(grid: GridInventory): boolean {
  const before = grid.entries();
  const sorted = before.slice().sort((a, b) => areaOf(a.instance.itemId, grid) - areaOf(b.instance.itemId, grid));
  sorted.reverse();

  const scratch = new GridInventory(grid.columns, grid.rows, {
    maxWeight: grid.maxWeight,
    catalog: grid.catalog,
    makeUid: (itemId) => `arrange:${itemId}`,
  });
  for (const entry of sorted) {
    if (!scratch.place(entry.instance, undefined)) return false;
  }

  grid.clear();
  for (const entry of scratch.entries()) {
    if (grid.place(entry.instance, entry.placement)) continue;
    // 理论上不会走到这里（同一套规则、同一块地）：真失败就按原坐标整体还原。
    grid.clear();
    restore(grid, before);
    return false;
  }
  return true;
}

function restore(grid: GridInventory, entries: readonly { instance: ItemInstance; placement: { x: number; y: number; rotated: boolean } }[]): void {
  for (const entry of entries) {
    if (grid.place(entry.instance, entry.placement)) continue;
    grid.addStack(entry.instance.itemId, entry.instance.quantity);
  }
}

function areaOf(itemId: string, grid: GridInventory): number {
  const def: LootItemDef | undefined = grid.catalog[itemId];
  if (!def) return 0;
  const size = itemSize(def, false);
  return size[0] * size[1];
}
