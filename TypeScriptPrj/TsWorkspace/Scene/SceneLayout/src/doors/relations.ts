/**
 * 门：只在“共边且重叠长度够开一扇门”的房间对之间生成。
 *
 * 选门策略 = 生成树（保证从入口可达所有房间） + 少量回路门（让布局不是一条直线）。
 * 门宽与落点都由 layout 流决定，重复生成同 seed 必得同一组门。
 */

import type { Rng } from "scene-framework";

import type { DoorSpec } from "../config.js";
import type { LayoutDoor } from "../plan.js";
import type { Rect } from "../geo/rooms.js";

export interface DoorCandidate {
  readonly a: number;
  readonly b: number;
  readonly wallAxis: "x" | "z";
  /** 墙线所在的格坐标。 */
  readonly coordCell: number;
  readonly fromCell: number;
  readonly toCell: number;
}

/** 枚举所有可开门的房间对，按 (a, b, 轴向) 排序，保证确定性。 */
export function collectAdjacency(rects: readonly Rect[]): DoorCandidate[] {
  const result: DoorCandidate[] = [];
  for (let a = 0; a < rects.length; a++) {
    for (let b = a + 1; b < rects.length; b++) {
      const left = rects[a];
      const right = rects[b];
      const zFrom = Math.max(left.z, right.z);
      const zTo = Math.min(left.z + left.d, right.z + right.d);
      if (zTo > zFrom) {
        if (left.x + left.w === right.x) {
          result.push({ a, b, wallAxis: "z", coordCell: right.x, fromCell: zFrom, toCell: zTo });
        } else if (right.x + right.w === left.x) {
          result.push({ a, b, wallAxis: "z", coordCell: left.x, fromCell: zFrom, toCell: zTo });
        }
      }
      const xFrom = Math.max(left.x, right.x);
      const xTo = Math.min(left.x + left.w, right.x + right.w);
      if (xTo > xFrom) {
        if (left.z + left.d === right.z) {
          result.push({ a, b, wallAxis: "x", coordCell: right.z, fromCell: xFrom, toCell: xTo });
        } else if (right.z + right.d === left.z) {
          result.push({ a, b, wallAxis: "x", coordCell: left.z, fromCell: xFrom, toCell: xTo });
        }
      }
    }
  }
  return result;
}

export interface DoorSelection {
  readonly doors: readonly LayoutDoor[];
  /** 被跳过的相邻对数量（重叠长度不足以开 minWidth）。 */
  readonly skipped: number;
}

/** 门 → 无向邻接表：roomId → 相邻 roomId 列表（用途配套继承、相邻亲和复用）。 */
export function neighborMapOf(doors: readonly LayoutDoor[]): ReadonlyMap<string, readonly string[]> {
  const map = new Map<string, string[]>();
  const push = (from: string, to: string): void => {
    const list = map.get(from) ?? [];
    if (!list.includes(to)) list.push(to);
    map.set(from, list);
  };
  for (const door of doors) {
    push(door.a, door.b);
    push(door.b, door.a);
  }
  return map;
}

/** 门 → 房间：roomId → 关联门 id 列表（按门选择顺序）。 */
export function doorsByRoom(doors: readonly LayoutDoor[]): ReadonlyMap<string, readonly string[]> {
  const map = new Map<string, string[]>();
  for (const door of doors) {
    for (const roomId of [door.a, door.b]) {
      const list = map.get(roomId) ?? [];
      list.push(door.id);
      map.set(roomId, list);
    }
  }
  return map;
}

export interface DoorOptions {
  /** 房间 id 表（按 rects 顺序）；缺省沿用 `room.<index>`。多楼层必须传，否则上层门会指回首层房间。 */
  readonly roomIds?: readonly string[];
  /** 层号：>0 时门 id 加层前缀，避免跨层重名。 */
  readonly level?: number;
  /** 该层楼面标高（米），写进门 center.y。 */
  readonly baseY?: number;
}

/** 生成树 + 回路门；不依赖房间索引顺序之外的任何全局状态。 */
export function selectDoors(
  rects: readonly Rect[],
  candidates: readonly DoorCandidate[],
  cell: number,
  spec: DoorSpec,
  rng: Rng,
  options?: DoorOptions,
): DoorSelection {
  const usable = candidates.filter((candidate) => (candidate.toCell - candidate.fromCell) * cell >= spec.minWidth + 0.4);
  const skipped = candidates.length - usable.length;

  const parent = rects.map((_, index) => index);
  const find = (value: number): number => {
    let root = value;
    while (parent[root] !== root) root = parent[root];
    while (parent[value] !== root) {
      const next = parent[value];
      parent[value] = root;
      value = next;
    }
    return root;
  };
  const union = (a: number, b: number): boolean => {
    const ra = find(a);
    const rb = find(b);
    if (ra === rb) return false;
    parent[Math.max(ra, rb)] = Math.min(ra, rb);
    return true;
  };

  const selected: DoorCandidate[] = [];
  for (const candidate of usable) {
    if (union(candidate.a, candidate.b)) selected.push(candidate);
  }

  const extrasPerRoom = new Map<number, number>();
  for (const candidate of usable) {
    if (selected.includes(candidate)) continue;
    const countA = extrasPerRoom.get(candidate.a) ?? 0;
    const countB = extrasPerRoom.get(candidate.b) ?? 0;
    if (countA >= 1 || countB >= 1) continue;
    if (!rng.chance(0.3)) continue;
    selected.push(candidate);
    extrasPerRoom.set(candidate.a, countA + 1);
    extrasPerRoom.set(candidate.b, countB + 1);
  }

  const level = options?.level ?? 0;
  const baseY = options?.baseY ?? 0;
  const idOf = (index: number): string => options?.roomIds?.[index] ?? `room.${index}`;
  const doors = selected.map((candidate, index) => {
    const overlapFrom = candidate.fromCell * cell;
    const overlapTo = candidate.toCell * cell;
    const overlap = overlapTo - overlapFrom;
    const width = rng.float(spec.minWidth, Math.min(spec.maxWidth, overlap - 0.4));
    const margin = 0.25;
    const startMin = overlapFrom + margin;
    const startMax = overlapTo - width - margin;
    const start = startMax > startMin ? rng.float(startMin, startMax) : overlapFrom + (overlap - width) / 2;
    const span: readonly [number, number] = [start, start + width];
    const coord = candidate.coordCell * cell;
    return {
      id: level > 0 ? `door.${level}.${index}` : `door.${index}`,
      index,
      a: idOf(candidate.a),
      b: idOf(candidate.b),
      wallAxis: candidate.wallAxis,
      coord,
      center:
        candidate.wallAxis === "z"
          ? { x: coord, y: baseY, z: (span[0] + span[1]) / 2 }
          : { x: (span[0] + span[1]) / 2, y: baseY, z: coord },
      width,
      span,
      ...(level > 0 ? { level } : {}),
    } satisfies LayoutDoor;
  });

  return { doors, skipped };
}
