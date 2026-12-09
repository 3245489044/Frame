/**
 * 计划 → SceneDecl 桥。
 *
 * 这是布局进入渲染管线的最小接缝：房间出地板节点，墙段出带碰撞的墙节点，门出洞口节点，
 * 物件与锚点原样映射。kind 全部可配置，默认值只是占位词表，不绑定任何产品素材。
 *
 * 产物可以直接交给 scene-framework 的 planScene()，与现有 ScenePlan 消费链一致。
 */

import type { AnchorDecl, NodeDecl, SceneDecl, TransformDecl } from "scene-framework";

import type { LayoutAnchorKind, LayoutGroup, LayoutPlan } from "./plan.js";
import { shellTop } from "./shell.js";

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
  /**
   * 是否输出**建筑结构**节点：`layout.group`（围合组 + 外壳规格）、`layout.shell`（屋顶/女儿墙）、
   * `layout.opening`（立面开口）、`layout.gate`（场地大门）。
   *
   * 默认输出——"整体是一栋建筑"这件事应该由布局层声明，而不是让每个产品自己从 layout 反推。
   * 这些节点都**不带碰撞**：壳体挡人是产品的事（它知道墙要多厚、屋顶要不要走人）。
   */
  includeStructure?: boolean;
  /** 结构节点的 kind 覆盖；缺省 layout.group / layout.shell / layout.opening / layout.gate。 */
  groupKind?: string;
  shellKind?: string;
  openingKind?: string;
  gateKind?: string;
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
      // 房间分到的 program（骨架/主题/天花开间档）跟着地板节点走：渲染侧按房间建几何时，
      // 拿到的就只是这一间房的标签，不用再去查产品的表、也不用猜 roomId 的映射。
      const program = plan.programs?.[room.id];
      nodes.push({
        id: `floor.${room.index}`,
        loc,
        kind: options.floorKind ?? "layout.floor",
        params: {
          width: room.max.x - room.min.x,
          depth: room.max.z - room.min.z,
          roomId: room.id,
          role: room.role,
          ...(room.contentKey ? { contentKey: room.contentKey } : {}),
          ...(program ? { programId: program.id } : {}),
          ...(program?.data ? { program: program.data } : {}),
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

  // ── 建筑结构：组 / 外壳 / 开口 / 大门 ───────────────────────
  //
  // 这些节点的职责是**声明**，不是几何：告诉渲染侧"这栋楼由哪几块空间并成、外壳多高、
  // 屋顶是平是坡、女儿墙多厚、哪条边开着 6 米宽的卸货口"。墙段节点只给墙体本身；
  // 屋顶、女儿墙、洞口收边这些都没有对应墙段，只能由结构节点表达。
  if (options.includeStructure !== false) {
    const cell = plan.grid.cell;
    for (const group of plan.groups ?? []) {
      const center = groupCenterWorld(group, cell);
      const loc = place(`group.${group.id}`, center.x, 0, center.z);
      nodes.push({
        id: `group.${group.id}`,
        loc,
        kind: options.groupKind ?? "layout.group",
        params: {
          groupKind: group.kind,
          spaceIds: group.spaceIds,
          cell,
          footprint: group.footprint.map((rect) => ({
            x: rect.x * cell,
            z: rect.z * cell,
            w: rect.w * cell,
            d: rect.d * cell,
          })),
          ...(group.shell ? { shellHeight: group.shell.height, profileKey: group.shell.profileKey } : {}),
        },
        tags: ["layout", "group", group.kind],
      });

      if (!group.shell) continue;
      const shell = group.shell;
      // 外壳顶面：同一组立面墙顶齐平后再抬 `height`；没有立面墙时退回"外壳高度"本身。
      const top = shellTopOf(plan, group, shell.height);
      const shellLoc = place(`shell.${group.id}`, center.x, top, center.z);
      nodes.push({
        id: `shell.${group.id}`,
        loc: shellLoc,
        kind: options.shellKind ?? "layout.shell",
        params: {
          groupId: group.id,
          height: shell.height,
          top,
          profileKey: shell.profileKey,
          roof: { style: shell.roof.style, rise: shell.roof.rise, parapet: shell.roof.parapet },
          openingIds: shell.openingIds,
          cell,
          footprint: group.footprint.map((rect) => ({
            x: rect.x * cell,
            z: rect.z * cell,
            w: rect.w * cell,
            d: rect.d * cell,
          })),
        },
        tags: ["layout", "shell", shell.roof.style],
      });
    }

    for (const opening of plan.openings ?? []) {
      const mid = (opening.span[0] + opening.span[1]) / 2;
      const loc =
        opening.wallAxis === "x"
          ? place(`opening.${opening.index}`, mid, 0, opening.coord)
          : place(`opening.${opening.index}`, opening.coord, 0, mid);
      nodes.push({
        id: `opening.${opening.index}`,
        loc,
        kind: options.openingKind ?? "layout.opening",
        params: {
          a: opening.a,
          b: opening.b,
          wallAxis: opening.wallAxis,
          coord: opening.coord,
          span: opening.span,
          width: opening.width,
          ...(opening.height !== undefined ? { height: opening.height } : {}),
          profileKey: opening.profileKey,
        },
        tags: ["layout", "opening", opening.profileKey, "no-collider"],
      });
    }

    for (const gate of plan.zone?.gates ?? []) {
      const loc = place(`gate.${gate.id}`, gate.center.x, 0, gate.center.z);
      nodes.push({
        id: `gate.${gate.id}`,
        loc,
        kind: options.gateKind ?? "layout.gate",
        params: { side: gate.side, width: gate.width, centerX: gate.center.x, centerZ: gate.center.z },
        tags: ["layout", "gate", gate.side, "no-collider"],
      });
    }
  }

  for (const anchor of plan.anchors) {    const kind = options.anchorKinds?.[anchor.kind] ?? DEFAULT_ANCHOR_KINDS[anchor.kind];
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

/** 组并集的外接中心（世界坐标）；用来给组/外壳节点落点，几何本身看 footprint。 */
function groupCenterWorld(group: LayoutGroup, cell: number): { x: number; z: number } {
  if (group.footprint.length === 0) return { x: 0, z: 0 };
  let minX = Infinity;
  let minZ = Infinity;
  let maxX = -Infinity;
  let maxZ = -Infinity;
  for (const rect of group.footprint) {
    minX = Math.min(minX, rect.x * cell);
    minZ = Math.min(minZ, rect.z * cell);
    maxX = Math.max(maxX, (rect.x + rect.w) * cell);
    maxZ = Math.max(maxZ, (rect.z + rect.d) * cell);
  }
  return { x: (minX + maxX) / 2, z: (minZ + maxZ) / 2 };
}

/**
 * 外壳顶面与屋顶板片统一在 `shell.ts`：声明节点和出壳几何必须同一口径，
 * 否则"节点写着 9 米、屋顶画在 6 米"这种账，只有在截图里才看得出来。
 */
function shellTopOf(plan: LayoutPlan, group: LayoutGroup, shellHeight: number): number {
  return shellTop(plan, group, shellHeight);
}
