/**
 * 围合：给墙段定角色（外立面 / 内隔墙）、在立面上开洞、再按洞把墙切开。
 *
 * 判定只用采样：墙段中点沿法线各探 0.9m，落在本组空间内的侧数决定角色。
 * 这样不依赖“房间索引相邻”，T 形接头与共享墙也不会误判。
 */

import { DiagnosticBag, type Diagnostic, type Rng } from "scene-framework";

import type { GroupShellSpec, NormalizedContentProgram } from "../config.js";
import { LayoutDiagnosticCode } from "../diagnostics.js";
import type {
  LayoutGroup,
  LayoutOpening,
  LayoutRoom,
  LayoutShell,
  LayoutWall,
} from "../plan.js";
import { LAYOUT_EPS } from "../util/num.js";
import { ROOF_PARAPET_BY_STYLE, ROOF_RISE_BY_STYLE } from "../roof/defaults.js";

const EPS = LAYOUT_EPS;
const PROBE = 0.9;

export interface EnclosureResult {
  readonly walls: readonly LayoutWall[];
  readonly diagnostics: Diagnostic[];
}

/** 给墙段标角色；没有围合组时返回原样（退化模式不产出 role）。 */
export function classifyWalls(
  walls: readonly LayoutWall[],
  rooms: readonly LayoutRoom[],
  groupOfRoom: (roomId: string) => string | undefined,
  cell: number,
): EnclosureResult {
  const bag = new DiagnosticBag();
  const result: LayoutWall[] = [];

  for (const wall of walls) {
    // 按格宽切块逐段判定：一段墙可能一半是内隔墙、一半是外立面（L 形建筑）。
    // 内部切点必须落在格线上：墙端可能落在门洞边缘（非格点），
    // 若按 step 顺次累加会把“开门后的非格端点”传播到所有切点。
    const pieces: Array<{ from: number; to: number; role: "facade" | "partition"; groupId?: string }> = [];
    let cursor = wall.from;
    while (cursor < wall.to - EPS) {
      const nextGrid = (Math.floor(cursor / cell + EPS) + 1) * cell;
      const to = Math.min(nextGrid > cursor + EPS ? nextGrid : cursor + cell, wall.to);
      const mid = (cursor + to) / 2;
      const sides: Array<{ x: number; z: number }> =
        wall.axis === "x"
          ? [
              { x: mid, z: wall.coord - PROBE },
              { x: mid, z: wall.coord + PROBE },
            ]
          : [
              { x: wall.coord - PROBE, z: mid },
              { x: wall.coord + PROBE, z: mid },
            ];
      const sideRooms = sides.map((point) => rooms.find((room) => insidePoint(room, point)));
      const inside = sideRooms.filter((room): room is LayoutRoom => room !== undefined);
      if (inside.length === 0) {
        bag.error(LayoutDiagnosticCode.WallOrphan, `墙段 ${wall.id} 的 ${cursor}-${to} 段两侧都没有房间`, {
          path: `walls.${wall.id}`,
        });
        cursor = to;
        continue;
      }
      const groupId = groupOfRoom(inside[0].id);
      if (inside.length >= 2 && groupOfRoom(inside[1].id) !== groupId) {
        bag.error(LayoutDiagnosticCode.WallRoleConflict, `墙段 ${wall.id} 的 ${cursor}-${to} 段两侧属于不同的围合组`, {
          path: `walls.${wall.id}`,
        });
      }
      const role = inside.length >= 2 ? "partition" : "facade";
      const last = pieces[pieces.length - 1];
      if (last && last.role === role && last.groupId === groupId && Math.abs(last.to - cursor) < EPS) {
        last.to = to;
      } else {
        pieces.push({ from: cursor, to, role, groupId });
      }
      cursor = to;
    }

    for (const piece of pieces) {
      result.push({
        ...wall,
        id: `wall.${result.length}`,
        index: result.length,
        from: piece.from,
        to: piece.to,
        center:
          wall.axis === "x"
            ? { x: (piece.from + piece.to) / 2, y: wall.center.y, z: wall.coord }
            : { x: wall.coord, y: wall.center.y, z: (piece.from + piece.to) / 2 },
        roomIds: coveredRoomIds(rooms, wall.axis, wall.coord, piece.from, piece.to),
        role: piece.role,
        groupId: piece.groupId,
      });
    }
  }
  return { walls: result, diagnostics: bag.toArray() };
}

export interface OpeningSelection {
  readonly openings: readonly LayoutOpening[];
  readonly diagnostics: Diagnostic[];
}

/**
 * 在每栋结构组的外立面上开 1..max 个洞。
 * 选最长的几段立面，洞心离墙角至少 1.2m，宽度不超过段长的 70%。
 */
export function selectFacadeOpenings(
  groups: readonly LayoutGroup[],
  walls: readonly LayoutWall[],
  rooms: readonly LayoutRoom[],
  cell: number,
  rng: Rng,
  spec: { min: number; max: number; minWidth: number },
  shellHeight: number,
  programs?: ReadonlyMap<string, NormalizedContentProgram>,
): OpeningSelection {
  const bag = new DiagnosticBag();
  const openings: LayoutOpening[] = [];
  const roomById = new Map(rooms.map((room) => [room.id, room]));
  let index = 0;

  for (const group of groups) {
    if (!group.shell) continue;
    const area = group.spaceIds.reduce((sum, id) => sum + (roomById.get(id)?.grid.w ?? 0) * (roomById.get(id)?.grid.d ?? 0), 0) * cell * cell;
    const wanted = area >= 500 ? 2 : 1;
    const count = Math.min(Math.max(wanted, spec.min), spec.max);
    const candidates = walls
      .filter((wall) => wall.role === "facade" && wall.groupId === group.id)
      .sort((a, b) => b.to - b.from - (a.to - a.from));
    let placed = 0;
    const usedLines = new Set<string>();
    for (const wall of candidates) {
      if (placed >= count) break;
      const line = `${wall.axis}|${wall.coord.toFixed(4)}`;
      if (usedLines.has(line)) continue;
      const owner = wall.roomIds.map((id) => roomById.get(id)).find((room) => room !== undefined);
      if (!owner) continue;
      // 这一面属于哪间房，洞就按那间房的规格开；没配 program 时完全走全局规则。
      const want = programs?.get(owner.id)?.opening;
      const span = wall.to - wall.from;
      const usable = span - 2.4; // 两端各留 1.2m 墙角
      const width = Math.min(want?.width ?? 4.2, usable);
      if (width < Math.max(1.6, spec.minWidth)) continue;
      // 缺省高度沿用旧规则（3.2m 上限）；program 只在自己声明了才改。
      const wantHeight = want?.height ?? Math.min(shellHeight * 0.8, 3.2);
      const height = Math.max(1.8, Math.min(wantHeight, shellHeight * 0.95));
      const start = rng.float(wall.from + 1.2, wall.to - 1.2 - width);
      openings.push({
        id: `opening.${index}`,
        index,
        a: owner.id,
        b: null,
        wallAxis: wall.axis,
        coord: wall.coord,
        span: [start, start + width],
        width,
        height,
        profileKey: want?.profile ?? "gap",
      });
      index += 1;
      placed += 1;
      usedLines.add(line);
    }
    if (placed === 0) {
      bag.error(LayoutDiagnosticCode.GroupSealed, `组 ${group.id} 找不到可开洞的立面`, { path: `groups.${group.id}` });
    }
  }
  return { openings, diagnostics: bag.toArray() };
}

/** 按对外开口把墙段切开；角色、归属、房间列表原样保留。 */
export function cutWalls(
  walls: readonly LayoutWall[],
  openings: readonly LayoutOpening[],
): LayoutWall[] {
  const result: LayoutWall[] = [];
  // 编号按层各自从 0 起：多层时 `wall.<level>.<index>`，单层仍是 `wall.<index>`（摘要逐位不变）。
  const perLevel = new Map<number, number>();
  const nextIndex = (level: number): number => {
    const value = perLevel.get(level) ?? 0;
    perLevel.set(level, value + 1);
    return value;
  };
  const idOf = (level: number, index: number): string => (level > 0 ? `wall.${level}.${index}` : `wall.${index}`);
  for (const wall of walls) {
    const level = wall.level ?? 0;
    const cuts = openings
      .filter((opening) => opening.b === null && opening.wallAxis === wall.axis && Math.abs(opening.coord - wall.coord) < EPS)
      .map((opening) => [Math.max(wall.from, opening.span[0]), Math.min(wall.to, opening.span[1])] as const)
      .filter(([from, to]) => to > from)
      .sort((a, b) => a[0] - b[0]);
    if (cuts.length === 0) {
      const index = nextIndex(level);
      result.push({ ...wall, id: idOf(level, index), index });
      continue;
    }
    const segments: Array<[number, number]> = [];
    let cursor = wall.from;
    for (const [from, to] of cuts) {
      if (from > cursor + EPS) segments.push([cursor, from]);
      cursor = Math.max(cursor, to);
    }
    if (wall.to > cursor + EPS) segments.push([cursor, wall.to]);
    for (const [from, to] of segments) {
      if (to - from < 0.05) continue;
      const center =
        wall.axis === "x"
          ? { x: (from + to) / 2, y: wall.center.y, z: wall.coord }
          : { x: wall.coord, y: wall.center.y, z: (from + to) / 2 };
      const index = nextIndex(level);
      result.push({
        ...wall,
        id: idOf(level, index),
        index,
        from,
        to,
        center,
        openings: [
          ...wall.openings,
          ...openings.filter((opening) => opening.wallAxis === wall.axis && Math.abs(opening.coord - wall.coord) < EPS).map((opening) => opening.id),
        ],
      });
    }
  }
  return result;
}

export function buildShell(spec: GroupShellSpec, openingIds: readonly string[]): LayoutShell {
  const rise = ROOF_RISE_BY_STYLE[spec.roof];
  const parapet = ROOF_PARAPET_BY_STYLE[spec.roof];
  return {
    height: spec.height,
    roof: { style: spec.roof, rise, parapet },
    profileKey: spec.profileKey,
    openingIds,
  };
}

function insidePoint(room: LayoutRoom, point: { x: number; z: number }): boolean {
  return (
    point.x > room.min.x - EPS &&
    point.x < room.max.x + EPS &&
    point.z > room.min.z - EPS &&
    point.z < room.max.z + EPS
  );
}

/** 哪些房间的边界正好覆盖这段墙（共享墙会出现多个）。 */
function coveredRoomIds(
  rooms: readonly LayoutRoom[],
  axis: "x" | "z",
  coord: number,
  from: number,
  to: number,
): string[] {
  const result: string[] = [];
  for (const room of rooms) {
    const sideA = axis === "x" ? room.min.z : room.min.x;
    const sideB = axis === "x" ? room.max.z : room.max.x;
    if (Math.abs(sideA - coord) > EPS && Math.abs(sideB - coord) > EPS) continue;
    const spanFrom = axis === "x" ? room.min.x : room.min.z;
    const spanTo = axis === "x" ? room.max.x : room.max.z;
    if (Math.min(spanTo, to) - Math.max(spanFrom, from) > EPS) result.push(room.id);
  }
  return result;
}
