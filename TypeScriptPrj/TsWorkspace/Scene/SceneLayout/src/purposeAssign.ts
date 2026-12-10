/**
 * 用途分配：给每个房间挑一条 `purposes` 表里的用途身份。
 *
 * 与 `programs.ts` 同构的两层分工：
 * - 框架只做"按角色/权重/亲和/间隔挑一条"，不解释用途语义；
 * - 相邻房间可按 `pairedWith` 继承配套用途（办公室配小会议室、车间配仓储角），
 *   避免同一张图里用途毫无关联地混杂。
 *
 * 随机路径：`content/purpose/<room.id>`，一间房一条派生子路径。
 * 因此"某间房换到另一个用途"只影响那一间的身份与选件约束，不挪结构、不挪别房间的点位。
 * 未配置 `purposes` 时返回恒等结果（byRoom 为空），布局逐位一致。
 */

import type { NormalizedPurpose, PurposeSpec } from "./purpose.js";
import type { LayoutRoom } from "./plan.js";
import type { LayoutRole } from "./config.js";
import type { RandomScope } from "./random/sceneRandom.js";
import { purposesForRole, purposeRoleAffinity } from "./purpose.js";

export interface PurposeAssignment {
  /** 带 purposeId 的房间（未命中时原样返回）。 */
  readonly rooms: readonly LayoutRoom[];
  /** roomId → 用途规格；未命中的房间不在表里。 */
  readonly byRoom: ReadonlyMap<string, NormalizedPurpose>;
}

/**
 * 分配用途。
 *
 * @param rooms 房间列表（顺序即生长顺序，间隔/相邻继承都按此序）。
 * @param purposes 用途表；缺省或为空时返回恒等结果。
 * @param random 随机流。
 * @param neighbors 相邻房间 id 表：roomId → 相邻 roomId 列表；用于配套用途继承。
 */
export function assignPurposes(
  rooms: readonly LayoutRoom[],
  purposes: readonly NormalizedPurpose[] | undefined,
  random: RandomScope,
  neighbors?: ReadonlyMap<string, readonly string[]>,
): PurposeAssignment {
  if (!purposes || purposes.length === 0) {
    return { rooms, byRoom: new Map() };
  }

  const byRoom = new Map<string, NormalizedPurpose>();
  const lastUsedAt = new Map<string, number>();
  const assigned: LayoutRoom[] = rooms.map((room) => {
    const candidates = purposesForRole(purposes, room.role, lastUsedAt, room.index);
    if (candidates.length === 0) return room;

    // 相邻配套：先看邻间已分配的用途是否与本用途配套，命中则抬高该用途权重。
    const neighborPurposes = neighborPurposeIds(room.id, neighbors, byRoom);
    const scored = candidates.map((purpose) => ({
      purpose,
      score:
        Math.max(0, purpose.weight) *
        purposeRoleAffinity(purpose, room.role) *
        (neighborPurposes.some((id) => purpose.pairedWith.includes(id)) ? PAIRED_BOOST : 1),
    }));

    const rng = random.at(`content/purpose/${room.id}`);
    const total = scored.reduce((sum, entry) => sum + Math.max(0, entry.score), 0);
    let chosen: NormalizedPurpose | undefined;
    if (total <= 0) {
      chosen = candidates[rng.int(0, candidates.length - 1)];
    } else {
      let cursor = rng.next() * total;
      for (const entry of scored) {
        cursor -= Math.max(0, entry.score);
        if (cursor <= 0) {
          chosen = entry.purpose;
          break;
        }
      }
      chosen = chosen ?? scored[scored.length - 1]!.purpose;
    }

    byRoom.set(room.id, chosen);
    lastUsedAt.set(chosen.id, room.index);
    return { ...room, purposeId: chosen.id };
  });

  return { rooms: assigned, byRoom };
}

/** 配套相邻的权重倍率：邻间用途在本用途的 pairedWith 清单内时抬高。 */
const PAIRED_BOOST = 1.6;

/** 取相邻房间已分配的用途 id（未分配的邻间跳过）。 */
function neighborPurposeIds(
  roomId: string,
  neighbors: ReadonlyMap<string, readonly string[]> | undefined,
  byRoom: ReadonlyMap<string, NormalizedPurpose>,
): readonly string[] {
  if (!neighbors) return [];
  const result: string[] = [];
  for (const otherId of neighbors.get(roomId) ?? []) {
    const purpose = byRoom.get(otherId);
    if (purpose && !result.includes(purpose.id)) result.push(purpose.id);
  }
  return result;
}

/** 用途 id → 规格索引；供选件/骨架层按房间用途取约束。 */
export function purposeIndex(
  purposes: readonly NormalizedPurpose[] | undefined,
): ReadonlyMap<string, NormalizedPurpose> {
  const index = new Map<string, NormalizedPurpose>();
  for (const purpose of purposes ?? []) index.set(purpose.id, purpose);
  return index;
}

/** 供配置归一化复用：把产品侧 PurposeSpec[] 折成 NormalizedPurpose[] 的轻引用。 */
export type { PurposeSpec };
export type { LayoutRole };
