/**
 * 计划校验：生成不是“能出东西就算过”，必须逐条满足可玩约束。
 *
 * 覆盖：房间重叠/越界、入口与撤离、门宽与门洞位置、全图连通、房间至少一扇门、
 * 物件与锚点是否真的在房间里。所有结论都是诊断，不抛异常（生成器可以照常返回计划）。
 *
 * 各段不变量注册为有序 `Rule`，由内核 `ValidatorRunner` 按序执行；规则顺序即诊断
 * 产出顺序，不可调换。围合组结构校验（`validateSpaceStructure`）保留独立 bag 签名，
 * 固定在规则列表之后运行。
 */

import { DiagnosticBag, type Diagnostic } from "scene-framework";

import {
  BagDiagnosticPort,
  ContextImpl,
  ValidatorRunner,
  type ContextMap,
  type Rule,
} from "../engine/index.js";
import { LayoutDiagnosticCode } from "../diagnostics.js";
import type { LayoutPlan } from "../plan.js";
import { LAYOUT_EPS, roundTo } from "../util/num.js";
import { inside, sharedOverlap } from "./validate/predicates.js";
import { validateSpaceStructure } from "./validate/structure.js";

const EPS = LAYOUT_EPS;

interface ValidateKeys extends ContextMap {
  plan: LayoutPlan;
}

function roomIndex(plan: LayoutPlan): Map<string, (typeof plan.rooms)[number]> {
  return new Map(plan.rooms.map((room) => [room.id, room]));
}

/** 入口/撤离数量必须各为 1。 */
const entryExitRule: Rule<ValidateKeys> = {
  id: "validate/entry-exit",
  check(ctx, diag) {
    const plan = ctx.get("plan")!;
    const entries = plan.rooms.filter((room) => room.role === "entry");
    const exits = plan.rooms.filter((room) => room.role === "exit");
    if (entries.length !== 1) {
      diag.error(LayoutDiagnosticCode.MissingEntry, `入口房间数量应为 1，实际 ${entries.length}`, { path: "rooms" });
    }
    if (exits.length !== 1) {
      diag.error(LayoutDiagnosticCode.MissingExit, `撤离房间数量应为 1，实际 ${exits.length}`, { path: "rooms" });
    }
  },
};

/** 房间不得越出可用区域（含留白）。 */
const roomBoundsRule: Rule<ValidateKeys> = {
  id: "validate/room-bounds",
  check(ctx, diag) {
    const plan = ctx.get("plan")!;
    for (const room of plan.rooms) {
      const { x, z, w, d } = room.grid;
      if (
        x < plan.config.grid.margin ||
        z < plan.config.grid.margin ||
        x + w > plan.config.grid.width - plan.config.grid.margin ||
        z + d > plan.config.grid.depth - plan.config.grid.margin
      ) {
        diag.error(
          LayoutDiagnosticCode.RoomOutOfBounds,
          `房间 ${room.id} 超出可用区域（留白 ${plan.config.grid.margin} 格）`,
          { path: `rooms.${room.id}` },
        );
      }
    }
  },
};

/** 同层房间不得重叠；不同楼层平面重叠是合法的。 */
const roomOverlapRule: Rule<ValidateKeys> = {
  id: "validate/room-overlap",
  check(ctx, diag) {
    const plan = ctx.get("plan")!;
    const rooms = plan.rooms;
    for (let a = 0; a < rooms.length; a++) {
      for (let b = a + 1; b < rooms.length; b++) {
        const left = rooms[a].grid;
        const right = rooms[b].grid;
        // 不同楼层的房间在平面上本来就该重叠（这是楼，不是平房）。
        if ((rooms[a].level ?? 0) !== (rooms[b].level ?? 0)) continue;
        const overlap =
          left.x < right.x + right.w &&
          right.x < left.x + left.w &&
          left.z < right.z + right.d &&
          right.z < left.z + left.d;
        if (overlap) {
          diag.error(
            LayoutDiagnosticCode.RoomOverlap,
            `房间 ${rooms[a].id} 与 ${rooms[b].id} 重叠`,
            { path: `rooms.${rooms[a].id}` },
          );
        }
      }
    }
  },
};

/** 门引用合法、宽度达标、落在共享墙区间内。 */
const doorValidityRule: Rule<ValidateKeys> = {
  id: "validate/door-validity",
  check(ctx, diag) {
    const plan = ctx.get("plan")!;
    const roomById = roomIndex(plan);
    for (const door of plan.doors) {
      const roomA = roomById.get(door.a);
      const roomB = roomById.get(door.b);
      if (!roomA || !roomB) {
        diag.error(LayoutDiagnosticCode.DoorUnknownRoom, `门 ${door.id} 引用了不存在的房间`, {
          path: `doors.${door.id}`,
        });
        continue;
      }
      if (door.width < plan.config.doors.minWidth - EPS) {
        diag.error(
          LayoutDiagnosticCode.DoorNarrow,
          `门 ${door.id} 宽 ${roundTo(door.width, 3)}m，小于下限 ${plan.config.doors.minWidth}m`,
          { path: `doors.${door.id}` },
        );
      }
      const shared = sharedOverlap(roomA.grid, roomB.grid, door.wallAxis);
      if (!shared) {
        diag.error(LayoutDiagnosticCode.DoorOutsideWall, `门 ${door.id} 的两个房间并不共边`, {
          path: `doors.${door.id}`,
        });
        continue;
      }
      const cell = plan.config.grid.cell;
      const expectedCoord = shared.coordCell * cell;
      if (Math.abs(door.coord - expectedCoord) > 0.05) {
        diag.error(
          LayoutDiagnosticCode.DoorOutsideWall,
          `门 ${door.id} 的墙线坐标 ${roundTo(door.coord, 3)} 与共享边 ${roundTo(expectedCoord, 3)} 不符`,
          { path: `doors.${door.id}` },
        );
      }
      const from = shared.from * cell;
      const to = shared.to * cell;
      if (door.span[0] < from - 0.05 || door.span[1] > to + 0.05) {
        diag.error(
          LayoutDiagnosticCode.DoorOutsideWall,
          `门 ${door.id} 的开口 [${roundTo(door.span[0], 3)}, ${roundTo(door.span[1], 3)}] 超出共享墙 [${roundTo(from, 3)}, ${roundTo(to, 3)}]`,
          { path: `doors.${door.id}` },
        );
      }
    }
  },
};

/** 全局连通性：退化模式从入口沿门 BFS；围合组模式由开放场地承担连通（跳过）。 */
const connectivityRule: Rule<ValidateKeys> = {
  id: "validate/connectivity",
  check(ctx, diag) {
    const plan = ctx.get("plan")!;
    const start = plan.rooms.find((room) => room.role === "entry");
    // 有围合组时，组间没有门，连通性改为由开放场地承担；
    // 继续用“门”做全局 BFS 会把合法的簇群布局误判为断开。
    const structureMode = (plan.groups?.length ?? 0) > 0 || (plan.openings?.length ?? 0) > 0;
    if (!start || structureMode) return;

    const visited = new Set<string>([start.id]);
    const queue: string[] = [start.id];
    while (queue.length > 0) {
      const current = queue.shift() as string;
      for (const door of plan.doors) {
        if (door.a !== current && door.b !== current) continue;
        const other = door.a === current ? door.b : door.a;
        if (visited.has(other)) continue;
        visited.add(other);
        queue.push(other);
      }
    }
    for (const room of plan.rooms) {
      if (!visited.has(room.id)) {
        diag.error(
          LayoutDiagnosticCode.Disconnected,
          `房间 ${room.id} 无法从入口 ${start.id} 到达`,
          { path: `rooms.${room.id}` },
        );
      }
    }
  },
};

/** 多房间时每间至少一扇门（warning）。 */
const roomNoDoorRule: Rule<ValidateKeys> = {
  id: "validate/room-no-door",
  check(ctx, diag) {
    const plan = ctx.get("plan")!;
    for (const room of plan.rooms) {
      if (plan.rooms.length > 1 && room.doorIds.length === 0) {
        diag.warning(LayoutDiagnosticCode.RoomNoDoor, `房间 ${room.id} 没有门`, { path: `rooms.${room.id}` });
      }
    }
  },
};

/** 物件必须落在所属房间内。 */
const propInsideRule: Rule<ValidateKeys> = {
  id: "validate/prop-inside",
  check(ctx, diag) {
    const plan = ctx.get("plan")!;
    const roomById = roomIndex(plan);
    for (const prop of plan.props) {
      const room = roomById.get(prop.roomId);
      if (!room) {
        diag.error(LayoutDiagnosticCode.PropOutsideRoom, `物件 ${prop.id} 引用了不存在的房间`, {
          path: `props.${prop.id}`,
        });
        continue;
      }
      if (!inside(prop.position, room.min, room.max)) {
        diag.error(LayoutDiagnosticCode.PropOutsideRoom, `物件 ${prop.id} 落在房间 ${room.id} 之外`, {
          path: `props.${prop.id}`,
        });
      }
    }
  },
};

/** 锚点必须落在所属房间内；大门模式下 entry/exit 锚点豁免。 */
const anchorInsideRule: Rule<ValidateKeys> = {
  id: "validate/anchor-inside",
  check(ctx, diag) {
    const plan = ctx.get("plan")!;
    const roomById = roomIndex(plan);
    const gateAnchors = plan.config.zone?.anchors === "gates";
    for (const anchor of plan.anchors) {
      if (gateAnchors && (anchor.kind === "entry" || anchor.kind === "exit")) continue;
      const room = roomById.get(anchor.roomId);
      if (!room) {
        diag.error(LayoutDiagnosticCode.AnchorOutOfRoom, `锚点 ${anchor.id} 引用了不存在的房间`, {
          path: `anchors.${anchor.id}`,
        });
        continue;
      }
      if (!inside(anchor.position, room.min, room.max)) {
        diag.error(LayoutDiagnosticCode.AnchorOutOfRoom, `锚点 ${anchor.id} 落在房间 ${room.id} 之外`, {
          path: `anchors.${anchor.id}`,
        });
      }
    }
  },
};

/** 墙段区间与厚度/高度合法。 */
const wallValidRule: Rule<ValidateKeys> = {
  id: "validate/wall-valid",
  check(ctx, diag) {
    const plan = ctx.get("plan")!;
    for (const wall of plan.walls) {
      if (!(wall.to > wall.from)) {
        diag.error(LayoutDiagnosticCode.WallInvalid, `墙段 ${wall.id} 的区间为空`, { path: `walls.${wall.id}` });
      }
      if (!(wall.thickness > 0) || !(wall.height > 0)) {
        diag.error(LayoutDiagnosticCode.WallInvalid, `墙段 ${wall.id} 的厚度/高度非法`, { path: `walls.${wall.id}` });
      }
    }
  },
};

/** 规则执行顺序 = 诊断产出顺序，与拆分前逐段对应。 */
const VALIDATE_RULES: readonly Rule<ValidateKeys>[] = [
  entryExitRule,
  roomBoundsRule,
  roomOverlapRule,
  doorValidityRule,
  connectivityRule,
  roomNoDoorRule,
  propInsideRule,
  anchorInsideRule,
  wallValidRule,
];

export function validateLayout(plan: LayoutPlan): Diagnostic[] {
  const bag = new DiagnosticBag();

  if (plan.rooms.length === 0) {
    bag.error(LayoutDiagnosticCode.PlanEmpty, "计划没有任何房间", { path: "rooms" });
    return bag.toArray();
  }

  const port = new BagDiagnosticPort(bag);
  const ctx = new ContextImpl<ValidateKeys>(port, undefined);
  ctx.set("plan", plan);

  const runner = new ValidatorRunner<ValidateKeys>();
  for (const rule of VALIDATE_RULES) runner.add(rule);
  runner.run(ctx, port);

  validateSpaceStructure(plan, bag);

  return bag.toArray();
}
