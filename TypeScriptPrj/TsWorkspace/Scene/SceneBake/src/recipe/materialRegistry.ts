/**
 * 集中式材质声明注册表 —— 模型式声明，配方按 id 引用。
 *
 * 目标：材质不再散落在 bridge 映射、compact 解码、各 preset 闭包与默认值里；
 * 一类材质在这里写一条声明（PBR 因子 + 表面描述符），几何/槽位/装配只拿 `materialId`。
 *
 * 纪律：
 * - 注册表项只含类型名、数值、数组、seed，可 JSON 往返；不内联函数/闭包；
 * - 内置表是确定性默认值，配方可整表覆盖或按 id 追加；
 * - 未知 id 不静默兜底成常数表面：解析器显式报错，由调用方按 id 查表；
 * - 与 `MaterialDecl` 同构：注册表是「材质库」，配方 `materials[]` 是「本次装配实例」。
 */

import type { GenericMaterialDecl } from "scene-framework";
import type { SurfaceDecl, Vec3Tuple } from "./schema.js";

/** 集中注册的一条材质声明；字段与配方 `MaterialDecl` 对齐。 */
export interface MaterialRegistryEntry {
  /** 稳定材质 id；几何槽位与配方按此引用。 */
  readonly id: string;
  /** standard = PBR；v1 拒绝 unlit（需 glTF 扩展，不在本轮开放）。 */
  readonly kind?: "standard" | "unlit";
  /** 线性空间基色 0..1；缺省中性灰。 */
  readonly baseColor?: Vec3Tuple;
  /** 粗糙度 0..1；缺省 0.6。 */
  readonly roughness?: number;
  /** 金属度 0..1；缺省 0。 */
  readonly metalness?: number;
  /** 自发光色；缺省 [0,0,0]。 */
  readonly emissive?: Vec3Tuple;
  /** 双面；缺省 false。 */
  readonly doubleSided?: boolean;
  /** 程序化表面描述符；缺省为纯色 PBR 材质。 */
  readonly surface?: SurfaceDecl;
}

/** 注册表：id → 材质声明。 */
export type MaterialRegistry = Readonly<Record<string, MaterialRegistryEntry>>;

/** 中性兜底 PBR 因子（不含表面图案）。 */
const NEUTRAL = {
  baseColor: [0.72, 0.72, 0.74] as Vec3Tuple,
  roughness: 0.55,
  metalness: 0,
};

/**
 * 内置材质库：仓库 / 码头掩体题材的默认表面。
 *
 * 表面描述符走 framework 通用管线（mode=generic）；旧 preset 兼容期内
 * 也允许用 `preset` 名登记，迁移完成后统一到 generic 描述符。
 */
export const BUILTIN_MATERIALS: MaterialRegistry = {
  m_default: {
    id: "m_default",
    kind: "standard",
    baseColor: NEUTRAL.baseColor,
    roughness: NEUTRAL.roughness,
    metalness: NEUTRAL.metalness,
  },
  m_concrete: {
    id: "m_concrete",
    kind: "standard",
    baseColor: [0.36, 0.36, 0.36],
    roughness: 0.92,
    metalness: 0,
    surface: { preset: "concrete", params: { baseColor: [0.36, 0.36, 0.36] } },
  },
  m_metal: {
    id: "m_metal",
    kind: "standard",
    baseColor: [0.62, 0.64, 0.66],
    roughness: 0.55,
    metalness: 0.7,
    surface: { preset: "brushed_metal", params: { baseColor: [0.62, 0.64, 0.66] } },
  },
  m_dark_metal: {
    id: "m_dark_metal",
    kind: "standard",
    baseColor: [0.32, 0.33, 0.35],
    roughness: 0.62,
    metalness: 0.65,
    surface: { preset: "brushed_metal", params: { baseColor: [0.32, 0.33, 0.35] } },
  },
  m_wood: {
    id: "m_wood",
    kind: "standard",
    baseColor: [0.42, 0.28, 0.16],
    roughness: 0.8,
    metalness: 0,
    surface: { preset: "wood", params: { baseColor: [0.42, 0.28, 0.16] } },
  },
};

/** 查表结果。 */
export interface MaterialLookup {
  readonly found: boolean;
  readonly entry?: MaterialRegistryEntry;
}

/**
 * 在「配方覆盖表 + 内置表」里按 id 查材质。配方表优先，内置表兜底。
 * 未命中时 `found=false`，由调用方决定是否报错（不在注册表内静默造常数表面）。
 */
export function lookupMaterial(
  id: string,
  overrides: readonly MaterialRegistryEntry[] | undefined,
): MaterialLookup {
  if (overrides) {
    for (const entry of overrides) {
      if (entry.id === id) return { found: true, entry };
    }
  }
  const builtin = BUILTIN_MATERIALS[id];
  return builtin ? { found: true, entry: builtin } : { found: false };
}

/** 注册表 id 清单（排序，供缓存键 / 门禁对账）。 */
export function registryIds(overrides: readonly MaterialRegistryEntry[] | undefined): readonly string[] {
  const ids = new Set<string>(Object.keys(BUILTIN_MATERIALS));
  if (overrides) for (const entry of overrides) ids.add(entry.id);
  return [...ids].sort();
}
