/**
 * 围合结构不变量（I1–I5、I8）。
 *
 * 退化模式（没有 groups/openings/role）直接返回，保证旧计划零新增诊断。
 */

import { DiagnosticBag } from "scene-framework";

import { LayoutDiagnosticCode } from "../../diagnostics.js";
import type { LayoutGroup, LayoutPlan, LayoutWall } from "../../plan.js";
import { LAYOUT_EPS, roundTo } from "../../util/num.js";
import {
  isGridMeters,
  isGridValue,
  rectSetRelation,
} from "./predicates.js";

const EPS = LAYOUT_EPS;

/**
 * 校验围合组的空间归属、组间距、墙角色、开口引用、组内连通与整数格几何。
 */
export function validateSpaceStructure(plan: LayoutPlan, bag: DiagnosticBag): void {
  const groups = plan.groups ?? [];
  const openings = plan.openings ?? [];
  const hasStructure = groups.length > 0 || openings.length > 0 || plan.walls.some((wall) => wall.role !== undefined);
  if (!hasStructure) return;

  const cell = plan.config.grid.cell;
  const groupById = new Map(groups.map((group) => [group.id, group]));
  const knownSpaces = new Set<string>();
  for (const space of plan.spaces ?? []) knownSpaces.add(space.id);
  for (const room of plan.rooms) knownSpaces.add(room.id);

  // I1：空间必须属于恰好一个组，组不得引用不存在的空间。
  const owners = new Map<string, string[]>();
  for (const group of groups) {
    for (const spaceId of group.spaceIds) {
      const list = owners.get(spaceId) ?? [];
      list.push(group.id);
      owners.set(spaceId, list);
    }
  }
  for (const spaceId of knownSpaces) {
    const list = owners.get(spaceId) ?? [];
    if (list.length === 0) {
      bag.error(LayoutDiagnosticCode.SpaceOrphan, `空间 ${spaceId} 不属于任何围合组`, { path: `spaces.${spaceId}` });
    } else if (list.length > 1) {
      bag.error(LayoutDiagnosticCode.SpaceMultiGroup, `空间 ${spaceId} 同时属于 ${list.join(" / ")}`, {
        path: `spaces.${spaceId}`,
      });
    }
  }
  for (const group of groups) {
    const seen = new Set<string>();
    for (const spaceId of group.spaceIds) {
      if (!knownSpaces.has(spaceId)) {
        bag.error(LayoutDiagnosticCode.GroupUnknownSpace, `组 ${group.id} 引用了不存在的空间 ${spaceId}`, {
          path: `groups.${group.id}`,
        });
      }
      if (seen.has(spaceId)) {
        bag.error(LayoutDiagnosticCode.SpaceMultiGroup, `组 ${group.id} 重复登记空间 ${spaceId}`, {
          path: `groups.${group.id}`,
        });
      }
      seen.add(spaceId);
    }
    if (group.spaceIds.length === 0) {
      bag.error(LayoutDiagnosticCode.SpaceOrphan, `组 ${group.id} 是空组`, { path: `groups.${group.id}` });
    }
  }

  // I2：组之间不得重叠；多组时最小间距 ≥ 1 格。楼梯井把上下两层叠在一起，同层比较。
  for (let a = 0; a < groups.length; a++) {
    for (let b = a + 1; b < groups.length; b++) {
      if ((groups[a].level ?? 0) !== (groups[b].level ?? 0)) continue;
      const relation = rectSetRelation(groups[a].footprint, groups[b].footprint);
      if (relation.overlap) {
        bag.error(
          LayoutDiagnosticCode.GroupOverlap,
          `组 ${groups[a].id} 与 ${groups[b].id} 的占地重叠`,
          { path: `groups.${groups[a].id}` },
        );
      } else if (relation.gap < 1 - EPS) {
        bag.error(
          LayoutDiagnosticCode.GroupGap,
          `组 ${groups[a].id} 与 ${groups[b].id} 间距 ${roundTo(relation.gap, 3)} 格，小于 1`,
          { path: `groups.${groups[a].id}` },
        );
      }
    }
  }

  // I3：墙段角色完整且归属唯一。
  if (groups.some((group) => group.shell) || plan.walls.some((wall) => wall.role !== undefined)) {
    for (const wall of plan.walls) {
      if (!wall.role) {
        bag.error(LayoutDiagnosticCode.WallRoleMissing, `墙段 ${wall.id} 没有围合角色`, { path: `walls.${wall.id}` });
        continue;
      }
      const group = wall.groupId ? groupById.get(wall.groupId) : undefined;
      if (wall.role === "perimeter") {
        if (wall.groupId || wall.roomIds.length > 0) {
          bag.error(LayoutDiagnosticCode.WallRoleConflict, `围墙段 ${wall.id} 不应归属房间或组`, {
            path: `walls.${wall.id}`,
          });
        }
        continue;
      }
      if (!group) {
        bag.error(LayoutDiagnosticCode.WallRoleConflict, `墙段 ${wall.id} 引用了不存在的组`, {
          path: `walls.${wall.id}`,
        });
        continue;
      }
      if (wall.role === "facade" && !group.shell) {
        bag.error(LayoutDiagnosticCode.WallRoleConflict, `墙段 ${wall.id} 标为 facade，但组 ${group.id} 没有外壳`, {
          path: `walls.${wall.id}`,
        });
      }
      if (wall.role === "partition" && wall.roomIds.length < 2) {
        bag.error(LayoutDiagnosticCode.WallRoleConflict, `墙段 ${wall.id} 标为 partition，但只贴着 ${wall.roomIds.length} 个房间`, {
          path: `walls.${wall.id}`,
        });
      }
      if (wall.roomIds.some((roomId) => !group.spaceIds.includes(roomId))) {
        bag.error(LayoutDiagnosticCode.WallRoleConflict, `墙段 ${wall.id} 的归属与组 ${group.id} 的空间不一致`, {
          path: `walls.${wall.id}`,
        });
      }
    }
  }

  // 开口引用完整性。
  for (const opening of openings) {
    if (!knownSpaces.has(opening.a)) {
      bag.error(LayoutDiagnosticCode.OpeningUnknownSpace, `开口 ${opening.id} 引用了不存在的空间 ${opening.a}`, {
        path: `openings.${opening.id}`,
      });
    }
    if (opening.b !== null && !knownSpaces.has(opening.b)) {
      bag.error(LayoutDiagnosticCode.OpeningUnknownSpace, `开口 ${opening.id} 引用了不存在的空间 ${opening.b}`, {
        path: `openings.${opening.id}`,
      });
    }
  }

  // I4 / I5：每个 structure 组必须对外开口，且组内沿开口连通。
  //
  // 多层例外：上层组不对外开口（开洞就是"从楼板走出的通高缺口"），它的"入口"是楼梯。
  // 所以上层的 I4 换成"必须有一部通到本层的楼梯"，连通性也从楼梯落点起算。
  for (const group of groups) {
    if (group.kind !== "structure") continue;
    const level = group.level ?? 0;
    const stair = level > 0 ? plan.stairs?.find((item) => item.toLevel === level) : undefined;
    const entrances = openings.filter((opening) => opening.b === null && group.spaceIds.includes(opening.a));
    if (level > 0) {
      if (!stair) {
        bag.error(LayoutDiagnosticCode.GroupSealed, `组 ${group.id}（第 ${level} 层）没有任何楼梯进入`, {
          path: `groups.${group.id}`,
        });
        continue;
      }
    } else if (entrances.length === 0) {
      bag.error(LayoutDiagnosticCode.GroupSealed, `组 ${group.id} 没有任何对外开口`, { path: `groups.${group.id}` });
    }
    const edges = openings.length > 0
      ? openings
          .filter(
            (opening) =>
              opening.b !== null &&
              group.spaceIds.includes(opening.a) &&
              group.spaceIds.includes(opening.b),
          )
          .map((opening) => [opening.a, opening.b as string] as const)
      : plansDoorsAsEdges(plan, group);
    const stairRoom =
      stair && group.spaceIds.length > 0
        ? plan.rooms.find((room) => {
            if ((room.level ?? 0) !== level) return false;
            const cx = (stair.rect.min.x + stair.rect.max.x) / 2;
            const cz = (stair.rect.min.z + stair.rect.max.z) / 2;
            return cx >= room.min.x && cx <= room.max.x && cz >= room.min.z && cz <= room.max.z;
          })?.id
        : undefined;
    const startId = stairRoom ?? entrances[0]?.a ?? group.spaceIds[0];
    if (!startId) continue;
    const visited = new Set<string>([startId]);
    const queue = [startId];
    while (queue.length > 0) {
      const current = queue.shift() as string;
      for (const [a, b] of edges) {
        const other = a === current ? b : b === current ? a : null;
        if (!other || visited.has(other)) continue;
        visited.add(other);
        queue.push(other);
      }
    }
    for (const spaceId of group.spaceIds) {
      if (!visited.has(spaceId)) {
        bag.error(
          LayoutDiagnosticCode.GroupDisconnected,
          `组 ${group.id} 的空间 ${spaceId} 无法从入口沿开口到达`,
          { path: `groups.${group.id}` },
        );
      }
    }
  }

  // I8：只接受整数格几何。
  for (const group of groups) {
    for (const rect of group.footprint) {
      if (!isGridValue(rect.x, EPS) || !isGridValue(rect.z, EPS) || !isGridValue(rect.w, EPS) || !isGridValue(rect.d, EPS)) {
        bag.error(LayoutDiagnosticCode.NonGridGeometry, `组 ${group.id} 的占地不是整数格`, { path: `groups.${group.id}` });
      }
    }
  }
  if (groups.length > 0) {
    // 切开门洞后，墙段的起点/终点会落在开口边缘（宽度由随机决定），
    // 这类端点与开口 span 对齐即可视为合法；其余端点仍必须是格边界。
    const isOpeningEdge = (wall: LayoutWall, value: number): boolean =>
      openings.some(
        (opening) =>
          opening.wallAxis === wall.axis &&
          Math.abs(opening.coord - wall.coord) < EPS &&
          (Math.abs(opening.span[0] - value) < EPS || Math.abs(opening.span[1] - value) < EPS),
      );
    const endpointOk = (wall: LayoutWall, value: number): boolean =>
      isGridMeters(value, cell, EPS) || isOpeningEdge(wall, value);
    for (const wall of plan.walls) {
      if (!isGridMeters(wall.coord, cell, EPS) || !endpointOk(wall, wall.from) || !endpointOk(wall, wall.to)) {
        bag.error(LayoutDiagnosticCode.NonGridGeometry, `墙段 ${wall.id} 的坐标不在格边界上`, { path: `walls.${wall.id}` });
      }
    }
    for (const opening of openings) {
      // 开口只要求落在格墙线上；沿墙的 span 与门一样由随机宽度决定，不强制对齐格点。
      if (!isGridMeters(opening.coord, cell, EPS)) {
        bag.error(LayoutDiagnosticCode.NonGridGeometry, `开口 ${opening.id} 的墙线不在格边界上`, {
          path: `openings.${opening.id}`,
        });
      }
    }
  }
}

/** 退化路径：没有 openings 时用门当组内边。 */
function plansDoorsAsEdges(plan: LayoutPlan, group: LayoutGroup): Array<readonly [string, string]> {
  return plan.doors
    .filter((door) => group.spaceIds.includes(door.a) && group.spaceIds.includes(door.b))
    .map((door) => [door.a, door.b] as const);
}
