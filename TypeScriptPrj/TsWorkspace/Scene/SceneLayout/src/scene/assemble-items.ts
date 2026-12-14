/**
 * 可摆放物件与锚点映射：props 落成带碰撞的物件节点，anchors 落成语义锚点。
 * 纯函数搬运：节点 ID、顺序、params、碰撞体与偏移口径与原桥逐位一致。
 */

import type { AnchorDecl, NodeDecl } from "scene-framework";

import type { LayoutPlan } from "../plan.js";
import {
  DEFAULT_ANCHOR_KINDS,
  type LayoutSceneOptions,
  type PlaceRegistrar,
} from "./assemble-types.js";

/** 物件节点：朝向写进矩阵的同时也留在 params 里，消费端按 params 建几何不必再解矩阵。 */
export function pushProps(
  plan: LayoutPlan,
  options: LayoutSceneOptions,
  place: PlaceRegistrar,
  nodes: NodeDecl[],
): void {
  if (options.includeProps === false) return;
  plan.props.forEach((prop, index) => {
    const loc = place(`prop.${index}`, prop.position.x, prop.position.y, prop.position.z, prop.yaw);
    nodes.push({
      id: `prop.${index}`,
      loc,
      kind: prop.kind,
      params: {
        ...prop.params,
        roomId: prop.roomId,
        yaw: prop.yaw,
        ...(prop.templateId ? { templateId: prop.templateId } : {}),
        ...(prop.assetId ? { assetId: prop.assetId } : {}),
        ...(prop.archetypeId ? { archetypeId: prop.archetypeId } : {}),
      },
      ...(prop.collider
        ? {
            collider: {
              size: [prop.collider.size.x, prop.collider.size.y, prop.collider.size.z] as const,
              ...(prop.collider.offset
                ? {
                    offset: [
                      prop.collider.offset.x,
                      prop.collider.offset.y,
                      prop.collider.offset.z,
                    ] as const,
                  }
                : {}),
            },
          }
        : {}),
      tags: ["layout", "prop"],
    });
  });
}

/** 锚点节点：按语义映射为 playerStart / extraction / loot / spawn。 */
export function pushAnchors(
  plan: LayoutPlan,
  options: LayoutSceneOptions,
  place: PlaceRegistrar,
  anchors: AnchorDecl[],
): void {
  for (const anchor of plan.anchors) {
    const kind = options.anchorKinds?.[anchor.kind] ?? DEFAULT_ANCHOR_KINDS[anchor.kind];
    const loc = place(`anchor.${anchor.id}`, anchor.position.x, anchor.position.y, anchor.position.z, anchor.yaw);
    anchors.push({
      id: anchor.id,
      loc,
      kind,
      params: { ...anchor.params, roomId: anchor.roomId },
      tags: ["layout", anchor.kind],
    });
  }
}
