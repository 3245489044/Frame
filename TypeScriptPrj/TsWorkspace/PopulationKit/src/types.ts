/**
 * 生物防治网络的数据契约（纯数据，零 THREE 依赖）。
 *
 * 这里只描述"谁是谁的饭、谁怕谁、谁和谁成群、守住多大一块地"，
 * 不描述任何执行细节：不生成、不移动、不打人。
 * 运行时（`PopulationDirector` / `EcologyBrain`）只读这张表做决策，
 * 于是"加一个物种"= 在 `enemyArchetypes` 里多写一行 `ecology`，不改代码。
 */

/** 生态位：捕食者、猎物、清道夫、同侪（既不捕食也不被吃）。 */
export type EcologyRole = 'predator' | 'prey' | 'scavenger' | 'peer';

export interface EcologyGroup {
  /** 同种集团规模上限（1 = 独行）。 */
  readonly size: number;
  /** 集团内成员保持的间距（米）。 */
  readonly spacing: number;
}

/** 恐惧反应：看到带 `tag` 的生物时，在 `radius` 内退避。 */
export interface EcologyFear {
  readonly tag: string;
  readonly radius: number;
}

export interface EcologyCap {
  /** 单区域种群上限；0 表示本物种不进入常规种群（只能剧本生成）。 */
  readonly perRegion: number;
  /** 从被清空到恢复到上限所需秒数，用来做"杀不绝"的回补节奏。 */
  readonly respawn: number;
}

/**
 * 潜伏：地面物种可以钻进地里，只在有食物时冒出来。
 *
 * 这是"生物防治"里最省成本的一层丰富度 —— 一个潜伏者在地面上不占可见预算、
 * 不参与瞄准判定，却让"地上那圈残渣"变成有风险的诱饵。
 */
export interface EcologyBurrow {
  /** 埋入地表以下的深度（米）；只需大于体型高度的一半，就足以"看不见"。 */
  readonly depth: number;
  /** 没有猎物/食物多久之后钻回去（秒）。 */
  readonly hide: number;
}

/**
 * 呼救：看见玩家之后，把这附近的同类"叫醒"。
 *
 * 这是《饥荒》里"猪人叫狗"那种联动的成本最低做法：不做寻路广播、不做消息队列，
 * 只在"刚看见玩家"这个事件上给半径内的同类写一次 `alert/lastKnown`。
 */
export interface EcologyAlarm {
  /** 被叫醒的对象标签（如 `machine` = 机械狗一族）。 */
  readonly tag: string;
  /** 呼叫半径（米）。 */
  readonly radius: number;
}

export interface EnemyEcology {
  readonly role: EcologyRole;
  /** 本物种的标签，供别人当食物/恐惧源匹配。 */
  readonly tags: readonly string[];
  /** 食谱：匹配对方 `tags` 中的任意一项即视为可食。 */
  readonly diet: readonly string[];
  /**
   * 对玩家的主动敌意 0..1。
   * 0 = 完全不打玩家（纯生态角色）；1 = 优先玩家（原有没有生态时的行为）。
   */
  readonly hostility: number;
  readonly group: EcologyGroup;
  /** 领地半径（米）；0 = 游荡不守土。 */
  readonly territory: number;
  readonly fear?: EcologyFear;
  readonly cap: EcologyCap;
  /** 可选潜伏能力：只有地面物种才该写，飞行单位不会用到。 */
  readonly burrow?: EcologyBurrow;
  /** 可选呼救：看见玩家时把半径内这个标签的同类叫向玩家。 */
  readonly alarm?: EcologyAlarm;
}

/** 一条捕食关系：`predator` 会主动攻击 `prey`。 */
export interface EcologyEdge {
  readonly predator: string;
  readonly prey: string;
  /** 猎物在捕食者眼里值多少"觅食收益"，1 = 基准。 */
  readonly value: number;
}

export interface EcologyNode {
  readonly species: string;
  readonly role: EcologyRole;
  readonly tags: readonly string[];
  readonly diet: readonly string[];
  readonly edgesOut: readonly string[];
  readonly edgesIn: readonly string[];
}
