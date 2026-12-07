/**
 * 房间模板：把“内容”与“空间”解耦。
 *
 * 模板只声明相对位置（0..1 归一化）与所需最小格尺寸；落位时用 decor 流抖动，
 * 并做离墙/离门检查。模板永远不会改变房间图，因此换模板不会改变布局摘要。
 */

import { DiagnosticBag, type Diagnostic, type Rng } from "scene-framework";

import type {
  DecorScatterSpec,
  RoomTemplate,
  TemplatePropSpec,
  LayoutRole,
} from "./config.js";
import { LayoutDiagnosticCode } from "./diagnostics.js";
import type { LayoutDoor, LayoutGridRect, LayoutProp, LayoutRoom } from "./plan.js";
import { doorsOfRoom, samplePoint } from "./sampling.js";

export interface PropPlacement {
  readonly props: readonly LayoutProp[];
  readonly diagnostics: readonly Diagnostic[];
}

const DEFAULT_CLEARANCE = 0.35;
const DEFAULT_SCATTER_CLEARANCE = 0.7;

/** 按房间角色与尺寸挑模板；没有可用模板返回 null（不降级到更大模板）。 */
export function pickTemplate(
  templates: readonly RoomTemplate[],
  role: LayoutRole,
  grid: LayoutGridRect,
  rng: Rng,
): RoomTemplate | null {
  const fits = templates.filter((template) => template.size[0] <= grid.w && template.size[1] <= grid.d);
  if (fits.length === 0) return null;
  const roleScoped = fits.filter((template) => !template.roles || template.roles.includes(role));
  return rng.pick(roleScoped.length > 0 ? roleScoped : fits);
}

export function placeTemplateProps(
  room: LayoutRoom,
  template: RoomTemplate,
  doors: readonly LayoutDoor[],
  decor: Rng,
): PropPlacement {
  const bag = new DiagnosticBag();
  if (template.size[0] > room.grid.w || template.size[1] > room.grid.d) {
    bag.warning(
      LayoutDiagnosticCode.TemplateNoFit,
      `模板 ${template.id} 需要 ${template.size[0]}×${template.size[1]} 格，房间 ${room.id} 只有 ${room.grid.w}×${room.grid.d} 格`,
      { path: `rooms.${room.id}` },
    );
    return { props: [], diagnostics: bag.toArray() };
  }

  const roomDoors = doorsOfRoom(room, doors);
  const props: LayoutProp[] = [];
  (template.props ?? []).forEach((spec, index) => {
    const clearance = spec.clearance ?? DEFAULT_CLEARANCE;
    const minX = room.min.x + clearance;
    const maxX = room.max.x - clearance;
    const minZ = room.min.z + clearance;
    const maxZ = room.max.z - clearance;
    if (maxX <= minX || maxZ <= minZ) {
      bag.warning(
        LayoutDiagnosticCode.PropOutsideRoom,
        `房间 ${room.id} 太小，放不下模板 ${template.id} 的第 ${index} 个物件（净空 ${clearance}m）`,
        { path: `rooms.${room.id}` },
      );
      return;
    }

    const jitter = spec.jitter ?? 0;
    const targetX = room.min.x + spec.at[0] * (room.max.x - room.min.x) + (jitter > 0 ? decor.float(-jitter, jitter) : 0);
    const targetZ = room.min.z + spec.at[1] * (room.max.z - room.min.z) + (jitter > 0 ? decor.float(-jitter, jitter) : 0);
    const x = clamp(targetX, minX, maxX);
    const z = clamp(targetZ, minZ, maxZ);

    if (blocksDoor(x, z, roomDoors, spec, clearance)) {
      bag.warning(
        LayoutDiagnosticCode.PropBlocksDoor,
        `模板 ${template.id} 的第 ${index} 个物件落在 ${room.id} 的门洞净空内，已跳过`,
        { path: `rooms.${room.id}` },
      );
      return;
    }

    props.push({
      id: `prop.${room.index}.${index}`,
      roomId: room.id,
      kind: spec.kind,
      position: { x, y: 0, z },
      yaw: spec.yaw ?? 0,
      params: spec.params ?? {},
      ...(spec.collider
        ? {
            collider: {
              size: {
                x: spec.collider.size[0],
                y: spec.collider.size[1],
                z: spec.collider.size[2],
              },
              ...(spec.collider.offset
                ? {
                    offset: {
                      x: spec.collider.offset[0],
                      y: spec.collider.offset[1],
                      z: spec.collider.offset[2],
                    },
                  }
                : {}),
            },
          }
        : {}),
      templateId: template.id,
    });
  });

  return { props, diagnostics: bag.toArray() };
}

/** 无模板房间的散件：种类、位置、朝向全部走 decor 流。 */
export function placeScatterProps(
  rooms: readonly LayoutRoom[],
  spec: DecorScatterSpec | undefined,
  doors: readonly LayoutDoor[],
  decor: Rng,
): PropPlacement {
  const bag = new DiagnosticBag();
  if (!spec) return { props: [], diagnostics: [] };
  if (spec.kinds.length === 0) {
    bag.warning(LayoutDiagnosticCode.ConfigContentInvalid, "decor.kinds 为空，散件不会产出", { path: "decor.kinds" });
    return { props: [], diagnostics: bag.toArray() };
  }

  const props: LayoutProp[] = [];
  for (const room of rooms) {
    const count = decor.int(spec.perRoom.min, spec.perRoom.max);
    for (let index = 0; index < count; index++) {
      const point = samplePoint(room, spec.clearance ?? DEFAULT_SCATTER_CLEARANCE, doors, decor);
      if (!point) {
        bag.warning(
          LayoutDiagnosticCode.AnchorCrowded,
          `房间 ${room.id} 没有足够净空放第 ${index} 个散件（净空 ${spec.clearance ?? DEFAULT_SCATTER_CLEARANCE}m）`,
          { path: `rooms.${room.id}` },
        );
        break;
      }
      props.push({
        id: `decor.${room.index}.${index}`,
        roomId: room.id,
        kind: decor.pick(spec.kinds),
        position: point,
        yaw: decor.float(-Math.PI, Math.PI),
        params: {},
      });
    }
  }

  return { props, diagnostics: bag.toArray() };
}

function blocksDoor(
  x: number,
  z: number,
  doors: readonly LayoutDoor[],
  spec: TemplatePropSpec,
  clearance: number,
): boolean {
  const radius = spec.collider ? Math.max(spec.collider.size[0], spec.collider.size[2]) / 2 : 0.3;
  return doors.some((door) => {
    const dx = x - door.center.x;
    const dz = z - door.center.z;
    return Math.hypot(dx, dz) < door.width / 2 + radius + clearance;
  });
}

function clamp(value: number, min: number, max: number): number {
  return Math.min(max, Math.max(min, value));
}
