/**
 * 计划校验：生成不是“能出东西就算过”，必须逐条满足可玩约束。
 *
 * 覆盖：房间重叠/越界、入口与撤离、门宽与门洞位置、全图连通、房间至少一扇门、
 * 物件与锚点是否真的在房间里。所有结论都是诊断，不抛异常（生成器可以照常返回计划）。
 */

import { DiagnosticBag, type Diagnostic } from "scene-framework";

import { LayoutDiagnosticCode } from "./diagnostics.js";
import type { LayoutPlan } from "./plan.js";

const EPS = 1e-6;

export function validateLayout(plan: LayoutPlan): Diagnostic[] {
  const bag = new DiagnosticBag();
  const { rooms, doors, props, anchors, config } = plan;
  const roomById = new Map(rooms.map((room) => [room.id, room]));

  if (rooms.length === 0) {
    bag.error(LayoutDiagnosticCode.PlanEmpty, "计划没有任何房间", { path: "rooms" });
    return bag.toArray();
  }

  const entries = rooms.filter((room) => room.role === "entry");
  const exits = rooms.filter((room) => room.role === "exit");
  if (entries.length !== 1) {
    bag.error(LayoutDiagnosticCode.MissingEntry, `入口房间数量应为 1，实际 ${entries.length}`, { path: "rooms" });
  }
  if (exits.length !== 1) {
    bag.error(LayoutDiagnosticCode.MissingExit, `撤离房间数量应为 1，实际 ${exits.length}`, { path: "rooms" });
  }

  for (const room of rooms) {
    const { x, z, w, d } = room.grid;
    if (
      x < config.grid.margin ||
      z < config.grid.margin ||
      x + w > config.grid.width - config.grid.margin ||
      z + d > config.grid.depth - config.grid.margin
    ) {
      bag.error(
        LayoutDiagnosticCode.RoomOutOfBounds,
        `房间 ${room.id} 超出可用区域（留白 ${config.grid.margin} 格）`,
        { path: `rooms.${room.id}` },
      );
    }
  }

  for (let a = 0; a < rooms.length; a++) {
    for (let b = a + 1; b < rooms.length; b++) {
      const left = rooms[a].grid;
      const right = rooms[b].grid;
      const overlap =
        left.x < right.x + right.w &&
        right.x < left.x + left.w &&
        left.z < right.z + right.d &&
        right.z < left.z + left.d;
      if (overlap) {
        bag.error(
          LayoutDiagnosticCode.RoomOverlap,
          `房间 ${rooms[a].id} 与 ${rooms[b].id} 重叠`,
          { path: `rooms.${rooms[a].id}` },
        );
      }
    }
  }

  for (const door of doors) {
    const roomA = roomById.get(door.a);
    const roomB = roomById.get(door.b);
    if (!roomA || !roomB) {
      bag.error(LayoutDiagnosticCode.DoorUnknownRoom, `门 ${door.id} 引用了不存在的房间`, { path: `doors.${door.id}` });
      continue;
    }
    if (door.width < config.doors.minWidth - EPS) {
      bag.error(
        LayoutDiagnosticCode.DoorNarrow,
        `门 ${door.id} 宽 ${round(door.width)}m，小于下限 ${config.doors.minWidth}m`,
        { path: `doors.${door.id}` },
      );
    }
    const shared = sharedOverlap(roomA.grid, roomB.grid, door.wallAxis);
    if (!shared) {
      bag.error(LayoutDiagnosticCode.DoorOutsideWall, `门 ${door.id} 的两个房间并不共边`, {
        path: `doors.${door.id}`,
      });
      continue;
    }
    const cell = config.grid.cell;
    const expectedCoord = shared.coordCell * cell;
    if (Math.abs(door.coord - expectedCoord) > 0.05) {
      bag.error(
        LayoutDiagnosticCode.DoorOutsideWall,
        `门 ${door.id} 的墙线坐标 ${round(door.coord)} 与共享边 ${round(expectedCoord)} 不符`,
        { path: `doors.${door.id}` },
      );
    }
    const from = shared.from * cell;
    const to = shared.to * cell;
    if (door.span[0] < from - 0.05 || door.span[1] > to + 0.05) {
      bag.error(
        LayoutDiagnosticCode.DoorOutsideWall,
        `门 ${door.id} 的开口 [${round(door.span[0])}, ${round(door.span[1])}] 超出共享墙 [${round(from)}, ${round(to)}]`,
        { path: `doors.${door.id}` },
      );
    }
  }

  const start = entries[0];
  if (start) {
    const visited = new Set<string>([start.id]);
    const queue: string[] = [start.id];
    while (queue.length > 0) {
      const current = queue.shift() as string;
      for (const door of doors) {
        if (door.a !== current && door.b !== current) continue;
        const other = door.a === current ? door.b : door.a;
        if (visited.has(other)) continue;
        visited.add(other);
        queue.push(other);
      }
    }
    for (const room of rooms) {
      if (!visited.has(room.id)) {
        bag.error(
          LayoutDiagnosticCode.Disconnected,
          `房间 ${room.id} 无法从入口 ${start.id} 到达`,
          { path: `rooms.${room.id}` },
        );
      }
    }
  }

  for (const room of rooms) {
    if (rooms.length > 1 && room.doorIds.length === 0) {
      bag.warning(LayoutDiagnosticCode.RoomNoDoor, `房间 ${room.id} 没有门`, { path: `rooms.${room.id}` });
    }
  }

  for (const prop of props) {
    const room = roomById.get(prop.roomId);
    if (!room) {
      bag.error(LayoutDiagnosticCode.PropOutsideRoom, `物件 ${prop.id} 引用了不存在的房间`, { path: `props.${prop.id}` });
      continue;
    }
    if (!inside(prop.position, room.min, room.max)) {
      bag.error(LayoutDiagnosticCode.PropOutsideRoom, `物件 ${prop.id} 落在房间 ${room.id} 之外`, {
        path: `props.${prop.id}`,
      });
    }
  }

  for (const anchor of anchors) {
    const room = roomById.get(anchor.roomId);
    if (!room) {
      bag.error(LayoutDiagnosticCode.AnchorOutOfRoom, `锚点 ${anchor.id} 引用了不存在的房间`, {
        path: `anchors.${anchor.id}`,
      });
      continue;
    }
    if (!inside(anchor.position, room.min, room.max)) {
      bag.error(LayoutDiagnosticCode.AnchorOutOfRoom, `锚点 ${anchor.id} 落在房间 ${room.id} 之外`, {
        path: `anchors.${anchor.id}`,
      });
    }
  }

  for (const wall of plan.walls) {
    if (!(wall.to > wall.from)) {
      bag.error(LayoutDiagnosticCode.PlanEmpty, `墙段 ${wall.id} 的区间为空`, { path: `walls.${wall.id}` });
    }
    if (!(wall.thickness > 0) || !(wall.height > 0)) {
      bag.error(LayoutDiagnosticCode.ConfigWallInvalid, `墙段 ${wall.id} 的厚度/高度非法`, { path: `walls.${wall.id}` });
    }
  }

  return bag.toArray();
}

function inside(
  point: { x: number; z: number },
  min: { x: number; z: number },
  max: { x: number; z: number },
): boolean {
  return point.x >= min.x - 0.05 && point.x <= max.x + 0.05 && point.z >= min.z - 0.05 && point.z <= max.z + 0.05;
}

/** 两个房间在给定墙线方向上的共享区间（格）与墙线所在的格坐标。 */
function sharedOverlap(
  a: { x: number; z: number; w: number; d: number },
  b: { x: number; z: number; w: number; d: number },
  axis: "x" | "z",
): { from: number; to: number; coordCell: number } | null {
  if (axis === "z") {
    const coordCell = a.x + a.w === b.x ? b.x : b.x + b.w === a.x ? a.x : null;
    if (coordCell === null) return null;
    const from = Math.max(a.z, b.z);
    const to = Math.min(a.z + a.d, b.z + b.d);
    return to > from ? { from, to, coordCell } : null;
  }
  const coordCell = a.z + a.d === b.z ? b.z : b.z + b.d === a.z ? a.z : null;
  if (coordCell === null) return null;
  const from = Math.max(a.x, b.x);
  const to = Math.min(a.x + a.w, b.x + b.w);
  return to > from ? { from, to, coordCell } : null;
}

function round(value: number): number {
  return Math.round(value * 1000) / 1000;
}
