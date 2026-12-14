/**
 * 房间角色归属纯解析器：不生长、不落位、不消费随机。
 *
 * 角色优先级固定为 入口(entry) → 撤离(exit) → 主组(main) / 支组(branch)；
 * 上层房间（level > 0）原样保留。规则与归属判定集中在此，编排入口只传入角色上下文。
 */

import type { LayoutRole } from "../../config.js";
import type { LayoutRoom } from "../../plan.js";

/** 角色归属判定上下文：入口/撤离房 id 与各自所属组 id。 */
export interface RoleContext {
  readonly entryId?: string;
  readonly exitId?: string;
  readonly entryGroupId?: string;
  readonly exitGroupId?: string;
}

/** 兜底角色：既非入口也非撤离时，按所属组区分主组/支组。 */
function fallbackRole(room: LayoutRoom, ctx: RoleContext): LayoutRole {
  const inMain = room.groupId === ctx.entryGroupId || room.groupId === ctx.exitGroupId;
  return inMain ? "main" : "branch";
}

/**
 * 解析房间角色：上层房间原样保留；首层按 入口 → 撤离 → 主组/支组 优先级归属。
 * 纯函数；判定结果逐位等价于原内联映射链。
 */
export function resolveRoomRoles(rooms: readonly LayoutRoom[], ctx: RoleContext): LayoutRoom[] {
  return rooms.map((room) => {
    if (room.level !== undefined && room.level > 0) return room;
    if (room.id === ctx.entryId) return { ...room, role: "entry", tags: ["entry"] };
    if (room.id === ctx.exitId) return { ...room, role: "exit", tags: ["exit"] };
    const role = fallbackRole(room, ctx);
    return { ...room, role, tags: [role] };
  });
}
