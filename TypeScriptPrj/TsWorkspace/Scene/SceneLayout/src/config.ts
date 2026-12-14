/**
 * 布局配置：输入契约、默认值与合法性校验。
 *
 * 原则：
 * - 配置只描述“空间预算与内容预算”，不描述具体坐标；
 * - 所有数量都是闭区间，生成器只在该区间内取值；
 * - 归一化后的配置进入 LayoutPlan.config，保证“同输入同计划”。
 *
 * 规范化见 ./config/normalize.ts，校验见 ./config/validate.ts，默认值见 ./config/constants.ts。
 */
import type { AssetSpec, NormalizedAssetSpec } from "./assignment/assets.js";
import type { RoomArchetype } from "./assignment/archetype.js";
import type { NormalizedPurpose, PurposeSpec } from "./assignment/purpose.js";
import type { SpatialPolicy } from "./geo/spatial.js";
import type { GateSide } from "./plan.js";
import type { ContentRegionRuleSpec } from "./generation/regions.js";
import type { CountRange, Vec2Tuple, Vec3Tuple } from "./types.js";
import type { ThemeCatalog } from "./assignment/theme.js";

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
// 对外默认值、规范化与校验再暴露，保持包根桶导出不变。
export {
  DEFAULT_BRANCH,
  DEFAULT_DOORS,
  DEFAULT_GROUP,
  DEFAULT_MARGIN,
  DEFAULT_WALL,
  DEFAULT_ZONE,
} from "./config/constants.js";
export { normalizeLayoutConfig } from "./config/normalize.js";
export { validateLayoutConfig } from "./config/validate.js";
