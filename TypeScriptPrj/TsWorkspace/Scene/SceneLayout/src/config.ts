/**
 * 布局配置：输入契约、默认值与合法性校验。
 *
 * 原则：
 * - 配置只描述“空间预算与内容预算”，不描述具体坐标；
 * - 所有数量都是闭区间，生成器只在该区间内取值；
 * - 归一化后的配置进入 LayoutPlan.config，保证“同输入同计划”。
 */

import { DiagnosticBag, type Diagnostic } from "scene-framework";

import { normalizeAssets, validateAssets, type AssetSpec, type NormalizedAssetSpec } from "./assets.js";
import {
  DEFAULT_ARCHETYPES,
  DEFAULT_MAX_COVERAGE,
  validateArchetypes,
  type RoomArchetype,
} from "./archetype.js";
import { LayoutDiagnosticCode } from "./diagnostics.js";
import type { CountRange, Vec2Tuple, Vec3Tuple } from "./types.js";

export type LayoutRole = "entry" | "main" | "branch" | "exit" | "corridor";

/** 房间尺寸区间，单位是格（不是米）。 */
export interface RoomSizeSpec {
  min: Vec2Tuple;
  max: Vec2Tuple;
}

export interface LayoutGridSpec {
  /** 每格的世界尺寸（米）。房间坐标全部落在格边界上。 */
  cell: number;
  /** 横向格数（x）。 */
  width: number;
  /** 纵向格数（z）。 */
  depth: number;
  /** 四周留白（格），默认 1。 */
  margin?: number;
}

export interface WallSpec {
  /** 墙厚（米）。 */
  thickness: number;
  /** 墙高（米）。 */
  height: number;
}

export interface DoorSpec {
  minWidth: number;
  maxWidth: number;
}

export interface LootSpec {
  /** 每个房间的搜刮点数量。 */
  perRoom: CountRange;
  /** 搜刮点种类词表（产品侧映射成容器）。 */
  kinds: readonly string[];
  /** 距墙最小净空（米），默认 0.9。 */
  clearance?: number;
  /** 不放置搜刮点的房间角色。 */
  excludeRoles?: readonly LayoutRole[];
}

export interface SpawnSpec {
  perRoom: CountRange;
  /** 刷怪点种类词表；缺省为 `["spawn"]`。 */
  kinds?: readonly string[];
  clearance?: number;
  /** 默认排除 entry，避免刷在玩家脚下。 */
  excludeRoles?: readonly LayoutRole[];
}

export interface DecorScatterSpec {
  perRoom: CountRange;
  kinds: readonly string[];
  clearance?: number;
}

/** 模板内的物件声明：位置用房间内归一化坐标（0..1），由装饰流抖动。 */
export interface TemplatePropSpec {
  kind: string;
  at: Vec2Tuple;
  yaw?: number;
  /** 抖动半径（米），默认 0。 */
  jitter?: number;
  /** 距墙净空（米），默认 0.35。 */
  clearance?: number;
  params?: Readonly<Record<string, unknown>>;
  collider?: {
    size: Vec3Tuple;
    offset?: Vec3Tuple;
  };
}

export interface RoomTemplate {
  id: string;
  /** 需要的房间最小尺寸（格）。 */
  size: Vec2Tuple;
  /** 只允许用于这些角色；缺省表示不限。 */
  roles?: readonly LayoutRole[];
  props?: readonly TemplatePropSpec[];
  tags?: readonly string[];
}

/** 走廊：狭长的连接房间，用来把大网格里的房间簇拉开距离、形成通道。 */
export interface CorridorSpec {
  /** 条数。 */
  count: CountRange;
  /** 宽度（格），建议 2 格以上以保证能开门。 */
  width: CountRange;
  /** 长度（格）。 */
  length: CountRange;
}

/**
 * 自动排布开关。打开后：
 * - 房间内容由“资产目录 + 骨架槽位”推导，templates / decor.kinds 不再参与道具生成；
 * - 新增模型只需在 assets 里加一条，就会被自动排进任何匹配的房间。
 */
export interface AutoLayoutSpec {
  /** 默认 true（写了 autoLayout 就是启用了）。 */
  enabled?: boolean;
  /** 全局密度倍率，默认 1。作用于实体掩体与装饰的基础槽位件数。 */
  densityScale?: number;
  /** 全局占地覆盖率上限（0..1）；缺省用骨架自己的声明。 */
  maxCoverage?: number;
  /**
   * 可穿行小装饰（资产声明 solid:false）的额外密度倍率，默认 1。
   * 模型无关：只按“是否产生碰撞”分流，不点名具体模型；装饰件不计入掩体覆盖率预算、
   * 不参与通路连通性守卫，席位抽样也按小件放宽，因此可以在通行空隙里成簇加密。
   */
  decorDensityScale?: number;
}

export interface LayoutConfig {
  seed: string | number;
  grid: LayoutGridSpec;
  room: RoomSizeSpec;
  /** 按角色覆盖房间尺寸；未列出的角色沿用 room。 */
  roomByRole?: Partial<Record<LayoutRole, RoomSizeSpec>>;
  /** 主线房间数，含入口与撤离；min 至少为 2。 */
  mainPath: CountRange;
  branch?: {
    count: CountRange;
    rooms: CountRange;
  };
  corridors?: CorridorSpec;
  wall?: WallSpec;
  doors?: DoorSpec;
  templates?: readonly RoomTemplate[];
  /** 资产目录：模型无关的排布元数据。 */
  assets?: readonly AssetSpec[];
  /** 房间骨架；缺省在启用 autoLayout 时用框架内置骨架。 */
  archetypes?: readonly RoomArchetype[];
  autoLayout?: AutoLayoutSpec;
  loot?: LootSpec;
  spawn?: SpawnSpec;
  decor?: DecorScatterSpec;
}

export interface NormalizedLayoutConfig {
  readonly seed: string | number;
  readonly grid: Required<LayoutGridSpec>;
  readonly room: RoomSizeSpec;
  readonly roomByRole: Partial<Record<LayoutRole, RoomSizeSpec>>;
  readonly mainPath: CountRange;
  readonly branch: { readonly count: CountRange; readonly rooms: CountRange };
  readonly corridors?: CorridorSpec;
  readonly wall: WallSpec;
  readonly doors: DoorSpec;
  readonly templates: readonly RoomTemplate[];
  readonly assets: readonly NormalizedAssetSpec[];
  readonly archetypes: readonly RoomArchetype[];
  readonly autoLayout?: Required<AutoLayoutSpec>;
  readonly loot?: LootSpec;
  readonly spawn?: SpawnSpec;
  readonly decor?: DecorScatterSpec;
}

export const DEFAULT_WALL: WallSpec = { thickness: 0.25, height: 3 };
export const DEFAULT_DOORS: DoorSpec = { minWidth: 1.2, maxWidth: 2.2 };
export const DEFAULT_BRANCH = {
  count: { min: 1, max: 2 },
  rooms: { min: 1, max: 2 },
} as const;
export const DEFAULT_MARGIN = 1;

/** 补齐默认值；不做合法性判断（由 validateLayoutConfig 负责）。 */
export function normalizeLayoutConfig(input: LayoutConfig): NormalizedLayoutConfig {
  const autoLayout = input.autoLayout
    ? {
        enabled: input.autoLayout.enabled ?? true,
        densityScale: input.autoLayout.densityScale ?? 1,
        maxCoverage: input.autoLayout.maxCoverage ?? DEFAULT_MAX_COVERAGE,
        decorDensityScale: input.autoLayout.decorDensityScale ?? 1,
      }
    : undefined;
  return {
    seed: input.seed,
    grid: {
      cell: input.grid.cell,
      width: input.grid.width,
      depth: input.grid.depth,
      margin: input.grid.margin ?? DEFAULT_MARGIN,
    },
    room: input.room,
    roomByRole: input.roomByRole ?? {},
    mainPath: input.mainPath,
    branch: input.branch ?? DEFAULT_BRANCH,
    corridors: input.corridors,
    wall: input.wall ?? DEFAULT_WALL,
    doors: input.doors ?? DEFAULT_DOORS,
    templates: input.templates ?? [],
    assets: normalizeAssets(input.assets ?? []),
    archetypes: input.archetypes ?? (autoLayout?.enabled ? DEFAULT_ARCHETYPES : []),
    autoLayout,
    loot: input.loot,
    spawn: input.spawn,
    decor: input.decor,
  };
}

/** 配置校验：任何一条 error 都会阻断生成（不产出半套布局）。 */
export function validateLayoutConfig(config: NormalizedLayoutConfig): Diagnostic[] {
  const bag = new DiagnosticBag();
  const { grid, room, mainPath, branch, wall, doors } = config;

  if (config.seed === "" || (typeof config.seed === "number" && !Number.isFinite(config.seed))) {
    bag.error(LayoutDiagnosticCode.ConfigSeedEmpty, "seed 不能为空或非有限数", { path: "seed" });
  }

  const gridOk =
    Number.isFinite(grid.cell) &&
    grid.cell > 0 &&
    Number.isInteger(grid.width) &&
    grid.width >= 2 &&
    Number.isInteger(grid.depth) &&
    grid.depth >= 2 &&
    Number.isInteger(grid.margin) &&
    grid.margin >= 0;
  if (!gridOk) {
    bag.error(
      LayoutDiagnosticCode.ConfigGridInvalid,
      `grid 非法：cell 必须 > 0，width/depth 必须是 ≥ 2 的整数，margin 必须是 ≥ 0 的整数（当前 cell=${grid.cell} width=${grid.width} depth=${grid.depth} margin=${grid.margin}）`,
      { path: "grid" },
    );
  }

  const sizeOk =
    isPositiveInt(room.min[0]) &&
    isPositiveInt(room.min[1]) &&
    isPositiveInt(room.max[0]) &&
    isPositiveInt(room.max[1]) &&
    room.min[0] <= room.max[0] &&
    room.min[1] <= room.max[1];
  if (!sizeOk) {
    bag.error(LayoutDiagnosticCode.ConfigRoomSizeInvalid, "room 尺寸必须是正整数且 min ≤ max", { path: "room" });
  } else if (gridOk && (room.max[0] + 2 * grid.margin > grid.width || room.max[1] + 2 * grid.margin > grid.depth)) {
    bag.error(
      LayoutDiagnosticCode.ConfigGridInvalid,
      `grid 放不下最大房间：需要 width ≥ ${room.max[0] + 2 * grid.margin}、depth ≥ ${room.max[1] + 2 * grid.margin}`,
      { path: "grid" },
    );
  }

  if (!Number.isInteger(mainPath.min) || !Number.isInteger(mainPath.max) || mainPath.min < 2 || mainPath.max < mainPath.min) {
    bag.error(LayoutDiagnosticCode.ConfigMainPathInvalid, "mainPath 必须是整数区间且 min ≥ 2", { path: "mainPath" });
  }

  if (
    !Number.isInteger(branch.count.min) ||
    !Number.isInteger(branch.count.max) ||
    branch.count.min < 0 ||
    branch.count.max < branch.count.min ||
    !Number.isInteger(branch.rooms.min) ||
    !Number.isInteger(branch.rooms.max) ||
    branch.rooms.min < 0 ||
    branch.rooms.max < branch.rooms.min
  ) {
    bag.error(LayoutDiagnosticCode.ConfigBranchInvalid, "branch.count/rooms 必须是非负整数区间且 min ≤ max", {
      path: "branch",
    });
  }

  for (const [role, spec] of Object.entries(config.roomByRole)) {
    if (!spec) continue;
    if (!isPositiveInt(spec.min[0]) || !isPositiveInt(spec.min[1]) || !isPositiveInt(spec.max[0]) || !isPositiveInt(spec.max[1]) || spec.min[0] > spec.max[0] || spec.min[1] > spec.max[1]) {
      bag.error(LayoutDiagnosticCode.ConfigRoomSizeInvalid, `roomByRole.${role} 尺寸必须是正整数且 min ≤ max`, {
        path: `roomByRole.${role}`,
      });
    }
  }

  if (config.corridors) {
    const { count, width, length } = config.corridors;
    if (
      !Number.isInteger(count.min) ||
      !Number.isInteger(count.max) ||
      count.min < 0 ||
      count.max < count.min ||
      !Number.isInteger(width.min) ||
      !Number.isInteger(width.max) ||
      width.min < 1 ||
      width.max < width.min ||
      !Number.isInteger(length.min) ||
      !Number.isInteger(length.max) ||
      length.min < 2 ||
      length.max < length.min
    ) {
      bag.error(
        LayoutDiagnosticCode.ConfigBranchInvalid,
        "corridors.count/width/length 必须是整数区间，且 width ≥ 1、length ≥ 2",
        { path: "corridors" },
      );
    }
  }

  if (!(wall.thickness > 0) || !(wall.height > 0) || (gridOk && wall.thickness >= grid.cell)) {
    bag.error(
      LayoutDiagnosticCode.ConfigWallInvalid,
      `wall 非法：thickness 必须 > 0 且小于 cell，height 必须 > 0（当前 ${wall.thickness}/${wall.height}）`,
      { path: "wall" },
    );
  }

  if (!(doors.minWidth > 0) || doors.maxWidth < doors.minWidth) {
    bag.error(LayoutDiagnosticCode.ConfigDoorInvalid, "doors 必须满足 0 < minWidth ≤ maxWidth", { path: "doors" });
  } else if (sizeOk && gridOk) {
    const narrowest = Math.min(room.min[0], room.min[1]) * grid.cell;
    if (doors.maxWidth > narrowest - 0.4) {
      bag.error(
        LayoutDiagnosticCode.ConfigDoorInvalid,
        `doors.maxWidth 超过最小房间可容纳的墙长：上限 ${round(narrowest - 0.4)}`,
        { path: "doors" },
      );
    }
  }

  const templateIds = new Set<string>();
  for (const template of config.templates) {
    if (!template.id || templateIds.has(template.id)) {
      bag.error(LayoutDiagnosticCode.ConfigTemplateInvalid, `模板 id 为空或重复：${template.id}`, { path: "templates" });
      continue;
    }
    templateIds.add(template.id);
    if (!isPositiveInt(template.size[0]) || !isPositiveInt(template.size[1])) {
      bag.error(LayoutDiagnosticCode.ConfigTemplateInvalid, `模板 ${template.id} 的 size 必须是正整数`, {
        path: "templates",
      });
    } else if (sizeOk && (template.size[0] > room.max[0] || template.size[1] > room.max[1])) {
      bag.error(
        LayoutDiagnosticCode.ConfigTemplateInvalid,
        `模板 ${template.id} 的最小尺寸超过 room.max，永远不会被使用`,
        { path: "templates" },
      );
    }
  }

  for (const spec of [config.loot, config.spawn, config.decor]) {
    if (!spec) continue;
    if (!Number.isInteger(spec.perRoom.min) || !Number.isInteger(spec.perRoom.max) || spec.perRoom.min < 0 || spec.perRoom.max < spec.perRoom.min) {
      bag.error(LayoutDiagnosticCode.ConfigContentInvalid, "perRoom 必须是非负整数区间且 min ≤ max", { path: "perRoom" });
    }
  }

  // 资产目录与骨架：模型无关层，单独校验（空目录只告警，不阻断）。
  bag.merge(validateAssets(config.assets));
  bag.merge(validateArchetypes(config.archetypes));

  if (config.autoLayout?.enabled) {
    if (!(config.autoLayout.densityScale > 0)) {
      bag.error(LayoutDiagnosticCode.ConfigContentInvalid, "autoLayout.densityScale 必须 > 0", {
        path: "autoLayout.densityScale",
      });
    }
    if (config.autoLayout.maxCoverage <= 0 || config.autoLayout.maxCoverage > 1) {
      bag.error(LayoutDiagnosticCode.ConfigContentInvalid, "autoLayout.maxCoverage 必须落在 (0, 1]", {
        path: "autoLayout.maxCoverage",
      });
    }
    if (config.autoLayout.decorDensityScale !== undefined && !(config.autoLayout.decorDensityScale > 0)) {
      bag.error(LayoutDiagnosticCode.ConfigContentInvalid, "autoLayout.decorDensityScale 必须 > 0", {
        path: "autoLayout.decorDensityScale",
      });
    }
    if (config.assets.length === 0) {
      bag.error(
        LayoutDiagnosticCode.ConfigAssetInvalid,
        "autoLayout 已启用但 assets 为空：房间将没有任何道具",
        { path: "assets" },
      );
    }
  }

  return bag.toArray();
}

function isPositiveInt(value: number): boolean {
  return Number.isInteger(value) && value > 0;
}

function round(value: number): number {
  return Math.round(value * 1000) / 1000;
}
