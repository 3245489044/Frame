/**
 * 簇群生成：配置了 groups 时，先放“组包络”，再在包络内生长空间，
 * 最后定入口/撤离、开门、分角色、开立面洞、切墙。
 *
 * 这一层只做几何与数据；内容（搜刮/刷怪/物件）仍走 graph 的统一分支。
 */

import { DiagnosticBag, type Diagnostic, type Rng } from "scene-framework";

import type { NormalizedLayoutConfig } from "./config.js";
import { LayoutDiagnosticCode } from "./diagnostics.js";
import { collectAdjacency, selectDoors } from "./doors.js";
import { buildShell, classifyWalls, cutWalls, selectFacadeOpenings } from "./enclosure.js";
import { growGroupSpaces, placeGroupEnvelopes, type GroupEnvelope } from "./groups.js";
import type {
  GateSide,
  LayoutDoor,
  LayoutGridInfo,
  LayoutGroup,
  LayoutOpening,
  LayoutRoom,
  LayoutWall,
  LayoutZone,
} from "./plan.js";
import { rectCenter, roomWorld, toGridRect, type Rect } from "./rooms.js";
import type { LayoutStreams } from "./streams.js";
import { buildWalls } from "./walls.js";
import { buildZone } from "./zone.js";
import { assignContentPrograms, type ProgramAssignment } from "./programs.js";

export interface ClusterGraph {
  readonly rooms: readonly LayoutRoom[];
  readonly doors: readonly LayoutDoor[];
  readonly walls: readonly LayoutWall[];
  readonly groups: readonly LayoutGroup[];
  readonly openings: readonly LayoutOpening[];
  readonly zone: LayoutZone;
  readonly diagnostics: readonly Diagnostic[];
  /** 房间 → program。**在这一层就定好**，因为对外开口的宽窄要跟着房间用途走。 */
  readonly programs: ProgramAssignment;
}

/** 生成失败（一个组都放不下）返回 null，由调用方决定回退。 */
export function buildClusterGraph(
  config: NormalizedLayoutConfig,
  grid: LayoutGridInfo,
  streams: LayoutStreams,
  minOverlap: number,
  bag: DiagnosticBag,
): ClusterGraph | null {
  const spec = config.groups;
  if (!spec) return null;
  const entrySide = pickSide(config.zone?.entrySides ?? ["west"], streams.groups);
  const exitSide = pickSide(config.zone?.exitSides ?? ["east"], streams.groups);

  const envelopes = placeGroupEnvelopes(grid, spec, streams.groups);
  if (envelopes.length === 0) {
    bag.error(LayoutDiagnosticCode.GroupShort, "一个围合组都放不下（网格或包络尺寸过小）", { path: "groups" });
    return null;
  }
  if (envelopes.length < spec.count.min) {
    bag.warning(
      LayoutDiagnosticCode.GroupShort,
      `只放下 ${envelopes.length}/${spec.count.min} 个围合组（网格不足或 gap 过大）`,
      { path: "groups" },
    );
  }

  const groupRects = envelopes.map((envelope) => ({
    envelope,
    rects: growGroupSpaces(envelope, config, grid, streams.spaces, minOverlap),
  }));
  if (groupRects.some((group) => group.rects.length === 0)) {
    bag.error(LayoutDiagnosticCode.GroupShort, "存在没有任何空间的围合组", { path: "groups" });
  }

  // 组装房间；先给全局索引，再按组分配 id。
  let roomIndex = 0;
  const roomGroup = new Map<string, string>();
  const rooms: LayoutRoom[] = [];
  const spaceIdsByGroup = new Map<string, string[]>();
  const rectByRoom = new Map<string, Rect>();
  for (const group of groupRects) {
    const ids: string[] = [];
    for (const rect of group.rects) {
      const world = roomWorld(rect, grid.cell);
      const id = `room.${roomIndex}`;
      roomIndex += 1;
      const room: LayoutRoom = {
        id,
        index: rooms.length,
        role: "main",
        grid: toGridRect(rect),
        min: world.min,
        max: world.max,
        center: rectCenter(rect, grid.cell),
        doorIds: [],
        tags: [],
        kind: "room",
        rects: [world],
        area: rect.w * rect.d * grid.cell * grid.cell,
        groupId: group.envelope.id,
      };
      rooms.push(room);
      ids.push(id);
      roomGroup.set(id, group.envelope.id);
      rectByRoom.set(id, rect);
    }
    spaceIdsByGroup.set(group.envelope.id, ids);
  }

  // 入口/撤离：按边的距离选组，再在组内选最贴边的空间。
  const entryGroup = pickExtremeGroup(groupRects, entrySide, grid, "near");
  const exitGroup = entryGroup
    ? pickExtremeGroup(groupRects, entrySide, grid, "far", entryGroup.envelope.id)
    : undefined;
  const entryRoom = entryGroup ? nearestRoom(entryGroup.rects, entrySide, grid) : undefined;
  // 单组（一栋主体建筑）时没有"第二组"可选，撤离要落在同一栋里最贴撤离边的那间，
  // 否则会退化成"最后建出来的房间"，入口撤离经常贴在一起（实测直线 15–56m，审计 exit-too-close）。
  let exitRoom = exitGroup
    ? nearestRoom(exitGroup.rects, exitSide, grid)
    : entryGroup
      ? nearestRoom(entryGroup.rects, exitSide, grid)
      : undefined;
  if (entryRoom && exitRoom && entryRoom === exitRoom && rooms.length >= 2) {
    exitRoom = farthestRoom(rooms, entryRoom, rectByRoom);
  }

  let entryId = entryRoom ? roomIdOf(entryRoom, rooms) : rooms[0]?.id;
  let exitId = exitRoom ? roomIdOf(exitRoom, rooms) : rooms[rooms.length - 1]?.id;
  if (entryId && exitId && entryId === exitId && rooms.length > 1) {
    exitId = rooms.find((room) => room.id !== entryId)?.id;
  }
  const entryGroupId = entryGroup?.envelope.id;
  const exitGroupId = exitGroup?.envelope.id;
  const finalRooms: LayoutRoom[] = rooms.map((room) => {
    if (room.id === entryId) return { ...room, role: "entry", tags: ["entry"] };
    if (room.id === exitId) return { ...room, role: "exit", tags: ["exit"] };
    const inMain = room.groupId === entryGroupId || room.groupId === exitGroupId;
    return { ...room, role: inMain ? "main" : "branch", tags: [inMain ? "main" : "branch"] };
  });

  // 门：组间有 gap，collectAdjacency 天然只会命中组内。
  const rects = finalRooms.map((room) => rectByRoom.get(room.id) as Rect);
  const candidates = collectAdjacency(rects);
  const selection = selectDoors(rects, candidates, grid.cell, config.doors, streams.doors);
  if (selection.skipped > 0) {
    bag.info(LayoutDiagnosticCode.DoorNarrow, `${selection.skipped} 个相邻空间对因共享墙不足未开门`, {
      path: "doors",
    });
  }
  const doors = selection.doors;
  const doorsByRoom = new Map<string, string[]>();
  for (const door of doors) {
    for (const id of [door.a, door.b]) {
      const list = doorsByRoom.get(id) ?? [];
      list.push(door.id);
      doorsByRoom.set(id, list);
    }
  }
  const roomsWithDoors: LayoutRoom[] = finalRooms.map((room) => ({
    ...room,
    doorIds: doorsByRoom.get(room.id) ?? [],
  }));

  // 用途分配必须早于立面开口：卸货厅的 6.4m 卷帘口、库房 3m 平门，
  // 宽度取决于这一间房是谁。分配走 `content/program/<roomId>` 子路径，与结构流互不消费。
  const programs = assignContentPrograms(roomsWithDoors, config.contentPrograms, streams.random);
  const programmedRooms = programs.rooms;

  const wallsWithRoles = classifyWalls(
    buildWalls(programmedRooms, doors, config.wall),
    programmedRooms,
    (roomId) => roomGroup.get(roomId),
    grid.cell,
  );
  bag.merge(wallsWithRoles.diagnostics);

  const provisionalGroups = groupRects
    .filter((group) => group.rects.length > 0)
    .map((group, index) => ({
      id: group.envelope.id,
      index,
      kind: "structure" as const,
      spaceIds: spaceIdsByGroup.get(group.envelope.id) ?? [],
      footprint: group.rects.map((rect) => toGridRect(rect)),
      shell: buildShell(spec.shell, []),
    }));

  const facade = selectFacadeOpenings(
    provisionalGroups,
    wallsWithRoles.walls,
    programmedRooms,
    grid.cell,
    streams.facade,
    { min: spec.openings.min, max: spec.openings.max, minWidth: config.doors.minWidth },
    spec.shell.height,
    programs.byRoom,
  );
  bag.merge(facade.diagnostics);

  const interiorOpenings: LayoutOpening[] = doors.map((door) => ({
    id: `opening.door.${door.index}`,
    index: door.index,
    a: door.a,
    b: door.b,
    wallAxis: door.wallAxis,
    coord: door.coord,
    span: door.span,
    width: door.width,
    profileKey: "door",
  }));
  const openings: LayoutOpening[] = [
    ...interiorOpenings,
    ...facade.openings.map((opening, index) => ({ ...opening, index: interiorOpenings.length + index })),
  ];
  const walls = cutWalls(wallsWithRoles.walls, facade.openings);

  const groups: LayoutGroup[] = provisionalGroups.map((group) => ({
    ...group,
    shell: buildShell(
      spec.shell,
      facade.openings.filter((opening) => group.spaceIds.includes(opening.a)).map((opening) => opening.id),
    ),
  }));

  const entry = entryId ? programmedRooms.find((room) => room.id === entryId) : undefined;
  const exit = exitId ? programmedRooms.find((room) => room.id === exitId) : undefined;
  const zone: LayoutZone = buildZone(
    grid,
    entry ?? programmedRooms[0],
    exit ?? programmedRooms[programmedRooms.length - 1],
    entrySide,
    exitSide,
    config.zone?.gateWidth ?? 4,
    grid.cell,
  );

  return {
    rooms: programmedRooms,
    doors,
    walls,
    groups,
    openings,
    zone,
    programs,
    diagnostics: bag.toArray(),
  };
}

function pickSide(sides: readonly GateSide[], rng: Rng): GateSide {
  return sides[rng.int(0, sides.length - 1)];
}

function pickExtremeGroup(
  groups: readonly { envelope: GroupEnvelope; rects: readonly Rect[] }[],
  side: GateSide,
  grid: LayoutGridInfo,
  mode: "near" | "far",
  except?: string,
): { envelope: GroupEnvelope; rects: readonly Rect[] } | undefined {
  let best: { envelope: GroupEnvelope; rects: readonly Rect[] } | undefined;
  let bestScore = mode === "near" ? Number.POSITIVE_INFINITY : Number.NEGATIVE_INFINITY;
  for (const group of groups) {
    if (except && group.envelope.id === except) continue;
    const score = sideDistance(group.envelope.rect, side, grid);
    if (mode === "near" ? score < bestScore : score > bestScore) {
      bestScore = score;
      best = group;
    }
  }
  return best;
}

function sideDistance(rect: Rect, side: GateSide, grid: LayoutGridInfo): number {
  switch (side) {
    case "west":
      return rect.x - grid.margin;
    case "east":
      return grid.width - grid.margin - (rect.x + rect.w);
    case "north":
      return rect.z - grid.margin;
    case "south":
      return grid.depth - grid.margin - (rect.z + rect.d);
  }
}

function nearestRoom(rects: readonly Rect[], side: GateSide, grid: LayoutGridInfo): Rect | undefined {
  let best: Rect | undefined;
  let bestScore = Number.POSITIVE_INFINITY;
  for (const rect of rects) {
    const score = sideDistance(rect, side, grid);
    if (score < bestScore) {
      bestScore = score;
      best = rect;
    }
  }
  return best;
}

function farthestRoom(
  rooms: readonly LayoutRoom[],
  entryRect: Rect,
  rectByRoom: Map<string, Rect>,
): Rect | undefined {
  let best: Rect | undefined;
  let bestDistance = -1;
  for (const room of rooms) {
    const rect = rectByRoom.get(room.id);
    if (!rect || rect === entryRect) continue;
    const distance = Math.hypot(rect.x - entryRect.x, rect.z - entryRect.z);
    if (distance > bestDistance) {
      bestDistance = distance;
      best = rect;
    }
  }
  return best;
}

function roomIdOf(rect: Rect, rooms: readonly LayoutRoom[]): string | undefined {
  return rooms.find((room) => room.grid.x === rect.x && room.grid.z === rect.z && room.grid.w === rect.w && room.grid.d === rect.d)?.id;
}
