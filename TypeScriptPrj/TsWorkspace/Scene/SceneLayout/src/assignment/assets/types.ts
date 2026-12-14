/**
 * 资产目录类型契约与共享常量。
 *
 * 框架不认识任何具体模型名：排布只依赖 size / classes / affinity / weight / variants。
 * 这一层只描述数据结构与缺省阈值，不做规范化、几何或抽取。
 */

import type { Rng } from "scene-framework";

import type { LayoutRole } from "../../config.js";
import type { Vec2Tuple, Vec3Tuple } from "../../types.js";
import type { ThemeBinding } from "../theme.js";
import type { SlotRole } from "../archetype.js";

/** 物件与房间空间的关系偏好。 */
export type PropAffinity = "wall" | "corner" | "center" | "line" | "cluster" | "scatter";

/** 标准槽位类别。产品可以自定义字符串，这里只是公共词表。 */
export const PROP_CLASS = {
  /** 大体量掩体：集装箱、废车、设备柜。 */
  mass: "cover.mass",
  /** 低矮掩体：水马、管堆、沙袋。 */
  low: "cover.low",
  /** 竖向物件：灯杆、立柱、货架。 */
  tall: "prop.tall",
  /** 装饰散件：桶、箱、轮胎、锥桶。 */
  decor: "prop.decor",
} as const;

/** 变体：同一个模型的不同规格/颜色/朝向，不改变排布尺寸语义（scale 除外）。 */
export interface AssetVariantSpec {
  /** 相对权重，默认 1。 */
  weight?: number;
  /** 固定朝向（弧度）。缺省由排布引擎按 rotatable 抽。 */
  yaw?: number;
  /** 叠层数。必须落在 asset.stack.maxLayers 之内。 */
  layers?: number;
  /** 尺寸缩放（同模型的不同规格，如 20ft / 40ft）。会同步缩放占地与碰撞盒。 */
  scale?: number;
  /** 透传到 ScenePlan.objects[].params 的附加参数（颜色名、材质变体等）。 */
  params?: Readonly<Record<string, unknown>>;
}

export interface AssetSpec {
  /** 目录内唯一 id，用于日志与对拍。 */
  readonly id: string;
  /** 落到 ScenePlan 的 kind，渲染侧据此分发 builder。 */
  readonly kind: string;
  readonly name?: string;
  /** 未旋转时的占地尺寸（米）：[沿 x, 沿 z]。 */
  readonly size: Vec2Tuple;
  /** 未旋转高度（米），用于碰撞盒与叠层，默认 1。 */
  readonly height?: number;
  /** 与墙、门洞的最小净空（米），默认 0.35。 */
  readonly clearance?: number;
  /** 能填的槽位类别，与 RoomArchetype.slots[].class 对齐。 */
  readonly classes: readonly string[];
  /** 允许出现的房间角色；缺省不限。 */
  readonly roles?: readonly LayoutRole[];
  /** 基础权重，默认 1。 */
  readonly weight?: number;
  /** 按角色覆写权重，用于“仓库里多箱子、支线里多杂物”。 */
  readonly weightByRole?: Partial<Record<LayoutRole, number>>;
  /** 正交旋转：false 固定朝向，true 允许 0°/90°，默认 true。 */
  readonly rotatable?: boolean;
  /** 是否产生碰撞。默认 true；小装饰可以设 false，导航会直接穿过。 */
  readonly solid?: boolean;
  /** 可叠层：maxLayers ≥ 1。layerHeight 用于碰撞盒高度。 */
  readonly stack?: { readonly maxLayers: number; readonly layerHeight: number };
  /** 可成簇：同簇最多 max 件，簇半径 spread（米）。 */
  readonly cluster?: { readonly max: number; readonly spread: number };
  /** 占地覆盖率权重：默认 1；>1 表示同样面积下更“占地方”，会更早触顶预算。 */
  readonly coverageWeight?: number;
  /** 碰撞盒尺寸与偏移；缺省按 size/height/layers 推导。 */
  readonly collider?: { readonly size: Vec3Tuple; readonly offset?: Vec3Tuple };
  readonly variants?: readonly AssetVariantSpec[];
  readonly params?: Readonly<Record<string, unknown>>;
  readonly tags?: readonly string[];
  /** 一级语义域：与用途规格的 `domain`/`forbiddenDomains` 对齐；缺省不参与用途亲和。 */
  readonly domain?: string;
  /** 家族键：命中用途 `companions` 清单即为配套族；缺省不参与配套分级。 */
  readonly family?: string;
}

export interface NormalizedVariantSpec {
  readonly weight: number;
  readonly yaw?: number;
  readonly layers?: number;
  readonly scale: number;
  readonly params: Readonly<Record<string, unknown>>;
}

export interface NormalizedAssetSpec {
  readonly id: string;
  readonly kind: string;
  readonly name?: string;
  readonly size: Vec2Tuple;
  readonly height: number;
  readonly clearance: number;
  readonly classes: readonly string[];
  readonly roles?: readonly LayoutRole[];
  readonly weight: number;
  readonly weightByRole: Partial<Record<LayoutRole, number>>;
  readonly rotatable: boolean;
  readonly solid: boolean;
  readonly stack?: { readonly maxLayers: number; readonly layerHeight: number };
  readonly cluster?: { readonly max: number; readonly spread: number };
  readonly coverageWeight: number;
  readonly collider?: { readonly size: Vec3Tuple; readonly offset?: Vec3Tuple };
  readonly variants: readonly NormalizedVariantSpec[];
  readonly params: Readonly<Record<string, unknown>>;
  readonly tags: readonly string[];
  /** 解析出的主题绑定；无主题目录时缺省。 */
  readonly theme?: ThemeBinding;
  /** 一级语义域（来自资产声明，用途分层查表用）。 */
  readonly domain?: string;
  /** 家族键（来自资产声明，用途配套分级用）。 */
  readonly family?: string;
}

export interface ColliderSpec {
  readonly size: Vec3Tuple;
  readonly offset?: Vec3Tuple;
}

/** 权重索引：Fenwick（树状数组）前缀和。 */
export interface WeightIndex {
  readonly size: number;
  /** 当前总权重（已被排除的候选不计）。 */
  total(): number;
  /** 读取某件当前叶子权重（测试/审计用；不改变状态）。 */
  leafWeight(id: string): number | undefined;
  /** 把某件权重乘以系数（同款衰减复用；系数 1 恢复基准权重）。 */
  scaleWeight(id: string, factor: number): void;
  /** 按权重抽一件；`exclude` 命中的候选本次视为 0 权，抽完立即恢复。 */
  pick(rng: Rng, exclude?: ReadonlySet<string> | null): NormalizedAssetSpec | null;
}

/** 一个槽位（类别 + 材质 + 主题）预筛后的候选，`base` 已按角色/材质过滤。 */
export interface AssetPoolSlot {
  readonly base: readonly NormalizedAssetSpec[];
  readonly themed: readonly NormalizedAssetSpec[];
  /** 权重索引；`themed` 非空时才有第二份。 */
  readonly tables: { readonly base: WeightIndex; readonly themed: WeightIndex | null };
}

/** 房间级候选池缓存。 */
export interface AssetPoolCache {
  slot(
    className: string,
    material: 'decor' | 'solid' | undefined,
    theme: string | undefined,
    role?: SlotRole,
  ): AssetPoolSlot;
  pick(
    slot: AssetPoolSlot,
    request: {
      readonly rng: import("scene-framework").Rng;
      readonly exclude?: ReadonlySet<string>;
    },
  ): NormalizedAssetSpec | null;
  /**
   * 某件资产在本房又落了一件：按同款衰减刷新它在各槽位索引里的权重。
   * 只在**成功落位**后调用一次（失败重试不改权重）。
   */
  notePlaced(assetId: string, uses: number): void;
}

/** 缺省净空（米）。 */
export const DEFAULT_CLEARANCE = 0.35;
/** 最小占地（米），低于此值截断。 */
export const MIN_SIZE = 0.05;

/** 建索引用的空用法表：等价于「每件都还没放过」。 */
export const EMPTY_USES: ReadonlyMap<string, number> = new Map<string, number>();
