/**
 * 空间骨架节点映射：房间地板、场地表面分区、墙段、门洞。
 * 全部为纯函数搬运：节点 ID、顺序、params 与碰撞体口径与原桥逐位一致。
 */

import type { NodeDecl } from "scene-framework";

import type { LayoutPlan } from "../plan.js";
import type { LayoutSceneOptions, PlaceRegistrar } from "./assemble-types.js";

/** 房间地板节点：分到的 program / 用途身份跟着地板节点走。 */
export function pushFloors(
  plan: LayoutPlan,
  options: LayoutSceneOptions,
  place: PlaceRegistrar,
  nodes: NodeDecl[],
): void {
  if (options.includeFloors === false) return;
  for (const room of plan.rooms) {
    const loc = place(`floor.${room.index}`, room.center.x, room.center.y, room.center.z);
    // 房间分到的 program（骨架/主题/天花开间档）跟着地板节点走：渲染侧按房间建几何时，
    // 拿到的就只是这一间房的标签，不用再去查产品的表、也不用猜 roomId 的映射。
    const program = plan.programs?.[room.id];
    const purposeId = plan.purposes?.[room.id];
    nodes.push({
      id: `floor.${room.index}`,
      loc,
      kind: options.floorKind ?? "layout.floor",
      params: {
        width: room.max.x - room.min.x,
        depth: room.max.z - room.min.z,
        roomId: room.id,
        role: room.role,
        ...(room.contentKey ? { contentKey: room.contentKey } : {}),
        ...(program ? { programId: program.id } : {}),
        ...(program?.data ? { program: program.data } : {}),
        ...(purposeId ? { purposeId } : {}),
        ...(room.level !== undefined ? { level: room.level } : {}),
        ...(room.baseY !== undefined && room.baseY > 0 ? { baseY: room.baseY } : {}),
      },
      tags: ["layout", "floor", room.role],
    });
  }
}

/** 场地表面分区：通道/室内/边角各自的地面材质与脚步声，渲染侧按节点叠铺贴地平面。 */
export function pushSurfaces(plan: LayoutPlan, place: PlaceRegistrar, nodes: NodeDecl[]): void {
  for (const region of plan.zone?.surfaces ?? []) {
    const cx = (region.rect.min.x + region.rect.max.x) / 2;
    const cz = (region.rect.min.z + region.rect.max.z) / 2;
    const loc = place(`surface.${region.id}`, cx, 0, cz);
    nodes.push({
      id: `surface.${region.id}`,
      loc,
      kind: "layout.surface",
      params: {
        surface: region.surface,
        width: region.rect.max.x - region.rect.min.x,
        depth: region.rect.max.z - region.rect.min.z,
        centerX: cx,
        centerZ: cz,
        // 跨坡的区域必须声明 drape：渲染侧据此按地面格细分，而不是摊一张平板。
        ...(region.drape ? { drape: true } : {}),
        ...(region.params ?? {}),
      },
      tags: ["layout", "surface"],
    });
  }
}

/** 墙段节点：带碰撞，碰撞盒尺寸随墙线方向对调。 */
export function pushWalls(
  plan: LayoutPlan,
  options: LayoutSceneOptions,
  place: PlaceRegistrar,
  nodes: NodeDecl[],
): void {
  if (options.includeWalls === false) return;
  for (const wall of plan.walls) {
    // 用 `wall.id` 而不是 `wall.index` 做节点/log 键：多楼层里 index 逐层从 0 起，会撞名。
    // 单层时 `wall.id` 就是 `wall.<index>`，与旧声明逐字相同。
    const loc = place(wall.id, wall.center.x, wall.center.y, wall.center.z);
    const length = wall.to - wall.from;
    nodes.push({
      id: wall.id,
      loc,
      kind: options.wallKind ?? "layout.wall",
      params: {
        length,
        thickness: wall.thickness,
        height: wall.height,
        axis: wall.axis,
        coord: wall.coord,
        roomIds: wall.roomIds,
        ...(wall.level !== undefined ? { level: wall.level } : {}),
      },
      collider: {
        size:
          wall.axis === "x"
            ? [length, wall.height, wall.thickness]
            : [wall.thickness, wall.height, length],
      },
      tags: ["layout", "wall"],
    });
  }
}

/** 门洞节点：不带碰撞，门扇由产品决定。 */
export function pushDoors(
  plan: LayoutPlan,
  options: LayoutSceneOptions,
  place: PlaceRegistrar,
  nodes: NodeDecl[],
): void {
  for (const door of plan.doors) {
    const loc = place(door.id, door.center.x, door.center.y, door.center.z);
    nodes.push({
      id: door.id,
      loc,
      kind: options.doorKind ?? "layout.door",
      params: {
        width: door.width,
        wallAxis: door.wallAxis,
        coord: door.coord,
        a: door.a,
        b: door.b,
        ...(door.level !== undefined ? { level: door.level } : {}),
      },
      tags: ["layout", "door", "no-collider"],
    });
  }
}
