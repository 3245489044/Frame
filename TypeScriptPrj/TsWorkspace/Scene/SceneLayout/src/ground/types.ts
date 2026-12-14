/**
 * 地面契约类型与常量（纯类型 + 无状态常量，不含实现逻辑）。
 *
 * 供 ground.ts / seating.ts / audit.ts / rectUtils.ts 共用。
 */
import type { Diagnostic } from "scene-framework";
import type { LayoutPlan } from "../plan.js";
import type { TerrainBand, TerrainBandCriteria } from "../terrain/bands.js";

export interface GroundRect {
  readonly min: { readonly x: number; readonly z: number };
  readonly max: { readonly x: number; readonly z: number };
}

/**
 * 平台边缘策略：
 * - `slope`：平台外向 `apron` 范围内按 smoothstep 收敛到原地形（吃掉高差的缓坡）；
 * - `riser`：平台边界即陡坎，平台外立刻回到原地形（挡土墙/散水由产品建）；
 * - `auto`：高差 ≤ `stepUp` 走 `slope`，否则走 `riser`。
 */

export type GroundPadEdge = "slope" | "riser" | "auto";

/** 平台标高取法：区间最低 / 最高 / 中点（挖填平衡）。 */

export type GroundSeat = "min" | "max" | "mid";

/**
 * 平台：一块"要站人的平面"。
 *
 * 房间地坪、建筑地块、铺装区域、堆场排、门口广场都是平台——差别只在 `priority` 与 `edge`，
 * 不是五套实现。`h: 'auto'` 表示"按原地形自行取一个标高"，取法由 `seat` 决定。
 */

export interface GroundPad {
  readonly id: string;
  /** 谁要求的这块平面：`room:<id>` / `lot:<id>` / `surface:<id>` / `plaza:<id>`。 */
  readonly owner: string;
  readonly rect: GroundRect;
  /** 恒定标高（米）；`'auto'` 时按 `seat` 从原地形推出。 */
  readonly h: number | "auto";
  readonly edge: GroundPadEdge;
  /** 收坡宽度（米）；仅 `edge: 'slope'` 且未给 `auto` 时有效。缺省按 `maxGrade` 反推。 */
  readonly apron?: number | "auto";
  /** 冲突时谁压谁：大者优先。同优先级按"面积小者优先"，再按 id 稳定排序。 */
  readonly priority?: number;
  /** `h: 'auto'` 时的取法，默认 `mid`。 */
  readonly seat?: GroundSeat;
  readonly tags?: readonly string[];
}

/** 坡道：沿某一轴线性升降的矩形（走廊、门前坡）。 */

export interface GroundRamp {
  readonly id: string;
  readonly owner: string;
  readonly rect: GroundRect;
  /** 沿哪条轴爬升；`from` 在 min 端，`to` 在 max 端。 */
  readonly axis: "x" | "z";
  readonly from: number;
  readonly to: number;
  readonly priority?: number;
}

/** 连续高度场（行主序）。`mask`/`label` 只在产品侧保留，不属于契约。 */

export interface GroundField {
  readonly cell: number;
  readonly x0: number;
  readonly z0: number;
  readonly nx: number;
  readonly nz: number;
  /** 第 j 行第 i 列 = heights[j * nx + i]。 */
  readonly heights: readonly number[];
  /**
   * 分区噪声掩码 0..1，与 heights 同格同序；用于联合判定材质带（草/土/岩/沙）。
   * 缺省时按中性 0.5 处理，分区只随高程与坡度走，不引入额外随机。
   */
  readonly masks?: readonly number[];
  /**
   * 结构格类型数值编码（口径见 `BAND_CELL_KIND`），与 heights 同格同序。
   * 用于把坎壁/崖面固定为岩、台地顶面固定为草，离散标记按最近格读取，不做双线性软化。
   * 缺省按连续坡处理。
   */
  readonly kinds?: readonly number[];
  /** 分区阈值口径；缺省取 {@link DEFAULT_BAND_CRITERIA}。 */
  readonly bandCriteria?: TerrainBandCriteria;
}

/**
 * 地面计划：唯一的地面真值。
 *
 * 三层按 `priority` 叠：平台 → 坡道 → 高度场 → 0。上层覆盖下层；
 * 平台的 `apron` 只把"平台高差"收敛到下层高度，不改变下层本身的起伏。
 */

export interface GroundPlan {
  readonly pads: readonly GroundPad[];
  readonly ramps?: readonly GroundRamp[];
  readonly field?: GroundField;
  /** 采样格（米），默认 0.5；`range()` 的缺省步长也取它。 */
  readonly cell?: number;
  /** 可一次越过的台阶高（米），默认 0.45；`edge: 'auto'` 用它分档。 */
  readonly stepUp?: number;
  /** 按坡率反推 apron 时用的坡率，默认 0.12（12%）。 */
  readonly maxGrade?: number;
}

/** 采样结果：高度 + 命中哪一层。消费端按 `kind` 决定后续策略，不必再自己判断。 */

export interface GroundSample {
  readonly h: number;
  readonly kind: "pad" | "ramp" | "field" | "base";
  readonly owner?: string;
  /** 该点地形分区材质带；仅 `kind: "field"` 由高度场联合判定给出，其余层为 undefined。 */
  readonly band?: TerrainBand;
}

/** 矩形内的高度统计。装配体与铺装必须按区间决策——中心点采样正是穿模的成因。 */

export interface GroundRange {
  readonly min: number;
  readonly max: number;
  readonly mean: number;
  /** `max - min`：这块地有多不平。 */
  readonly drop: number;
}

/**
 * 一块候选占地的地形画像：**区间**（不是中心点）+ 外围一圈的自然地面。
 *
 * 选址、落位、基础三件事读同一份画像：
 * - `drop` 决定这块地能不能盖楼（占地内坡差）；
 * - `midFill / midCut` 决定挖填是否平衡；
 * - `maxSkirt` 是"按最高点落位"时低侧要补的高度。
 */

export interface GroundSite {
  readonly range: GroundRange;
  readonly edge: GroundRange;
  readonly drop: number;
  readonly midFill: number;
  readonly midCut: number;
  readonly maxSkirt: number;
  /** 占地压到的平台 id（全部相交的，按计划顺序）。 */
  readonly pads: readonly string[];
  /**
   * 占地跨在平台边界上：有的平台只盖住一部分，没有哪个平台能盖住整块占地。
   *
   * 这不是"坡陡"，是**结构冲突**——楼的一半站在 A 台、一半悬在 B 台，
   * 无论 `seat` 取 min/mid/max 都会有一侧埋土或悬空。落位资格必须直接否掉它，
   * 而不是拿坡度阈值去蒙。
   */
  readonly crossesPadEdge: boolean;
}

export interface GroundGradient {
  x: number;
  z: number;
}

/**
 * 一行高度真值：**只需要"能采样"的消费端**（地形网格、贴地铺装、标线）用这个类型。
 *
 * 它是 `GroundSurface` 的窄化视图，不是另立一套地面：产品把 `resolveGround` 解出来的
 * 那个 surface 直接传进来即可。为什么要把这条窄口子显式写出来——几何只需要高度，
 * 不需要平台/坡道/审计能力；依赖越窄，几何层越不可能偷偷长出第二套地面规则
 * （旧的地形网格就是靠 `isRamp` + "有没有高度场"自己判断该怎么采样，于是渲染面
 * 和碰撞面分了家）。
 */

export interface GroundHeightField {
  /** 地面高度（米）。 */
  heightAt(x: number, z: number): number;
}

export interface GroundSurface extends GroundHeightField {
  readonly plan: GroundPlan;
  readonly cell: number;
  /** 地面高度（米）。所有消费点的唯一入口。 */
  heightAt(x: number, z: number): number;
  /** 同上，但带"命中哪一层/哪块平台"，贴地策略按它分支。 */
  sample(x: number, z: number): GroundSample;  /** 矩形内 min/max/mean/drop；`step` 缺省取 `cell`。 */
  range(rect: GroundRect, step?: number): GroundRange;
  /** 地面梯度（米/米，中心差分）。 */
  gradientAt(x: number, z: number, out?: GroundGradient): GroundGradient;
  /** 坡率 |∇h|（tan，不是角度）。 */
  slopeAt(x: number, z: number): number;
  /**
   * 地形分区材质带：由高程 + 坡度 + 噪声掩码联合判定，是分区唯一出口。
   * 渲染、植被、铺装都读这一个结果，禁止消费点自己按 UV 噪声推材质带。
   */
  bandAt(x: number, z: number): TerrainBand;
  /** 平台解析后的标高（`h: 'auto'` 已经解完）；不是平台返回 null。 */
  padHeight(id: string): number | null;
}

/** 常用优先级：产品直接用这些常量，别各写魔法数。 */

export const GROUND_PRIORITY = {
  room: 30,
  lot: 20,
  plaza: 15,
  surface: 10,
  yard: 5,
} as const;

/**
 * 可一次越过的台阶高（米）：契约里"平面到这里为止"的那条线。
 *
 * 它同时是三个东西的判据，所以必须是单源：
 * 1. `GroundPad.edge: 'auto'` 按它分「收坡」还是「陡坎」；
 * 2. 消费端渲染/物理按它决定"这一处是台阶还是坡"（网格在超过它的格里立陡坎）；
 * 3. 审计按它判"是不是把可走面切成了台地"。
 *
 * 写成常量而不是各处 0.45：同一处高差，量的人、画的人、走的人必须得到同一个答案。
 */

export const GROUND_STEP_UP = 0.45;

export interface LayoutAssemblyPart {
  readonly propId: string;
  readonly localY: number;
}

/**
 * 楼面（地板）：装配体的"脚站在哪块板上"。
 *
 * 为什么必须进契约：没有它，一栋楼可以合法地"没有地板"——框架只知道一栋楼有哪些件、
 * 共同基面在哪，不知道脚下有没有实体面。于是产品侧漏掉楼板层，框架也查不出来，
 * 楼内只剩地形可用，而地形和铺装又只差几毫米（见 `layers.ts`），看起来就是地板时有时无。
 *
 * 契约只有一条：**楼板顶面 = 装配体基面**（`baseY`）。所以楼板不需要声明顶面高程，
 * 只声明厚度；顶面由基面决定，墙脚永远落在板上，不存在"板比墙高/低"的第二种解释。
 * 楼板顶面相对地面基准面的抬升由 `SURFACE_LAYERS.deck` 统一给出——产品按
 * `layerY('deck', baseY)` 落位，楼板自然比周围铺装高一步，不会共面。
 */

export interface AssemblyDeck {
  /** 板厚（米，向下）。必须 ≥ `MIN_DECK_THICKNESS`：薄过这个数就只是贴图，不是楼面。 */
  readonly thickness: number;
  /** 楼板比占地边界内收多少（米）；0 = 出到墙外皮。 */
  readonly inset?: number;
  /** 楼面材质键（产品解释，框架不读）。 */
  readonly surface?: string;
}

/** 楼板最小板厚（米）：再薄就是贴面，承担不了"人在上面走"的语义。 */

export const MIN_DECK_THICKNESS = 0.06;

/**
 * 墙脚收口几何：基座 / 裙边 / 压边的契约数据。
 *
 * 过去收口几何散在各产品语法里：平地按阈值跳过基础、成品体量裸落地、勒脚退化成薄线脚，
 * 框架只能量"基面落在哪"，无法保证"体量底面被基座或垫层盖住"。这里把收口的**尺寸与高度**
 * 收进契约：深度、外挑、裙边高度全部由框架按 `skirt`（`baseY - range.min`）与 `footing`
 * 派生，产品只负责把数据落成几何，不在各语法里写常数或 if/else。
 *
 * 几何口径（与 `SURFACE_LAYERS` 同一套阶梯）：
 * - 基座顶面压在 `footingCap` 一档（基面以下），地面永远盖住它；
 * - 基座比占地每边外挑 `overhang`，压住墙根、盖住墙底与地面的缝；
 * - 坡侧裙边沿占地外沿，高度按低侧落差 `skirt` 给，替代贴墙薄线脚。
 */

export interface AssemblyBase {
  /** 基座/裙座向下深度（米）。由 `seatAssemblies` 按 `footing` 派生，产品回写实际已建深度。 */
  readonly depth: number;
  /** 基座比占地每边外挑（米）；0 = 与墙外皮齐平。 */
  readonly overhang: number;
  /** 坡侧挡土裙边高度（米）；0 = 不出裙边（平地/已压平）。 */
  readonly skirt: number;
}

/**
 * 装配体：一组必须一起升降的物件。
 *
 * 契约只有一句：`prop.position.y = baseY + part.localY`，且 `baseY` 由整个 `rect` 一次解出。
 * 这条把"逐件采样"从根上断掉——屋面错台、墙板错缝都是逐件采样的直接后果。
 */

export interface LayoutAssembly {
  readonly id: string;
  /** 产品解释：`building` / `propStack` / 其它。 */
  readonly kind: string;
  readonly rect: GroundRect;
  readonly seat: GroundSeat;
  /**
   * 骑坡姿势：`flatten` 靠平台压平（配合 GroundPad），`plinth` 由产品按 `skirt` 建裙座，
   * `stilt` 落柱，`cut` 切坡。框架只算高差，几何归产品。
   */
  readonly base: "flatten" | "plinth" | "stilt" | "cut";
  /** 落位基面（米）；由 `seatAssemblies` 写入，计划里必须给初值（未落位填 0）。 */
  readonly baseY: number;
  /**
   * 楼面：声明了就必须有实体板。缺省 = 不要求（旧计划兼容），
   * `auditGround({ requireDeck: true })` 时才把"建筑没有楼面"判成缺陷。
   */
  readonly deck?: AssemblyDeck;
  /**
   * 墙脚收口：基座/裙边/压边的尺寸与高度。缺省 = 旧计划兼容（产品自行决定收口几何）；
   * 声明后，深度与裙边高度由框架按 `skirt`/`footing` 派生，产品只消费。
   */
  readonly baseSkirt?: AssemblyBase;
  /**
   * 已建裙座/基础的深度（米，向下）。由产品按 `SeatedAssembly.footing` 建几何后回写；
   * 缺省 = 未声明，门禁不要求（旧计划兼容）。
   */
  readonly footing?: number;
  readonly parts: readonly LayoutAssemblyPart[];
}

export type GroundDiagnosticCode =
  | "ground/missing-part"
  | "ground/duplicate-part"
  | "ground/deck";

export interface GroundDiagnostic extends Diagnostic {
  readonly code: GroundDiagnosticCode;
}

export interface SeatedAssembly {
  readonly id: string;
  readonly baseY: number;
  readonly range: GroundRange;
  /** 占地外一圈自然地面的高度区间（用于算基础埋深，不含平台）。 */
  readonly edge: GroundRange;
  /** `baseY - range.min`：基面以下需要填/挡的高度（裙座、散水、挡土）。 */
  readonly skirt: number;
  /** `baseY - edge.min`：基面低于外围最低地面多少；`base:'plinth'` 时由基础补齐。 */
  readonly footing: number;
  /**
   * 楼板顶面世界高程（米）。声明了 `deck` 时为 `baseY + SURFACE_LAYERS.deck`，
   * 否则等于 `baseY`（没有楼面，脚下就是地面）。产品按这个数落楼板，不再自己算抬升。
   */
  readonly deckTopY: number;
  /** `range.max - baseY`：土高出基面的高度（正数 = 穿透）。 */
  readonly penetration: number;
  /**
   * 收口几何：基座深度/外挑/裙边高度。声明了 `base` 的装配体由框架派生；
   * 缺省时为 null，产品自行决定收口（旧计划兼容）。
   */
  readonly base: AssemblyBase | null;
}

export interface SeatOptions {
  /** 顺带把 `sit: 'ground'` 的散件按点高落位（默认 false，保持旧计划逐位不变）。 */
  readonly seatLoose?: boolean;
}

export interface SeatResult {
  readonly plan: LayoutPlan;
  readonly assemblies: readonly SeatedAssembly[];
  readonly diagnostics: readonly GroundDiagnostic[];
}

/**
 * 按地面落位：装配体一次定基面，散件按声明贴地。
 *
 * 返回新计划（不改入参）。没有 `plan.assemblies` 时逐位返回原物件，
 * 保证"不接地面的旧场景"一位不变。
 */

export type GroundIssueCode =
  | "ground/invalid-assembly"
  | "ground/penetration"
  | "ground/assembly-shear"
  | "ground/footing"
  | "ground/no-deck"
  | "ground/deck-thickness"
  | "ground/base-skim"
  | "ground/pad-flat"
  | "ground/pad-conflict"
  | "ground/drape"
  | "ground/band-conflict"
  | "ground/edge-drop"
  | "ground/missing-part"
  | "ground/duplicate-part";

export interface GroundIssue {
  readonly code: GroundIssueCode;
  readonly message: string;
  readonly id?: string;
}

export interface GroundMetrics {
  readonly pads: number;
  readonly assemblies: number;
  /** 所有装配体里"土高出基面"的最大值（米）。 */
  readonly penetrationMax: number;
  /** 所有装配体里"外围低地低于基面"的最大值（米，基础应补的深度）。 */
  readonly footingMax: number;
  /** 所有装配体里"部件各自基面"的最大离散（米）。 */
  readonly shearMax: number;
  /** 平台内高度落差不达标的格（米，取最大；只看该平台真正管辖的格）。 */
  readonly padDropMax: number;
  /** 平台被别的平台压掉的面积占比（取最大）。 */
  readonly padConflictShare: number;
  /** 表面分区跨过的高度落差（米，取最大）。 */
  readonly surfaceDropMax: number;
  /** 缺楼面的建筑装配体数（只在 `requireDeck` 开启时统计，否则恒 0）。 */
  readonly deckMissing: number;
  /** 陡坡露岩格占比 0..1：坡率 ≥ 岩石阈值且分区为 rock 的格数 / 有效格数。 */
  readonly slopeRockShare: number;
  /** 分区与坡度冲突的最大冲突度 0..1（陡坡铺草/缓坡露岩）。 */
  readonly bandConflictMax: number;
  /** 高度场边界一圈的最大落差（米）；边界未平滑收边时会出现垂直陡坎。 */
  readonly edgeDropMax: number;
}

export interface GroundAuditOptions {
  /** 穿透容差（米），默认 0.05。 */
  readonly penetrationTolerance?: number;
  /** 装配体部件基面离散容差（米），默认 0.02。 */
  readonly shearTolerance?: number;
  /** 平台内高度落差容差（米），默认 0.01。 */
  readonly padTolerance?: number;
  /** 表面分区落差容差（米），默认 0.15。 */
  readonly drapeTolerance?: number;
  /**
   * 要求 `kind: 'building'` 的装配体必须声明楼面（`deck`）。默认 false（旧计划兼容）。
   * 建筑这类"人要站进去"的体量应当开启：没有楼面的楼在几何上就是四面墙扣在地上，
   * 脚下的面全靠地形与铺装的毫米级抬升，这正是"地板时有时无"的来源。
   */
  readonly requireDeck?: boolean;
}

export interface GroundAuditResult {
  readonly ok: boolean;
  readonly issues: readonly GroundIssue[];
  readonly metrics: GroundMetrics;
}

/**
 * 地面验收：四条通用断言 + 四项指标。
 *
 * 平地场景（所有平台与地面等高、没有装配体）恒为绿，不需要按场景分叉——
 * 这是它能进框架门禁的前提。
 */
