/**
 * 室内房间布置审计（通用）：按房间统计件数 / 组件 / 散件 / zone / 程序来源，并做几何侵入检查。
 *
 * 内核不认壳体 / 件册 / 通行谓词：房间、件、门洞、通行带与判定函数全部由调用方以端口注入。
 * 几何侵入使用局部 AABB；门洞让位框与通行带判定委托端口（与摆放层保持同一口径）。
 */

import type { RectBounds } from '../geometry/placement/clearance.js';
import { localAabbOverlapArea, type LocalAabb } from '../geometry/placement/rect.js';

export interface RoomAuditReading {
  readonly roomId: string;
  readonly program: string;
  readonly programSource: string;
  readonly zones: readonly string[];
  readonly sets: readonly string[];
  readonly items: number;
  readonly groupItems: number;
  readonly scatterItems: number;
}

export interface RoomAuditResult {
  readonly readings: readonly RoomAuditReading[];
  readonly programSources: Readonly<Record<string, number>>;
  readonly sets: number;
  readonly totalItems: number;
  readonly scatterItems: number;
  readonly scatterRatio: number;
  readonly passageViolations: number;
  readonly layerMisaligned: number;
}

export interface RoomAuditPorts<TRoom, TItem, TFurnishing> {
  readonly rooms: readonly TRoom[];
  readonly roomIdOf: (room: TRoom) => string;
  readonly roomProgramOf: (room: TRoom) => string;
  readonly zonesOf: (room: TRoom) => readonly string[];
  readonly itemsOf: (room: TRoom) => readonly TItem[];
  readonly itemProgram: (item: TItem) => string;
  readonly itemProgramSource: (item: TItem) => string;
  readonly itemSet: (item: TItem) => string | null;
  readonly itemZone?: (item: TItem) => string | undefined;
  readonly itemRect: (item: TItem) => LocalAabb;
  readonly isHardItem: (item: TItem) => boolean;
  readonly doorsOf: (room: TRoom) => readonly LocalAabb[];
  readonly aislesOf: (room: TRoom) => readonly RectBounds[];
  readonly passageOk: (aisle: RectBounds, hardRects: readonly LocalAabb[]) => boolean;
  readonly furnishing: readonly TFurnishing[];
  readonly furnishingRoomOf: (item: TFurnishing) => string;
  readonly furnishingZoneOf: (item: TFurnishing) => string | undefined;
  /** 门洞侵入面积阈值（默认 0.01）。 */
  readonly overlapThreshold?: number;
}

/** 逐房间统计 + 门洞 / 通行带侵入 + 覆面层 zone 对齐检查。 */
export function auditRoomPlacements<TRoom, TItem, TFurnishing>(
  ports: RoomAuditPorts<TRoom, TItem, TFurnishing>,
): RoomAuditResult {
  const overlapThreshold = ports.overlapThreshold ?? 0.01;
  const programSources: Record<string, number> = {};
  const readings: RoomAuditReading[] = ports.rooms.map((room) => {
    const roomItems = ports.itemsOf(room);
    const first = roomItems[0];
    const program = first ? ports.itemProgram(first) : ports.roomProgramOf(room);
    const programSource = first ? ports.itemProgramSource(first) : 'none';
    programSources[programSource] = (programSources[programSource] ?? 0) + 1;
    const zones = [...ports.zonesOf(room)];
    for (const item of roomItems) {
      const zone = ports.itemZone?.(item);
      if (zone && !zones.includes(zone)) zones.push(zone);
    }
    const setIds = [...new Set(roomItems.map((item) => ports.itemSet(item)).filter((set): set is string => !!set))];
    const scatter = roomItems.filter((item) => ports.itemSet(item) === null).length;
    return {
      roomId: ports.roomIdOf(room),
      program,
      programSource,
      zones,
      sets: setIds,
      items: roomItems.length,
      groupItems: roomItems.length - scatter,
      scatterItems: scatter,
    };
  });
  const totalItems = readings.reduce((sum, room) => sum + room.items, 0);
  const scatterItems = readings.reduce((sum, room) => sum + room.scatterItems, 0);
  const scatterRatio = totalItems > 0 ? scatterItems / totalItems : 0;
  const sets = readings.reduce((sum, room) => sum + room.sets.length, 0);

  let passageViolations = 0;
  for (const room of ports.rooms) {
    const roomItems = ports.itemsOf(room);
    if (roomItems.length === 0) continue;
    const localItems = roomItems.map((item) => ({ item, rect: ports.itemRect(item) }));
    const doors = ports.doorsOf(room);
    for (const { rect } of localItems) {
      if (doors.some((door) => localAabbOverlapArea(rect, door) > overlapThreshold)) passageViolations += 1;
    }
    const hardRects = localItems
      .filter(({ item }) => ports.isHardItem(item))
      .map(({ rect }) => rect);
    for (const aisle of ports.aislesOf(room)) {
      if (!ports.passageOk(aisle, hardRects)) passageViolations += 1;
    }
  }

  const zoneById = new Map<string, readonly string[]>();
  for (const room of ports.rooms) zoneById.set(ports.roomIdOf(room), ports.zonesOf(room));
  let layerMisaligned = 0;
  for (const item of ports.furnishing) {
    const roomZones = zoneById.get(ports.furnishingRoomOf(item));
    const zone = ports.furnishingZoneOf(item);
    if (!roomZones || !zone || !roomZones.includes(zone)) layerMisaligned += 1;
  }

  return {
    readings,
    programSources,
    sets,
    totalItems,
    scatterItems,
    scatterRatio,
    passageViolations,
    layerMisaligned,
  };
}
