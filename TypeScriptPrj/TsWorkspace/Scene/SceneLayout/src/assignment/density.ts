/**
 * 密度系数纯函数：把"房间摆多少件"从写死整数归一成可测几何 × 单位密度先验 × 角色系数。
 *
 * 面积模式（房间内掩体 / 散件）：
 *
 * ```
 * n_c = clamp( round( ρ_c · A_eff · R(role) · S ), n_min(c), n_max(c) )
 * ```
 *
 * - `ρ_c`：单位面积密度（件/m²），由骨架 `per100m2 / 100` 换算；
 * - `A_eff`：扣门区 / 主脊 / 保留圆后的净面积（m²）；
 * - `R(role)`：角色系数——通道类减薄，充实类加满；
 * - `S`：全局密度档（实体 / 散件双档，由调用方传入）。
 *
 * 本模块不碰 rng、不读落位结果；输入几何与先验，输出目标件数。
 */

import type { LayoutRole } from "../config.js";
import type { ThemeGrade } from "./theme.js";

/**
 * 角色密度系数 R：通道类房间要留出走道，件数减薄；充实类房间按基准加满。
 * 未登记的角色退到 1（不增减）。
 */
export const ROLE_DENSITY_FACTOR: Readonly<Record<LayoutRole, number>> = {
  entry: 0.95,
  main: 1.0,
  branch: 1.0,
  exit: 0.95,
  corridor: 0.8,
};

/**
 * 门区 / 主脊 / 保留圆占去的面积比例（净面积先验）。
 * 通道类留边更多，净面积折减更大；取值 0..1。
 */
export const ROLE_CLEARANCE_FRACTION: Readonly<Record<LayoutRole, number>> = {
  entry: 0.12,
  main: 0.1,
  branch: 0.1,
  exit: 0.12,
  corridor: 0.18,
};

/** 骨架 `per100m2`（件/100m²）→ 单位面积密度 ρ（件/m²）。 */
export function perAreaDensity(per100m2: number | undefined): number {
  return Math.max(0, per100m2 ?? 0) / 100;
}

/**
 * 主题系数 T：主族 / 配套按基准加满，跨域点缀减薄。
 * 与角色系数 R 正交，作为件数目标的另一乘子；未登记分级退到 1。
 */
export const THEME_QUOTA_FACTOR: Readonly<Record<ThemeGrade, number>> = {
  primary: 1,
  companion: 1,
  accent: 0.6,
};

/** 主题分级 → 件数配额乘子 T。 */
export function themeQuotaFactor(grade: ThemeGrade): number {
  return THEME_QUOTA_FACTOR[grade];
}

/** 净面积 `A_eff`：按角色先验比例扣掉门区 / 主脊 / 保留圆后的可用面积（m²）。 */
export function effectiveArea(area: number, role: LayoutRole): number {
  const fraction = Math.min(1, Math.max(0, ROLE_CLEARANCE_FRACTION[role]));
  return Math.max(0, area * (1 - fraction));
}

/**
 * 面积模式目标件数（未夹取到 `n_min / n_max`；绝对 `count` 槽不走这里）。
 *
 * @param per100m2 骨架槽位声明的每 100 m² 件数。
 * @param area 房间原始面积（m²）。
 * @param role 房间语义角色。
 * @param scale 全局密度档 S（实体掩体或散件倍率）。
 */
export function areaSlotCount(
  per100m2: number | undefined,
  area: number,
  role: LayoutRole,
  scale: number,
): number {
  const eff = effectiveArea(area, role);
  const roleFactor = ROLE_DENSITY_FACTOR[role];
  const rho = perAreaDensity(per100m2);
  return Math.round(rho * eff * roleFactor * Math.max(0, scale));
}

/**
 * 沿线模式目标件数（套件贴宿主 / 堆场码排），未夹取到 `n_min / n_max`。
 *
 * ```
 * n = round( floor + q_c · L · R(role) · S )
 * ```
 *
 * @param perMeter 单位线密度 q_c（件/m），对应成组规则的 `perMeter`。
 * @param floor 成组兜底件数：宿主再小也至少带这么多件（对应规则 `base`）。
 * @param hostEdge 宿主可贴边长 L（m）。
 * @param role 房间语义角色。
 * @param scale 全局密度档 S（缺省 1，即不缩放）。
 */
export function lineSlotCount(
  perMeter: number | undefined,
  floor: number,
  hostEdge: number,
  role: LayoutRole,
  scale = 1,
): number {
  const q = Math.max(0, perMeter ?? 0);
  const roleFactor = ROLE_DENSITY_FACTOR[role];
  const base = Math.max(0, floor);
  return Math.round(base + q * hostEdge * roleFactor * Math.max(0, scale));
}

/**
 * 层 C 配额：由可测几何度量与单位先验直接推导目标件数，再夹到安全上下限。
 *
 * 与面积 / 线密度不同，套件组数、堆场排数这类"配额"没有独立的每平米 / 每米
 * 件数先验，先验是"每组占地 m²"或"每件占长 m"——直接用几何度量除先验得到目标。
 *
 * ```
 * n = clamp( round( measure / prior ), n_min, n_max )
 * ```
 *
 * @param measure 几何度量（面积 m²，或周长 / 边长 m）。
 * @param prior 单位先验：每件 / 每组占用的度量（m² 或 m）。
 * @param min 安全下限（再小也至少保留）。
 * @param max 安全上限（再大也不得突破）。
 */
export function geometryQuota(
  measure: number,
  prior: number,
  min: number,
  max: number,
  factor = 1,
): number {
  const safeMax = Math.max(min, max);
  if (!(prior > 0)) return safeMax;
  const target = (Math.max(0, measure) / prior) * Math.max(0, factor);
  return Math.min(safeMax, Math.max(min, Math.round(target)));
}
