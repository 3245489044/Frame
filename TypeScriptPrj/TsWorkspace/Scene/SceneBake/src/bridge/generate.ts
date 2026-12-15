/**
 * 桥接生成器：BridgeLayoutSnapshot + BridgeMapping → `scene-recipe/v1` 配方对象。
 *
 * 产出的配方直接喂给 SceneBake 的装载/烘焙链（decl 直烘模式）：
 *   - 房间 → floor 节点（每间一块地台，避免预览浮空）；
 *   - 墙段 → wall 节点（按 axis 对调长宽，带碰撞）；
 *   - 门 → 只登记为无碰撞的薄占位节点（开口由墙段互补保证，不堵路）；
 *   - 物件 → 按映射表落到原语 kind，坐标来自快照，朝向写进矩阵；
 *   - 锚点 → 不产几何，只写进 decl.anchors（玩法层消费）。
 *
 * 本模块纯函数、零 I/O、零全局随机：坐标与数量全部来自快照，seed 透传。
 */

import type { SceneDecl, TransformDecl } from "scene-framework";

import type {
  BridgeDiagnostic,
  BridgeKindRule,
  BridgeLayoutSnapshot,
  BridgeMapping,
  BridgeProp,
  BridgeWall,
} from "./types.js";

/** SceneBake 配方顶层形状（桥接只填这几段，其余走装载默认值）。 */
export interface BridgeRecipe {
  readonly schema: "scene-recipe/v1";
  readonly id: string;
  readonly version: number;
  readonly seed: number;
  readonly scope: "scene";
  readonly profile: "props";
  readonly decl: SceneDecl;
  readonly materialLibrary?: import("../recipe/schema.js").MaterialRegistryDecl[];
  readonly budget: import("../recipe/schema.js").SceneBudget;
}

export interface BridgeResult {
  readonly recipe: BridgeRecipe;
  readonly diagnostics: readonly BridgeDiagnostic[];
  /** 统计信息，供上层核对（房间/墙/门/物件/锚点数量）。 */
  readonly counts: {
    readonly rooms: number;
    readonly walls: number;
    readonly doors: number;
    readonly props: number;
    readonly anchors: number;
    readonly unmappedKinds: readonly string[];
  };
}

/** 把字符串 seed 归一成整数（与 SceneBake deriveSeed 同口径的简单哈希）。 */
function normalizeSeed(seed: string | number): number {
  if (typeof seed === "number") return Number.isFinite(seed) ? Math.abs(Math.floor(seed)) : 1;
  let hash = 0;
  for (let i = 0; i < seed.length; i += 1) {
    hash = (hash * 31 + seed.charCodeAt(i)) | 0;
  }
  return Math.abs(hash) || 1;
}

function mat(pos: [number, number, number], yaw = 0): TransformDecl {
  return { pos, rot: [0, yaw, 0] };
}

function wallSize(wall: BridgeWall): [number, number, number] {
  const length = Math.max(0.1, wall.to - wall.from);
  return wall.axis === "x"
    ? [length, wall.height, wall.thickness]
    : [wall.thickness, wall.height, length];
}

function resolveRule(
  mapping: BridgeMapping,
  prop: BridgeProp,
  unmapped: Set<string>,
): BridgeKindRule {
  const direct = mapping.kindRules[prop.kind];
  if (direct) return direct;
  // 兼容槽位类别：上游 kind 可能是 cover.mass / prop.tall 这类类别串。
  const byClass = mapping.kindRules[prop.kind];
  if (byClass) return byClass;
  unmapped.add(prop.kind);
  return mapping.fallback;
}

function propSize(rule: BridgeKindRule, prop: BridgeProp): [number, number, number] {
  const derived = rule.sizeOf?.(prop);
  if (derived) return [derived[0], derived[1], derived[2]];
  const collider = prop.collider?.size;
  if (collider) return [collider[0], collider[1], collider[2]];
  return [rule.defaultSize[0], rule.defaultSize[1], rule.defaultSize[2]];
}

/**
 * 生成配方。
 *
 * @param snapshot 布局快照（来自 SceneLayout 或离线数据）。
 * @param mapping  语义词表 → 原语/材质映射；缺省用仓库码头默认表。
 * @param options.id 配方名（同时是 GLB 文件名，需符合 ^[A-Za-z0-9_-]{1,64}$）。
 */
export function buildBridgeRecipe(
  snapshot: BridgeLayoutSnapshot,
  mapping: BridgeMapping,
  options: { id?: string } = {},
): BridgeResult {
  const diagnostics: BridgeDiagnostic[] = [];
  const unmapped = new Set<string>();

  const matrix: Record<string, TransformDecl> = {};
  const locs: Record<string, { at: string }> = {};
  const nodes: import("scene-framework").NodeDecl[] = [];
  const anchors: import("scene-framework").AnchorDecl[] = [];

  const bind = (loc: string, pos: [number, number, number], yaw = 0): void => {
    matrix[`m.${loc}`] = mat(pos, yaw);
    locs[loc] = { at: `m.${loc}` };
  };

  // ── 房间地板 ──────────────────────────────────────────────
  for (const room of snapshot.rooms) {
    const loc = `floor.${room.index}`;
    const w = Math.max(0.2, room.rect.maxX - room.rect.minX);
    const d = Math.max(0.2, room.rect.maxZ - room.rect.minZ);
    bind(loc, [room.center.x, -0.075, room.center.z]);
    nodes.push({
      id: loc,
      loc,
      kind: "floor",
      params: { size: [w, 0.15, d], material: mapping.floorMaterial },
      tags: ["bridge", "floor", room.role],
    });
  }

  // ── 墙段（带碰撞）──────────────────────────────────────────
  for (const wall of snapshot.walls) {
    const loc = `wall.${wall.index}`;
    const size = wallSize(wall);
    bind(loc, [wall.center.x, wall.center.y, wall.center.z]);
    nodes.push({
      id: loc,
      loc,
      kind: "wall",
      params: { size, material: mapping.wallMaterial },
      collider: { size },
      tags: ["bridge", "wall"],
    });
  }

  // ── 门（无碰撞占位）────────────────────────────────────────
  for (const door of snapshot.doors) {
    const loc = `door.${door.index}`;
    const len = Math.max(0.2, door.width);
    const size = door.wallAxis === "x" ? [len, 2.2, 0.1] : [0.1, 2.2, len];
    bind(loc, [door.center.x, 1.1, door.center.z]);
    nodes.push({
      id: loc,
      loc,
      kind: "crate",
      params: { size, material: mapping.wallMaterial, bevel: 0 },
      tags: ["bridge", "door", "no-collider"],
    });
  }

  // ── 物件 ──────────────────────────────────────────────────
  for (const prop of snapshot.props) {
    const rule = resolveRule(mapping, prop, unmapped);
    const size = propSize(rule, prop);
    const loc = `prop.${prop.id}`;
    bind(loc, [prop.position.x, prop.position.y, prop.position.z], prop.yaw);

    const params: Record<string, unknown> = { material: rule.material };
    if (rule.kind === "pillar") {
      const radius = Math.max(0.08, Math.min(size[0], size[2]) / 2);
      params["radius"] = radius;
      params["height"] = size[1];
      params["segments"] = 14;
    } else {
      params["size"] = size;
    }
    Object.assign(params, prop.params ?? {});

    nodes.push({
      id: loc,
      loc,
      kind: rule.kind,
      params,
      ...(prop.collider ? { collider: { size: [...prop.collider.size] as [number, number, number] } } : {}),
      tags: ["bridge", "prop", prop.kind],
    });
  }

  // ── 锚点（只登记，不产几何）────────────────────────────────
  for (const anchor of snapshot.anchors) {
    const loc = `anchor.${anchor.id}`;
    bind(loc, [anchor.position.x, anchor.position.y, anchor.position.z], anchor.yaw);
    anchors.push({
      id: anchor.id,
      loc,
      kind: anchor.kind,
      params: { ...anchor.params, roomId: anchor.roomId },
      tags: ["bridge", anchor.kind],
    });
  }

  if (unmapped.size > 0) {
    diagnostics.push({
      severity: "warning",
      code: "bridge/kind-unmapped",
      message: `${unmapped.size} 个语义 kind 未命中规则，已按 fallback 兜底`,
      detail: { kinds: [...unmapped] },
    });
  }

  const recipe: BridgeRecipe = {
    schema: "scene-recipe/v1",
    id: options.id ?? "bridge_scene",
    version: 1,
    seed: normalizeSeed(snapshot.seed),
    scope: "scene",
    profile: "props",
    decl: {
      id: options.id ?? "bridge_scene",
      version: 1,
      matrix,
      locs,
      nodes,
      anchors,
    },
    materialLibrary: mapping.materials.map((m) => ({
      id: m.id,
      ...(m.baseColor ? { baseColor: [m.baseColor[0], m.baseColor[1], m.baseColor[2]] as [number, number, number] } : {}),
      ...(m.roughness !== undefined ? { roughness: m.roughness } : {}),
      ...(m.metalness !== undefined ? { metalness: m.metalness } : {}),
      surface: { preset: m.preset, size: 128 },
    })),
    budget: {
      maxTriangles: 120000,
      maxMeshes: 400,
      maxTextureSize: 128,
      textures: "none",
    },
  };

  return {
    recipe,
    diagnostics,
    counts: {
      rooms: snapshot.rooms.length,
      walls: snapshot.walls.length,
      doors: snapshot.doors.length,
      props: snapshot.props.length,
      anchors: snapshot.anchors.length,
      unmappedKinds: [...unmapped],
    },
  };
}
