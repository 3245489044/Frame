/**
 * 禁区分区与通路守卫：门洞缓冲区、主脊通道、锚点连通性 BFS。
 * 纯几何栅格 + 邻接判定，不生成落位坐标。
 */
import type { AutoKeepOut, Box, PlacedBox } from "./types.js";
import type { LayoutDoor, LayoutRoom } from "../../plan.js";
import type { SpatialMetrics } from "../../geo/spatial.js";
import { DOOR_ZONE_EPS } from "./constants.js";

/** 门内落点：从门洞往房间内退 `doorPortalDepth` 米，作为通路判定的起点。 */
function doorPortal(room: LayoutRoom, door: LayoutDoor, spatial: SpatialMetrics): { x: number; z: number } {
  if (door.wallAxis === "z") {
    const inward = room.min.x >= door.coord - DOOR_ZONE_EPS ? 1 : -1;
    return { x: door.coord + inward * spatial.doorPortalDepth, z: door.center.z };
  }
  const inward = room.min.z >= door.coord - DOOR_ZONE_EPS ? 1 : -1;
  return { x: door.center.x, z: door.coord + inward * spatial.doorPortalDepth };
}

/**
 * 主脊：每道门 → 房心的 L 形通道（两段矩形，宽 `spineWidth`）。
 *
 * 这是“房间不被横穿封死”的结构性保证：只要主脊上不放东西，任意两道门之间、
 * 门与房心之间天然连通，剩下的连通性守卫只需要处理锚点被围死这种局部情况。
 * 用 L 形而不是 AABB，避免门偏离房心时把半个房间划成禁区。
 */
export function buildSpineZones(
  room: LayoutRoom,
  doors: readonly LayoutDoor[],
  spineWidth: number,
  spatial: SpatialMetrics,
): Box[] {
  const so = spineWidth / 2;
  const center = { x: (room.min.x + room.max.x) / 2, z: (room.min.z + room.max.z) / 2 };
  const zones: Box[] = [];
  for (const door of doors) {
    const portal = doorPortal(room, door, spatial);
    if (door.wallAxis === "x") {
      zones.push({
        minX: Math.min(portal.x, center.x),
        maxX: Math.max(portal.x, center.x),
        minZ: portal.z - so,
        maxZ: portal.z + so,
      });
      zones.push({
        minX: center.x - so,
        maxX: center.x + so,
        minZ: Math.min(portal.z, center.z),
        maxZ: Math.max(portal.z, center.z),
      });
    } else {
      zones.push({
        minX: portal.x - so,
        maxX: portal.x + so,
        minZ: Math.min(portal.z, center.z),
        maxZ: Math.max(portal.z, center.z),
      });
      zones.push({
        minX: Math.min(portal.x, center.x),
        maxX: Math.max(portal.x, center.x),
        minZ: center.z - so,
        maxZ: center.z + so,
      });
    }
  }
  return zones;
}

/** 门洞缓冲区：从门洞往房间内延伸 depth 的一段走廊，物件不得占用。 */
export function buildDoorZones(
  room: LayoutRoom,
  doors: readonly LayoutDoor[],
  depth: number,
  spatial: SpatialMetrics,
): Box[] {
  const zones: Box[] = [];
  for (const door of doors) {
    const halfWidth = door.width / 2 + spatial.doorBufferSide;
    if (door.wallAxis === "z") {
      const towardPositive = room.min.x >= door.coord - DOOR_ZONE_EPS;
      const start = towardPositive ? door.coord : door.coord - depth;
      zones.push({
        minX: Math.min(start, start + depth),
        maxX: Math.max(start, start + depth),
        minZ: door.span[0] - halfWidth,
        maxZ: door.span[1] + halfWidth,
      });
    } else {
      const towardPositive = room.min.z >= door.coord - DOOR_ZONE_EPS;
      const start = towardPositive ? door.coord : door.coord - depth;
      zones.push({
        minX: door.span[0] - halfWidth,
        maxX: door.span[1] + halfWidth,
        minZ: Math.min(start, start + depth),
        maxZ: Math.max(start, start + depth),
      });
    }
  }
  return zones;
}

export interface PassageGuard {
  allows(placed: readonly PlacedBox[]): boolean;
}

/**
 * 房间内通路守卫：把“门内落点 + 锚点”当成必须连通的节点集合，
 * 用 0.4m 栅格（玩家半径 0.38）做一次局部 BFS。任何会把这些节点切开的落位都被否决。
 *
 * 这条约束只看占地，不看模型：换资产、加资产都不需要重新证明“房间还能走通”。
 */
export function createPassageGuard(
  room: LayoutRoom,
  doors: readonly LayoutDoor[],
  keepOut: readonly AutoKeepOut[],
  spatial: SpatialMetrics,
): PassageGuard | null {
  const width = room.max.x - room.min.x;
  const depth = room.max.z - room.min.z;
  // 比两条错身通道还小的房间没有“通道”可言，守卫退化为无意义。
  if (width < spatial.passingGap * 2 || depth < spatial.passingGap * 2) return null;

  const cols = Math.max(1, Math.ceil(width / spatial.guardCell));
  const rows = Math.max(1, Math.ceil(depth / spatial.guardCell));
  const minX = room.min.x;
  const minZ = room.min.z;
  const base = new Uint8Array(cols * rows);
  for (let row = 0; row < rows; row++) {
    for (let col = 0; col < cols; col++) {
      const x = minX + (col + 0.5) * spatial.guardCell;
      const z = minZ + (row + 0.5) * spatial.guardCell;
      const inside =
        x > minX + spatial.guardWallInset &&
        x < room.max.x - spatial.guardWallInset &&
        z > minZ + spatial.guardWallInset &&
        z < room.max.z - spatial.guardWallInset;
      base[row * cols + col] = inside ? 0 : 1;
    }
  }

  const required: Array<{ x: number; z: number }> = [];
  for (const door of doors) {
    required.push(doorPortal(room, door, spatial));
  }
  for (const circle of keepOut) {
    if (circle.x > room.min.x && circle.x < room.max.x && circle.z > room.min.z && circle.z < room.max.z) {
      required.push({ x: circle.x, z: circle.z });
    }
  }
  if (required.length < 2) return null;

  const indexOfCell = (x: number, z: number): number => {
    const col = Math.floor((x - minX) / spatial.guardCell);
    const row = Math.floor((z - minZ) / spatial.guardCell);
    if (col < 0 || col >= cols || row < 0 || row >= rows) return -1;
    return row * cols + col;
  };

  const nearestFree = (mask: Uint8Array, x: number, z: number): number => {
    const origin = indexOfCell(x, z);
    if (origin < 0) return -1;
    if (mask[origin] === 0) return origin;
    const baseCol = origin % cols;
    const baseRow = Math.floor(origin / cols);
    for (let ring = 1; ring <= 3; ring++) {
      for (let dz = -ring; dz <= ring; dz++) {
        for (let dx = -ring; dx <= ring; dx++) {
          if (Math.abs(dx) !== ring && Math.abs(dz) !== ring) continue;
          const col = baseCol + dx;
          const row = baseRow + dz;
          if (col < 0 || col >= cols || row < 0 || row >= rows) continue;
          const index = row * cols + col;
          if (mask[index] === 0) return index;
        }
      }
    }
    return -1;
  };

  const mask = new Uint8Array(cols * rows);
  const visited = new Uint8Array(cols * rows);
  const queue = new Int32Array(cols * rows);

  return {
    allows(placedBoxes) {
      mask.set(base);
      for (const box of placedBoxes) {
        if (!box.solid) continue;
        const colFrom = Math.max(0, Math.floor((box.minX - spatial.guardRadius - minX) / spatial.guardCell));
        const colTo = Math.min(cols - 1, Math.floor((box.maxX + spatial.guardRadius - minX) / spatial.guardCell));
        const rowFrom = Math.max(0, Math.floor((box.minZ - spatial.guardRadius - minZ) / spatial.guardCell));
        const rowTo = Math.min(rows - 1, Math.floor((box.maxZ + spatial.guardRadius - minZ) / spatial.guardCell));
        for (let row = rowFrom; row <= rowTo; row++) {
          for (let col = colFrom; col <= colTo; col++) mask[row * cols + col] = 1;
        }
      }

      const start = nearestFree(mask, required[0].x, required[0].z);
      if (start < 0) return false;
      visited.fill(0);
      let head = 0;
      let tail = 0;
      queue[tail++] = start;
      visited[start] = 1;
      while (head < tail) {
        const index = queue[head++];
        const col = index % cols;
        const row = Math.floor(index / cols);
        if (col > 0 && !visited[index - 1] && !mask[index - 1]) {
          visited[index - 1] = 1;
          queue[tail++] = index - 1;
        }
        if (col < cols - 1 && !visited[index + 1] && !mask[index + 1]) {
          visited[index + 1] = 1;
          queue[tail++] = index + 1;
        }
        if (row > 0 && !visited[index - cols] && !mask[index - cols]) {
          visited[index - cols] = 1;
          queue[tail++] = index - cols;
        }
        if (row < rows - 1 && !visited[index + cols] && !mask[index + cols]) {
          visited[index + cols] = 1;
          queue[tail++] = index + cols;
        }
      }

      for (const point of required) {
        const target = nearestFree(mask, point.x, point.z);
        if (target < 0 || !visited[target]) return false;
      }
      return true;
    },
  };
}
