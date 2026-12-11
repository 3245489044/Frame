/**
 * 地形分区契约：高程 + 坡度 + 材质带的一体判定。
 *
 * 背景：地面契约（ground.ts）只存高程场，材质带过去由贴图侧按 UV 噪声各自混合，
 * 几何坡度算出来后没有回灌到分区——于是陡坡本该露岩却铺成草皮，边缘形成悬空绿地
 * 盖层；分带只看高程阈值，区间互相重叠，同一格既可判台地又可判岩壁。
 *
 * 本模块把分区收成纯函数：
 *   - 输入：归一化高程 h（0..1）、坡率 slope（|∇h|，tan，不是角度）、噪声掩码 mask（0..1）；
 *   - 判定：高度阈值 + 坡度阈值 + 噪声掩码三条件联合，输出唯一 band，区间不重叠；
 *   - 纪律：零 THREE、零 DOM、零随机；权重 0..1，同输入逐位一致。
 *
 * 渲染面、碰撞面、植被/铺装全部读同一个分区结果，禁止第二套坡度—材质计算。
 */

import { clamp01, smooth01 } from "scene-framework";

/** 地形材质带：草皮 / 裸土 / 岩石 / 沙地 / 硬化路面。 */
export type TerrainBand = "grass" | "soil" | "rock" | "sand" | "road";

/**
 * 格类型（与产品 `CELL_KIND` 数值口径对齐）。
 *
 * 分区判定不只要高程/坡度/掩码，还要知道这一格在结构上是什么：
 * - `plateau` 骨架台地：平整可走，顶面不按高处风化层判裸土/岩壁；
 * - `continuous` / `meadow` 连续坡：走高程—坡度—掩码自然判定；
 * - `fault` 断层坎壁：陡坎立面，固定露岩，不被缓坡草皮盖住；
 * - `scenic` 崖面/虚空：固定露岩，渲染侧另裁三角形。
 */
export type CellBandKind = "plateau" | "continuous" | "fault" | "meadow" | "scenic";

/** 格类型数值编码：与产品 `CELL_KIND` 同源；契约层只约定数值，不反依赖产品包。 */
export const BAND_CELL_KIND = {
  continuous: 0,
  plateau: 1,
  fault: 2,
  meadow: 3,
  scenic: 4,
} as const;

const CELL_KIND_NAME: Readonly<Record<number, CellBandKind>> = {
  [BAND_CELL_KIND.continuous]: "continuous",
  [BAND_CELL_KIND.plateau]: "plateau",
  [BAND_CELL_KIND.fault]: "fault",
  [BAND_CELL_KIND.meadow]: "meadow",
  [BAND_CELL_KIND.scenic]: "scenic",
};

/**
 * 归一外部格类型（数值编码或名字）到框架格类型；无法识别返回 null。
 * 产品侧高度场的 `kinds` 是数值数组，这里集中做一次解码，消费点不各自判数值。
 */
export function bandCellKindOf(value: unknown): CellBandKind | null {
  if (typeof value === "string") {
    return (CELL_KIND_NAME as Record<string, CellBandKind>)[value] ?? null;
  }
  if (typeof value === "number" && Number.isFinite(value)) {
    return CELL_KIND_NAME[Math.round(value)] ?? null;
  }
  return null;
}

/**
 * 分区阈值口径（米/无量纲）。阈值集中在这一处单源，不在各消费点写魔法数。
 *
 * 判定优先级（从高到低，先命中先返回，区间不重叠）：
 *   1. road  —— 已声明的硬化面（由上层标注，不靠噪声推）；
 *   2. rock  —— 坡率超过 `rockSlope`（陡坡露岩）；
 *   3. sand  —— 低高程且干燥掩码高（谷底/沙地）；
 *   4. soil  —— 中高程或噪声掩码偏高（裸土过渡带）；
 *   5. grass —— 其余缓坡顶面。
 */
export interface TerrainBandCriteria {
  /** 坡率 ≥ 此值判为岩石（tan）；默认 0.65（≈33°）。 */
  readonly rockSlope: number;
  /** 高程 ≤ 此值（0..1）且干燥掩码 ≥ 此值判为沙地。 */
  readonly sandHeight: number;
  readonly sandMask: number;
  /** 高程 ≥ 此值（0..1）判为偏裸土（高处风化层）。 */
  readonly soilHeight: number;
  /** 噪声掩码 ≥ 此值（0..1）判为裸土成团。 */
  readonly soilMask: number;
}

export const DEFAULT_BAND_CRITERIA: Readonly<TerrainBandCriteria> = {
  rockSlope: 0.65,
  sandHeight: 0.25,
  sandMask: 0.7,
  soilHeight: 0.72,
  soilMask: 0.62,
};

/** 分区结果：高程、坡率、命中的材质带。 */
export interface TerrainBandSample {
  readonly h: number;
  readonly slope: number;
  readonly band: TerrainBand;
}

/**
 * 联合判定一个采样点的材质带。
 *
 * @param h      归一化高程 0..1
 * @param slope  坡率 |∇h|（tan），非负
 * @param mask   噪声掩码 0..1（干燥/成团倾向）；缺省 0.5（中性，不偏向裸土或沙地）
 * @param criteria 阈值口径；缺省取 {@link DEFAULT_BAND_CRITERIA}
 * @param kind   结构格类型；缺省按连续坡处理。坎壁/崖面固定露岩，台地顶面固定草皮，
 *               优先级高于高程—坡度—掩码判定。
 */
export function classifyBand(
  h: number,
  slope: number,
  mask = 0.5,
  criteria: TerrainBandCriteria = DEFAULT_BAND_CRITERIA,
  kind?: CellBandKind,
): TerrainBand {
  const height = clamp01(h);
  const dry = clamp01(mask);
  const grade = Math.max(0, slope);

  // 结构格类型硬约束（先于自然判定）：
  // 1. 坎壁/崖面：固定露岩，缓坡草皮不允许盖在陡坎立面上（悬空草盖层的结构根因）。
  if (kind === "fault" || kind === "scenic") return "rock";
  // 2. 台地顶面：平整可走，不按高处风化层判裸土/岩壁；铺装由表面场覆盖。
  if (kind === "plateau") return "grass";
  // 3. 陡坡露岩：坡率压过岩石阈值，不再按高程分带。
  if (grade >= criteria.rockSlope) return "rock";
  // 4. 谷底沙地：低高程 + 干燥掩码高。
  if (height <= criteria.sandHeight && dry >= criteria.sandMask) return "sand";
  // 5. 裸土：高处风化层，或噪声成团的裸土斑块。
  if (height >= criteria.soilHeight || dry >= criteria.soilMask) return "soil";
  // 6. 其余缓坡顶面为草皮。
  return "grass";
}

/**
 * 分区冲突度：某格的材质带与"坡度—高程—结构格类型"应属带不符的程度 0..1。
 *
 * 用途：地形审计扫描高度场，统计陡坡铺草、缓坡露岩、坎壁被铺成草皮这类冲突格；
 * 冲突度越高说明材质带与地形结构脱节越严重。返回值是连续量，门禁按阈值判 fail，不靠目检兜。
 *
 * 冲突口径：
 *   - 陡坡（≥ rockSlope）却是 grass/soil：冲突度 = 超出阈值的坡率归一值；
 *   - 缓坡（≤ rockSlope 的一半）却是 rock：冲突度 = 缓坡程度归一值；
 *   - fault/scenic 却不是 rock：冲突度 = 1（结构立面被草土覆盖）；
 *   - plateau 却是 rock：冲突度 = 1（平整台地被当成岩壁）；
 *   - 其余为 0。
 */
export function bandConflictScore(
  band: TerrainBand,
  slope: number,
  criteria: TerrainBandCriteria = DEFAULT_BAND_CRITERIA,
  kind?: CellBandKind,
): number {
  const grade = Math.max(0, slope);
  const rock = criteria.rockSlope;

  // 结构格类型硬约束优先于坡度—高程推断：
  // 坎壁/崖面必须露岩，台地顶面不能是岩壁；不先用坡度归一稀释这层结构冲突。
  if (kind === "fault" || kind === "scenic") {
    return band === "rock" ? 0 : 1;
  }
  if (kind === "plateau" && band === "rock") {
    return 1;
  }

  if ((band === "grass" || band === "soil") && grade >= rock) {
    return clamp01((grade - rock) / rock);
  }
  if (band === "rock" && grade <= rock * 0.5) {
    return clamp01(1 - grade / (rock * 0.5));
  }
  return 0;
}

/**
 * 带间过渡权重：在相邻两带边界做平滑过渡，避免贴图/几何出现硬边色带。
 * 由噪声掩码在 `edge` 宽度内做 smooth01 混合，返回 t∈[0,1]（0 = a 带，1 = b 带）。
 */
export function bandBlendT(mask: number, edge = 0.12): number {
  const width = Math.max(1e-3, edge);
  return smooth01(0, width, clamp01(mask));
}
