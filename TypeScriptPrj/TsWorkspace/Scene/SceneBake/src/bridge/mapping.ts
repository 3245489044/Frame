/**
 * 默认映射表：仓库 / 码头掩体题材。
 *
 * 把上游语义 kind（crate / safe / barrel / 掩体类槽位 cover.mass / cover.low /
 * 竖向 prop.tall / 装饰 prop.decor）映射到 SceneBake 内置原语。
 * 产品接入时可整表替换，或在默认表上追加规则——桥接层不认识任何具体模型名。
 */

import type {
  BridgeKindRule,
  BridgeMapping,
  BridgeMaterial,
  BridgeProp,
} from "./types.js";

const M_CONCRETE = "m_concrete";
const M_METAL = "m_metal";
const M_WOOD = "m_wood";
const M_DARK = "m_dark_metal";

/**
 * 默认材质库条目：与集中注册表 `BUILTIN_MATERIALS` 对齐。
 * 桥接层只引用 id；PBR 因子与表面描述符在材质库一处维护。
 */
export const DEFAULT_BRIDGE_MATERIALS: readonly BridgeMaterial[] = [
  { id: M_CONCRETE, preset: "concrete", roughness: 0.92, metalness: 0.0 },
  { id: M_METAL, preset: "brushed_metal", roughness: 0.55, metalness: 0.7 },
  { id: M_DARK, preset: "brushed_metal", baseColor: [0.32, 0.33, 0.35], roughness: 0.62, metalness: 0.65 },
  { id: M_WOOD, preset: "wood", roughness: 0.8, metalness: 0.0 },
];

/** 由占地 footprint 推箱体水平尺寸，高度取 collider 或缺省。 */
function boxFromFootprint(height: number) {
  return (prop: BridgeProp): readonly [number, number, number] | undefined => {
    if (!prop.footprint) return undefined;
    const [fx, fz] = prop.footprint;
    const h = prop.collider?.size[1] ?? height;
    return [Math.max(0.1, fx), Math.max(0.1, h), Math.max(0.1, fz)];
  };
}

const CRATE: BridgeKindRule = {
  kind: "crate",
  material: M_WOOD,
  defaultSize: [0.6, 0.6, 0.6],
  sizeOf: boxFromFootprint(0.6),
};

const SAFE: BridgeKindRule = {
  kind: "crate",
  material: M_METAL,
  defaultSize: [0.7, 1.0, 0.7],
  sizeOf: boxFromFootprint(1.0),
};

const BARREL: BridgeKindRule = {
  kind: "pillar",
  material: M_DARK,
  defaultSize: [0.3, 0.9, 0.3],
  sizeOf: (prop) => {
    if (!prop.footprint) return undefined;
    const [fx] = prop.footprint;
    const r = Math.max(0.12, fx / 2);
    const h = prop.collider?.size[1] ?? 0.9;
    // pillar 用 radius/height 表达；这里返回箱体尺寸占位，由 kind 映射层换算。
    return [r * 2, Math.max(0.1, h), r * 2];
  },
};

const COVER_MASS: BridgeKindRule = {
  kind: "crate",
  material: M_DARK,
  defaultSize: [2.4, 2.2, 1.2],
  sizeOf: boxFromFootprint(2.2),
};

const COVER_LOW: BridgeKindRule = {
  kind: "wall",
  material: M_CONCRETE,
  defaultSize: [1.6, 1.1, 0.25],
  sizeOf: boxFromFootprint(1.1),
};

const PROP_TALL: BridgeKindRule = {
  kind: "pillar",
  material: M_METAL,
  defaultSize: [0.35, 2.6, 0.35],
  sizeOf: (prop) => {
    if (!prop.footprint) return undefined;
    const [fx] = prop.footprint;
    const r = Math.max(0.12, fx / 2);
    const h = prop.collider?.size[1] ?? 2.6;
    return [r * 2, Math.max(0.1, h), r * 2];
  },
};

const PROP_DECOR: BridgeKindRule = {
  kind: "crate",
  material: M_WOOD,
  defaultSize: [0.4, 0.4, 0.4],
  sizeOf: boxFromFootprint(0.4),
};

/**
 * 语义 kind → 规则。键同时匹配上游 kind 字符串与资产槽位类别；
 * 匹配顺序：精确 kind > 类别槽位 > fallback。
 */
export const DEFAULT_BRIDGE_MAPPING: BridgeMapping = {
  floorMaterial: M_CONCRETE,
  wallMaterial: M_CONCRETE,
  materials: DEFAULT_BRIDGE_MATERIALS,
  kindRules: {
    crate: CRATE,
    crates: CRATE,
    safe: SAFE,
    barrel: BARREL,
    "cover.mass": COVER_MASS,
    "cover.low": COVER_LOW,
    "prop.tall": PROP_TALL,
    "prop.decor": PROP_DECOR,
  },
  fallback: PROP_DECOR,
};
