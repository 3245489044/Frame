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
import { normalizePurpose, validatePurposes, type NormalizedPurpose, type PurposeSpec } from "./purpose.js";
import { deriveSpatialMetrics, type SpatialPolicy } from "./spatial.js";
import type { GateSide } from "./plan.js";
import type { ContentRegionRuleSpec } from "./regions.js";
import type { CountRange, Vec2Tuple, Vec3Tuple } from "./types.js";
import { resolveAssetTheme, type ThemeCatalog } from "./theme.js";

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

export type RoofStyle = "flat" | "gable" | "shed" | "hip" | "none";

/** 组外壳的静态档：F1 只用一档，F2 再由 shell 目录按权重抽。 */
export interface GroupShellSpec {
  height: number;
  roof: RoofStyle;
  profileKey: string;
}

/**
 * 围合组：把房间按簇分开，簇与簇之间留出空地。
 *
 * 缺省不配置时，整张图就是“单组、无外壳”的退化情形，与旧行为逐位一致。
 */
export interface GroupSpec {
  /** 组数。 */
  count: CountRange;
  /** 每组空间数。 */
  spaces: CountRange;
  /** 组间最小格距；多组时必须 ≥ 1。 */
  gapCells: CountRange;
  /** 每组外接包络尺寸（格）；缺省按房间上限推导。 */
  envelope?: { width: CountRange; depth: CountRange };
  /** 外壳规格；缺省仍按结构组生成外壳（否则 I5 要求对外开口，无法满足）。 */
  shell?: GroupShellSpec;
  /**
   * 每组对外开口数量。
   *
   * `levels` 限定"哪几层开洞"（缺省全部层）。多层建筑的上层开洞是**通高缺口**，
   * 玩家能从楼板上直接走出建筑，所以产品通常只在首层开洞、上层留窗（另建模子）。
   */
  openings?: { min: number; max: number; levels?: readonly number[] };
  /**
   * 楼层层数。缺省 1 层，与"单层厂房"逐位一致。
   *
   * 层与层之间不是复制：每层在**下一层的房间并集**里重新生长空间，
   * 于是上层自然比下层小一圈（退台），并且一定能找到层间楼梯的位置。
   */
  levels?: LevelsSpec;
}

/** 楼层规格：层数与层高（米）。层高缺省取墙高，正好一层墙一层楼板。 */
export interface LevelsSpec {
  count: CountRange;
  /** 单层层高（米）；缺省 `wall.height`。 */
  floorHeight?: number;
}

/** 场地：入口/撤离所在边与大门宽度。 */
export interface ZoneSpec {
  entrySides?: readonly GateSide[];
  exitSides?: readonly GateSide[];
  gateWidth?: number;
  /**
   * 入口/撤离锚点落在哪：
   * - `rooms`（缺省）：锚点在入口/撤离房间中心，进楼即开局；
   * - `gates`：锚点落在两道大门内沿，出生在墙外场院 —— 建筑整体是"目标"而不是"出生点"，
   *   适用于"场区 + 主体建筑"的形态（撤离距离由场地宽度决定，而不是建筑宽度）。
   */
  anchors?: GateAnchorMode;
  /**
   * 大门内沿到建筑外沿的进深（米）：`anchors: "gates"` 时锚点落在这条线上（缺省 4）。
   * 必须小于产品侧围墙到建筑外沿的距离，否则锚点会落到围墙外（出生在地图外）。
   */
  siteDepth?: number;
}

export type GateAnchorMode = "rooms" | "gates";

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

/**
 * 内容程序：一个"房间用途"的数据条目。
 *
 * 只有 id 是必需的；其余都是**覆盖项**——不写就沿用全局 `loot/spawn.perRoom` 与
 * `autoLayout.densityScale`。这样 framework 可以只做分配，语义全留在产品侧。
 */
export interface ContentProgramSpec {
  id: string;
  /** 抽选权重（默认 1）；按权重比例铺满全图。 */
  weight?: number;
  /** 只分配给这些房间角色；缺省不限。用来把"卸货厅"钉在入口。 */
  roles?: readonly LayoutRole[];
  /**
   * 配合 `roles` 使用：声明了 roles 的 program 若设 `exclusive`，这些角色的房间**只能**用它。
   *
   * 没有这一条时 `roles` 只是"允许范围"——入口房照样可能抽到主仓，
   * 而"出生区必须干净"是语义要求，不是概率问题。多个 exclusive 命中同一角色时按权重取一。
   */
  exclusive?: boolean;
  /** 覆盖每房间搜刮配额（含 0，表示这间不放）。 */
  loot?: CountRange;
  /** 覆盖每房间刷怪配额。 */
  spawn?: CountRange;
  /** 覆盖实体密度：与 `autoLayout.densityScale` **相乘**，不是替换。 */
  densityScale?: number;
  /** 同一 program 两次出现的最小间隔（按房间序号）；默认 0 = 不限。 */
  minSeparation?: number;
  /**
   * 不透明标签：框架**不认识**内容，只负责把它原样带到 `SceneDecl`（`layout.group` / `layout.floor` 的
   * params）。产品在这里挂 `archetypeId / themeDomain / ceiling / openingProfile` 之类的语义，
   * 框架侧不用新增字段就能透传——这是"语义留在产品、机制留在框架"的分界。
   */
  data?: Readonly<Record<string, unknown>>;
  /**
   * 本房对外开口的形态：洞宽（米）与档位词（产品解释成卷帘/平门/塌口）。
   *
   * 和 loot/spawn/densityScale 同一层级：都是"这间房自己的规格"，不是整栋楼的规格。
   * 不给就用全局开口规则（最宽 4.2m、档位 `gap`）——所以不配这一条时几何完全不变。
   */
  opening?: ProgramOpeningSpec;
}

/** 对外开口规格：宽度缺省沿用全局上限，档位缺省 `gap`。 */
export interface ProgramOpeningSpec {
  width?: number;
  height?: number;
  profile?: string;
}

export interface NormalizedContentProgram {
  readonly id: string;
  readonly weight: number;
  readonly roles?: readonly LayoutRole[];
  readonly exclusive?: boolean;
  readonly loot?: CountRange;
  readonly spawn?: CountRange;
  readonly densityScale?: number;
  readonly minSeparation: number;
  readonly data?: Readonly<Record<string, unknown>>;
  readonly opening?: ProgramOpeningSpec;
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
  /**
   * 门洞缓冲区纵深（米）；缺省由 `spatial` 与实际门宽推导。
   * 该带内不许放物件；调小才能把大掩体（集装箱）摆到门侧靠墙带。
   */
  doorBufferDepth?: number;
  /** 门到房心的主脊通道宽度（米）；缺省由 `spatial` 与实际门宽推导。 */
  spineWidth?: number;
  /** 空间度量的物理覆盖项；缺省按 `DEFAULT_AGENT_RADIUS` 推导。 */
  spatial?: Partial<SpatialPolicy>;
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
  /** 主题目录：标签 → 域/二级族映射与规格；缺省不启用主题分级。 */
  themes?: ThemeCatalog;
  /** 房间骨架；缺省在启用 autoLayout 时用框架内置骨架。 */
  archetypes?: readonly RoomArchetype[];
  autoLayout?: AutoLayoutSpec;
  /** 场地：入口/撤离边与大门。 */
  zone?: ZoneSpec;
  /** 围合组：配置后进入“多簇 + 外壳”生成；缺省为退化单组。 */
  groups?: GroupSpec;
  loot?: LootSpec;
  spawn?: SpawnSpec;
  decor?: DecorScatterSpec;
  /**
   * 内容程序表：把"每房内容预算"从全局 `loot/spawn.perRoom` 拆到**按房间**。
   *
   * 这是"房间差异"的框架接口：产品侧写一张 program 表（卸货厅 / 主仓 / 工坊…），
   * 框架按权重把 program 分给每个空间，命中后该空间的搜刮/刷怪配额与密度用 program 的值。
   * 框架不认识任何具体 program 的语义，只做分配与预算覆盖。
   */
  contentPrograms?: readonly ContentProgramSpec[];
  /**
   * 用途表：把"房间身份"（领域 / 骨架亲和 / 配套家族 / 禁止域 / 角色亲和）单独成表。
   *
   * 与 `contentPrograms` 解耦：program 管预算，purpose 管身份。不配此表时用途分配恒等，
   * 选件与骨架的用途约束也不生效，布局与基线逐位一致。
   */
  purposes?: readonly PurposeSpec[];
  /**
   * 内容区域规则：按"区域"（一层的一组房间）决定内容密度与配额。
   *
   * 这是把"只排首层"这类硬编码换成数据的地方：不写规则 = 所有层所有区域倍率 1；
   * 写 `{ levels:[1,2], anchorScale:0.7 }` 就是"楼上稀疏一点"。
   * 规则顺序即优先级，一个区域只被第一条命中的规则接管。
   */
  contentRegions?: readonly ContentRegionRuleSpec[];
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
  readonly themes?: ThemeCatalog;
  readonly archetypes: readonly RoomArchetype[];
  readonly autoLayout?: Required<AutoLayoutSpec>;
  readonly zone?: NormalizedZoneSpec;
  readonly groups?: NormalizedGroupSpec;
  readonly loot?: LootSpec;
  readonly spawn?: SpawnSpec;
  readonly decor?: DecorScatterSpec;
  readonly contentPrograms?: readonly NormalizedContentProgram[];
  readonly purposes?: readonly NormalizedPurpose[];
  readonly contentRegions: readonly ContentRegionRuleSpec[];
}

export const DEFAULT_WALL: WallSpec = { thickness: 0.25, height: 3 };
export const DEFAULT_DOORS: DoorSpec = { minWidth: 1.2, maxWidth: 2.2 };
export const DEFAULT_BRANCH = {
  count: { min: 1, max: 2 },
  rooms: { min: 1, max: 2 },
} as const;
export const DEFAULT_MARGIN = 1;

export interface NormalizedGroupSpec {
  readonly count: CountRange;
  readonly spaces: CountRange;
  readonly gapCells: CountRange;
  readonly envelope: { readonly width: CountRange; readonly depth: CountRange };
  readonly shell: GroupShellSpec;
  readonly openings: { readonly min: number; readonly max: number; readonly levels?: readonly number[] };
  readonly levels: { readonly count: CountRange; readonly floorHeight: number };
}

export interface NormalizedZoneSpec {
  readonly entrySides: readonly GateSide[];
  readonly exitSides: readonly GateSide[];
  readonly gateWidth: number;
  readonly anchors: GateAnchorMode;
  /** 大门内沿到建筑外沿的进深（米）：`anchors: "gates"` 时锚点落在这里。 */
  readonly siteDepth: number;
}

export const DEFAULT_GROUP: NormalizedGroupSpec = {
  count: { min: 2, max: 4 },
  spaces: { min: 2, max: 4 },
  gapCells: { min: 2, max: 4 },
  envelope: { width: { min: 10, max: 18 }, depth: { min: 8, max: 16 } },
  shell: { height: 6, roof: "flat", profileKey: "shell" },
  openings: { min: 1, max: 3 },
  levels: { count: { min: 1, max: 1 }, floorHeight: DEFAULT_WALL.height },
};

export const DEFAULT_ZONE: NormalizedZoneSpec = {
  entrySides: ["west"],
  exitSides: ["east"],
  gateWidth: 4,
  anchors: "rooms",
  siteDepth: 4,
};

/** 补齐默认值；不做合法性判断（由 validateLayoutConfig 负责）。 */
export function normalizeLayoutConfig(input: LayoutConfig): NormalizedLayoutConfig {
  const doors = input.doors ?? DEFAULT_DOORS;
  // 门缓冲/主脊不再各存一份默认常数：由“代理半径 + 最窄门宽”统一推导。
  const spatial = deriveSpatialMetrics(input.autoLayout?.spatial ?? {}, doors.minWidth);
  const autoLayout = input.autoLayout
    ? {
        enabled: input.autoLayout.enabled ?? true,
        densityScale: input.autoLayout.densityScale ?? 1,
        maxCoverage: input.autoLayout.maxCoverage ?? DEFAULT_MAX_COVERAGE,
        decorDensityScale: input.autoLayout.decorDensityScale ?? 1,
        doorBufferDepth: input.autoLayout.doorBufferDepth ?? spatial.doorBufferDepth,
        spineWidth: input.autoLayout.spineWidth ?? spatial.spineWidth,
        spatial: input.autoLayout.spatial ?? {},
      }
    : undefined;
  const catalog = input.themes;
  const assets = normalizeAssets(input.assets ?? []).map((asset) =>
    catalog ? { ...asset, theme: resolveAssetTheme(asset, catalog) } : asset,
  );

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
    doors,
    templates: input.templates ?? [],
    assets,
    themes: catalog,
    archetypes: input.archetypes ?? (autoLayout?.enabled ? DEFAULT_ARCHETYPES : []),
    autoLayout,
    zone: input.zone
      ? {
          entrySides: input.zone.entrySides ?? DEFAULT_ZONE.entrySides,
          exitSides: input.zone.exitSides ?? DEFAULT_ZONE.exitSides,
          gateWidth: input.zone.gateWidth ?? DEFAULT_ZONE.gateWidth,
          anchors: input.zone.anchors ?? DEFAULT_ZONE.anchors,
          siteDepth: input.zone.siteDepth ?? DEFAULT_ZONE.siteDepth,
        }
      : undefined,
    groups: input.groups
      ? {
          count: input.groups.count,
          spaces: input.groups.spaces,
          gapCells: input.groups.gapCells,
          envelope: {
            width: input.groups.envelope?.width ?? DEFAULT_GROUP.envelope.width,
            depth: input.groups.envelope?.depth ?? DEFAULT_GROUP.envelope.depth,
          },
          shell: {
            height: input.groups.shell?.height ?? DEFAULT_GROUP.shell.height,
            roof: input.groups.shell?.roof ?? DEFAULT_GROUP.shell.roof,
            profileKey: input.groups.shell?.profileKey ?? DEFAULT_GROUP.shell.profileKey,
          },
          openings: {
            min: input.groups.openings?.min ?? DEFAULT_GROUP.openings.min,
            max: input.groups.openings?.max ?? DEFAULT_GROUP.openings.max,
            ...(input.groups.openings?.levels ? { levels: [...input.groups.openings.levels] } : {}),
          },
          levels: {
            count: input.groups.levels?.count ?? DEFAULT_GROUP.levels.count,
            floorHeight:
              input.groups.levels?.floorHeight ?? (input.wall?.height ?? DEFAULT_WALL.height),
          },
        }
      : undefined,
    loot: input.loot,
    spawn: input.spawn,
    decor: input.decor,
    contentPrograms: input.contentPrograms?.map(normalizeContentProgram),
    purposes: input.purposes?.map(normalizePurpose),
    contentRegions: input.contentRegions ?? [],
  };
}

function normalizeContentProgram(spec: ContentProgramSpec): NormalizedContentProgram {
  return {
    id: spec.id,
    weight: spec.weight ?? 1,
    roles: spec.roles,
    exclusive: spec.exclusive,
    loot: spec.loot,
    spawn: spec.spawn,
    densityScale: spec.densityScale,
    minSeparation: spec.minSeparation ?? 0,
    data: spec.data,
    opening: spec.opening,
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

  if (config.contentPrograms) {
    const seen = new Set<string>();
    for (const program of config.contentPrograms) {
      const path = `contentPrograms.${program.id}`;
      if (!program.id || seen.has(program.id)) {
        bag.error(LayoutDiagnosticCode.ConfigProgramInvalid, `program id 为空或重复：${program.id || "(空)"}`, { path });
        continue;
      }
      seen.add(program.id);
      if (!(program.weight > 0) || !Number.isFinite(program.weight)) {
        bag.error(LayoutDiagnosticCode.ConfigProgramInvalid, `program ${program.id} 的 weight 必须 > 0`, { path });
      }
      if (program.densityScale !== undefined && !(program.densityScale > 0)) {
        bag.error(LayoutDiagnosticCode.ConfigProgramInvalid, `program ${program.id} 的 densityScale 必须 > 0`, { path });
      }
      if (program.exclusive && (!program.roles || program.roles.length === 0)) {
        bag.error(LayoutDiagnosticCode.ConfigProgramInvalid, `program ${program.id} 声明了 exclusive 但没有 roles`, { path });
      }
      if (!Number.isInteger(program.minSeparation) || program.minSeparation < 0) {
        bag.error(LayoutDiagnosticCode.ConfigProgramInvalid, `program ${program.id} 的 minSeparation 必须是非负整数`, { path });
      }
      for (const [key, range] of [
        ["loot", program.loot],
        ["spawn", program.spawn],
      ] as const) {
        if (!range) continue;
        if (!Number.isInteger(range.min) || !Number.isInteger(range.max) || range.min < 0 || range.max < range.min) {
          bag.error(
            LayoutDiagnosticCode.ConfigProgramInvalid,
            `program ${program.id} 的 ${key} 必须是非负整数区间且 min ≤ max`,
            { path },
          );
        }
      }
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
  bag.merge(validatePurposes(config.purposes ?? []));

  if (config.groups) {
    const { count, spaces, gapCells, envelope, shell, openings } = config.groups;
    const rangeOk = (range: CountRange, min: number): boolean =>
      Number.isInteger(range.min) && Number.isInteger(range.max) && range.min >= min && range.max >= range.min;
    if (!rangeOk(count, 1) || !rangeOk(spaces, 1) || !rangeOk(gapCells, 1)) {
      bag.error(
        LayoutDiagnosticCode.ConfigGroupInvalid,
        "groups.count/spaces 必须是 ≥ 1 的整数区间，gapCells 必须是 ≥ 1 的整数区间",
        { path: "groups" },
      );
    }
    if (!rangeOk(envelope.width, 1) || !rangeOk(envelope.depth, 1)) {
      bag.error(LayoutDiagnosticCode.ConfigGroupInvalid, "groups.envelope.width/depth 必须是 ≥ 1 的整数区间", {
        path: "groups.envelope",
      });
    } else if (sizeOk && (envelope.width.max < room.max[0] || envelope.depth.max < room.max[1])) {
      bag.error(
        LayoutDiagnosticCode.ConfigGroupInvalid,
        `groups.envelope 放不下最大房间：width ≥ ${room.max[0]}、depth ≥ ${room.max[1]}`,
        { path: "groups.envelope" },
      );
    } else if (gridOk && (envelope.width.max + 2 * grid.margin > grid.width || envelope.depth.max + 2 * grid.margin > grid.depth)) {
      bag.error(
        LayoutDiagnosticCode.ConfigGroupInvalid,
        `groups.envelope 超过网格：width ≤ ${grid.width - 2 * grid.margin}、depth ≤ ${grid.depth - 2 * grid.margin}`,
        { path: "groups.envelope" },
      );
    }
    if (!(shell.height > 0) || shell.profileKey.length === 0 || !["flat", "gable", "shed", "none"].includes(shell.roof)) {
      bag.error(LayoutDiagnosticCode.ConfigGroupInvalid, "groups.shell 的 height 必须 > 0、profileKey 非空，roof 必须是合法档", {
        path: "groups.shell",
      });
    }
    if (!Number.isInteger(openings.min) || !Number.isInteger(openings.max) || openings.min < 0 || openings.max < openings.min) {
      bag.error(LayoutDiagnosticCode.ConfigGroupInvalid, "groups.openings 必须是非负整数区间且 min ≤ max", {
        path: "groups.openings",
      });
    }
    if (openings.levels && openings.levels.some((level) => !Number.isInteger(level) || level < 0)) {
      bag.error(LayoutDiagnosticCode.ConfigGroupInvalid, "groups.openings.levels 必须是 ≥ 0 的整数层号", {
        path: "groups.openings.levels",
      });
    }
    const levels = config.groups.levels;
    const floorHeight = levels?.floorHeight ?? config.wall?.height ?? 3;
    if (levels && (!rangeOk(levels.count, 1) || !(floorHeight > 0))) {
      bag.error(LayoutDiagnosticCode.ConfigGroupInvalid, "groups.levels 的 count 必须是 ≥ 1 的整数区间、floorHeight 必须 > 0", {
        path: "groups.levels",
      });
    }
  }

  if (config.zone) {
    const { entrySides, exitSides, gateWidth, siteDepth } = config.zone;
    let sidesOk =
      entrySides.length > 0 &&
      exitSides.length > 0 &&
      entrySides.every((side) => ["west", "east", "north", "south"].includes(side)) &&
      exitSides.every((side) => ["west", "east", "north", "south"].includes(side));
    const seen = new Set<string>();
    for (const side of [...entrySides, ...exitSides]) {
      if (seen.has(side)) sidesOk = false;
      seen.add(side);
    }
    if (!sidesOk) {
      bag.error(LayoutDiagnosticCode.ConfigZoneInvalid, "zone.entrySides/exitSides 必须非空、合法且互不重复", {
        path: "zone",
      });
    }
    if (!(gateWidth > 0)) {
      bag.error(LayoutDiagnosticCode.ConfigZoneInvalid, "zone.gateWidth 必须 > 0", { path: "zone.gateWidth" });
    } else if (gridOk && gateWidth >= Math.min(grid.width, grid.depth) * grid.cell - 4) {
      bag.error(LayoutDiagnosticCode.ConfigZoneInvalid, "zone.gateWidth 相对网格过大", { path: "zone.gateWidth" });
    }
    if (!(siteDepth > 0)) {
      bag.error(LayoutDiagnosticCode.ConfigZoneInvalid, "zone.siteDepth 必须 > 0", { path: "zone.siteDepth" });
    }
  }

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
    if (config.autoLayout.doorBufferDepth !== undefined && !(config.autoLayout.doorBufferDepth > 0)) {
      bag.error(LayoutDiagnosticCode.ConfigContentInvalid, "autoLayout.doorBufferDepth 必须 > 0", {
        path: "autoLayout.doorBufferDepth",
      });
    }
    if (config.autoLayout.spineWidth !== undefined && !(config.autoLayout.spineWidth > 0)) {
      bag.error(LayoutDiagnosticCode.ConfigContentInvalid, "autoLayout.spineWidth 必须 > 0", {
        path: "autoLayout.spineWidth",
      });
    }
    const spatial = config.autoLayout.spatial;
    if (spatial?.agentRadius !== undefined && !(spatial.agentRadius > 0)) {
      bag.error(LayoutDiagnosticCode.ConfigContentInvalid, "autoLayout.spatial.agentRadius 必须 > 0", {
        path: "autoLayout.spatial.agentRadius",
      });
    }
    if (spatial?.comfort !== undefined && !(spatial.comfort >= 0)) {
      bag.error(LayoutDiagnosticCode.ConfigContentInvalid, "autoLayout.spatial.comfort 必须 ≥ 0", {
        path: "autoLayout.spatial.comfort",
      });
    }
    if (spatial?.doorWidthMin !== undefined && !(spatial.doorWidthMin > 0)) {
      bag.error(LayoutDiagnosticCode.ConfigContentInvalid, "autoLayout.spatial.doorWidthMin 必须 > 0", {
        path: "autoLayout.spatial.doorWidthMin",
      });
    }
    if (spatial?.guardCandidates !== undefined && !(spatial.guardCandidates >= 1)) {
      bag.error(LayoutDiagnosticCode.ConfigContentInvalid, "autoLayout.spatial.guardCandidates 必须 ≥ 1", {
        path: "autoLayout.spatial.guardCandidates",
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
