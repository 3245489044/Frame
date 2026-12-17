/**
 * D5 · 做旧家族词汇表（纯值层，零 THREE、零 GLSL、零场景坐标）。
 *
 * 口径：
 * - 做旧不是"再开一份材质"，而是挂在既定族上的一层因果遮罩：作用面、强度通道、承载参数；
 * - 本文件只声明**词汇 → 通道口径**的映射纯数据；实际遮罩 / 法线 / 贴图由装配侧与 overlay 层消费；
 * - 词汇与既有运行时 aging overlay 的五个通道（贴地扬尘 / 竖向流痕 / 顶面积尘 / 棱边磨损 / 盐线）对齐，
 *   这里只补此前缺位的烟熏 / 剥落 / 裂纹 / 水渍语义，不重复定义 shader。
 *
 * 边界：
 * - 不在此写颜色值 / 强度美术数（颜色归调色板，强度归 overlay 档位）；
 * - 词汇可挂多族；`appliesTo` 只声明适用 PBR 族，供装配侧裁剪不适用的做旧（如织物不上锈）。
 */

import type { MaterialFamily } from './familyPresets.js';

/** 做旧作用面：遮罩沿哪个几何 / 方位判断。 */
export type AgingSurface =
  /** 朝上面：积灰 / 烟熏上浮。 */
  | 'upward'
  /** 立面根部 / 贴地处：泥渍 / 水渍 / 盐线。 */
  | 'ground_contact'
  /** 棱边 / 凸边：磨损露底。 */
  | 'edges'
  /** 全立面：流痕 / 裂纹 / 剥落。 */
  | 'facade'
  /** 按 UV / 贴花位置局部施加：题字 / 铭牌 / 警示带。 */
  | 'decal_site';

/** 做旧词汇条目。 */
export interface AgingLexiconEntry {
  /** 词汇 id（稳定键，进 overlay 缓存键 / 声明对拍）。 */
  readonly id: string;
  /** 中文说明（纯注释，不进键）。 */
  readonly label: string;
  /** 适用 PBR 族；空数组 = 全族可挂。 */
  readonly appliesTo: readonly MaterialFamily[];
  /** 主要作用面。 */
  readonly surface: AgingSurface;
  /** 承载通道：遮罩 / 法线 / 粗糙度 / 自发光…的语义槽位。 */
  readonly channels: readonly string[];
  /** 强度语义：wetness 同时影响 albedo / roughness / 法线强度；其余为单遮罩。 */
  readonly mode: 'mask' | 'wetness' | 'edge_wear' | 'crack_normal';
  /** 与既有 aging overlay 通道的对齐键（权重口径）；空 = 无对应运行时通道。 */
  readonly agingChannel?: 'grime' | 'streak' | 'dust' | 'salt' | 'edge';
}

/**
 * 做旧家族词汇表。
 * 顺序即默认挂载顺序；新增词汇只加条目，不改调用点闭包。
 */
export const AGING_LEXICON: readonly AgingLexiconEntry[] = [
  {
    id: 'rust',
    label: '锈',
    appliesTo: ['metal'],
    surface: 'edges',
    channels: ['mask', 'roughness', 'bare_metal'],
    mode: 'edge_wear',
    agingChannel: 'edge',
  },
  {
    id: 'water_stain',
    label: '水渍 / 湿润',
    appliesTo: ['metal', 'polymer', 'textile', 'colloid'],
    surface: 'ground_contact',
    channels: ['mask', 'roughness', 'albedo', 'normal_strength'],
    mode: 'wetness',
    agingChannel: 'grime',
  },
  {
    id: 'crack',
    label: '裂纹',
    appliesTo: ['polymer', 'textile'],
    surface: 'facade',
    channels: ['mask', 'crack_normal'],
    mode: 'crack_normal',
  },
  {
    id: 'energy_weave',
    label: '能量纹理 / 辉光分层',
    appliesTo: ['energy'],
    surface: 'facade',
    channels: ['emissive', 'normal_strength'],
    mode: 'mask',
  },
  {
    id: 'colloid_smudge',
    label: '胶体凝痕 / 表面擦痕',
    appliesTo: ['colloid'],
    surface: 'facade',
    channels: ['mask', 'roughness', 'normal_strength'],
    mode: 'edge_wear',
  },
  {
    id: 'smoke',
    label: '烟熏',
    appliesTo: ['metal', 'polymer', 'textile'],
    surface: 'upward',
    channels: ['mask', 'albedo'],
    mode: 'mask',
  },
  {
    id: 'peeling',
    label: '剥落',
    appliesTo: ['polymer', 'metal'],
    surface: 'facade',
    channels: ['mask', 'bare_substrate'],
    mode: 'edge_wear',
  },
  {
    id: 'dust',
    label: '灰尘 / 积灰',
    appliesTo: ['metal', 'polymer', 'textile', 'colloid'],
    surface: 'upward',
    channels: ['mask', 'roughness'],
    mode: 'mask',
    agingChannel: 'dust',
  },
  {
    id: 'salt',
    label: '盐析 / 海风盐线',
    appliesTo: ['metal'],
    surface: 'ground_contact',
    channels: ['mask', 'roughness'],
    mode: 'mask',
    agingChannel: 'salt',
  },
  {
    id: 'streak',
    label: '竖向流痕',
    appliesTo: ['metal', 'polymer', 'textile'],
    surface: 'facade',
    channels: ['mask', 'albedo'],
    mode: 'mask',
    agingChannel: 'streak',
  },
];

/** 按 id 索引的词汇表；缺失返回 null（调用方不静默兜底成未知做旧）。 */
const LEXICON_BY_ID = new Map(AGING_LEXICON.map((entry) => [entry.id, entry]));

/** 取词汇条目；未知 id 返回 null。 */
export function agingLexiconEntry(id: string): AgingLexiconEntry | null {
  return LEXICON_BY_ID.get(id) ?? null;
}

/** 某族适用的全部做旧词汇；全族可挂（appliesTo 为空）一并返回。 */
export function agingLexiconForFamily(family: MaterialFamily): readonly AgingLexiconEntry[] {
  return AGING_LEXICON.filter(
    (entry) => entry.appliesTo.length === 0 || entry.appliesTo.includes(family),
  );
}

/** 词汇 id 是否合法（声明校验用；非法 id 由 validateMaterial 类门禁报出）。 */
export function isValidAgingId(id: string): boolean {
  return LEXICON_BY_ID.has(id);
}
