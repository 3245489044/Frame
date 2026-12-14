/**
 * 簇群生成：配置了 groups 时，先放“组包络”，再在包络内生长空间，
 * 最后定入口/撤离、开门、分角色、开立面洞、切墙。
 *
 * 多楼层：每个包络可以长 1..N 层。层 0 用原来的流程（零漂移）；
 * 层 L 在**下一层房间的并集**里重新生长（第一间直接落在下层最大的房里），
 * 于是上层天然退台、且一定有层间楼梯的落点。
 *
 * 这一层只做几何与数据；内容（搜刮/刷怪/物件）仍走 graph 的统一分支。
 */

import { DiagnosticBag, type Diagnostic, type Rng } from "scene-framework";

import type { NormalizedLayoutConfig } from "./config.js";
import { LayoutDiagnosticCode } from "./diagnostics.js";
import { collectAdjacency, neighborMapOf, selectDoors } from "./doors.js";
import { buildShell, classifyWalls, cutWalls, selectFacadeOpenings } from "./enclosure.js";
import {
  growGroupSpaces,
  growLevelSpaces,
  placeGroupEnvelopes,
  type GroupEnvelope,
} from "./groups.js";
import type {
  GateSide,
  LayoutCluster,
  LayoutDoor,
  LayoutFloorInfo,
  LayoutGridInfo,
  LayoutGroup,
  LayoutOpening,
  LayoutRoom,
  LayoutStair,
  LayoutWall,
  LayoutZone,
} from "./plan.js";
import { rectCenter, roomWorld, toGridRect, type Rect } from "./rooms.js";
import type { LayoutStreams } from "./streams.js";
import { buildWalls } from "./walls.js";
import { buildZone } from "./zone.js";
import { assignContentPrograms, type ProgramAssignment } from "./programs.js";
import { assignPurposes, type PurposeAssignment } from "./purposeAssign.js";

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
  /** 房间 → purpose 身份；缺省配置时为空分配。 */
  readonly purposes: PurposeAssignment;
  /** 层间楼梯；单层为空。 */
  readonly stairs: readonly LayoutStair[];
  /** 楼层清单；单层为空。 */
  readonly floors: readonly LayoutFloorInfo[];
  /** 空间区块一等实体：同一 envelope 的各层组聚成一个区块。 */
  readonly clusters: readonly LayoutCluster[];
  /** @deprecated 兼容旧名：等同 `clusters`。 */
  readonly buildings: readonly LayoutCluster[];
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

  // ── 层数：区间退化为定值时**不抽**，保证单层配置逐位不变 ──────────
  const levelCount =
    spec.levels.count.min === spec.levels.count.max
      ? Math.max(1, spec.levels.count.min)
      : Math.max(1, streams.groups.int(spec.levels.count.min, spec.levels.count.max));
  const floorHeight = spec.levels.floorHeight;
  const multi = levelCount > 1;

  // ── 每层生长 ────────────────────────────────────────────────
  interface LevelPlan {
    readonly envelope: GroupEnvelope;
    readonly level: number;
    readonly baseY: number;
    readonly rects: readonly Rect[];
  }
  const levels: LevelPlan[] = [];
  const lowerByEnvelope = new Map<string, readonly Rect[]>();
  for (const envelope of envelopes) {
    const floor0 = growGroupSpaces(envelope, config, grid, streams.spaces, minOverlap);
    lowerByEnvelope.set(envelope.id, floor0);
    levels.push({ envelope, level: 0, baseY: 0, rects: floor0 });
    if (floor0.length === 0) continue;
    for (let level = 1; level < levelCount; level++) {
      const scoped = streams.random.at(`layout/spaces/${level}`);
      const target = Math.max(1, envelope.targetSpaces - level - 1);
      const rects = growLevelSpaces(
        envelope,
        level,
        lowerByEnvelope.get(envelope.id) ?? [],
        config,
        grid,
        scoped,
        minOverlap,
        target,
      );
      if (rects.length === 0) {
        bag.warning(LayoutDiagnosticCode.LevelUnreachable, `组 ${envelope.id} 的第 ${level} 层放不下空间`, {
          path: `groups.${envelope.id}`,
        });
        break;
      }
      lowerByEnvelope.set(envelope.id, [...(lowerByEnvelope.get(envelope.id) ?? []), ...rects]);
      levels.push({ envelope, level, baseY: level * floorHeight, rects });
    }
  }

  // ── 房间 ─────────────────────────────────────────────────────
  let roomIndex = 0;
  const groupIdOf = (envelope: GroupEnvelope, level: number): string =>
    level > 0 ? `group.${envelope.index}.${level}` : envelope.id;
  const rooms: LayoutRoom[] = [];
  const rectByRoom = new Map<string, Rect>();
  const roomsByLevel = new Map<string, LayoutRoom[]>();
  for (const plan of levels) {
    const groupId = groupIdOf(plan.envelope, plan.level);
    const list: LayoutRoom[] = [];
    for (const rect of plan.rects) {
      const world = roomWorld(rect, grid.cell);
      const id = plan.level > 0 ? `room.${plan.level}.${roomIndex}` : `room.${roomIndex}`;
      roomIndex += 1;
      const room: LayoutRoom = {
        id,
        index: rooms.length,
        role: "main",
        grid: toGridRect(rect),
        min: world.min,
        max: world.max,
        center:
          multi && plan.level > 0
            ? { x: rectCenter(rect, grid.cell).x, y: plan.baseY, z: rectCenter(rect, grid.cell).z }
            : rectCenter(rect, grid.cell),
        doorIds: [],
        tags: plan.level > 0 ? [`level.${plan.level}`] : [],
        kind: "room",
        rects: [world],
        area: rect.w * rect.d * grid.cell * grid.cell,
        groupId,
        ...(multi ? { level: plan.level, baseY: plan.baseY } : {}),
      };
      rooms.push(room);
      list.push(room);
      rectByRoom.set(id, rect);
    }
    roomsByLevel.set(groupId, list);
  }
  if (levels.some((plan) => plan.rects.length === 0)) {
    bag.error(LayoutDiagnosticCode.GroupShort, "存在没有任何空间的围合组", { path: "groups" });
  }

  // 首层房间（按 rect 找 id 时只在首层里找：上层可能正好叠在下面同一位置）。
  const groundRooms = rooms.filter((room) => (room.level ?? 0) === 0);

  // ── 入口/撤离：只在首层选（楼上是目标房，不是出生点） ─────────
  const groundGroups = levels
    .filter((plan) => plan.level === 0)
    .map((plan) => ({ envelope: plan.envelope, rects: plan.rects }));
  const entryGroup = pickExtremeGroup(groundGroups, entrySide, grid, "near");
  // 撤离组按撤离侧就近选：入口侧与撤离侧非对侧时，“离入口最远”并不等于“贴撤离侧”。
  const exitGroup = entryGroup
    ? pickExtremeGroup(groundGroups, exitSide, grid, "near", entryGroup.envelope.id)
    : undefined;
  const entryRoom = entryGroup ? nearestRoom(entryGroup.rects, entrySide, grid) : undefined;
  // 单组（一栋主体建筑）时没有"第二组"可选，撤离要落在同一栋里最贴撤离边的那间，
  // 否则会退化成"最后建出来的房间"，入口撤离经常贴在一起（实测直线 15–56m，审计 exit-too-close）。
  let exitRoom = exitGroup
    ? nearestRoom(exitGroup.rects, exitSide, grid)
    : entryGroup
      ? nearestRoom(entryGroup.rects, exitSide, grid)
      : undefined;
  if (entryRoom && exitRoom && entryRoom === exitRoom && groundRooms.length >= 2) {
    exitRoom = farthestRoom(groundRooms, entryRoom, rectByRoom);
  }

  let entryId = entryRoom ? roomIdOf(entryRoom, groundRooms) : groundRooms[0]?.id;
  let exitId = exitRoom
    ? roomIdOf(exitRoom, groundRooms)
    : groundRooms[groundRooms.length - 1]?.id;
  if (entryId && exitId && entryId === exitId && groundRooms.length > 1) {
    exitId = groundRooms.find((room) => room.id !== entryId)?.id;
  }
  const entryGroupId = entryGroup?.envelope.id;
  const exitGroupId = exitGroup?.envelope.id;
  const roleRooms: LayoutRoom[] = rooms.map((room) => {
    if (room.level !== undefined && room.level > 0) return room;
    if (room.id === entryId) return { ...room, role: "entry", tags: ["entry"] };
    if (room.id === exitId) return { ...room, role: "exit", tags: ["exit"] };
    const inMain = room.groupId === entryGroupId || room.groupId === exitGroupId;
    return { ...room, role: inMain ? "main" : "branch", tags: [inMain ? "main" : "branch"] };
  });

  // 用途分配必须早于立面开口：卸货厅的 6.4m 卷帘口、库房 3m 平门，
  // 宽度取决于这一间房是谁。分配走 `content/program/<roomId>` 子路径，与结构流互不消费。
  const programs = assignContentPrograms(roleRooms, config.contentPrograms, streams.random);
  const programmedRooms = programs.rooms;
  const programmedById = new Map(programmedRooms.map((room) => [room.id, room]));

  // ── 每层：门 → 墙 → 组 → 立面开口 → 切墙 ────────────────────
  const doorsAll: LayoutDoor[] = [];
  const wallsAll: LayoutWall[] = [];
  const groupsAll: LayoutGroup[] = [];
  // 开口编号沿用旧口径：**先全部室内洞、再全部对外洞**。多组时顺序与改造前一致，
  // 单组时也就是原来的 `interior.length + i`。所以这里先分开收集，最后统一编号。
  const interiorAll: LayoutOpening[] = [];
  const facadeAll: LayoutOpening[] = [];
  for (const plan of levels) {
    const groupId = groupIdOf(plan.envelope, plan.level);
    const levelRooms = (roomsByLevel.get(groupId) ?? []).map((room) => programmedById.get(room.id) ?? room);
    if (levelRooms.length === 0) continue;
    const rects = levelRooms.map((room) => rectByRoom.get(room.id) as Rect);

    const doorsRng = plan.level > 0 ? streams.random.at(`layout/doors/${plan.level}`) : streams.doors;
    const candidates = collectAdjacency(rects);
    const selection = selectDoors(rects, candidates, grid.cell, config.doors, doorsRng, {
      roomIds: levelRooms.map((room) => room.id),
      level: plan.level,
      baseY: plan.baseY,
    });
    if (selection.skipped > 0) {
      bag.info(LayoutDiagnosticCode.DoorNarrow, `${selection.skipped} 个相邻空间对因共享墙不足未开门`, {
        path: `doors.${groupId}`,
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
    const withDoors: LayoutRoom[] = levelRooms.map((room) => ({
      ...room,
      doorIds: doorsByRoom.get(room.id) ?? [],
    }));
    roomsByLevel.set(groupId, withDoors);

    const wallsWithRoles = classifyWalls(
      buildWalls(withDoors, doors, config.wall, { baseY: plan.baseY, level: plan.level }),
      withDoors,
      () => groupId,
      grid.cell,
    );
    bag.merge(wallsWithRoles.diagnostics);

    const shellHeight = multi ? floorHeight : spec.shell.height;
    const clusterId = `building.${plan.envelope.index}`;
    const provisional: LayoutGroup = {
      id: groupId,
      index: plan.envelope.index,
      kind: "structure",
      spaceIds: withDoors.map((room) => room.id),
      footprint: withDoors.map((room) => toGridRect(rectByRoom.get(room.id) as Rect)),
      shell: buildShell({ ...spec.shell, height: shellHeight }, []),
      clusterId,
      ...(multi ? { level: plan.level, baseY: plan.baseY } : {}),
    };

    const facadeRng = plan.level > 0 ? streams.random.at(`layout/facade/${plan.level}`) : streams.facade;
    const facade = selectFacadeOpenings(
      [provisional],
      wallsWithRoles.walls,
      withDoors,
      grid.cell,
      facadeRng,
      { min: spec.openings.min, max: spec.openings.max, minWidth: config.doors.minWidth },
      shellHeight,
      programs.byRoom,
    );
    bag.merge(facade.diagnostics);

    // `openings.levels` 限定开洞层：上层开洞是通高缺口（能直接从楼板走出建筑），
    // 在多层的退台体上通常是"窗"而不是"门洞"，由产品另建模子；这里只负责不开洞。
    const openingLevels = spec.openings.levels;
    const openingsAllowed = !openingLevels || openingLevels.includes(plan.level);
    // 不允许开洞的层：既不出开口对象，也**不切墙**（切了就是一个没有框的通高洞）。
    const activeFacade = openingsAllowed ? facade.openings : [];
    const facadeOpenings: LayoutOpening[] = activeFacade.map((opening, index) => ({
      ...opening,
      id: plan.level > 0 ? `opening.${plan.level}.${index}` : opening.id,
      index: 0,
      ...(multi ? { level: plan.level } : {}),
    }));
    const interiorOpenings: LayoutOpening[] = doors.map((door, index) => ({
      id: plan.level > 0 ? `opening.door.${plan.level}.${index}` : `opening.door.${door.index}`,
      index: 0,
      a: door.a,
      b: door.b,
      wallAxis: door.wallAxis,
      coord: door.coord,
      span: door.span,
      width: door.width,
      profileKey: "door",
      ...(multi ? { level: plan.level } : {}),
    }));

    const walls = cutWalls(wallsWithRoles.walls, activeFacade);

    const group: LayoutGroup = {
      ...provisional,
      shell: buildShell(
        { ...spec.shell, height: shellHeight },
        activeFacade
          .filter((opening) => provisional.spaceIds.includes(opening.a))
          .map((opening) => opening.id),
      ),
    };

    doorsAll.push(...doors);
    wallsAll.push(...walls);
    groupsAll.push(group);
    interiorAll.push(...interiorOpenings);
    facadeAll.push(...facadeOpenings);
  }

  const openingsAll: LayoutOpening[] = [
    ...interiorAll.map((opening, index) => ({ ...opening, index })),
    ...facadeAll.map((opening, index) => ({ ...opening, index: interiorAll.length + index })),
  ];

  // ── 层间楼梯：上层房间挑与下层重叠最大的一间 ──────────────────
  const stairs: LayoutStair[] = [];
  if (multi) {
    for (const envelope of envelopes) {
      for (let level = 1; level < levelCount; level++) {
        const upper = roomsByLevel.get(groupIdOf(envelope, level)) ?? [];
        const lower = roomsByLevel.get(groupIdOf(envelope, level - 1)) ?? [];
        if (upper.length === 0 || lower.length === 0) continue;
        const pair = bestOverlapPair(upper, lower, rectByRoom);
        if (!pair) {
          bag.error(LayoutDiagnosticCode.LevelUnreachable, `组 ${envelope.id} 第 ${level} 层与下层没有足够重叠，楼梯无处落`, {
            path: `groups.${envelope.id}`,
          });
          continue;
        }
        stairs.push(
          makeStair(pair, level, grid, floorHeight, stairs.length),
        );
      }
    }
  }

  // 用途身份：与 program 同一批角色房间；邻接表由门推导，供配套用途相邻继承。
  const purposeNeighbors = neighborMapOf(doorsAll);
  const purposes = assignPurposes(programmedRooms, config.purposes, streams.random, purposeNeighbors);

  const entry = entryId ? programmedById.get(entryId) : undefined;
  const exit = exitId ? programmedById.get(exitId) : undefined;
  const zone: LayoutZone = buildZone(
    grid,
    entry ?? programmedRooms[0],
    exit ?? programmedRooms[programmedRooms.length - 1],
    entrySide,
    exitSide,
    config.zone?.gateWidth ?? 4,
    grid.cell,
  );

  const floors: LayoutFloorInfo[] = multi
    ? Array.from({ length: levelCount }, (_, level) => ({
        level,
        baseY: level * floorHeight,
        height: floorHeight,
      }))
    : [];

  const clusters = buildClusters(envelopes, groupsAll, stairs, floors);
  const clusterIdByRoom = new Map<string, string>();
  for (const cluster of clusters) {
    for (const roomId of cluster.roomIds) clusterIdByRoom.set(roomId, cluster.id);
  }
  const roomsWithCluster = purposes.rooms.map((room) => ({
    ...room,
    ...(clusterIdByRoom.has(room.id) ? { clusterId: clusterIdByRoom.get(room.id)! } : {}),
  }));

  return {
    rooms: roomsWithCluster,
    doors: doorsAll,
    walls: wallsAll,
    groups: groupsAll,
    openings: openingsAll,
    zone,
    programs,
    purposes: purposes as PurposeAssignment,
    stairs,
    floors,
    clusters,
    buildings: clusters,
    diagnostics: bag.toArray(),
  };
}

/**
 * 按 envelope 把各层组聚成楼栋一等实体。
 *
 * 同一槽位的所有层组归一栋；包络取放置阶段的 envelope 矩形；楼梯按两端房间归属归入本栋；
 * 外壳取首层组外壳。空组（无外壳）不出楼栋实体。
 */
function buildClusters(
  envelopes: readonly GroupEnvelope[],
  groups: readonly LayoutGroup[],
  stairs: readonly LayoutStair[],
  floors: readonly LayoutFloorInfo[],
): LayoutCluster[] {
  const clusters: LayoutCluster[] = [];
  for (const envelope of envelopes) {
    const levelGroups = groups
      .filter((group) => group.index === envelope.index)
      .sort((a, b) => (a.level ?? 0) - (b.level ?? 0));
    if (levelGroups.length === 0) continue;
    const shell = levelGroups[0].shell;
    const roomIds = levelGroups.flatMap((group) => group.spaceIds);
    const roomSet = new Set(roomIds);
    clusters.push({
      id: `building.${envelope.index}`,
      envelope: toGridRect(envelope.rect),
      levelGroups: levelGroups.map((group) => group.id),
      roomIds,
      floors,
      stairs: stairs.filter((stair) => roomSet.has(stair.a) || roomSet.has(stair.b)),
      ...(shell ? { shell } : {}),
    });
  }
  return clusters;
}

/** 上层每间房与下层重叠的最大面积；取全组最大的一对。 */
function bestOverlapPair(
  upper: readonly LayoutRoom[],
  lower: readonly LayoutRoom[],
  rectByRoom: ReadonlyMap<string, Rect>,
): { top: LayoutRoom; bottom: LayoutRoom; overlap: Rect } | null {
  let best: { top: LayoutRoom; bottom: LayoutRoom; overlap: Rect } | null = null;
  let bestArea = 0;
  for (const top of upper) {
    const a = rectByRoom.get(top.id);
    if (!a) continue;
    for (const bottom of lower) {
      const b = rectByRoom.get(bottom.id);
      if (!b) continue;
      const x0 = Math.max(a.x, b.x);
      const z0 = Math.max(a.z, b.z);
      const x1 = Math.min(a.x + a.w, b.x + b.w);
      const z1 = Math.min(a.z + a.d, b.z + b.d);
      const w = x1 - x0;
      const d = z1 - z0;
      if (w < 2 || d < 2) continue;
      const area = w * d;
      if (area > bestArea) {
        bestArea = area;
        best = { top, bottom, overlap: { x: x0, z: z0, w, d } };
      }
    }
  }
  return best;
}

/** 楼梯井：重叠区里居中取一段，长边 = 走向，净宽不超过 1.8m。 */
function makeStair(
  pair: { top: LayoutRoom; bottom: LayoutRoom; overlap: Rect },
  level: number,
  grid: LayoutGridInfo,
  floorHeight: number,
  index: number,
): LayoutStair {
  const { overlap } = pair;
  const cell = grid.cell;
  const widthWorld = overlap.w * cell;
  const depthWorld = overlap.d * cell;
  const axis: "x" | "z" = widthWorld >= depthWorld ? "x" : "z";
  const longWorld = Math.max(widthWorld, depthWorld);
  const run = Math.round(Math.min(longWorld - 0.6, Math.max(3.6, floorHeight * 1.4)) * 1000) / 1000;
  const width = Math.min(1.8, Math.max(1.2, Math.min(widthWorld, depthWorld) - 0.6));
  const cx = (overlap.x + overlap.w / 2) * cell;
  const cz = (overlap.z + overlap.d / 2) * cell;
  const rect =
    axis === "x"
      ? { min: { x: cx - run / 2, z: cz - width / 2 }, max: { x: cx + run / 2, z: cz + width / 2 } }
      : { min: { x: cx - width / 2, z: cz - run / 2 }, max: { x: cx + width / 2, z: cz + run / 2 } };
  return {
    id: `stair.${level}.${index}`,
    index,
    a: pair.bottom.id,
    b: pair.top.id,
    fromLevel: level - 1,
    toLevel: level,
    rect,
    width,
    baseY: (level - 1) * floorHeight,
    topY: level * floorHeight,
    axis,
    profileKey: "stair.steel",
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
