/**
 * 锚点：入口、撤离与内容锚点（搜刮 / 刷怪）。
 *
 * loot 与 spawn 各走自己的流：同一 seed 下改刷怪数量不会移动搜刮点，
 * 改搜刮数量也不会移动刷怪点。位置全部在房间内、离墙离门有净空。
 */

import { DiagnosticBag, type Diagnostic, type Rng } from "scene-framework";

import type { NormalizedContentProgram, NormalizedLayoutConfig, LayoutRole } from "../config.js";
import { LayoutDiagnosticCode } from "../diagnostics.js";
import type { LayoutAnchor, LayoutDoor, LayoutRoom } from "../plan.js";
import { samplePoint, type SampleBox } from "./sampling.js";

export interface AnchorPlacement {
  readonly anchors: readonly LayoutAnchor[];
  readonly diagnostics: readonly Diagnostic[];
}

export function placeAnchors(
  rooms: readonly LayoutRoom[],
  doors: readonly LayoutDoor[],
  config: NormalizedLayoutConfig,
  streams: { loot: Rng; spawn: Rng },
  baseYaw: (room: LayoutRoom) => number,
  /** 已被物件占用的矩形；采样会避开，避免搜刮点落进箱子里。 */
  blockers: readonly SampleBox[] = [],
  /**
   * 内容程序表：命中时用 program 的 perRoom 覆盖全局配额（含 0，表示这间不放）。
   * 只覆盖**数量区间**；净空、种类、排除角色仍走全局配置。
   */
  programs: ReadonlyMap<string, NormalizedContentProgram> = new Map(),
  /** 区域规则给出的逐房配额倍率（乘在 program / 全局 perRoom 上）；缺省无。 */
  scaleById: ReadonlyMap<string, number> = new Map(),
): AnchorPlacement {
  const bag = new DiagnosticBag();
  const anchors: LayoutAnchor[] = [];

  for (const room of rooms) {
    if (room.role !== "entry" && room.role !== "exit") continue;
    anchors.push({
      id: `${room.role}.${room.index}`,
      kind: room.role,
      roomId: room.id,
      position: room.center,
      yaw: baseYaw(room),
      params: { role: room.role },
    });
  }

  for (const room of rooms) {
    const program = programs.get(room.id);
    const scale = scaleById.get(room.id) ?? 1;
    const loot = config.loot;
    if (loot && !isExcluded(room.role, loot.excludeRoles)) {
      const perRoom = program?.loot ?? loot.perRoom;
      const count = scaledCount(streams.loot.int(perRoom.min, perRoom.max), scale);
      for (let index = 0; index < count; index++) {
        const point = samplePoint(room, loot.clearance ?? 0.9, doors, streams.loot, 12, blockers);
        if (!point) {
          bag.warning(
            LayoutDiagnosticCode.AnchorCrowded,
            `房间 ${room.id} 放不下第 ${index} 个搜刮点（净空 ${loot.clearance ?? 0.9}m）`,
            { path: `rooms.${room.id}` },
          );
          break;
        }
        anchors.push({
          id: `loot.${room.index}.${index}`,
          kind: "loot",
          roomId: room.id,
          position: point,
          yaw: streams.loot.float(-Math.PI, Math.PI),
          params: { lootKind: streams.loot.pick(loot.kinds) },
        });
      }
    }

    const spawn = config.spawn;
    if (spawn && !isExcluded(room.role, spawn.excludeRoles ?? ["entry"])) {
      const perRoom = program?.spawn ?? spawn.perRoom;
      const count = scaledCount(streams.spawn.int(perRoom.min, perRoom.max), scale);
      for (let index = 0; index < count; index++) {
        const point = samplePoint(room, spawn.clearance ?? 1.2, doors, streams.spawn, 12, blockers);
        if (!point) {
          bag.warning(
            LayoutDiagnosticCode.AnchorCrowded,
            `房间 ${room.id} 放不下第 ${index} 个刷怪点（净空 ${spawn.clearance ?? 1.2}m）`,
            { path: `rooms.${room.id}` },
          );
          break;
        }
        anchors.push({
          id: `spawn.${room.index}.${index}`,
          kind: "spawn",
          roomId: room.id,
          position: point,
          yaw: streams.spawn.float(-Math.PI, Math.PI),
          params: { spawnKind: streams.spawn.pick(spawn.kinds ?? ["spawn"]) },
        });
      }
    }
  }

  return { anchors, diagnostics: bag.toArray() };
}

/** 入口/撤离的朝向：优先朝向自己最近的一扇门，让生成物一眼看得出该往哪走。 */
export function makeBaseYaw(rooms: readonly LayoutRoom[], doors: readonly LayoutDoor[] = []): (room: LayoutRoom) => number {
  return (room: LayoutRoom): number => {
    if (room.role !== "entry" && room.role !== "exit") return 0;
    const door = doors.find((item) => item.a === room.id || item.b === room.id);
    if (door) {
      const dx = door.center.x - room.center.x;
      const dz = door.center.z - room.center.z;
      return Math.atan2(dx, dz);
    }
    const neighbour =
      room.role === "entry"
        ? rooms[room.index + 1] ?? rooms[1]
        : rooms[room.index - 1] ?? rooms[rooms.length - 2];
    if (!neighbour) return 0;
    const dx = neighbour.center.x - room.center.x;
    const dz = neighbour.center.z - room.center.z;
    return Math.atan2(dx, dz);
  };
}

function isExcluded(role: LayoutRole, roles: readonly LayoutRole[] | undefined): boolean {
  return roles?.includes(role) ?? false;
}

/** 配额倍率：四舍五入，至少 1（倍率 0 由"区域不参与排布"表达，不靠这里清零）。 */
function scaledCount(raw: number, scale: number): number {
  if (!(scale > 0)) return 0;
  if (scale === 1) return raw;
  return Math.max(1, Math.round(raw * scale));
}
