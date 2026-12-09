/**
 * 计划校验：生成不是“能出东西就算过”，必须逐条满足可玩约束。
 *
 * 覆盖：房间重叠/越界、入口与撤离、门宽与门洞位置、全图连通、房间至少一扇门、
 * 物件与锚点是否真的在房间里。所有结论都是诊断，不抛异常（生成器可以照常返回计划）。
 */

import { DiagnosticBag, type Diagnostic } from "scene-framework";

import { LayoutDiagnosticCode } from "./diagnostics.js";
import type { LayoutGroup, LayoutPlan, LayoutWall } from "./plan.js";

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
      // 不同楼层的房间在平面上本来就该重叠（这是楼，不是平房）。
      if ((rooms[a].level ?? 0) !== (rooms[b].level ?? 0)) continue;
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
  // 有围合组时，组间没有门，连通性改为由开放场地承担（I4/I5 逐组校验）；
  // 继续用“门”做全局 BFS 会把合法的簇群布局误判为断开。
  const structureMode = (plan.groups?.length ?? 0) > 0 || (plan.openings?.length ?? 0) > 0;
  if (start && !structureMode) {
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

  // `zone.anchors: "gates"` 时入口/撤离锚点就落在大门内沿，本来就不属于任何房间，
  // 这两条锚点跳过"锚点在房内"校验；其余锚点口径不变。
  const gateAnchors = plan.config.zone?.anchors === "gates";
  for (const anchor of anchors) {
    if (gateAnchors && (anchor.kind === "entry" || anchor.kind === "exit")) continue;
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

  validateSpaceStructure(plan, bag);

  return bag.toArray();
}

/**
 * 围合结构不变量（I1–I5、I8）。
 *
 * 退化模式（没有 groups/openings/role）直接返回，保证旧计划零新增诊断。
 */
function validateSpaceStructure(plan: LayoutPlan, bag: DiagnosticBag): void {
  const groups = plan.groups ?? [];
  const openings = plan.openings ?? [];
  const hasStructure = groups.length > 0 || openings.length > 0 || plan.walls.some((wall) => wall.role !== undefined);
  if (!hasStructure) return;

  const cell = plan.config.grid.cell;
  const groupById = new Map(groups.map((group) => [group.id, group]));
  const knownSpaces = new Set<string>();
  for (const space of plan.spaces ?? []) knownSpaces.add(space.id);
  for (const room of plan.rooms) knownSpaces.add(room.id);

  // I1：空间必须属于恰好一个组，组不得引用不存在的空间。
  const owners = new Map<string, string[]>();
  for (const group of groups) {
    for (const spaceId of group.spaceIds) {
      const list = owners.get(spaceId) ?? [];
      list.push(group.id);
      owners.set(spaceId, list);
    }
  }
  for (const spaceId of knownSpaces) {
    const list = owners.get(spaceId) ?? [];
    if (list.length === 0) {
      bag.error(LayoutDiagnosticCode.SpaceOrphan, `空间 ${spaceId} 不属于任何围合组`, { path: `spaces.${spaceId}` });
    } else if (list.length > 1) {
      bag.error(LayoutDiagnosticCode.SpaceMultiGroup, `空间 ${spaceId} 同时属于 ${list.join(" / ")}`, {
        path: `spaces.${spaceId}`,
      });
    }
  }
  for (const group of groups) {
    const seen = new Set<string>();
    for (const spaceId of group.spaceIds) {
      if (!knownSpaces.has(spaceId)) {
        bag.error(LayoutDiagnosticCode.GroupUnknownSpace, `组 ${group.id} 引用了不存在的空间 ${spaceId}`, {
          path: `groups.${group.id}`,
        });
      }
      if (seen.has(spaceId)) {
        bag.error(LayoutDiagnosticCode.SpaceMultiGroup, `组 ${group.id} 重复登记空间 ${spaceId}`, {
          path: `groups.${group.id}`,
        });
      }
      seen.add(spaceId);
    }
    if (group.spaceIds.length === 0) {
      bag.error(LayoutDiagnosticCode.SpaceOrphan, `组 ${group.id} 是空组`, { path: `groups.${group.id}` });
    }
  }

  // I2：组之间不得重叠；多组时最小间距 ≥ 1 格。楼梯井把上下两层叠在一起，同层比较。
  for (let a = 0; a < groups.length; a++) {
    for (let b = a + 1; b < groups.length; b++) {
      if ((groups[a].level ?? 0) !== (groups[b].level ?? 0)) continue;
      const relation = rectSetRelation(groups[a].footprint, groups[b].footprint);
      if (relation.overlap) {
        bag.error(
          LayoutDiagnosticCode.GroupOverlap,
          `组 ${groups[a].id} 与 ${groups[b].id} 的占地重叠`,
          { path: `groups.${groups[a].id}` },
        );
      } else if (relation.gap < 1 - EPS) {
        bag.error(
          LayoutDiagnosticCode.GroupGap,
          `组 ${groups[a].id} 与 ${groups[b].id} 间距 ${round(relation.gap)} 格，小于 1`,
          { path: `groups.${groups[a].id}` },
        );
      }
    }
  }

  // I3：墙段角色完整且归属唯一。
  if (groups.some((group) => group.shell) || plan.walls.some((wall) => wall.role !== undefined)) {
    for (const wall of plan.walls) {
      if (!wall.role) {
        bag.error(LayoutDiagnosticCode.WallRoleMissing, `墙段 ${wall.id} 没有围合角色`, { path: `walls.${wall.id}` });
        continue;
      }
      const group = wall.groupId ? groupById.get(wall.groupId) : undefined;
      if (wall.role === "perimeter") {
        if (wall.groupId || wall.roomIds.length > 0) {
          bag.error(LayoutDiagnosticCode.WallRoleConflict, `围墙段 ${wall.id} 不应归属房间或组`, {
            path: `walls.${wall.id}`,
          });
        }
        continue;
      }
      if (!group) {
        bag.error(LayoutDiagnosticCode.WallRoleConflict, `墙段 ${wall.id} 引用了不存在的组`, {
          path: `walls.${wall.id}`,
        });
        continue;
      }
      if (wall.role === "facade" && !group.shell) {
        bag.error(LayoutDiagnosticCode.WallRoleConflict, `墙段 ${wall.id} 标为 facade，但组 ${group.id} 没有外壳`, {
          path: `walls.${wall.id}`,
        });
      }
      if (wall.role === "partition" && wall.roomIds.length < 2) {
        bag.error(LayoutDiagnosticCode.WallRoleConflict, `墙段 ${wall.id} 标为 partition，但只贴着 ${wall.roomIds.length} 个房间`, {
          path: `walls.${wall.id}`,
        });
      }
      if (wall.roomIds.some((roomId) => !group.spaceIds.includes(roomId))) {
        bag.error(LayoutDiagnosticCode.WallRoleConflict, `墙段 ${wall.id} 的归属与组 ${group.id} 的空间不一致`, {
          path: `walls.${wall.id}`,
        });
      }
    }
  }

  // 开口引用完整性。
  for (const opening of openings) {
    if (!knownSpaces.has(opening.a)) {
      bag.error(LayoutDiagnosticCode.OpeningUnknownSpace, `开口 ${opening.id} 引用了不存在的空间 ${opening.a}`, {
        path: `openings.${opening.id}`,
      });
    }
    if (opening.b !== null && !knownSpaces.has(opening.b)) {
      bag.error(LayoutDiagnosticCode.OpeningUnknownSpace, `开口 ${opening.id} 引用了不存在的空间 ${opening.b}`, {
        path: `openings.${opening.id}`,
      });
    }
  }

  // I4 / I5：每个 structure 组必须对外开口，且组内沿开口连通。
  //
  // 多层例外：上层组不对外开口（开洞就是"从楼板走出的通高缺口"），它的"入口"是楼梯。
  // 所以上层的 I4 换成"必须有一部通到本层的楼梯"，连通性也从楼梯落点起算。
  for (const group of groups) {
    if (group.kind !== "structure") continue;
    const level = group.level ?? 0;
    const stair = level > 0 ? plan.stairs?.find((item) => item.toLevel === level) : undefined;
    const entrances = openings.filter((opening) => opening.b === null && group.spaceIds.includes(opening.a));
    if (level > 0) {
      if (!stair) {
        bag.error(LayoutDiagnosticCode.GroupSealed, `组 ${group.id}（第 ${level} 层）没有任何楼梯进入`, {
          path: `groups.${group.id}`,
        });
        continue;
      }
    } else if (entrances.length === 0) {
      bag.error(LayoutDiagnosticCode.GroupSealed, `组 ${group.id} 没有任何对外开口`, { path: `groups.${group.id}` });
    }
    const edges = openings.length > 0
      ? openings
          .filter(
            (opening) =>
              opening.b !== null &&
              group.spaceIds.includes(opening.a) &&
              group.spaceIds.includes(opening.b),
          )
          .map((opening) => [opening.a, opening.b as string] as const)
      : plansDoorsAsEdges(plan, group);
    const stairRoom =
      stair && group.spaceIds.length > 0
        ? plan.rooms.find((room) => {
            if ((room.level ?? 0) !== level) return false;
            const cx = (stair.rect.min.x + stair.rect.max.x) / 2;
            const cz = (stair.rect.min.z + stair.rect.max.z) / 2;
            return cx >= room.min.x && cx <= room.max.x && cz >= room.min.z && cz <= room.max.z;
          })?.id
        : undefined;
    const startId = stairRoom ?? entrances[0]?.a ?? group.spaceIds[0];
    if (!startId) continue;
    const visited = new Set<string>([startId]);
    const queue = [startId];
    while (queue.length > 0) {
      const current = queue.shift() as string;
      for (const [a, b] of edges) {
        const other = a === current ? b : b === current ? a : null;
        if (!other || visited.has(other)) continue;
        visited.add(other);
        queue.push(other);
      }
    }
    for (const spaceId of group.spaceIds) {
      if (!visited.has(spaceId)) {
        bag.error(
          LayoutDiagnosticCode.GroupDisconnected,
          `组 ${group.id} 的空间 ${spaceId} 无法从入口沿开口到达`,
          { path: `groups.${group.id}` },
        );
      }
    }
  }

  // I8：只接受整数格几何。
  for (const group of groups) {
    for (const rect of group.footprint) {
      if (!isGridValue(rect.x) || !isGridValue(rect.z) || !isGridValue(rect.w) || !isGridValue(rect.d)) {
        bag.error(LayoutDiagnosticCode.NonGridGeometry, `组 ${group.id} 的占地不是整数格`, { path: `groups.${group.id}` });
      }
    }
  }
  if (groups.length > 0) {
    // 切开门洞后，墙段的起点/终点会落在开口边缘（宽度由随机决定），
    // 这类端点与开口 span 对齐即可视为合法；其余端点仍必须是格边界。
    const isOpeningEdge = (wall: LayoutWall, value: number): boolean =>
      openings.some(
        (opening) =>
          opening.wallAxis === wall.axis &&
          Math.abs(opening.coord - wall.coord) < 1e-6 &&
          (Math.abs(opening.span[0] - value) < 1e-6 || Math.abs(opening.span[1] - value) < 1e-6),
      );
    const endpointOk = (wall: LayoutWall, value: number): boolean =>
      isGridMeters(value, cell) || isOpeningEdge(wall, value);
    for (const wall of plan.walls) {
      if (!isGridMeters(wall.coord, cell) || !endpointOk(wall, wall.from) || !endpointOk(wall, wall.to)) {
        bag.error(LayoutDiagnosticCode.NonGridGeometry, `墙段 ${wall.id} 的坐标不在格边界上`, { path: `walls.${wall.id}` });
      }
    }
    for (const opening of openings) {
      // 开口只要求落在格墙线上；沿墙的 span 与门一样由随机宽度决定，不强制对齐格点。
      if (!isGridMeters(opening.coord, cell)) {
        bag.error(LayoutDiagnosticCode.NonGridGeometry, `开口 ${opening.id} 的墙线不在格边界上`, {
          path: `openings.${opening.id}`,
        });
      }
    }
  }
}

/** 退化路径：没有 openings 时用门当组内边。 */
function plansDoorsAsEdges(plan: LayoutPlan, group: LayoutGroup): Array<readonly [string, string]> {
  return plan.doors
    .filter((door) => group.spaceIds.includes(door.a) && group.spaceIds.includes(door.b))
    .map((door) => [door.a, door.b] as const);
}

/** 两组占地的关系：是否重叠、最近间距（格）。 */
function rectSetRelation(
  a: readonly { readonly x: number; readonly z: number; readonly w: number; readonly d: number }[],
  b: readonly { readonly x: number; readonly z: number; readonly w: number; readonly d: number }[],
): { overlap: boolean; gap: number } {
  let gap = Number.POSITIVE_INFINITY;
  let overlap = false;
  for (const left of a) {
    for (const right of b) {
      const dx = axisGap(left.x, left.x + left.w, right.x, right.x + right.w);
      const dz = axisGap(left.z, left.z + left.d, right.z, right.z + right.d);
      if (dx.overlap && dz.overlap) overlap = true;
      const distance = dx.value === 0 ? dz.value : dz.value === 0 ? dx.value : Math.hypot(dx.value, dz.value);
      gap = Math.min(gap, distance);
    }
  }
  return { overlap, gap };
}

function axisGap(a0: number, a1: number, b0: number, b1: number): { value: number; overlap: boolean } {
  if (a1 <= b0) return { value: b0 - a1, overlap: false };
  if (b1 <= a0) return { value: a0 - b1, overlap: false };
  return { value: 0, overlap: true };
}

function isGridValue(value: number): boolean {
  return Math.abs(value - Math.round(value)) < 1e-6;
}

function isGridMeters(value: number, cell: number): boolean {
  return isGridValue(value / cell);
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
