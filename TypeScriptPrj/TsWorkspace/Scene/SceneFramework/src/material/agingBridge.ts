/**
 * 做旧族桥接层：既有旧五族 ↔ D5 五族预设 + 做旧词汇表（纯数据，零 THREE）。
 *
 * 背景：
 * - 运行时 aging overlay 按旧五族 `steel / paint / wood / concrete / rubber` 出脏污调色板；
 * - D5 材质路线五族为 `metal / polymer / textile / energy / colloid`，做旧词汇在 `agingLexicon`；
 * - 两层暂时并存，本桥接表只做**单向映射**：旧族 → 新族 + 默认挂哪些词汇，供装配 / 诊断
 *   在两层收口前对齐语义；不构造材质、不调用 aging overlay、不读运行时状态。
 *
 * 边界：
 * - `energy / colloid` 旧族无对应（发光 / 胶体不上常规脏污），映射到 null；
 * - 旧族 `paint` 跨金属喷漆与聚合物涂层，桥接到 `polymer`，金属喷漆细节由调用方在 spec 覆写；
 * - 映射表是唯一口径，新增旧族 / 新族时只改本表，不在调用点写 if-else。
 */

import type { MaterialFamily } from './familyPresets.js';
import { agingLexiconForFamily, isValidAgingId } from './agingLexicon.js';

/** 既有运行时做旧族（与旧 AgingKind 字面量对齐，不反向 import 渲染层）。 */
export type LegacyAgingKind = 'steel' | 'paint' | 'wood' | 'concrete' | 'rubber';

/** 一条桥接条目：旧族 → 新族 + 默认做旧词汇（取新族适用词汇的建议首档）。 */
export interface AgingBridgeEntry {
  /** 旧做旧族。 */
  readonly legacy: LegacyAgingKind;
  /** 对齐到的 D5 材质族；null = 无常规做旧对应（发光 / 胶体）。 */
  readonly family: MaterialFamily | null;
  /** 默认挂载的做旧词汇 id；空数组 = 不挂常规做旧。 */
  readonly defaultAging: readonly string[];
  /** 桥接备注（纯说明，不进键）。 */
  readonly note: string;
}

/**
 * 旧五族 → D5 族桥接表。
 * `defaultAging` 从新族适用词汇中挑首档：金属锈 + 积灰；聚合物 / 织物挂积灰与裂纹类；
 * 混凝土在新五族中无独立族，归入 `polymer`（硬质不吸水族），仅挂积灰 / 裂纹。
 */
export const AGING_BRIDGE: Readonly<Record<LegacyAgingKind, AgingBridgeEntry>> = {
  steel: {
    legacy: 'steel',
    family: 'metal',
    defaultAging: ['rust', 'dust'],
    note: '钢 / 镀锌 / 抛光：锈走棱边露金属，顶面积灰；盐析按海风场景再挂。',
  },
  paint: {
    legacy: 'paint',
    family: 'polymer',
    defaultAging: ['peeling', 'dust'],
    note: '喷漆 / 涂层：剥落露底 + 积灰；金属喷漆细节由 spec 覆写金属度。',
  },
  wood: {
    legacy: 'wood',
    family: 'textile',
    defaultAging: ['dust', 'crack'],
    note: '木 / 织物族：积灰 + 表面裂纹；木纹走向与磨损由细节法线档承载。',
  },
  concrete: {
    legacy: 'concrete',
    family: 'polymer',
    defaultAging: ['dust', 'crack'],
    note: '混凝土 / 石材：新五族无独立硬质族，暂归 polymer；积灰 + 裂纹，泥渍由水渍词汇按场景挂。',
  },
  rubber: {
    legacy: 'rubber',
    family: 'textile',
    defaultAging: ['dust'],
    note: '橡胶 / 织物 / 握把套：低做旧，仅积灰；不上锈、不挂裂纹。',
  },
};

/** 旧族 → 新族；无对应返回 null。 */
export function bridgeFamily(legacy: LegacyAgingKind): MaterialFamily | null {
  return AGING_BRIDGE[legacy]?.family ?? null;
}

/** 旧族默认做旧词汇 id 清单；非法 id 在表内即被校验拦下（双保险）。 */
export function bridgeDefaultAging(legacy: LegacyAgingKind): readonly string[] {
  const entry = AGING_BRIDGE[legacy];
  if (!entry) return [];
  return entry.defaultAging.filter((id) => isValidAgingId(id));
}

/** 新族适用的全部做旧词汇（直接取词汇表，供装配侧按族裁剪）。 */
export function agingForFamily(family: MaterialFamily): readonly string[] {
  return agingLexiconForFamily(family).map((e) => e.id);
}
