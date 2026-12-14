/**
 * 碰撞盒形状适配：资产碰撞元组 → 计划里的 Vec3 对象形状（ScenePlan 碰撞盒约定）。
 */
import { colliderOf } from "../../assignment/assets.js";
import type { LayoutProp } from "../../plan.js";

export function toPlanCollider(
  collider: ReturnType<typeof colliderOf>,
): LayoutProp["collider"] | undefined {
  if (!collider) return undefined;
  return {
    size: { x: collider.size[0], y: collider.size[1], z: collider.size[2] },
    ...(collider.offset
      ? { offset: { x: collider.offset[0], y: collider.offset[1], z: collider.offset[2] } }
      : {}),
  };
}
