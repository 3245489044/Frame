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
   * 是否输出**建筑结构**声明：一栋楼一个 `layout.group` 节点（并集、外壳规格、通向室外的开口），
   * 外加 `layout.gateSlot`（场地大门槽位）。默认输出——"整体是一栋建筑"该由布局层声明，
   * 而不是让每个产品自己从 layout 反推。结构节点**都不带碰撞**：壳体挡人是产品的事。
   */
  includeStructure?: boolean;
  /** 结构节点的 kind 覆盖；缺省 layout.group / layout.gateSlot。 */
  groupKind?: string;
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
      const purposeId = plan.purposes?.[room.id];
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
          ...(purposeId ? { purposeId } : {}),
          ...(room.level !== undefined ? { level: room.level } : {}),
          ...(room.baseY !== undefined && room.baseY > 0 ? { baseY: room.baseY } : {}),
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
        // 跨坡的区域必须声明 drape：渲染侧据此按地面格细分，而不是摊一张平板。
        ...(region.drape ? { drape: true } : {}),
        ...(region.params ?? {}),
      },
      tags: ["layout", "surface"],
    });
  }

  if (options.includeWalls !== false) {
    for (const wall of plan.walls) {
      // 用 `wall.id` 而不是 `wall.index` 做节点/log 键：多楼层里 index 逐层从 0 起，会撞名。
      // 单层时 `wall.id` 就是 `wall.<index>`，与旧声明逐字相同。
      const loc = place(wall.id, wall.center.x, wall.center.y, wall.center.z);
      const length = wall.to - wall.from;
      nodes.push({
        id: wall.id,
        loc,
        kind: options.wallKind ?? "layout.wall",
        params: {
          length,
          thickness: wall.thickness,
          height: wall.height,
          axis: wall.axis,
          coord: wall.coord,
          roomIds: wall.roomIds,
          ...(wall.level !== undefined ? { level: wall.level } : {}),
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
    const loc = place(door.id, door.center.x, door.center.y, door.center.z);
    nodes.push({
      id: door.id,
      loc,
      kind: options.doorKind ?? "layout.door",
      params: {
        width: door.width,
        wallAxis: door.wallAxis,
        coord: door.coord,
        a: door.a,
        b: door.b,
        ...(door.level !== undefined ? { level: door.level } : {}),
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

  // ── 建筑结构：一栋楼一个节点 ─────────────────────────────
  //
  // 这里的节点是**声明**，不是几何：告诉渲染侧"这栋楼由哪几块空间并成、外壳多高、屋顶是平是坡、
  // 女儿墙多厚、哪些开口通向室外"。墙段节点只描述墙体本身；屋顶、女儿墙、洞口收边没有对应墙段，
  // 只能由结构声明表达——这就是过去每个产品各算一遍的那部分。
  //
  // 刻意**一栋楼一个 `layout.group` 节点**，不拆成 shell / opening 独立节点：
  // 产品侧已有同语义的 `layout.shell` / `layout.opening`（`withCompoundShell` 的 extras），
  // 再拆一层会出现两套同类节点、渲染器可能建两遍。声明粒度 = 建筑粒度，数据全部挂在这个节点上。
  if (options.includeStructure !== false) {
    const cell = plan.grid.cell;
    const openings = plan.openings ?? [];
    for (const group of plan.groups ?? []) {
      const footprint = group.footprint.map((rect) => ({
        x: rect.x * cell,
        z: rect.z * cell,
        w: rect.w * cell,
        d: rect.d * cell,
      }));
      // 开口按"a 侧房间属于哪个组"归拢；跨组的开口（组间通道）不进单栋声明。
      const groupOpenings = openings
        .filter((opening) => plan.rooms.find((room) => room.id === opening.a)?.groupId === group.id)
        .map((opening) => ({
          index: opening.index,
          a: opening.a,
          b: opening.b,
          wallAxis: opening.wallAxis,
          coord: opening.coord,
          span: opening.span,
          width: opening.width,
          ...(opening.height !== undefined ? { height: opening.height } : {}),
          profileKey: opening.profileKey,
        }));
      const shell = group.shell;
      const top = shell ? shellTop(plan, group, shell.height) : undefined;
      const center = groupCenterWorld(group, cell);
      const loc = place(`group.${group.id}`, center.x, shell && top !== undefined ? top : 0, center.z);
      nodes.push({
        id: `group.${group.id}`,
        loc,
        kind: options.groupKind ?? "layout.group",
        params: {
          groupKind: group.kind,
          spaceIds: group.spaceIds,
          cell,
          footprint,
          openings: groupOpenings,
          ...(shell && top !== undefined
            ? {
                shell: {
                  height: shell.height,
                  top,
                  profileKey: shell.profileKey,
                  roof: { style: shell.roof.style, rise: shell.roof.rise, parapet: shell.roof.parapet },
                  openingIds: shell.openingIds,
                },
              }
            : {}),
          ...(group.level !== undefined
            ? {
                level: group.level,
                baseY: group.baseY ?? 0,
                floors: plan.floors?.length ?? 1,
                floorHeight: plan.floors?.[0]?.height,
              }
            : {}),
        },
        tags: ["layout", "group", group.kind, ...(shell ? ["shell"] : [])],
      });
    }

    // 场地大门是"槽位"而不是成品门扇：门扇厚度/血量/有无碰撞是产品决定，
    // 所以这里用 `layout.gateSlot`，和产品建出来的 `layout.gate` 分开，避免计数翻倍。
    for (const gate of plan.zone?.gates ?? []) {
      const loc = place(`gateSlot.${gate.id}`, gate.center.x, 0, gate.center.z);
      nodes.push({
        id: `gateSlot.${gate.id}`,
        loc,
        kind: options.gateKind ?? "layout.gateSlot",
        params: { side: gate.side, width: gate.width, centerX: gate.center.x, centerZ: gate.center.z },
        tags: ["layout", "gateSlot", gate.side, "no-collider"],
      });
    }

    // 层间楼梯：楼梯井矩形 + 起止标高，渲染侧据此在楼板上开洞、摆梯段。
    for (const stair of plan.stairs ?? []) {
      const cx = (stair.rect.min.x + stair.rect.max.x) / 2;
      const cz = (stair.rect.min.z + stair.rect.max.z) / 2;
      const loc = place(`stair.${stair.id}`, cx, stair.baseY, cz);
      nodes.push({
        id: stair.id,
        loc,
        kind: "layout.stair",
        params: {
          a: stair.a,
          b: stair.b,
          fromLevel: stair.fromLevel,
          toLevel: stair.toLevel,
          rect: stair.rect,
          width: stair.width,
          baseY: stair.baseY,
          topY: stair.topY,
          axis: stair.axis,
          profileKey: stair.profileKey,
        },
        tags: ["layout", "stair", "no-collider"],
      });
    }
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
