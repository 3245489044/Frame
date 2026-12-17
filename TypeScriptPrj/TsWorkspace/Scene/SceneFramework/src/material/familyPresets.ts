/**
 * D5 · PBR 五族映射预设（纯值层，零 THREE、零场景坐标、零 GLSL）。
 *
 * 口径：
 * - 把"一件资产属于哪条 PBR 路线"收敛成五个声明族，每族一份默认响应 + 贴图通道建议；
 * - 本文件只给可序列化的字面量与纯函数合并规则，不构造 THREE 材质、不挂 shader 补丁；
 * - 族是**中间观察位**：装配层 / 模型库按资产用途选族，再叠 `MaterialSpec` 局部覆写；
 *   族内子档（阳极氧化 / 锻钢 / 镀锌 / 抛光…）由调用方在 spec 覆写里表达，不在此枚举。
 *
 * 与既有体系的关系：
 * - 既有 `SURFACE_DEFAULTS`（foliage/rock/wood/metal…）是**用途档**，决定粗糙度 / 金属度 / 切面 / 顶点色；
 *   本表五族是**PBR 路线**，决定通道结构（金属度主导 / 高粗糙低金属 / 透射自发光 / 胶体物理扩展）；
 *   两者正交：装配侧先定用途档，再取族预设，最后叠 spec 覆写。
 * - 框架贴图预设名（`preset`）只作建议键，缺失时由装配侧素面回退；本层不校验框架预设是否存在。
 */

import type { MaterialSpec } from './types.js';

/** PBR 路线五族。 */
export type MaterialFamily =
  /** 金属：阳极氧化 / 钢 / 镀锌 / 抛光；金属度主导，粗糙度分级。 */
  | 'metal'
  /** 聚合物：护木 / 握把 / 工具箱；高粗糙、低金属度、颗粒 grain。 */
  | 'polymer'
  /** 织物 / 橡胶 / 木：握把套 / 枪托木 / 麻袋 / 织物；高粗糙、纹理方向与磨损分层。 */
  | 'textile'
  /** 能量体：法术辉光 / 法杖 / 能量弹匣；自发光分层、辉光不混色。 */
  | 'energy'
  /** 胶体：史莱姆 / 水晶 / 奶油；transmission / thickness / IOR / attenuation / clearcoat。 */
  | 'colloid';

/** 一族的默认响应声明（缺省打底，允许被 spec 局部覆写）。 */
export interface FamilyPreset {
  /** 族标识；供风格包覆写色调与功能族豁免覆写对齐。 */
  readonly family: MaterialFamily;
  /** 管线类别；physical 族走 MeshPhysicalMaterial，其余 standard。 */
  readonly kind: NonNullable<MaterialSpec['kind']>;
  /** 默认粗糙度 0..1。 */
  readonly roughness: number;
  /** 默认金属度 0..1。 */
  readonly metalness: number;
  /** 默认环境反射强度（地景件压低，金属件保留）。 */
  readonly envMapIntensity: number;
  /** 建议的框架程序化贴图预设名；空串 = 素面回退。 */
  readonly pbrPreset: string;
  /** 族内典型子档备注（纯说明，不进缓存键）。 */
  readonly notes: string;
  /** 胶体 / 透明罩专属物理扩展；仅 colloid 族消费。 */
  readonly physical?: MaterialSpec['physical'];
}

/**
 * 五族预设表。数值取 3A 常规区间缺省，不锁死美术值；具体件由 spec 覆写。
 */
export const FAMILY_PRESETS: Readonly<Record<MaterialFamily, FamilyPreset>> = {
  metal: {
    family: 'metal',
    kind: 'standard',
    roughness: 0.42,
    metalness: 0.78,
    envMapIntensity: 0.6,
    pbrPreset: 'gunmetal',
    notes: '阳极氧化 / 锻钢 / 镀锌 / 抛光；金属度主导，粗糙度按子档分级，边缘露金属走磨损层。',
  },
  polymer: {
    family: 'polymer',
    kind: 'standard',
    roughness: 0.72,
    metalness: 0.06,
    envMapIntensity: 0.25,
    pbrPreset: 'painted_steel',
    notes: '护木 / 握把 / 工具箱；高粗糙、低金属度，表面颗粒由纹理 / 微观法线承载。',
  },
  textile: {
    family: 'textile',
    kind: 'standard',
    roughness: 0.86,
    metalness: 0.02,
    envMapIntensity: 0.15,
    pbrPreset: 'wood_boards',
    notes: '织物 / 橡胶 / 木；纹理方向（经纬 / 木纹 / 橡胶颗粒）与磨损分层，高粗糙低反射。',
  },
  energy: {
    family: 'energy',
    kind: 'basic',
    roughness: 0.4,
    metalness: 0.0,
    envMapIntensity: 0.1,
    pbrPreset: '',
    notes: '辉光 / 能量件；自发光分层、辉光不混色，色调由实例色 / 自发光通道表达。',
  },
  colloid: {
    family: 'colloid',
    kind: 'physical',
    roughness: 0.24,
    metalness: 0.0,
    envMapIntensity: 0.35,
    pbrPreset: '',
    notes: '史莱姆 / 水晶 / 奶油；透射 / 厚度 / IOR / 衰减 / 清漆分层，SSS 仅半透明变体开。',
    physical: {
      clearcoat: 0.4,
      clearcoatRoughness: 0.25,
      transmission: 0.35,
      thickness: 0.2,
      ior: 1.35,
      attenuation: 0.9,
    },
  },
};

/** 族 → 既有用途档映射（供 `resolveSpec` 取用途档默认打底）。 */
export const FAMILY_TO_SURFACE_KIND: Readonly<Record<MaterialFamily, 'metal' | 'wood' | 'rock' | 'debris' | 'generic'>> = {
  metal: 'metal',
  polymer: 'generic',
  textile: 'wood',
  energy: 'generic',
  colloid: 'generic',
};

/** 取族预设；未知族回退 generic 族（polymer 缺省响应口径）。 */
export function familyPreset(family: MaterialFamily): FamilyPreset {
  return FAMILY_PRESETS[family] ?? FAMILY_PRESETS.polymer;
}

/**
 * 把族预设叠进一份 `MaterialSpec`：族值作缺省，spec 显式声明的字段优先。
 * 纯函数：不修改入参，返回新对象；不构造 THREE。
 *
 * 合并规则：
 * - `kind`：spec 声明优先，否则取族预设；
 * - 响应数值（roughness / metalness / envMapIntensity）：spec ?? 族预设；
 * - `pbr.preset`：spec 显式 pbr 优先，否则取族建议预设；
 * - `physical`：spec 显式 physical 优先，否则取族预设（仅 colloid 族）。
 */
export function applyFamilyPreset(family: MaterialFamily, spec: MaterialSpec = {}): MaterialSpec {
  const preset = familyPreset(family);
  const pbr =
    spec.pbr ?? (preset.pbrPreset ? { preset: preset.pbrPreset } : undefined);
  return {
    ...spec,
    kind: spec.kind ?? preset.kind,
    roughness: spec.roughness ?? preset.roughness,
    metalness: spec.metalness ?? preset.metalness,
    envMapIntensity: spec.envMapIntensity ?? preset.envMapIntensity,
    physical: spec.physical ?? preset.physical,
    ...(pbr ? { pbr } : {}),
    materialFamily: spec.materialFamily ?? family,
  };
}
