/**
 * CSG 最小子集：特征盒体与主体 AABB 的求交判定 + 布尔结果描述 —— 引擎无关纯计算。
 *
 * 现状 `assembly/feature.ts` 只做特征描述与局部 AABB 探针，没回答「这个槽/孔到底落没落在
 * 主体内、可用的重叠体积是哪块、凸台贴的是哪个面」这三个装配链路上必须先答的问题。
 *
 * 本模块只落最小可测子集：
 * - `intersectsAabb`：两盒是否真有正体积重叠（相切不算重叠）。
 * - `resolveFeature`：按特征类型给判定——`cutout` 要求正体积相交（槽/孔必须切进材料），
 *   `boss` 允许「贴合面」（相交体积为零但接触面非零）作为有效附着。
 *
 * 明确不做：三角级布尔（网格合并、开孔、特征与主体三角求交），通用 CSG 求值器仍暂缓。
 */

import type { Aabb } from "../math/aabb.js";
import { FeatureError, type FeatureInstance, type FeatureKind } from "./feature.js";

/** 相交体积判定默认阈值（各轴重叠厚度）。 */
const DEFAULT_EPSILON = 1e-9;

/** 布尔判定结果：是否命中 + 重叠盒（未命中为 null）+ 特征类型。 */
export interface CsgDecision {
  /** 特征是否有效落在主体上（cutout = 正体积相交；boss = 相交或贴合）。 */
  readonly hit: boolean;
  /** 重叠区域（boss 贴合时可能某轴厚度为 0，表示附着面而非体积）；未命中为 null。 */
  readonly overlap: Aabb | null;
  readonly kind: FeatureKind;
}

/** resolveFeature 选项。 */
export interface ResolveFeatureOptions {
  /** 未命中主体时是否抛 `feature/out-of-bounds`；默认 true（不静默兜底）。 */
  readonly strict?: boolean;
  /** 相交体积判定阈值（各轴重叠厚度），默认 1e-9。 */
  readonly epsilon?: number;
}

/** 校验盒体：有限数且 min ≤ max（各轴）。 */
function assertAabb(range: Aabb, label: string, featureId: string): void {
  const axes = ["x", "y", "z"] as const;
  for (const axis of axes) {
    const lo = range?.min?.[axis];
    const hi = range?.max?.[axis];
    if (!Number.isFinite(lo) || !Number.isFinite(hi)) {
      throw new FeatureError("feature/invalid-aabb", `${label} 的 ${axis} 分量必须是有限数`, {
        featureId,
        label,
        axis,
        range,
      });
    }
    if (lo > hi) {
      throw new FeatureError("feature/invalid-aabb", `${label} 的 ${axis} 上界小于下界`, {
        featureId,
        label,
        axis,
        range,
      });
    }
  }
}

/** 各轴重叠厚度（负值 = 该轴有间隙）。 */
function overlapThickness(a: Aabb, b: Aabb): [number, number, number] {
  return [
    Math.min(a.max.x, b.max.x) - Math.max(a.min.x, b.min.x),
    Math.min(a.max.y, b.max.y) - Math.max(a.min.y, b.min.y),
    Math.min(a.max.z, b.max.z) - Math.max(a.min.z, b.min.z),
  ];
}

/** 两盒的重叠盒（不判有效性，直接取各轴交集）。 */
function intersectionBox(a: Aabb, b: Aabb): Aabb {
  return {
    min: { x: Math.max(a.min.x, b.min.x), y: Math.max(a.min.y, b.min.y), z: Math.max(a.min.z, b.min.z) },
    max: { x: Math.min(a.max.x, b.max.x), y: Math.min(a.max.y, b.max.y), z: Math.min(a.max.z, b.max.z) },
  };
}

/**
 * 两个 AABB 是否真的相交。
 *
 * 判据：三个轴的重叠厚度都大于阈值 `epsilon`（即相交体积为正）。
 * 因此「相接」（某轴厚度为 0，只贴面/贴边/贴点）判 false，与 `rectsOverlap` 的
 * 「边界相切不算重叠」口径一致。
 *
 * @throws FeatureError `feature/invalid-aabb` 盒体非法
 */
export function intersectsAabb(a: Aabb, b: Aabb, epsilon = DEFAULT_EPSILON): boolean {
  assertAabb(a, "a", "-");
  assertAabb(b, "b", "-");
  if (!Number.isFinite(epsilon) || epsilon < 0) {
    throw new FeatureError("feature/invalid-aabb", "相交阈值必须是非负有限数", { epsilon });
  }
  const [tx, ty, tz] = overlapThickness(a, b);
  return tx > epsilon && ty > epsilon && tz > epsilon;
}

/**
 * 把特征盒体与主体 AABB 的求交结果解成布尔判定描述。
 *
 * - `cutout`（减法）：要求**正体积**相交——槽/孔必须真切进材料；越界（相离或只贴面）
 *   视为建模错误，`strict` 下抛 `feature/out-of-bounds`。
 * - `boss`（加法）：相交体积为正，**或**贴合（某轴厚度为 0、另两轴接触面为正）都算有效附着；
 *   只有间隙（任何轴厚度为负）或接触面退化成线/点才判未命中。
 *
 * @param feature 已由 `describeFeature` 归一化的特征实例。
 * @param body    主体 AABB。
 * @param options strict（默认 true）/ epsilon。
 */
export function resolveFeature(
  feature: FeatureInstance,
  body: Aabb,
  options: ResolveFeatureOptions = {},
): CsgDecision {
  assertAabb(feature.bounds, "feature.bounds", feature.id);
  assertAabb(body, "body", feature.id);

  const epsilon = options.epsilon ?? DEFAULT_EPSILON;
  if (!Number.isFinite(epsilon) || epsilon < 0) {
    throw new FeatureError("feature/invalid-aabb", "相交阈值必须是非负有限数", { epsilon });
  }

  const [tx, ty, tz] = overlapThickness(feature.bounds, body);
  const thickness = [tx, ty, tz];
  const positives = thickness.filter((t) => t > epsilon).length;
  // 负值超过阈值才算真有间隙；[-epsilon, 0] 视为贴合。
  const hasGap = thickness.some((t) => t < -epsilon);

  let hit: boolean;
  if (feature.kind === "cutout") {
    hit = !hasGap && positives === 3;
  } else {
    hit = !hasGap && positives >= 2;
  }

  if (!hit) {
    if (options.strict ?? true) {
      throw new FeatureError(
        "feature/out-of-bounds",
        `特征 ${feature.id}（${feature.kind}）未落在主体上：重叠厚度 [${tx}, ${ty}, ${tz}]`,
        { featureId: feature.id, kind: feature.kind, thickness },
      );
    }
    return { hit: false, overlap: null, kind: feature.kind };
  }

  return { hit: true, overlap: intersectionBox(feature.bounds, body), kind: feature.kind };
}
