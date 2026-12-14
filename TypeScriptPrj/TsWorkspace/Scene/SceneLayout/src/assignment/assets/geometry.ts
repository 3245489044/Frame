/**
 * 资产几何与派生量：朝向集合、变体、占地半宽半深、面积、碰撞盒、角色权重。
 * 纯函数，零随机、零 THREE。
 */

import type { LayoutRole } from "../../config.js";
import { isQuarterTurn } from "../../modular/frame.js";
import type {
  ColliderSpec,
  NormalizedAssetSpec,
  NormalizedVariantSpec,
} from "./types.js";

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
