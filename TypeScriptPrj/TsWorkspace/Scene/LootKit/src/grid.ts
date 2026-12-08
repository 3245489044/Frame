/**
 * 格栅背包 / 容器 / 仓库：物品按尺寸占格、可堆叠、可旋转、可移动。
 *
 * 纯逻辑：不依赖引擎、DOM、渲染层。同种子行为完全由调用方注入的 uid 工厂决定，
 * 物品目录由 `catalog` 注入（框架不内置任何物品数据）。
 *
 * 目录缺失一律抛 `LootError`：过去遇到未知 itemId 直接 `continue`，
 * 症状是"东西凭空消失、重量对不上"，排查成本远高于一条明确的报错。
 */

import { LootError } from './items.js';
import type { GridEntry, ItemCatalog, ItemInstance, LootItemDef, LootStack, Placement } from './items.js';

export interface GridOptions {
  readonly maxWeight?: number;
  /** 生成实例 uid；一次行动内应共享同一个带种子前缀的工厂。 */
  readonly makeUid?: (itemId: string) => string;
  /** 物品目录；省略则用 `setDefaultItemCatalog` 注册的那一份。 */
  readonly catalog?: ItemCatalog;
}

export interface AddStackResult {
  /** 实际放进去的数量。 */
  readonly added: number;
  /** 放不下的余量；调用方据此回滚或提示。 */
  readonly remainder: number;
  readonly instances: readonly ItemInstance[];
}

/** 跨格栅转移一叠的结果；放不下的部分已放回来源格栅。 */
export interface StackTransferResult {
  /** 实际进入目标格栅的数量。 */
  readonly moved: number;
  /** 仍留在来源格栅的数量（含完全没搬动的情况）。 */
  readonly remainder: number;
  /** 放回来源格栅的实例，供调用方提示/记录。 */
  readonly back: readonly ItemInstance[];
}

/** 旋转后的真实占位；不可旋转的物品忽略 rotated。 */
export function itemSize(def: LootItemDef, rotated: boolean): readonly [number, number] {
  return rotated && def.rotatable ? [def.size[1], def.size[0]] : def.size;
}

/**
 * 默认目录：只给"一个进程一份内容配置"的宿主用，省得每个 new 都传 catalog。
 * 多内容包共用框架时应显式传 `catalog`，避免隐式全局。
 */
let installedCatalog: ItemCatalog = {};

export function setDefaultItemCatalog(catalog: ItemCatalog): void {
  installedCatalog = catalog;
}

export function defaultItemCatalog(): ItemCatalog {
  return installedCatalog;
}

let fallbackUidSeq = 0;

export class GridInventory {
  readonly columns: number;
  readonly rows: number;
  readonly maxWeight: number;
  private readonly makeUid: (itemId: string) => string;
  /** 本格栅使用的物品目录（持久化/整理要按同一份目录推尺寸与价格）。 */
  readonly catalog: ItemCatalog;
  private readonly list: GridEntry[] = [];

  constructor(columns: number, rows: number, options: GridOptions = {}) {
    this.columns = Math.max(1, Math.floor(columns));
    this.rows = Math.max(1, Math.floor(rows));
    this.maxWeight = options.maxWeight ?? Number.POSITIVE_INFINITY;
    this.makeUid = options.makeUid ?? ((itemId) => `i${(++fallbackUidSeq).toString(36)}:${itemId}`);
    this.catalog = options.catalog ?? installedCatalog;
  }

  get cells(): number {
    return this.columns * this.rows;
  }

  get count(): number {
    return this.list.length;
  }

  get isEmpty(): boolean {
    return this.list.length === 0;
  }

  get usedCells(): number {
    return this.sum((def, _quantity, rotated) => {
      const size = itemSize(def, rotated);
      return size[0] * size[1];
    });
  }

  get weight(): number {
    return this.sum((def, quantity) => def.weight * quantity);
  }

  get totalValue(): number {
    return this.sum((def, quantity) => def.value * quantity);
  }

  get overweight(): boolean {
    return this.weight > this.maxWeight;
  }

  /** 取一个新 uid；水合时按存档坐标还原前需要先造实例，用它。 */
  nextUid(itemId: string): string {
    return this.makeUid(itemId);
  }

  /** 快照；外部修改不会穿透到背包内部。 */
  entries(): GridEntry[] {
    return this.list.map(cloneEntry);
  }

  entry(uid: string): GridEntry | undefined {
    const found = this.list.find((entry) => entry.instance.uid === uid);
    return found ? cloneEntry(found) : undefined;
  }

  countOf(itemId: string): number {
    return this.list.reduce(
      (sum, entry) => sum + (entry.instance.itemId === itemId ? entry.instance.quantity : 0),
      0,
    );
  }

  toStacks(): LootStack[] {
    const totals = new Map<string, number>();
    for (const entry of this.list) {
      totals.set(entry.instance.itemId, (totals.get(entry.instance.itemId) ?? 0) + entry.instance.quantity);
    }
    return [...totals.entries()].map(([itemId, quantity]) => ({ itemId, quantity }));
  }

  /** 只读查询：这件物品在忽略 uid 之后能放在哪。界面拿来做落点预览。 */
  findSlot(instance: ItemInstance, ignoreUid?: string): Placement | null {
    const def = this.requireDef(instance.itemId);
    const [width, height] = def.size;
    // 先扫原朝向的全部位置，再试旋转；避免为了塞进角落而到处竖放。
    const orientations: ReadonlyArray<readonly [number, number, boolean]> =
      def.rotatable && width !== height
        ? [
            [width, height, false],
            [height, width, true],
          ]
        : [[width, height, false]];
    for (const [w, h, rotated] of orientations) {
      for (let y = 0; y + h <= this.rows; y++) {
        for (let x = 0; x + w <= this.columns; x++) {
          if (this.fits(x, y, w, h, ignoreUid)) return { x, y, rotated };
        }
      }
    }
    return null;
  }

  /** 原子放置单件；失败返回 null 且不改动任何格子。 */
  place(instance: ItemInstance, at?: Placement): Placement | null {
    const def = this.requireDef(instance.itemId);
    if (!Number.isInteger(instance.quantity) || instance.quantity <= 0) return null;
    if (instance.quantity > def.stackMax) return null;
    if (this.list.some((entry) => entry.instance.uid === instance.uid)) return null;

    const placement = at ?? this.findSlot(instance);
    if (!placement) return null;
    const rotated = placement.rotated && def.rotatable;
    const size = itemSize(def, rotated);
    if (!this.fits(placement.x, placement.y, size[0], size[1])) return null;

    const settled: Placement = { x: placement.x, y: placement.y, rotated };
    this.list.push({ instance: { ...instance, rotated }, placement: settled });
    return settled;
  }

  /**
   * 按堆叠上限拆分后尽量放入：先补满已有同类堆，再开新格。
   * 放不下的部分通过 remainder 回传，已放入的部分不回滚——这正是"全部拿取"的语义。
   */
  addStack(itemId: string, quantity: number): AddStackResult {
    if (!Number.isInteger(quantity) || quantity <= 0) {
      return { added: 0, remainder: Number.isFinite(quantity) ? Math.max(0, quantity) : 0, instances: [] };
    }
    const def = this.requireDef(itemId);

    let remaining = quantity;
    for (const entry of this.list) {
      if (remaining === 0) break;
      if (entry.instance.itemId !== itemId) continue;
      const room = def.stackMax - entry.instance.quantity;
      if (room <= 0) continue;
      const amount = Math.min(room, remaining);
      entry.instance.quantity += amount;
      remaining -= amount;
    }

    const instances: ItemInstance[] = [];
    while (remaining > 0) {
      const amount = Math.min(def.stackMax, remaining);
      const instance: ItemInstance = { uid: this.makeUid(itemId), itemId, quantity: amount, rotated: false };
      const placement = this.findSlot(instance);
      if (!placement) break;
      const settled: ItemInstance = { ...instance, rotated: placement.rotated };
      this.list.push({ instance: settled, placement });
      instances.push({ ...settled });
      remaining -= amount;
    }

    return { added: quantity - remaining, remainder: remaining, instances };
  }

  /**
   * 跨格栅转移一叠：目标尽量装，装不下的部分放回来源原格。
   * 先加后删——目标侧抛错（如目录缺 id）时来源不受影响；单个格栅内的原子性由 addStack/place 保证。
   */
  transferStack(from: GridInventory, to: GridInventory, uid: string): StackTransferResult {
    const entry = from.entry(uid);
    if (!entry) return { moved: 0, remainder: 0, back: [] };

    const { instance } = entry;
    const result = to.addStack(instance.itemId, instance.quantity);
    from.remove(uid);

    if (result.remainder === 0) {
      return { moved: result.added, remainder: 0, back: [] };
    }

    // 原 uid 在原格已释放，余量按原坐标放回；部分转移时同一 uid 继续代表剩余那叠。
    const backInstance: ItemInstance = {
      ...instance,
      quantity: result.remainder,
      rotated: entry.placement.rotated,
    };
    const placed = from.place(backInstance, entry.placement);
    if (placed) {
      return {
        moved: result.added,
        remainder: result.remainder,
        back: [{ ...backInstance, rotated: placed.rotated }],
      };
    }

    // 理论上原格刚被腾空，place 必定成功；若目录/尺寸在转移途中变化，退回按堆叠补位。
    const fallback = from.addStack(instance.itemId, result.remainder);
    return { moved: result.added, remainder: fallback.remainder, back: fallback.instances };
  }

  remove(uid: string): ItemInstance | null {
    const index = this.list.findIndex((entry) => entry.instance.uid === uid);
    if (index < 0) return null;
    const [removed] = this.list.splice(index, 1);
    return { ...removed.instance };
  }

  /** 移动到指定格；越界或与其它物品重叠则不动。 */
  move(uid: string, to: Placement): boolean {
    const index = this.list.findIndex((entry) => entry.instance.uid === uid);
    if (index < 0) return false;
    const entry = this.list[index];
    const def = this.requireDef(entry.instance.itemId);
    const rotated = to.rotated && def.rotatable;
    const size = itemSize(def, rotated);
    if (!this.fits(to.x, to.y, size[0], size[1], uid)) return false;
    entry.instance.rotated = rotated;
    this.list[index] = { instance: entry.instance, placement: { x: to.x, y: to.y, rotated } };
    return true;
  }

  /** 原地旋转；放不下（例如贴边）时保持原朝向并返回 false。 */
  rotate(uid: string): boolean {
    const index = this.list.findIndex((entry) => entry.instance.uid === uid);
    if (index < 0) return false;
    const entry = this.list[index];
    const def = this.requireDef(entry.instance.itemId);
    if (!def.rotatable || def.size[0] === def.size[1]) return false;
    const rotated = !entry.placement.rotated;
    const size = itemSize(def, rotated);
    const { x, y } = entry.placement;
    if (!this.fits(x, y, size[0], size[1], uid)) return false;
    entry.instance.rotated = rotated;
    this.list[index] = { instance: entry.instance, placement: { x, y, rotated } };
    return true;
  }

  clear(): void {
    this.list.length = 0;
  }

  private sum(fn: (def: LootItemDef, quantity: number, rotated: boolean) => number): number {
    let total = 0;
    for (const entry of this.list) {
      total += fn(this.defOf(entry.instance.itemId), entry.instance.quantity, entry.placement.rotated);
    }
    return total;
  }

  private defOf(itemId: string): LootItemDef {
    return this.catalog[itemId] ?? installedCatalog[itemId];
  }

  private requireDef(itemId: string): LootItemDef {
    const def = this.defOf(itemId);
    if (!def) {
      throw new LootError(
        `物品目录里没有 "${itemId}"：请用 GridOptions.catalog 传入目录，或先调用 setDefaultItemCatalog。`,
      );
    }
    return def;
  }

  private fits(x: number, y: number, width: number, height: number, ignoreUid?: string): boolean {
    if (x < 0 || y < 0 || x + width > this.columns || y + height > this.rows) return false;
    for (const entry of this.list) {
      if (entry.instance.uid === ignoreUid) continue;
      const size = itemSize(this.requireDef(entry.instance.itemId), entry.placement.rotated);
      if (
        x < entry.placement.x + size[0]
        && x + width > entry.placement.x
        && y < entry.placement.y + size[1]
        && y + height > entry.placement.y
      ) {
        return false;
      }
    }
    return true;
  }
}

/** 跨格栅转移（自由函数入口；`from.transferStack` 是同一实现的实例入口）。 */
export function transferStack(from: GridInventory, to: GridInventory, uid: string): StackTransferResult {
  return from.transferStack(from, to, uid);
}

function cloneEntry(entry: GridEntry): GridEntry {
  return { instance: { ...entry.instance }, placement: { ...entry.placement } };
}
