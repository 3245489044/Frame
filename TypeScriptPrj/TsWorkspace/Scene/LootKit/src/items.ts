/**
 * 格栅物品的纯数据类型：不依赖引擎、DOM 或表现层。
 * 尺寸单位是"格"，背包、容器、仓库共用同一套格栅坐标。
 *
 * 这里刻意用宽字符串类型（rarity / category 为 `string`）：具体词表属于
 * 内容配置，由消费方在派生的 `ItemDef` 上用交叉类型收窄。
 */

export interface LootItemDef {
  readonly id: string;
  readonly name: string;
  readonly rarity: string;
  readonly category: string;
  /** 单价，结算与界面都按它乘数量。 */
  readonly value: number;
  /** 单件重量（kg），一件堆叠按数量线性累加。 */
  readonly weight: number;
  /** 格栅占位 [宽, 高]。 */
  readonly size: readonly [number, number];
  /** 单格堆叠上限；1 表示不可堆叠。 */
  readonly stackMax: number;
  /** 是否允许旋转 90° 后放置。 */
  readonly rotatable: boolean;
}

/** 只读物品目录（id → 定义）。内容配置注入，框架不内置任何物品。 */
export type ItemCatalog = Readonly<Record<string, LootItemDef>>;

export interface ItemInstance {
  /** 局内唯一标识；同种子必须可复现，不能用随机数。 */
  readonly uid: string;
  readonly itemId: string;
  quantity: number;
  /** 放置朝向；rotated 表示宽高互换。 */
  rotated: boolean;
}

/** 结算与存档沿用的"按物品聚合"表示。 */
export interface LootStack {
  itemId: string;
  quantity: number;
}

/** 物品在格栅中的左上角坐标与朝向（坐标 0 起）。 */
export interface Placement {
  x: number;
  y: number;
  rotated: boolean;
}

export interface GridEntry {
  readonly instance: ItemInstance;
  readonly placement: Placement;
}

/** 容器规格：内容配置决定具体数值，框架只用它算容量与搜索时长。 */
export interface ContainerSpec {
  /** 可选：内容配置里常带上，框架不依赖它（表本身按 kind 键控）。 */
  readonly kind?: string;
  readonly label: string;
  readonly columns: number;
  readonly rows: number;
  /** 搜索固定开销；总时长 = baseSeconds + perItemSeconds × 件数。 */
  readonly baseSeconds: number;
  readonly perItemSeconds: number;
  /** 单箱最少/最多件数。 */
  readonly minItems: number;
  readonly maxItems: number;
  /** 单箱内容价值预算，用来压住"一箱开出天价"的尾巴。 */
  readonly budget: number;
}

export interface LootTableEntry {
  readonly itemId: string;
  readonly weight: number;
}

/** 物品目录里查不到 id 时抛出：静默跳过会让"物品消失"变成难查的玄学。 */
export class LootError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'LootError';
  }
}
