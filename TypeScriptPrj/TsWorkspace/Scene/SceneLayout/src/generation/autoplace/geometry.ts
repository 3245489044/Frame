/**
 * 自动排布几何谓词：房间内包含、占地重叠、保留圆命中。纯几何，零随机、零 THREE。
 */
import { LAYOUT_EPS } from "../../util/num.js";
import type { AutoKeepOut, Box } from "./types.js";
import type { LayoutRoom } from "../../plan.js";

const EPS = LAYOUT_EPS;

export function insideRoom(box: Box, room: LayoutRoom, clearance: number): boolean {
  return (
    box.minX >= room.min.x + clearance - EPS &&
    box.minZ >= room.min.z + clearance - EPS &&
    box.maxX <= room.max.x - clearance + EPS &&
    box.maxZ <= room.max.z - clearance + EPS
  );
}

export function boxesOverlap(a: Box, b: Box, gap: number): boolean {
  return (
    a.minX < b.maxX + gap &&
    b.minX < a.maxX + gap &&
    a.minZ < b.maxZ + gap &&
    b.minZ < a.maxZ + gap
  );
}

export function circleHitsBox(circle: AutoKeepOut, box: Box): boolean {
  const dx = Math.max(box.minX - circle.x, 0, circle.x - box.maxX);
  const dz = Math.max(box.minZ - circle.z, 0, circle.z - box.maxZ);
  return Math.hypot(dx, dz) < circle.radius;
}
