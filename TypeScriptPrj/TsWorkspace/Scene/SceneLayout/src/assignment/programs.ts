/**
 * 内容程序分配：给每个房间挑一个 program（`contentPrograms` 表里的一条）。
 *
 * 职责只有"分配 + 预算覆盖"，不含任何语义：框架不知道"卸货厅"是什么，
 * 只知道它 loot=0、densityScale=1.3。语义（骨架、主题、开口型）全在产品侧。
 *
 * 随机路径：`content/program/<room.id>`，一间房一条派生子路径。
 * 因此"某间房换到另一个 program"只影响那一间的内容预算，不挪结构、不挪别房间的点位。
 */
import type { NormalizedContentProgram } from "../config.js";
import type { LayoutRoom, LayoutRoomProgram } from "../plan.js";
import type { RandomScope } from "../random/sceneRandom.js";

export interface ProgramAssignment {
  readonly rooms: readonly LayoutRoom[];
  /** roomId → program；未命中的房间不在表里（沿用全局预算）。 */
  readonly byRoom: ReadonlyMap<string, NormalizedContentProgram>;
}

export function assignContentPrograms(
  rooms: readonly LayoutRoom[],
  programs: readonly NormalizedContentProgram[] | undefined,
  random: RandomScope,
): ProgramAssignment {
  if (!programs || programs.length === 0) {
    return { rooms, byRoom: new Map() };
  }

  const byRoom = new Map<string, NormalizedContentProgram>();
  const lastUsedAt = new Map<string, number>();
  const assigned = rooms.map((room) => {
    const candidates = programs.filter((program) => {
      if (program.roles && !program.roles.includes(room.role)) return false;
      const last = lastUsedAt.get(program.id);
      // minSeparation 按"房间序号间隔"算：中间隔了至少 N 间房才能再用同一个 program。
      if (last !== undefined && room.index - last < program.minSeparation) return false;
      return true;
    });
    if (candidates.length === 0) return room;

    // 钉死角色：声明了 `exclusive` 的 program 若匹配本房间角色，该角色只能用它。
    // `roles` 单独用只是"允许范围"，入口房仍可能抽到主仓，所以语义要求得靠 exclusive。
    const claimed = candidates.filter((program) => program.exclusive && program.roles?.includes(room.role));
    const pool = claimed.length > 0 ? claimed : candidates;

    const rng = random.at(`content/program/${room.id}`);
    const total = pool.reduce((sum, program) => sum + program.weight, 0);
    let cursor = rng.float(0, total);
    let chosen = pool[pool.length - 1];
    for (const program of pool) {
      cursor -= program.weight;
      if (cursor <= 0) {
        chosen = program;
        break;
      }
    }

    byRoom.set(room.id, chosen);
    lastUsedAt.set(chosen.id, room.index);
    return { ...room, contentKey: chosen.id };
  });

  return { rooms: assigned, byRoom };
}

/**
 * 收集每间房的程序标签，给 `LayoutPlan.programs` 用。
 *
 * 只搬运 `id` 与不透明 `data`——语义字段是产品自己塞进 data 的，框架不解释、也不补默认值。
 * 没有任何 program 命中时返回 `undefined`，让退化模式的计划形状保持原样（摘要/形状零漂移）。
 */
export function programLabelsOf(
  programs: readonly NormalizedContentProgram[] | undefined,
  byRoom: ReadonlyMap<string, NormalizedContentProgram>,
): Record<string, LayoutRoomProgram> | undefined {
  if (!programs || programs.length === 0 || byRoom.size === 0) return undefined;
  const labels: Record<string, LayoutRoomProgram> = {};
  for (const [roomId, program] of byRoom) {
    labels[roomId] = program.data ? { id: program.id, data: program.data } : { id: program.id };
  }
  return labels;
}
