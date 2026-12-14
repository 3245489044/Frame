/**
 * 计划摘要：结构摘要（rooms/doors/walls + 围合结构）与内容摘要（props/anchors）。
 * 两条摘要分开，才能证明“改战利品不改布局”。纯函数，零随机、零 THREE。
 */

import { canonical, digestOf as digestOfScope } from "scene-framework";

import type {
  LayoutAnchor,
  LayoutDoor,
  LayoutGroup,
  LayoutOpening,
  LayoutProp,
  LayoutRoom,
  LayoutStair,
  LayoutWall,
  LayoutZone,
} from "../plan.js";

/** 结构摘要的可选扩展部分：只有非空时才进入摘要，保证退化模式逐位一致。 */
export interface StructureDigestParts {
  readonly zone?: LayoutZone;
  readonly groups?: readonly LayoutGroup[];
  readonly openings?: readonly LayoutOpening[];
  /** 层间楼梯：多楼层时是结构的一部分（影响可走性），单层为空不入摘要。 */
  readonly stairs?: readonly LayoutStair[];
}

function digestOf(value: unknown): string {
  return digestOfScope("scene-layout", value);
}

/** 结构摘要：房间、门、墙；有围合结构时追加 zone/groups/openings。 */
export function structureDigest(
  rooms: readonly LayoutRoom[],
  doors: readonly LayoutDoor[],
  walls: readonly LayoutWall[],
  parts?: StructureDigestParts,
): string {
  return digestOf({
    // `contentKey` / `purposeId` 是"这间房分到什么内容程序/用途身份"，属于内容归属，
    // 不是结构：算进结构摘要会让"改 program/purpose 表"看起来像改了房间几何，而实际几何一位没动。
    rooms: rooms.map(({ contentKey, purposeId, ...rest }) => rest),
    doors,
    walls,
    zone: parts?.zone,
    groups: parts?.groups && parts.groups.length > 0 ? parts.groups : undefined,
    openings: parts?.openings && parts.openings.length > 0 ? parts.openings : undefined,
    stairs: parts?.stairs && parts.stairs.length > 0 ? parts.stairs : undefined,
  });
}

/** 内容摘要：物件与锚点。 */
export function contentDigestOf(
  props: readonly LayoutProp[],
  anchors: readonly LayoutAnchor[],
): string {
  return digestOf({ props, anchors });
}

/** 稳定序列化由 scene-framework 统一；包内继续公开同一符号，调用方不变。 */
export { canonical };
