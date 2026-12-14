/**
 * 资产目录：把“模型”拆成排布引擎能读的元数据。
 *
 * 框架不认识任何具体模型名：排布只依赖 size / classes / affinity / weight / variants。
 * 产品新增模型 = 在目录里加一条 AssetSpec（渲染侧注册一个 builder），排布自动生效，
 * 不需要为它手写模板、坐标或计数器。
 *
 * 三条设计原则：
 * - 一条资产描述“占多大、能填什么槽、偏好贴哪里”，不描述“叫什么模型”；
 * - 数量由“覆盖率预算 + 槽位密度”推导，大模型自然少放、小模型自然多放；
 * - 颜色/朝向/层数属于 variant，由 decor 流抽，与形状解耦。
 */

import { DiagnosticBag, type Diagnostic, type Rng } from "scene-framework";

import type { LayoutRole } from "../config.js";
import { LayoutDiagnosticCode } from "../diagnostics.js";
import type { Vec2Tuple, Vec3Tuple } from "../types.js";
import { gradeOf, themeWeightOf, type ThemeBinding, type ThemeSpec } from "./theme.js";
import { castAgainstPurpose, purposeCastWeight, type NormalizedPurpose, type PurposeCast } from "./purpose.js";
import type { SlotRole } from "./archetype.js";
import { isQuarterTurn } from "../modular/frame.js";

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

const DEFAULT_CLEARANCE = 0.35;
const MIN_SIZE = 0.05;

export function normalizeAsset(spec: AssetSpec): NormalizedAssetSpec {
  const size: Vec2Tuple = [Math.max(MIN_SIZE, spec.size[0]), Math.max(MIN_SIZE, spec.size[1])];
  const stack = spec.stack
    ? { maxLayers: Math.max(1, Math.floor(spec.stack.maxLayers)), layerHeight: Math.max(0.01, spec.stack.layerHeight) }
    : undefined;
  return {
    id: spec.id,
    kind: spec.kind,
    ...(spec.name ? { name: spec.name } : {}),
    size,
    height: Math.max(0.01, spec.height ?? Math.max(size[0], size[1]) * 0.5),
    clearance: Math.max(0, spec.clearance ?? DEFAULT_CLEARANCE),
    classes: spec.classes,
    ...(spec.roles ? { roles: spec.roles } : {}),
    weight: Math.max(0.0001, spec.weight ?? 1),
    weightByRole: spec.weightByRole ?? {},
    rotatable: spec.rotatable ?? true,
    solid: spec.solid ?? true,
    ...(stack ? { stack } : {}),
    ...(spec.cluster ? { cluster: { max: Math.max(1, spec.cluster.max), spread: Math.max(0.2, spec.cluster.spread) } } : {}),
    coverageWeight: Math.max(0.01, spec.coverageWeight ?? 1),
    ...(spec.collider ? { collider: spec.collider } : {}),
    variants: (spec.variants ?? []).map((variant) => ({
      weight: Math.max(0.0001, variant.weight ?? 1),
      ...(variant.yaw !== undefined ? { yaw: variant.yaw } : {}),
      ...(variant.layers !== undefined ? { layers: Math.max(1, Math.floor(variant.layers)) } : {}),
      scale: Math.max(0.01, variant.scale ?? 1),
      params: variant.params ?? {},
    })),
    params: spec.params ?? {},
    tags: spec.tags ?? [],
    ...(spec.domain ? { domain: spec.domain } : {}),
    ...(spec.family ? { family: spec.family } : {}),
  };
}

export function normalizeAssets(specs: readonly AssetSpec[]): NormalizedAssetSpec[] {
  return specs.map(normalizeAsset);
}

export function validateAssets(specs: readonly NormalizedAssetSpec[]): Diagnostic[] {
  const bag = new DiagnosticBag();
  const ids = new Set<string>();

  if (specs.length === 0) {
    bag.warning(LayoutDiagnosticCode.ConfigAssetInvalid, "assets 为空，自动排布不会产出任何物件", { path: "assets" });
    return bag.toArray();
  }

  for (const spec of specs) {
    const path = `assets.${spec.id}`;
    if (!spec.id || ids.has(spec.id)) {
      bag.error(LayoutDiagnosticCode.ConfigAssetInvalid, `资产 id 为空或重复：${spec.id}`, { path });
      continue;
    }
    ids.add(spec.id);
    if (!spec.kind) bag.error(LayoutDiagnosticCode.ConfigAssetInvalid, `资产 ${spec.id} 缺少 kind`, { path });
    if (!(spec.size[0] >= MIN_SIZE) || !(spec.size[1] >= MIN_SIZE)) {
      bag.error(LayoutDiagnosticCode.ConfigAssetInvalid, `资产 ${spec.id} 的 size 必须 > 0`, { path });
    }
    if (spec.classes.length === 0) {
      bag.error(LayoutDiagnosticCode.ConfigAssetInvalid, `资产 ${spec.id} 没有声明 classes，永远不会被选中`, { path });
    }
    if (spec.stack && spec.stack.maxLayers < 1) {
      bag.error(LayoutDiagnosticCode.ConfigAssetInvalid, `资产 ${spec.id} 的 stack.maxLayers 必须 ≥ 1`, { path });
    }
    for (const variant of spec.variants) {
      if (variant.layers !== undefined && spec.stack && variant.layers > spec.stack.maxLayers) {
        bag.error(
          LayoutDiagnosticCode.ConfigAssetInvalid,
          `资产 ${spec.id} 的变体层数 ${variant.layers} 超过 stack.maxLayers ${spec.stack.maxLayers}`,
          { path },
        );
      }
    }
  }

  return bag.toArray();
}

/** 该资产允许的朝向集合（弧度，正交）。 */
export function yawOptionsOf(asset: NormalizedAssetSpec, variant?: NormalizedVariantSpec): number[] {
  if (variant?.yaw !== undefined) return [variant.yaw];
  return asset.rotatable ? [0, Math.PI / 2] : [0];
}

/** 同一模型可能带多个颜色/规格变体；缺省补一个空变体，选择逻辑无需分支。 */
export function variantOf(asset: NormalizedAssetSpec): readonly NormalizedVariantSpec[] {
  return asset.variants.length > 0
    ? asset.variants
    : [{ weight: 1, scale: 1, params: {} }];
}

/** 给定朝向的占地半宽半深（米）。 */
export function extentOf(asset: NormalizedAssetSpec, yaw: number, scale = 1): { ex: number; ez: number } {
  const w = asset.size[0] * scale;
  const d = asset.size[1] * scale;
  const quarterTurn = isQuarterTurn(yaw);
  return quarterTurn ? { ex: d / 2, ez: w / 2 } : { ex: w / 2, ez: d / 2 };
}

/** 占地矩形面积（用于覆盖率预算）；旋转不改变面积。 */
export function areaOf(asset: NormalizedAssetSpec, scale = 1): number {
  return asset.size[0] * asset.size[1] * scale * scale;
}

export interface ColliderSpec {
  readonly size: Vec3Tuple;
  readonly offset?: Vec3Tuple;
}

/** 碰撞盒：显式声明优先，否则按“占地 × 高度 × 层数”推导；solid=false 返回 null。 */
export function colliderOf(
  asset: NormalizedAssetSpec,
  _yaw: number,
  layers: number,
  scale = 1,
): ColliderSpec | null {
  if (!asset.solid) return null;
  if (asset.collider) {
    const size = asset.collider.size;
    // 碰撞盒按资产自身轴向声明（局部坐标）；ScenePlan / LayoutPlan 会按物件 yaw 再旋转一次，
    // 所以这里不能提前换轴，否则会出现“占地 2.4×6.1、碰撞盒 6.1×2.4”的双重旋转。
    return {
      size: [size[0] * scale, size[1] * (layers > 1 ? layers : 1), size[2] * scale],
      ...(asset.collider.offset ? { offset: asset.collider.offset } : {}),
    };
  }
  // 推导分支返回“局部轴向”尺寸：ScenePlan / LayoutPlan 会按物件 yaw 统一旋转一次。
  // 这里若用 extentOf(yaw) 给出世界轴向，管线会再转一次，集装箱会被判成横躺。
  const height = asset.stack ? asset.stack.layerHeight : asset.height;
  const w = asset.size[0] * scale;
  const d = asset.size[1] * scale;
  // 高度同样参与缩放：等比缩放变体（如 40ft 缩到 20ft 档）里，模型被整体缩小，
  // 碰撞盒若只缩平面不缩高度，就会出现"视觉 1.3m 高、物理 2.6m 高"的错位。
  return { size: [w, height * scale * Math.max(1, layers), d] };
}

export function assetWeightForRole(asset: NormalizedAssetSpec, role: LayoutRole): number {
  return asset.weight * (asset.weightByRole[role] ?? 1);
}

/** 按权重抽一个；权重必须为正，全部为 0 时按均分兜底。 */
export function weightedPick<T>(items: readonly T[], weightOf: (item: T) => number, rng: Rng): T | null {
  if (items.length === 0) return null;
  let total = 0;
  for (const item of items) total += Math.max(0, weightOf(item));
  if (total <= 0) return items[rng.int(0, items.length - 1)];
  let cursor = rng.next() * total;
  for (const item of items) {
    cursor -= Math.max(0, weightOf(item));
    if (cursor <= 0) return item;
  }
  return items[items.length - 1];
}

/** 资产选择：按角色权重 × 去重权重，避免同一间房里同一模型刷满。 */
export function pickAssetForClass(
  assets: readonly NormalizedAssetSpec[],
  request: {
    readonly className: string;
    readonly role: LayoutRole;
    readonly uses: ReadonlyMap<string, number>;
    readonly rng: Rng;
    /** 被排除的资产（簇已满、或上一个候选排不下）。 */
    readonly exclude?: ReadonlySet<string>;
    /** 限定材质：decor=可穿行小件，solid=实体掩体；缺省不限。 */
    readonly material?: 'decor' | 'solid';
  },
): NormalizedAssetSpec | null {
  const pool = assets.filter(
    (asset) =>
      asset.classes.includes(request.className) &&
      (!asset.roles || asset.roles.includes(request.role)) &&
      !request.exclude?.has(asset.id) &&
      (request.material === undefined ||
        (request.material === 'decor' ? !asset.solid : asset.solid)),
  );
  return weightedPick(
    pool,
    (asset) => {
      const base = assetWeightForRole(asset, request.role);
      const uses = request.uses.get(asset.id) ?? 0;
      // 实体掩体强去重，避免一房刷满同一种掩体；装饰中等去重，既能成簇重复，
      // 又不会让先抽中的一件一路霸榜、把同槽其它候选挤成个位数（赢家通吃）。
      const decay = asset.solid ? 1 + uses : 1 + uses * 0.5;
      return base / decay;
    },
    request.rng,
  );
}

/**
 * 目录按「槽位类别 × 实体/装饰」预分组，避免每次选件全目录扫描。
 * 键为 `${className}::${material ?? 'any'}`；角色过滤仍在选件时按 role 做。
 */
export function groupAssetsByClass(
  assets: readonly NormalizedAssetSpec[],
): ReadonlyMap<string, readonly NormalizedAssetSpec[]> {
  const groups = new Map<string, NormalizedAssetSpec[]>();
  const materialKey = (asset: NormalizedAssetSpec): string => (asset.solid ? 'solid' : 'decor');
  for (const asset of assets) {
    for (const className of asset.classes) {
      for (const material of [materialKey(asset), 'any'] as const) {
        const key = `${className}::${material}`;
        let bucket = groups.get(key);
        if (!bucket) groups.set(key, (bucket = []));
        bucket.push(asset);
      }
    }
  }
  return groups;
}

/** 从预分组里按类别 + 材质取候选；过滤条件与 pickAssetForClass 一致（角色/排除仍在调用方）。 */
export function poolFromGroup(
  groups: ReadonlyMap<string, readonly NormalizedAssetSpec[]>,
  request: { readonly className: string; readonly material?: 'decor' | 'solid' },
): readonly NormalizedAssetSpec[] {
  const material = request.material ?? 'any';
  return groups.get(`${request.className}::${material}`) ?? [];
}

/**
 * 在已过滤类别的候选池里选件；角色 / 排除 / 材质 / 去重权重口径与
 * `pickAssetForClass` 一致，供预分组索引复用，避免重复全目录扫描。
 *
 * 试过但**最终没采用**的"多铺型号"做法（2026-12-09，4 种子并集）：
 * - 未上车件加权（fresh ×1.35）：覆盖率 439 → 413；
 * - 按种子把权重偏置到池子某一段（分区 ×1.45 / ×1.15）：439 → 423 / 409。
 * 两者都让单图总件数从 ~750 掉到 ~700：选件偏好改变了件尺寸分布，先烧完按面积计的
 * 覆盖率预算，反而少见到模型。结论：提覆盖率要给容量，不是给选件加偏置。
 */
export function pickAssetFromPool(
  pool: readonly NormalizedAssetSpec[],
  request: {
    readonly role: LayoutRole;
    readonly uses: ReadonlyMap<string, number>;
    readonly rng: Rng;
    readonly exclude?: ReadonlySet<string>;
    readonly material?: 'decor' | 'solid';
    /** 簇主题标签（旧匹配）：命中同标签候选优先，没有则退回全池。 */
    readonly theme?: string;
    /** 主题分级上下文：主主题 + 配套族；提供后按分级权重梯度选件。 */
    readonly themeContext?: { primary: ThemeSpec; companions: readonly string[] } | null;
  },
): NormalizedAssetSpec | null {
  const filtered = pool.filter(
    (asset) =>
      (!asset.roles || asset.roles.includes(request.role)) &&
      !request.exclude?.has(asset.id) &&
      (request.material === undefined ||
        (request.material === 'decor' ? !asset.solid : asset.solid)),
  );
  const themedContext = request.themeContext ?? null;
  // 无分级上下文时退回旧标签白名单；有上下文时主池只收主主题 + 配套族，
  // 跨域点缀不进主池，仅在主池为空时兜底。
  const themed =
    !themedContext && request.theme
      ? filtered.filter((asset) => asset.tags.includes(request.theme as string))
      : [];
  const themedPool = themedContext
    ? filtered.filter((asset) => {
        if (!asset.theme) return false;
        const grade = gradeOf(asset.theme, themedContext.primary, themedContext.companions);
        return grade === "primary" || grade === "companion";
      })
    : [];
  const picked = themedContext
    ? themedPool.length > 0
      ? themedPool
      : filtered
    : themed.length >= 2
      ? themed
      : filtered;
  return weightedPick(picked, weightOf(request), request.rng);
}

/** 选件权重：角色基准 × 同款衰减 × 主题分级倍率。抽成函数供池缓存复用同一口径。 */
function weightOf(request: {
  readonly role: LayoutRole;
  readonly uses: ReadonlyMap<string, number>;
  readonly themeContext?: { primary: ThemeSpec; companions: readonly string[] } | null;
}): (asset: NormalizedAssetSpec) => number {
  const themedContext = request.themeContext ?? null;
  return (asset) => {
    const base = assetWeightForRole(asset, request.role);
    const uses = request.uses.get(asset.id) ?? 0;
    const decay = asset.solid ? 1 + uses : 1 + uses * 0.5;
    let mult = 1;
    if (themedContext && asset.theme) {
      mult = themeWeightOf(gradeOf(asset.theme, themedContext.primary, themedContext.companions));
    }
    return (base / decay) * mult;
  };
}

/**
 * 权重索引：Fenwick（树状数组）前缀和。
 *
 * 为什么不用「数组过滤 + 逐项累加」：自动排布是拒绝采样，同一槽位一次摆放要抽上百次，
 * 每次重算总和与线性扫描都是 O(候选数)。这里把总和变成 O(1)、抽样变成 O(log n)，
 * 同款衰减按 id 改一个叶子即可，不需要重建。
 *
 * 抽样口径与 `weightedPick` 一致：`rng.next() * 总和`，按下标顺序找第一个前缀和越过的候选。
 */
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

export function createWeightIndex(
  items: readonly NormalizedAssetSpec[],
  weightAt: (asset: NormalizedAssetSpec) => number,
): WeightIndex {
  const count = items.length;
  const leaf = new Float64Array(count);
  /** 基准权重：衰减一律按「基准 × 系数」覆盖，避免连乘漂移。 */
  const base = new Float64Array(count);
  const tree = new Float64Array(count + 1);
  const position = new Map<string, number>();
  let totalWeight = 0;
  for (let i = 0; i < count; i++) {
    const weight = Math.max(0, weightAt(items[i]));
    base[i] = weight;
    leaf[i] = weight;
    totalWeight += weight;
    position.set(items[i].id, i);
  }
  // 线性建树：每个节点先把自身计入，再并到父节点。
  for (let i = 1; i <= count; i++) {
    tree[i] += leaf[i - 1];
    const parent = i + (i & -i);
    if (parent <= count) tree[parent] += tree[i];
  }

  const writeLeaf = (index: number, weight: number): void => {
    const delta = weight - leaf[index];
    if (delta === 0) return;
    leaf[index] = weight;
    totalWeight += delta;
    for (let node = index + 1; node <= count; node += node & -node) tree[node] += delta;
  };

  return {
    size: count,
    total: () => totalWeight,
    leafWeight(id) {
      const index = position.get(id);
      return index === undefined ? undefined : leaf[index];
    },
    scaleWeight(id, factor) {
      const index = position.get(id);
      if (index === undefined) return;
      writeLeaf(index, Math.max(0, base[index] * factor));
    },
    pick(rng, exclude) {
      if (count === 0) return null;
      const saved: number[] = [];
      if (exclude && exclude.size > 0) {
        for (const id of exclude) {
          const index = position.get(id);
          if (index === undefined || leaf[index] === 0) continue;
          saved.push(index, leaf[index]);
          writeLeaf(index, 0);
        }
      }
      let picked: NormalizedAssetSpec | null = null;
      if (totalWeight > 0) {
        let target = rng.next() * totalWeight;
        let cursor = 0;
        let step = 1;
        while (step * 2 <= count) step *= 2;
        for (; step > 0; step >>= 1) {
          const next = cursor + step;
          if (next <= count && tree[next] <= target) {
            cursor = next;
            target -= tree[next];
          }
        }
        picked = cursor < count ? items[cursor] : items[count - 1];
      }
      for (let i = saved.length - 2; i >= 0; i -= 2) writeLeaf(saved[i], saved[i + 1]);
      return picked;
    },
  };
}

/** 一个槽位（类别 + 材质 + 主题）预筛后的候选，`base` 已按角色/材质过滤。 */
export interface AssetPoolSlot {
  readonly base: readonly NormalizedAssetSpec[];
  readonly themed: readonly NormalizedAssetSpec[];
  /** 权重索引；`themed` 非空时才有第二份。 */
  readonly tables: { readonly base: WeightIndex; readonly themed: WeightIndex | null };
}

/**
 * 房间级候选池缓存。
 *
 * 为什么需要：自动排布是**拒绝采样**——一个槽位放不下就排除一件再抽，
 * 单间实测平均每个物件要抽 190 次（`bench` 侧统计：19 万次抽取 / 1000 件）。
 * 每次抽取都重新按 角色/材质/排除/主题分级 过滤整个类别池（平均 450 条），
 * 于是 8700 万次无谓遍历——这就是布局段 9 秒的大头。
 *
 * 角色、材质、主题分级在同一间房里是常量，只有"排除集"和"同款衰减"在变。
 * 前四者建槽位时算一次；衰减由 `notePlaced` 改一个叶子；排除集临时置零再恢复。
 * 抽样结果与 `pickAssetFromPool` 同口径（同样的候选顺序、权重与 RNG 消耗）。
 */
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
      readonly rng: Rng;
      readonly exclude?: ReadonlySet<string>;
    },
  ): NormalizedAssetSpec | null;
  /**
   * 某件资产在本房又落了一件：按同款衰减刷新它在各槽位索引里的权重。
   * 只在**成功落位**后调用一次（失败重试不改权重）。
   */
  notePlaced(assetId: string, uses: number): void;
}

export function createAssetPoolCache(
  groups: ReadonlyMap<string, readonly NormalizedAssetSpec[]>,
  role: LayoutRole,
  themeContext: { primary: ThemeSpec; companions: readonly string[] } | null,
  /** 房间用途身份；提供后按 primary/companion/accent/forbidden 分层加权。缺省不启用。 */
  purpose?: NormalizedPurpose | null,
): AssetPoolCache {
  const slots = new Map<string, AssetPoolSlot>();
  const all: AssetPoolSlot[] = [];
  // 实体/装饰属性按「全目录」建档：槽位是懒建的，只靠 `slot()` 填表会漏掉
  // "先在某类别落位、后面才建另一个类别槽位"的资产，导致衰减口径不一致。
  const solids = new Map<string, boolean>();
  for (const bucket of groups.values()) {
    for (const asset of bucket) solids.set(asset.id, asset.solid);
  }
  /** 本房各件已落位次数：槽位表是懒建的，后建的表必须继承已有的同款衰减。 */
  const usesById = new Map<string, number>();
  // 槽位角色 → 用途层级的权重偏置：主角位优先同域主角，配套位把同域降一档、配套族升一档，
  // 点缀位优先跨域 accent；未声明 slotRole 时偏置恒为 1（零漂移）。
  const ROLE_CAST_BIAS: Readonly<Record<SlotRole, Record<PurposeCast, number>>> = {
    primary: { primary: 1.35, companion: 0.9, accent: 0.7, forbidden: 1 },
    companion: { primary: 0.72, companion: 1.6, accent: 0.85, forbidden: 1 },
    accent: { primary: 0.8, companion: 0.9, accent: 1.25, forbidden: 1 },
  };
  // 建槽位时的基准权重：uses 全 0，即「角色基准 × 主题倍率 × 用途分层倍率」。
  const purposeMult = (asset: NormalizedAssetSpec, role?: SlotRole): number => {
    const cast = purpose ? castAgainstPurpose(asset, purpose) : null;
    if (!cast) return 1;
    const base = purposeCastWeight(cast);
    const bias = role ? ROLE_CAST_BIAS[role][cast] : 1;
    return base * bias;
  };
  const themeMult = themeContext ? weightOf({ role, uses: EMPTY_USES, themeContext }) : null;
  const baseWithoutTheme = weightOf({ role, uses: EMPTY_USES });
  const baseWeightFor = (asset: NormalizedAssetSpec, role?: SlotRole): number => {
    const base = baseWithoutTheme(asset);
    return base * (themeMult ? themeMult(asset) : 1) * purposeMult(asset, role);
  };
  /** 同款衰减系数（实体强去重、装饰中等去重）。 */
  const factorOf = (assetId: string): number => {
    const uses = usesById.get(assetId) ?? 0;
    const solid = solids.get(assetId) ?? true;
    return 1 / (solid ? 1 + uses : 1 + uses * 0.5);
  };

  return {
    slot(className, material, theme, castRole) {
      const key = `${className}::${material ?? 'any'}::${themeContext ? 'ctx' : (theme ?? '')}::${castRole ?? ''}`;
      const cached = slots.get(key);
      if (cached) return cached;
      const base = poolFromGroup(groups, { className, material }).filter(
        (asset) =>
          (!asset.roles || asset.roles.includes(role)) &&
          (material === undefined || (material === 'decor' ? !asset.solid : asset.solid)),
      );
      let themed: readonly NormalizedAssetSpec[];
      if (themeContext) {
        themed = base.filter((asset) => {
          if (!asset.theme) return false;
          const grade = gradeOf(asset.theme, themeContext.primary, themeContext.companions);
          return grade === "primary" || grade === "companion";
        });
      } else if (theme) {
        themed = base.filter((asset) => asset.tags.includes(theme));
      } else {
        themed = [];
      }
      for (const asset of base) solids.set(asset.id, asset.solid);
      const slotWeight = (asset: NormalizedAssetSpec): number =>
        baseWeightFor(asset, castRole) * factorOf(asset.id);
      const slot: AssetPoolSlot = {
        base,
        themed,
        tables: {
          base: createWeightIndex(base, slotWeight),
          // 旧标签主题池要求命中两件以上才信主题信号，不足两件的池子等价于不存在。
          themed: themed.length >= (themeContext ? 1 : 2) ? createWeightIndex(themed, slotWeight) : null,
        },
      };
      slots.set(key, slot);
      all.push(slot);
      return slot;
    },

    pick(slot, request) {
      // 分级上下文：主池非空即用主池；旧标签：命中两件以上才信主题信号。
      const themedTable = slot.tables.themed;
      if (themedTable) {
        const themed = themedTable.pick(request.rng, request.exclude);
        if (themed) return themed;
      }
      return slot.tables.base.pick(request.rng, request.exclude);
    },

    notePlaced(assetId, uses) {
      usesById.set(assetId, uses);
      if (!solids.has(assetId)) return;
      const factor = factorOf(assetId);
      for (const slot of all) {
        slot.tables.base.scaleWeight(assetId, factor);
        slot.tables.themed?.scaleWeight(assetId, factor);
      }
    },
  };
}

/** 建索引用的空用法表：等价于「每件都还没放过」。 */
const EMPTY_USES: ReadonlyMap<string, number> = new Map<string, number>();
