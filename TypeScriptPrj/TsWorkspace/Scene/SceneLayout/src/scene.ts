/**
 * 计划 → SceneDecl 桥。
 *
 * 这是布局进入渲染管线的最小接缝：房间出地板节点，墙段出带碰撞的墙节点，门出洞口节点，
 * 物件与锚点原样映射。kind 全部可配置，默认值只是占位词表，不绑定任何产品素材。
 *
 * 产物可以直接交给 scene-framework 的 planScene()，与现有 ScenePlan 消费链一致。
 */

import type { AnchorDecl, NodeDecl, SceneDecl, TransformDecl } from "scene-framework";

import type { LayoutAnchorKind, LayoutPlan } from "./plan.js";

export interface LayoutSceneOptions {
  id?: string;
  version?: number;
  floorKind?: string;
  wallKind?: string;
  doorKind?: string;
  /** 锚点 kind 的映射；缺省用 playerStart / extraction / loot / spawn。 */
  anchorKinds?: Partial<Record<LayoutAnchorKind, string>>;
  includeProps?: boolean;
  includeWalls?: boolean;
  includeFloors?: boolean;
}

const DEFAULT_ANCHOR_KINDS: Record<LayoutAnchorKind, string> = {
  entry: "playerStart",
  exit: "extraction",
  loot: "loot",
  spawn: "spawn",
};

export function layoutToSceneDecl(plan: LayoutPlan, options: LayoutSceneOptions = {}): SceneDecl {
  const matrix: Record<string, TransformDecl> = {};
  const locs: Record<string, { at: string }> = {};
  const nodes: NodeDecl[] = [];
  const anchors: AnchorDecl[] = [];

  const place = (loc: string, x: number, y: number, z: number, yaw = 0): string => {
    const key = `m.${loc}`;
    matrix[key] = { pos: [x, y, z], rot: [0, yaw, 0] };
    locs[loc] = { at: key };
    return loc;
  };

  if (options.includeFloors !== false) {
    for (const room of plan.rooms) {
      const loc = place(`floor.${room.index}`, room.center.x, room.center.y, room.center.z);
      nodes.push({
        id: `floor.${room.index}`,
        loc,
        kind: options.floorKind ?? "layout.floor",
        params: {
          width: room.max.x - room.min.x,
          depth: room.max.z - room.min.z,
          roomId: room.id,
          role: room.role,
        },
        tags: ["layout", "floor", room.role],
      });
    }
  }

  // 场地表面分区：通道/室内/边角各自的地面材质与脚步声，渲染侧按节点叠铺贴地平面。
  for (const region of plan.zone?.surfaces ?? []) {
    const cx = (region.rect.min.x + region.rect.max.x) / 2;
    const cz = (region.rect.min.z + region.rect.max.z) / 2;
    const loc = place(`surface.${region.id}`, cx, 0, cz);
    nodes.push({
      id: `surface.${region.id}`,
      loc,
      kind: "layout.surface",
      params: {
        surface: region.surface,
        width: region.rect.max.x - region.rect.min.x,
        depth: region.rect.max.z - region.rect.min.z,
        centerX: cx,
        centerZ: cz,
        ...(region.params ?? {}),
      },
      tags: ["layout", "surface"],
    });
  }

  if (options.includeWalls !== false) {
    for (const wall of plan.walls) {
      const loc = place(`wall.${wall.index}`, wall.center.x, wall.center.y, wall.center.z);
      const length = wall.to - wall.from;
      nodes.push({
        id: `wall.${wall.index}`,
        loc,
        kind: options.wallKind ?? "layout.wall",
        params: {
          length,
          thickness: wall.thickness,
          height: wall.height,
          axis: wall.axis,
          coord: wall.coord,
          roomIds: wall.roomIds,
        },
        collider: {
          size:
            wall.axis === "x"
              ? [length, wall.height, wall.thickness]
              : [wall.thickness, wall.height, length],
        },
        tags: ["layout", "wall"],
      });
    }
  }

  for (const door of plan.doors) {
    const loc = place(`door.${door.index}`, door.center.x, door.center.y, door.center.z);
    nodes.push({
      id: `door.${door.index}`,
      loc,
      kind: options.doorKind ?? "layout.door",
      params: {
        width: door.width,
        wallAxis: door.wallAxis,
        coord: door.coord,
        a: door.a,
        b: door.b,
      },
      tags: ["layout", "door", "no-collider"],
    });
  }

  if (options.includeProps !== false) {
    plan.props.forEach((prop, index) => {
      const loc = place(`prop.${index}`, prop.position.x, prop.position.y, prop.position.z, prop.yaw);
      nodes.push({
        id: `prop.${index}`,
        loc,
        kind: prop.kind,
        params: {
          ...prop.params,
          roomId: prop.roomId,
          // 朝向写进矩阵的同时也留在 params 里：消费端按 params 建几何时不必再解矩阵。
          yaw: prop.yaw,
          ...(prop.templateId ? { templateId: prop.templateId } : {}),
          ...(prop.assetId ? { assetId: prop.assetId } : {}),
          ...(prop.archetypeId ? { archetypeId: prop.archetypeId } : {}),
        },
        ...(prop.collider
          ? {
              collider: {
                size: [prop.collider.size.x, prop.collider.size.y, prop.collider.size.z] as const,
                ...(prop.collider.offset
                  ? {
                      offset: [
                        prop.collider.offset.x,
                        prop.collider.offset.y,
                        prop.collider.offset.z,
                      ] as const,
                    }
                  : {}),
              },
            }
          : {}),
        tags: ["layout", "prop"],
      });
    });
  }

  for (const anchor of plan.anchors) {
    const kind = options.anchorKinds?.[anchor.kind] ?? DEFAULT_ANCHOR_KINDS[anchor.kind];
    const loc = place(`anchor.${anchor.id}`, anchor.position.x, anchor.position.y, anchor.position.z, anchor.yaw);
    anchors.push({
      id: anchor.id,
      loc,
      kind,
      params: { ...anchor.params, roomId: anchor.roomId },
      tags: ["layout", anchor.kind],
    });
  }

  return {
    id: options.id ?? "scene.layout",
    version: options.version ?? 1,
    matrix,
    locs,
    nodes,
    anchors,
  };
}
