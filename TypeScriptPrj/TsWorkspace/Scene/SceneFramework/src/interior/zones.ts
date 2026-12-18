/**
 * 房间功能带求解（室内规划几何层，产品无关）：
 * 把房间净空按门位 / 通行带切成可验证的功能带。
 *
 * 口径：
 * - 入口区：靠门内侧给定深度（默认 1.1 m）留空；
 * - 主功能区：按调用方给定的 zone 归属，取扣除入口带后的剩余矩形；
 * - 通行带：调用方申报的 aisle 落在房间内部分；
 * - 全部功能区落在房间净空内；切分确定、纯函数，不读随机流。
 */

import type { RectBounds } from '../geometry/placement/clearance.js';

export interface ZoneItem<K extends string = string> {
  readonly zone: K;
  readonly rect: RectBounds;
}

export interface ZoneKinds<K extends string> {
  readonly entry: K;
  readonly circulation: K;
}

export interface ZonePlanInput<K extends string> {
  /** 房间净空。 */
  readonly rect: RectBounds;
  /** 门洞矩形（用于切入口带）。 */
  readonly doors?: readonly RectBounds[];
  /** 壳申报通行带（裁剪到房间内后并入 circulation）。 */
  readonly aisles?: readonly RectBounds[];
  /** 房间主功能区归属（由调用方按用途映射）。 */
  readonly mainZone: K;
  /** 走廊：整间只给通行带。 */
  readonly corridor?: boolean;
  readonly kinds: ZoneKinds<K>;
  /** 入口留空带深度（米），默认 1.1。 */
  readonly entryDepth?: number;
}

const DEFAULT_ENTRY_DEPTH = 1.1;
const MIN_ZONE_SIDE = 0.6;
const MIN_MAIN_SIDE = 1.2;

function clampRect(inner: RectBounds, outer: RectBounds): RectBounds | null {
  const u0 = Math.max(inner.u0, outer.u0);
  const u1 = Math.min(inner.u1, outer.u1);
  const v0 = Math.max(inner.v0, outer.v0);
  const v1 = Math.min(inner.v1, outer.v1);
  if (u1 - u0 < MIN_ZONE_SIDE || v1 - v0 < MIN_ZONE_SIDE) return null;
  return { u0, u1, v0, v1 };
}

/** 门靠房间哪一侧；门中心离四条边都远时判为无门。 */
function doorSide(door: RectBounds, room: RectBounds): 'u0' | 'u1' | 'v0' | 'v1' | null {
  const du = (door.u0 + door.u1) / 2;
  const dv = (door.v0 + door.v1) / 2;
  const gapLeft = Math.abs(du - room.u0);
  const gapRight = Math.abs(du - room.u1);
  const gapBottom = Math.abs(dv - room.v0);
  const gapTop = Math.abs(dv - room.v1);
  const near = Math.min(gapLeft, gapRight, gapBottom, gapTop);
  if (near > Math.max(1.6, Math.min(room.u1 - room.u0, room.v1 - room.v0) * 0.35)) return null;
  if (near === gapLeft) return 'u0';
  if (near === gapRight) return 'u1';
  if (near === gapBottom) return 'v0';
  return 'v1';
}

/** 切出单个入口带：沿门所在边向房间内收，深度不超过房间短边的 1/3。 */
function entryZoneOf<K extends string>(
  room: RectBounds,
  doors: readonly RectBounds[],
  entry: K,
  entryDepth: number,
): ZoneItem<K> | null {
  for (const door of doors) {
    const side = doorSide(door, room);
    if (!side) continue;
    const depth = Math.min(entryDepth, (room.u1 - room.u0) / 3, (room.v1 - room.v0) / 3);
    let rect: RectBounds;
    if (side === 'u0') rect = { u0: room.u0, u1: room.u0 + depth, v0: room.v0, v1: room.v1 };
    else if (side === 'u1') rect = { u0: room.u1 - depth, u1: room.u1, v0: room.v0, v1: room.v1 };
    else if (side === 'v0') rect = { u0: room.u0, u1: room.u1, v0: room.v0, v1: room.v0 + depth };
    else rect = { u0: room.u0, u1: room.u1, v0: room.v1 - depth, v1: room.v1 };
    const clipped = clampRect(rect, room);
    if (clipped) return { zone: entry, rect: clipped };
  }
  return null;
}

/** 主功能区：取扣除入口带后的整块剩余净空；剩余过小时不产出。 */
function mainZonesOf<K extends string>(
  room: RectBounds,
  entry: ZoneItem<K> | null,
  mainZone: K,
): ZoneItem<K>[] {
  const rest: RectBounds = entry
    ? (() => {
        const e = entry.rect;
        const tol = 1e-6;
        if (Math.abs(e.u0 - room.u0) <= tol) return { u0: Math.min(e.u1, room.u1), u1: room.u1, v0: room.v0, v1: room.v1 };
        if (Math.abs(e.u1 - room.u1) <= tol) return { u0: room.u0, u1: Math.max(e.u0, room.u0), v0: room.v0, v1: room.v1 };
        if (Math.abs(e.v0 - room.v0) <= tol) return { u0: room.u0, u1: room.u1, v0: Math.min(e.v1, room.v1), v1: room.v1 };
        return { u0: room.u0, u1: room.u1, v0: room.v0, v1: Math.max(e.v0, room.v0) };
      })()
    : room;
  if (rest.u1 - rest.u0 < MIN_MAIN_SIDE || rest.v1 - rest.v0 < MIN_MAIN_SIDE) return [];
  return [{ zone: mainZone, rect: rest }];
}

/**
 * 求解房间功能带：入口带（有门时）+ 主功能带 + 通行带（aisle 落在房间内部分）。
 * 无门 / 无 aisle 时对应带缺省；结果按确定性顺序返回。
 */
export function planZones<K extends string>(input: ZonePlanInput<K>): ZoneItem<K>[] {
  const { rect, doors = [], aisles = [], mainZone, corridor = false, kinds } = input;
  const zones: ZoneItem<K>[] = [];
  if (corridor) {
    zones.push({ zone: kinds.circulation, rect });
  } else {
    const entry = entryZoneOf(rect, doors, kinds.entry, input.entryDepth ?? DEFAULT_ENTRY_DEPTH);
    if (entry) zones.push(entry);
    zones.push(...mainZonesOf(rect, entry, mainZone));
    if (!zones.some((zone) => zone.zone !== kinds.entry)) zones.push({ zone: mainZone, rect });
  }
  for (const aisle of aisles) {
    const clipped = clampRect(aisle, rect);
    if (clipped) zones.push({ zone: kinds.circulation, rect: clipped });
  }
  return zones;
}

/** 主功能区（排除给定类别后面积最大者）；无候选时退回全部带。 */
export function primaryZoneOf<K extends string>(
  zones: readonly ZoneItem<K>[],
  exclude: readonly K[],
): ZoneItem<K> {
  const candidates = zones.filter((zone) => !exclude.includes(zone.zone));
  const pool = candidates.length > 0 ? candidates : zones;
  return [...pool].sort((a, b) => {
    const areaA = (a.rect.u1 - a.rect.u0) * (a.rect.v1 - a.rect.v0);
    const areaB = (b.rect.u1 - b.rect.u0) * (b.rect.v1 - b.rect.v0);
    return areaB - areaA;
  })[0]!;
}

/** 点落在哪个功能带：先排除给定类别，再退回全部带。 */
export function zoneContaining<K extends string>(
  zones: readonly ZoneItem<K>[],
  u: number,
  v: number,
  exclude: readonly K[],
): ZoneItem<K> | undefined {
  const hit = (zone: ZoneItem<K>) =>
    u >= zone.rect.u0 && u <= zone.rect.u1 && v >= zone.rect.v0 && v <= zone.rect.v1;
  return zones.find((zone) => !exclude.includes(zone.zone) && hit(zone)) ?? zones.find(hit);
}