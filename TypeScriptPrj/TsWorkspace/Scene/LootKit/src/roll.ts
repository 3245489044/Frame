/**
 * 容器内容滚动：按权重抽物品、按价值预算封顶，并把结果放进容器的格栅里。
 *
 * 物品目录、容器规格、掉落表全部注入；框架不内置任何物品或保底物。
 * 保底物由 `fallbackItemId` 指定——过去写死某个物品 id 等于把内容耦合进框架，
 * 换内容包时那一件会变成"查不到定义"的空箱。
 */

import type { ItemCatalog, ContainerSpec, LootItemDef, LootTableEntry } from './items.js';
import { GridInventory } from './grid.js';

/** 只需要两个取整/取区间的能力；传 `createRng(seed)` 即可复现，本包不依赖场景框架。 */
export interface LootRng {
  range(min: number, max: number): number;
  int(min: number, max: number): number;
}

export interface LootRollConfig {
  readonly catalog: ItemCatalog;
  /** kind → 容器规格。 */
  readonly containers: Readonly<Record<string, ContainerSpec>>;
  /** kind → 掉落表。 */
  readonly tables: Readonly<Record<string, readonly LootTableEntry[]>>;
  readonly makeUid: (itemId: string) => string;
  /** 箱子一件都放不下时的保底物品；不给就允许空箱。 */
  readonly fallbackItemId?: string;
}

/** 同一次行动内共享的 uid 序列：同种子必定产出同一串 uid，便于对拍与回放。 */
export function createUidFactory(seed: string): (itemId: string) => string {
  let seq = 0;
  return (itemId) => `${seed}#${(seq++).toString(36)}:${itemId}`;
}

export type LootRoller = (kind: string) => GridInventory;

/** 关卡只需要一个"给我某类容器内容"的回调，随机流与 uid 由这里收口。 */
export function createLootRoller(random: LootRng, config: LootRollConfig): LootRoller {
  return (kind) => rollContainer(kind, random, config);
}

function pickWeighted(
  table: readonly LootTableEntry[],
  catalog: ItemCatalog,
  random: LootRng,
): LootItemDef | null {
  let total = 0;
  for (const entry of table) total += Math.max(0, entry.weight);
  if (total <= 0) return null;
  let roll = random.range(0, total);
  for (const entry of table) {
    roll -= Math.max(0, entry.weight);
    if (roll < 0) return catalog[entry.itemId] ?? null;
  }
  const tail = table[table.length - 1];
  return tail ? catalog[tail.itemId] ?? null : null;
}

export function rollContainer(kind: string, random: LootRng, config: LootRollConfig): GridInventory {
  const spec = config.containers[kind];
  const grid = new GridInventory(spec.columns, spec.rows, { makeUid: config.makeUid, catalog: config.catalog });
  const table = config.tables[kind] ?? [];
  const target = random.int(spec.minItems, spec.maxItems);
  let spent = 0;

  for (let i = 0; i < target; i++) {
    const def = pickWeighted(table, config.catalog, random);
    if (!def) break;
    const left = spec.budget - spent;
    // 单件都买不起就换下一件，而不是把预算打穿。
    if (left < def.value) continue;
    const affordable = Math.max(1, Math.min(def.stackMax, Math.floor(left / def.value)));
    const quantity = random.int(1, affordable);
    const result = grid.addStack(def.id, quantity);
    if (result.added === 0) continue;
    spent += def.value * result.added;
  }

  // 布局再挤也至少给一件，避免出现"打开是空箱"的坏体验；保底物由内容配置指定。
  if (grid.isEmpty && config.fallbackItemId) grid.addStack(config.fallbackItemId, 1);
  return grid;
}
