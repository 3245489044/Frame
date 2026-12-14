/**
 * 建筑结构节点映射：楼组并集、场地大门槽位、层间楼梯。
 * 结构节点都不带碰撞——壳体挡人是产品的事；纯函数搬运，ID/顺序/params 与原桥逐位一致。
 */

import type { NodeDecl } from "scene-framework";

import type { LayoutGroup, LayoutPlan } from "../plan.js";
import { groupRectWorld, shellTop } from "./shell.js";
import type { LayoutSceneOptions, PlaceRegistrar } from "./assemble-types.js";

/** 楼组节点：一栋楼一个 `layout.group` 节点，并集、外壳规格、通向室外的开口全挂在这上面。 */
export function pushGroups(
  plan: LayoutPlan,
  options: LayoutSceneOptions,
  place: PlaceRegistrar,
  nodes: NodeDecl[],
): void {
  if (options.includeStructure === false) return;
  const cell = plan.grid.cell;
  const openings = plan.openings ?? [];
  for (const group of plan.groups ?? []) {
    const footprint = group.footprint.map((rect) => ({
      x: rect.x * cell,
      z: rect.z * cell,
      w: rect.w * cell,
      d: rect.d * cell,
    }));
    // 开口按"a 侧房间属于哪个组"归拢；跨组的开口（组间通道）不进单栋声明。
    const groupOpenings = openings
      .filter((opening) => plan.rooms.find((room) => room.id === opening.a)?.groupId === group.id)
      .map((opening) => ({
        index: opening.index,
        a: opening.a,
        b: opening.b,
        wallAxis: opening.wallAxis,
        coord: opening.coord,
        span: opening.span,
        width: opening.width,
        ...(opening.height !== undefined ? { height: opening.height } : {}),
        profileKey: opening.profileKey,
      }));
    const shell = group.shell;
    const top = shell ? shellTop(plan, group, shell.height) : undefined;
    const center = groupCenterWorld(group, cell);
    const loc = place(`group.${group.id}`, center.x, shell && top !== undefined ? top : 0, center.z);
    nodes.push({
      id: `group.${group.id}`,
      loc,
      kind: options.groupKind ?? "layout.group",
      params: {
        groupKind: group.kind,
        spaceIds: group.spaceIds,
        cell,
        footprint,
        openings: groupOpenings,
        ...(shell && top !== undefined
          ? {
              shell: {
                height: shell.height,
                top,
                profileKey: shell.profileKey,
                roof: { style: shell.roof.style, rise: shell.roof.rise, parapet: shell.roof.parapet },
                openingIds: shell.openingIds,
              },
            }
          : {}),
        ...(group.level !== undefined
          ? {
              level: group.level,
              baseY: group.baseY ?? 0,
              floors: plan.floors?.length ?? 1,
              floorHeight: plan.floors?.[0]?.height,
            }
          : {}),
      },
      tags: ["layout", "group", group.kind, ...(shell ? ["shell"] : [])],
    });
  }
}

/** 场地大门槽位：门扇厚度/血量/有无碰撞是产品决定，故用 `layout.gateSlot`，与产品建出的 `layout.gate` 分开。 */
export function pushGateSlots(
  plan: LayoutPlan,
  options: LayoutSceneOptions,
  place: PlaceRegistrar,
  nodes: NodeDecl[],
): void {
  if (options.includeStructure === false) return;
  for (const gate of plan.zone?.gates ?? []) {
    const loc = place(`gateSlot.${gate.id}`, gate.center.x, 0, gate.center.z);
    nodes.push({
      id: `gateSlot.${gate.id}`,
      loc,
      kind: options.gateKind ?? "layout.gateSlot",
      params: { side: gate.side, width: gate.width, centerX: gate.center.x, centerZ: gate.center.z },
      tags: ["layout", "gateSlot", gate.side, "no-collider"],
    });
  }
}

/** 层间楼梯：楼梯井矩形 + 起止标高，渲染侧据此在楼板上开洞、摆梯段。 */
export function pushStairs(
  plan: LayoutPlan,
  options: LayoutSceneOptions,
  place: PlaceRegistrar,
  nodes: NodeDecl[],
): void {
  if (options.includeStructure === false) return;
  for (const stair of plan.stairs ?? []) {
    const cx = (stair.rect.min.x + stair.rect.max.x) / 2;
    const cz = (stair.rect.min.z + stair.rect.max.z) / 2;
    const loc = place(`stair.${stair.id}`, cx, stair.baseY, cz);
    nodes.push({
      id: stair.id,
      loc,
      kind: "layout.stair",
      params: {
        a: stair.a,
        b: stair.b,
        fromLevel: stair.fromLevel,
        toLevel: stair.toLevel,
        rect: stair.rect,
        width: stair.width,
        baseY: stair.baseY,
        topY: stair.topY,
        axis: stair.axis,
        profileKey: stair.profileKey,
      },
      tags: ["layout", "stair", "no-collider"],
    });
  }
}

/** 组并集的外接中心（世界坐标）；用来给组/外壳节点落点，几何本身看 footprint。 */
function groupCenterWorld(group: LayoutGroup, cell: number): { x: number; z: number } {
  const rect = groupRectWorld(group, cell);
  if (!rect) return { x: 0, z: 0 };
  return { x: (rect.min.x + rect.max.x) / 2, z: (rect.min.z + rect.max.z) / 2 };
}
