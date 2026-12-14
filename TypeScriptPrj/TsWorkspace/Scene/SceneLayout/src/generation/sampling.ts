/**
 * 房间内取点：锚点与散件共用的唯一采样口径。
 *
 * 取样必须满足两个条件：离墙有净空、离门有净空。取不到不兜底到房间中心，
 * 由调用方报警并少放一个（宁可空一间，也不把物件塞进门里）。
 */

import type { Rng, Vec3 } from "scene-framework";

import type { LayoutDoor, LayoutRoom } from "../plan.js";

/** 已被占用的平面矩形（世界坐标，米）。采样不会落进这些矩形里。 */
export interface SampleBox {
  readonly minX: number;
  readonly minZ: number;
  readonly maxX: number;
  readonly maxZ: number;
}

export function doorsOfRoom(room: LayoutRoom, doors: readonly LayoutDoor[]): LayoutDoor[] {
  return doors.filter((door) => door.a === room.id || door.b === room.id);
}

export function samplePoint(
  room: LayoutRoom,
  clearance: number,
  doors: readonly LayoutDoor[],
  rng: Rng,
  tries = 12,
  blockers: readonly SampleBox[] = [],
): Vec3 | null {
  const minX = room.min.x + clearance;
  const maxX = room.max.x - clearance;
  const minZ = room.min.z + clearance;
  const maxZ = room.max.z - clearance;
  if (maxX <= minX || maxZ <= minZ) return null;

  const roomDoors = doorsOfRoom(room, doors);
  for (let attempt = 0; attempt < tries; attempt++) {
    const x = rng.float(minX, maxX);
    const z = rng.float(minZ, maxZ);
    const blocked = roomDoors.some((door) => {
      const dx = x - door.center.x;
      const dz = z - door.center.z;
      return Math.hypot(dx, dz) < door.width / 2 + clearance + 0.3;
    });
    if (blocked) continue;
    if (blockers.some((box) => x > box.minX && x < box.maxX && z > box.minZ && z < box.maxZ)) continue;
    // 地面高度跟房间走：多层时 `room.center.y` 已经是本层楼面（baseY）。
    return { x, y: room.center.y, z };
  }
  return null;
}
