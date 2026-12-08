/**
 * LootKit — 引擎无关的格栅战利品内核。
 *
 * 三件事：格栅占位与堆叠（GridInventory）、容器搜索进度（SearchFlow）、
 * 按权重与价值预算滚动容器内容（rollContainer）。
 *
 * 全部零依赖：物品目录、容器规格、掉落表、随机源、uid 工厂都由调用方注入。
 * 框架不认识任何具体物品，也不假设任何世界尺度。
 */

export type {
  ContainerSpec,
  GridEntry,
  ItemCatalog,
  ItemInstance,
  LootItemDef,
  LootStack,
  LootTableEntry,
  Placement,
} from "./items.js";
export { LootError } from "./items.js";

export { GridInventory, defaultItemCatalog, itemSize, setDefaultItemCatalog, transferStack } from "./grid.js";
export type { AddStackResult, GridOptions, StackTransferResult } from "./grid.js";

export { SearchFlow, revealedFor, searchDurationFor } from "./search.js";
export type { ContainerSpecSource, SearchTick, SearchableContainer } from "./search.js";

export { createLootRoller, createUidFactory, rollContainer } from "./roll.js";
export type { LootRoller, LootRollConfig, LootRng } from "./roll.js";

export {
  arrangeGrid,
  depositGrid,
  hydrateGrid,
  serializeGrid,
  stackValue,
  stacksFromStored,
} from "./persist.js";
export type { GridDeposit, HydrateGridOptions, HydrateGridResult, StoredGridItem } from "./persist.js";
