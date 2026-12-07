/**
 * LayoutPlan → BridgeLayoutSnapshot 投影适配器。
 *
 * SceneLayout 是独立纯核心包，SceneBake 不反向依赖它。这里用结构化鸭子类型把
 * 上游 LayoutPlan 的字段逐段抄成桥接快照：只要上游字段名/形状不变，无需改本文件；
 * 上游改名时只在这一处收敛。
 *
 * 投影只做字段搬运与单位确认（布局内部已是米），不做几何推导、不产生新随机。
 */

import type {
  BridgeAnchor,
  BridgeDoor,
  BridgeLayoutSnapshot,
  BridgeProp,
  BridgeRect,
  BridgeRoom,
  BridgeRole,
  BridgeVec3,
  BridgeWall,
} from "./types.js";

/** 上游 LayoutPlan 的结构化约束（与 SceneLayout/plan.ts 对齐，不 import 该包）。 */
export interface LayoutPlanLike {
  readonly seed: string;
  readonly grid: { readonly cell: number; readonly width: number; readonly depth: number };
  readonly rooms: readonly LayoutRoomLike[];
  readonly walls: readonly LayoutWallLike[];
  readonly doors: readonly LayoutDoorLike[];
  readonly props: readonly LayoutPropLike[];
  readonly anchors: readonly LayoutAnchorLike[];
}

interface LayoutRoomLike {
  readonly id: string;
  readonly index: number;
  readonly role: BridgeRole;
  readonly min: { readonly x: number; readonly z: number };
  readonly max: { readonly x: number; readonly z: number };
  readonly center: BridgeVec3;
  readonly tags?: readonly string[];
}

interface LayoutWallLike {
  readonly id: string;
  readonly index: number;
  readonly axis: "x" | "z";
  readonly coord: number;
  readonly from: number;
  readonly to: number;
  readonly thickness: number;
  readonly height: number;
  readonly center: BridgeVec3;
  readonly roomIds: readonly string[];
}

interface LayoutDoorLike {
  readonly id: string;
  readonly index: number;
  readonly wallAxis: "x" | "z";
  readonly coord: number;
  readonly center: BridgeVec3;
  readonly width: number;
}

interface LayoutPropLike {
  readonly id: string;
  readonly roomId: string;
  readonly kind: string;
  readonly position: BridgeVec3;
  readonly yaw: number;
  readonly params: Readonly<Record<string, unknown>>;
  readonly collider?: { readonly size: readonly [number, number, number] };
  readonly footprint?: readonly [number, number];
}

interface LayoutAnchorLike {
  readonly id: string;
  readonly kind: "entry" | "exit" | "loot" | "spawn";
  readonly roomId: string;
  readonly position: BridgeVec3;
  readonly yaw: number;
  readonly params: Readonly<Record<string, unknown>>;
}

function rectOf(room: LayoutRoomLike): BridgeRect {
  return { minX: room.min.x, minZ: room.min.z, maxX: room.max.x, maxZ: room.max.z };
}

/** 把上游 LayoutPlan 投影成桥接快照。 */
export function snapshotFromLayout(plan: LayoutPlanLike): BridgeLayoutSnapshot {
  const rooms: BridgeRoom[] = plan.rooms.map((room) => ({
    id: room.id,
    index: room.index,
    role: room.role,
    rect: rectOf(room),
    center: { ...room.center },
    tags: room.tags ?? [],
  }));

  const walls: BridgeWall[] = plan.walls.map((wall) => ({
    id: wall.id,
    index: wall.index,
    axis: wall.axis,
    coord: wall.coord,
    from: wall.from,
    to: wall.to,
    thickness: wall.thickness,
    height: wall.height,
    center: { ...wall.center },
    roomIds: [...wall.roomIds],
  }));

  const doors: BridgeDoor[] = plan.doors.map((door) => ({
    id: door.id,
    index: door.index,
    wallAxis: door.wallAxis,
    coord: door.coord,
    center: { ...door.center },
    width: door.width,
  }));

  const props: BridgeProp[] = plan.props.map((prop) => ({
    id: prop.id,
    roomId: prop.roomId,
    kind: prop.kind,
    position: { ...prop.position },
    yaw: prop.yaw,
    params: { ...prop.params },
    ...(prop.collider ? { collider: { size: [...prop.collider.size] as [number, number, number] } } : {}),
    ...(prop.footprint ? { footprint: [...prop.footprint] as [number, number] } : {}),
  }));

  const anchors: BridgeAnchor[] = plan.anchors.map((anchor) => ({
    id: anchor.id,
    kind: anchor.kind,
    roomId: anchor.roomId,
    position: { ...anchor.position },
    yaw: anchor.yaw,
    params: { ...anchor.params },
  }));

  return {
    seed: plan.seed,
    grid: { ...plan.grid },
    rooms,
    walls,
    doors,
    props,
    anchors,
  };
}
