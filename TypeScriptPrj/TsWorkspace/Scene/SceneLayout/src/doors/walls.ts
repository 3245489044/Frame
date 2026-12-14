/**
 * 墙：把每个房间的四条边投影到“墙线”上，合并共线区间，再按门洞切开。
 *
 * 因为房间共边生长，相邻房间的边界坐标完全相同，合并后自然只剩一道共享墙；
 * 门洞直接减去门的 span，因此墙段与门的宽度严格对应（不会出现视觉堵死的门）。
 */

import type { LayoutDoor, LayoutRoom, LayoutWall } from "../plan.js";
import type { WallSpec } from "../config.js";
import { LAYOUT_EPS } from "../util/num.js";

interface LineSpan {
  from: number;
  to: number;
  roomId: string;
}

interface WallLine {
  axis: "x" | "z";
  coord: number;
  spans: LineSpan[];
}

const EPS = LAYOUT_EPS;

export interface WallOptions {
  /** 该层楼面标高（米），写进 center.y。 */
  readonly baseY?: number;
  /** 层号：>0 时墙 id 加层前缀，避免跨层重名。 */
  readonly level?: number;
}

export function buildWalls(
  rooms: readonly LayoutRoom[],
  doors: readonly LayoutDoor[],
  wall: WallSpec,
  options?: WallOptions,
): LayoutWall[] {
  const level = options?.level ?? 0;
  const baseY = options?.baseY ?? 0;
  const lines = new Map<string, WallLine>();

  const addSpan = (axis: "x" | "z", coord: number, from: number, to: number, roomId: string): void => {
    const key = `${axis}|${coord.toFixed(4)}`;
    let line = lines.get(key);
    if (!line) {
      line = { axis, coord, spans: [] };
      lines.set(key, line);
    }
    line.spans.push({ from, to, roomId });
  };

  for (const room of rooms) {
    addSpan("x", room.min.z, room.min.x, room.max.x, room.id);
    addSpan("x", room.max.z, room.min.x, room.max.x, room.id);
    addSpan("z", room.min.x, room.min.z, room.max.z, room.id);
    addSpan("z", room.max.x, room.min.z, room.max.z, room.id);
  }

  const sortedLines = [...lines.values()].sort((a, b) => {
    if (a.axis !== b.axis) return a.axis === "x" ? -1 : 1;
    return a.coord - b.coord;
  });

  const walls: LayoutWall[] = [];
  for (const line of sortedLines) {
    const merged = mergeSpans(line.spans);
    const lineDoors = doors
      .filter((door) => door.wallAxis === line.axis && Math.abs(door.coord - line.coord) < EPS)
      .sort((a, b) => a.span[0] - b.span[0]);

    for (const span of merged) {
      const segments = subtract(span, lineDoors.filter((door) => door.span[0] < span.to && door.span[1] > span.from));
      for (const segment of segments) {
        if (segment.to - segment.from < 0.05) continue;
        const index = walls.length;
        const thickness = wall.thickness;
        const height = wall.height;
        walls.push({
          id: level > 0 ? `wall.${level}.${index}` : `wall.${index}`,
          index,
          axis: line.axis,
          coord: line.coord,
          from: segment.from,
          to: segment.to,
          thickness,
          height,
          center:
            line.axis === "x"
              ? { x: (segment.from + segment.to) / 2, y: baseY + height / 2, z: line.coord }
              : { x: line.coord, y: baseY + height / 2, z: (segment.from + segment.to) / 2 },
          roomIds: coveredRooms(rooms, line.axis, line.coord, segment.from, segment.to),
          openings: lineDoors
            .filter((door) => door.span[0] < span.to && door.span[1] > span.from)
            .map((door) => door.id),
          ...(level > 0 ? { level } : {}),
        });
      }
    }
  }

  return walls;
}

function mergeSpans(spans: readonly LineSpan[]): Array<{ from: number; to: number }> {
  const sorted = [...spans].sort((a, b) => a.from - b.from || a.to - b.to);
  const merged: Array<{ from: number; to: number }> = [];
  for (const span of sorted) {
    const last = merged[merged.length - 1];
    if (last && span.from <= last.to + EPS) {
      last.to = Math.max(last.to, span.to);
    } else {
      merged.push({ from: span.from, to: span.to });
    }
  }
  return merged;
}

function subtract(
  span: { from: number; to: number },
  doors: readonly LayoutDoor[],
): Array<{ from: number; to: number }> {
  const cuts = doors
    .map((door) => [Math.max(span.from, door.span[0]), Math.min(span.to, door.span[1])] as const)
    .filter(([from, to]) => to > from)
    .sort((a, b) => a[0] - b[0]);

  const segments: Array<{ from: number; to: number }> = [];
  let cursor = span.from;
  for (const [from, to] of cuts) {
    if (from > cursor + EPS) segments.push({ from: cursor, to: from });
    cursor = Math.max(cursor, to);
  }
  if (span.to > cursor + EPS) segments.push({ from: cursor, to: span.to });
  return segments;
}

/** 哪些房间的边界正好落在这段墙上（共享墙会出现多个）。 */
function coveredRooms(
  rooms: readonly LayoutRoom[],
  axis: "x" | "z",
  coord: number,
  from: number,
  to: number,
): string[] {
  const result: string[] = [];
  for (const room of rooms) {
    const sideCoordA = axis === "x" ? room.min.z : room.min.x;
    const sideCoordB = axis === "x" ? room.max.z : room.max.x;
    if (Math.abs(sideCoordA - coord) > EPS && Math.abs(sideCoordB - coord) > EPS) continue;
    const sideFrom = axis === "x" ? room.min.x : room.min.z;
    const sideTo = axis === "x" ? room.max.x : room.max.z;
    if (Math.min(sideTo, to) - Math.max(sideFrom, from) > EPS) result.push(room.id);
  }
  return result;
}
