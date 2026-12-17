/**
 * 材质预设体系：基础默认值 + 用途档默认 + 局部覆写的合并纯函数（纯值层，零 THREE）。
 *
 * 合并优先级（低 → 高）：
 *   基础默认值（标准材质合理缺省）
 *     → 用途档默认（SURFACE_DEFAULTS：foliage/rock/metal/…）
 *     → spec 局部覆写
 *
 * 族预设（galvanized / painted-steel / gunmetal / wood …）在 familyPresets 以 MaterialSpec
 * 条目登记，经同一 `resolveSpec` 合并；本文件不持有任何 THREE 实例。
 */

import type { MaterialSpec } from './types.js';

/**
 * 用途档：决定默认粗糙度 / 金属度 / 切面着色 / 顶点色 / 双面。
 */
export type SurfaceKind =
  | 'foliage'
  | 'bark'
  | 'rock'
  | 'debris'
  | 'wood'
  | 'metal'
  | 'generic';

/** 各用途档的默认响应参数；调用方可逐项覆写。 */
export const SURFACE_DEFAULTS: Readonly<Record<SurfaceKind, SurfaceResponse>> = {
  // 叶片/草叶是压扁的锥瓣，几何本身只有一层壳；单面剔除会从瓣背看穿到对面叶团，
  // 这类薄壳饰件统一开双面，封闭实体仍走 FrontSide。
  foliage: { roughness: 0.9, metalness: 0.02, flatShading: false, vertexColors: true, doubleSided: true },
  bark: { roughness: 0.92, metalness: 0.0, flatShading: false, vertexColors: false, doubleSided: false },
  rock: { roughness: 0.95, metalness: 0.0, flatShading: true, vertexColors: true, doubleSided: false },
  debris: { roughness: 0.96, metalness: 0.0, flatShading: true, vertexColors: false, doubleSided: false },
  wood: { roughness: 0.82, metalness: 0.04, flatShading: false, vertexColors: false, doubleSided: false },
  metal: { roughness: 0.45, metalness: 0.7, flatShading: false, vertexColors: false, doubleSided: false },
  generic: { roughness: 0.8, metalness: 0.0, flatShading: false, vertexColors: false, doubleSided: false },
};

/**
 * 标准材质缓存的通用缺省响应（缓存键与材质构造函数共用这一张表，只写一份）。
 * 用途档（SURFACE_DEFAULTS）在其上打底，这里只补 three 标准材质层面的兜底值。
 */
export const STANDARD_MATERIAL_DEFAULTS = {
  /** 环境反射强度；地景件压到很低，避免素面材质发白。 */
  envMapIntensity: 0.18,
  /** 贴图平铺次数（每轴）。 */
  pbrRepeat: [1, 1] as readonly [number, number],
  /** 法线显示倍率。 */
  normalScale: 1,
  /** AO 强度。 */
  aoIntensity: 0.9,
  /** 不透明度兜底。 */
  opacity: 1,
  /** 自发光强度兜底。 */
  emissiveIntensity: 1,
} as const;

/**
 * 用途档 → 程序化 PBR 预设映射：未显式声明 `pbr.preset` 时按材质域取框架贴图。
 * 选近写实档位后，地景件据此挂 albedo/normal/ORM/AO；无映射回退素面。
 */
export const KIND_PBR_PRESET: Readonly<Partial<Record<SurfaceKind, string>>> = {
  rock: 'concrete_slab',
  debris: 'gravel',
  bark: 'weathered_wood',
  wood: 'wood_boards',
  metal: 'gunmetal',
};

/** 材质响应参数（可缓存键的子集）。 */
export interface SurfaceResponse {
  readonly roughness: number;
  readonly metalness: number;
  /** 切面着色：低多边形块面用 true 出硬边法线。 */
  readonly flatShading: boolean;
  /** 是否吃几何顶点色分层。 */
  readonly vertexColors: boolean;
  /** 是否双面渲染；薄壳饰件 true，封闭实体 false。 */
  readonly doubleSided: boolean;
}

/** 用途档默认响应；缺省回退 generic。 */
export function surfaceDefaults(kind: SurfaceKind): SurfaceResponse {
  return SURFACE_DEFAULTS[kind] ?? SURFACE_DEFAULTS.generic;
}

/** 解析后的材质声明：缺省已填充、数值已夹取，内核层只消费此结果。 */
export interface ResolvedMaterial extends Required<Pick<MaterialSpec, 'kind'>> {
  readonly spec: MaterialSpec;
  readonly response: SurfaceResponse;
}

/**
 * 合并预设与覆写：先取用途档默认，再叠 spec 局部覆写。
 * 纯函数：不修改入参，不触碰 THREE。
 */
export function resolveSpec(spec: MaterialSpec, kind?: SurfaceKind): ResolvedMaterial {
  const base = kind ? surfaceDefaults(kind) : SURFACE_DEFAULTS.generic;
  const response: SurfaceResponse = {
    roughness: spec.roughness ?? base.roughness,
    metalness: spec.metalness ?? base.metalness,
    flatShading: spec.flatShading ?? base.flatShading,
    vertexColors: spec.vertexColors ?? base.vertexColors,
    doubleSided: spec.doubleSided ?? base.doubleSided,
  };
  return {
    kind: spec.kind ?? 'standard',
    spec,
    response,
  };
}

/**
 * 解析环境反射强度；地景件缺省 0.18（素面 + 压反射，不吃满天空 IBL）。
 * 兜底值取自 `STANDARD_MATERIAL_DEFAULTS.envMapIntensity`，不再第二份写死。
 */
export function resolveEnvIntensity(spec: MaterialSpec): number {
  return spec.envMapIntensity ?? STANDARD_MATERIAL_DEFAULTS.envMapIntensity;
}
