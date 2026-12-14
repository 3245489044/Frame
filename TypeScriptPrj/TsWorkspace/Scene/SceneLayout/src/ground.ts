/**
 * 地面契约：布局计划里的「地」。
 *
 * 为什么要有这一层：布局计划过去只描述"物件摆在哪"，`y` 既是楼层堆叠又是场地标高，
 * 地面只能作为产品侧的事后处理存在。于是同一件事被消费点各写一遍：
 *
 * - 房内地坪要平 → 产品侧自己钉平；
 * - 一栋楼是多件装配体 → 每件各采一次地形高，楼被切成阶梯；
 * - 铺装是一张平板 → 取中心点高度，跨坡一侧埋一侧悬。
 *
 * 这一层把三件事变成契约，而不是让每个消费点自己决定：
 *
 * 1. **地面是计划数据**（`GroundPlan` = 平台 + 坡道 + 可选高度场），可序列化、可复算；
 * 2. **平台压平与边缘策略是声明的**（`GroundPad.edge`：缓坡收边 / 挡土陡坎）；
 * 3. **装配体按区间只落位一次**（`seatAssemblies`：一栋楼一个基面，禁止逐件采样）。
 *
 * 纯函数、零 THREE、零 DOM、零随机：同一份计划永远解出同一个面。
 */

import { clamp01, type Diagnostic } from "scene-framework";

import { SURFACE_LAYERS } from "./layers.js";
import type { LayoutPlan } from "./plan.js";
import { LAYOUT_EPS } from "./util/num.js";
import { classifyBand, bandConflictScore, bandCellKindOf, type CellBandKind, type TerrainBand, type TerrainBandCriteria } from "./terrain/bands.js";

/** 世界坐标矩形（米）。与 `LayoutRect` 同构，直接互换。 */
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

const DEFAULT_CELL = 0.5;
const DEFAULT_STEP_UP = GROUND_STEP_UP;
const DEFAULT_MAX_GRADE = 0.12;
const EPS = LAYOUT_EPS;

interface ResolvedPad {
  readonly id: string;
  readonly owner: string;
  readonly rect: GroundRect;
  readonly h: number;
  readonly edge: "slope" | "riser";
  readonly apron: number;
  readonly priority: number;
}

/**
 * 平台叠放顺序：**全框架只有这一处定义**。
 *
 * 谁在上：`priority` 大者 → 面积小者 → id 字典序。语义是"更具体的要求压过更笼统的要求"：
 * 库房地块压过整片院子，房间地坪压过地块。
 *
 * 为什么必须导出：产品侧常常要**自己栅格化**同一份平台（高度场先烘一遍再采样）。
 * 如果两边各写一套顺序，同一格会解出两个高度——装配体按 A 落位、地面按 B 起伏，
 * 就变成"楼悬在土里"。唯一顺序是这条契约的一部分，不是实现细节。
 */
export function orderGroundPads<T extends { readonly id: string; readonly rect: GroundRect; readonly priority?: number }>(
  pads: readonly T[],
): T[] {
  return pads
    .slice()
    .sort(
      (a, b) =>
        (b.priority ?? 0) - (a.priority ?? 0) ||
        areaOf(a.rect) - areaOf(b.rect) ||
        (a.id < b.id ? -1 : a.id > b.id ? 1 : 0),
    );
}

/**
 * 计划 → 可采样的地面。
 *
 * `h: 'auto'` 与 `edge: 'auto'` 在这里一次解完（用下层高度，不含平台自身），
 * 保证下游拿到的每个平台都是确定的数字，不再依赖调用顺序。
 */
export function resolveGround(plan: GroundPlan): GroundSurface {
  const cell = plan.cell && plan.cell > 0 ? plan.cell : DEFAULT_CELL;
  const stepUp = plan.stepUp ?? DEFAULT_STEP_UP;
  const maxGrade = plan.maxGrade && plan.maxGrade > 0 ? plan.maxGrade : DEFAULT_MAX_GRADE;
  const field = plan.field;
  const criteria = field?.bandCriteria;

  const fieldAt = (x: number, z: number): number => (field ? sampleField(field, x, z) : 0);
  const maskAt = (x: number, z: number): number => (field ? sampleMask(field, x, z) : 0.5);
  // 结构格类型是离散标记：按最近格读取，不做双线性插值（插值会把坎壁软化成坡）。
  const kindAt = (x: number, z: number) => (field ? sampleKind(field, x, z) : undefined);

  /** 坡度必须只读底层高度场，禁止经 `sample`/`heightAt` 折返平台层（否则坡 → 样 → 坡成环爆栈）。 */
  const slopeAt = (x: number, z: number): number => {
    const h = Math.max(0.05, cell * 0.5);
    const gx = (fieldAt(x + h, z) - fieldAt(x - h, z)) / (2 * h);
    const gz = (fieldAt(x, z + h) - fieldAt(x, z - h)) / (2 * h);
    return Math.hypot(gx, gz);
  };
  // 分区判定只看地形场本身的坡率：直接对场高度差分，不经过 heightAt→sample 分类链路。
  // 若反过来调对外 slopeAt，会形成 sample→slopeAt→heightAt→sample 的递归环。
  const fieldSlopeAt = (x: number, z: number): number => {
    const h = Math.max(0.05, cell * 0.5);
    const gx = (fieldAt(x + h, z) - fieldAt(x - h, z)) / (2 * h);
    const gz = (fieldAt(x, z + h) - fieldAt(x, z - h)) / (2 * h);
    return Math.hypot(gx, gz);
  };

  // 顺序即语义：先按统一规则排一次，后面"首个命中即此格归属"才和产品侧栅格化一致。
  const pads: ResolvedPad[] = orderGroundPads(plan.pads).map((pad) => {
    // 两个区间各管一件事，不能合并：
    // - `span`：**整块矩形**（含边界），用来量"这块平台要跨过多大落差"——`edge:'auto'` 分档、
    //   坡宽反推都读它，边界那一圈高差正是要跨的那一部分；
    // - `own`：**内部**（去掉一圈边界带），只用来定 `h:'auto'` 的标高——双线性在矩形边界会
    //   吸到邻台标高，拿它取 max 会让平台虚高（实测 lot pad 边缘虚高最多 1.13m）。
    const span = rangeOf(fieldAt, pad.rect, cell);
    const own = pad.h === "auto" ? rangeOf(fieldAt, interiorOf(pad.rect, cell), cell) : span;
    const h = pad.h === "auto" ? seatValue(own, pad.seat ?? "mid") : pad.h;
    // 平台自身与下层的最大偏离：auto 边缘按它分档，缓坡按它反推宽度。
    const drop = Math.max(h - span.min, span.max - h, 0);
    const edge: "slope" | "riser" =
      pad.edge === "auto" ? (drop <= stepUp ? "slope" : "riser") : pad.edge;
    const apron =
      edge !== "slope"
        ? 0
        : pad.apron === undefined || pad.apron === "auto"
          ? Math.min(24, drop / maxGrade)
          : Math.max(0, pad.apron);
    return { id: pad.id, owner: pad.owner, rect: pad.rect, h, edge, apron, priority: pad.priority ?? 0 };
  });

  const ramps = (plan.ramps ?? [])
    .slice()
    .sort((a, b) => (b.priority ?? 0) - (a.priority ?? 0) || (a.id < b.id ? -1 : a.id > b.id ? 1 : 0));

  const sample = (x: number, z: number): GroundSample => {
    for (const pad of pads) {
      if (contains(pad.rect, x, z)) return { h: pad.h, kind: "pad", owner: pad.id };
    }
    for (const ramp of ramps) {
      if (contains(ramp.rect, x, z)) return { h: rampHeight(ramp, x, z), kind: "ramp", owner: ramp.id };
    }
    // 收坡带：只在不落在任何平台/坡道内时生效，避免把两块平台之间的窄缝变成斜坡。
    let best: ResolvedPad | null = null;
    let bestDistance = Infinity;
    for (const pad of pads) {
      if (pad.apron <= EPS) continue;
      const d = distanceToRect(pad.rect, x, z);
      if (d > pad.apron) continue;
      if (d < bestDistance - EPS) {
        best = pad;
        bestDistance = d;
      }
    }
    if (best) {
      const base = fieldAt(x, z);
      const t = 1 - bestDistance / best.apron;
      const s = t * t * (3 - 2 * t);
      return { h: base + (best.h - base) * s, kind: "pad", owner: best.id };
    }
    if (field) {
      const h = fieldAt(x, z);
      const slope = fieldSlopeAt(x, z);
      const kind = kindAt(x, z);
      const band = classifyBand(h, slope, maskAt(x, z), criteria, kind);
      return { h, kind: "field", band };
    }
    return { h: 0, kind: "base" };
  };

  const heightAt = (x: number, z: number): number => sample(x, z).h;
  const padHeights = new Map(pads.map((pad) => [pad.id, pad.h] as const));

  return {
    plan,
    cell,
    heightAt,
    sample,
    padHeight: (id) => padHeights.get(id) ?? null,
    range: (rect, step) => rangeOf(heightAt, rect, step ?? cell),
    gradientAt: (x, z, out) => {
      const h = Math.max(0.05, cell * 0.5);
      const target = out ?? { x: 0, z: 0 };
      target.x = (heightAt(x + h, z) - heightAt(x - h, z)) / (2 * h);
      target.z = (heightAt(x, z + h) - heightAt(x, z - h)) / (2 * h);
      return target;
    },
    slopeAt,
    bandAt: (x, z) =>
      classifyBand(fieldAt(x, z), slopeAt(x, z), maskAt(x, z), criteria, kindAt(x, z)),
  };
}

// ── 装配体：一栋楼一个刚体基面 ──────────────────────────────

/** 装配件：相对装配体基面的堆叠高（米），**不含地面**。 */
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
export function seatAssemblies(plan: LayoutPlan, surface: GroundSurface, options: SeatOptions = {}): SeatResult {
  const diagnostics: GroundDiagnostic[] = [];
  const propsById = new Map(plan.props.map((prop) => [prop.id, prop] as const));
  const seatByProp = new Map<string, { baseY: number; localY: number }>();
  const assemblies: SeatedAssembly[] = [];

  for (const assembly of plan.assemblies ?? []) {
    const range = surface.range(assembly.rect);
    const baseY = seatValue(range, assembly.seat);
    const site = groundSiteOf(surface, assembly.rect);
    const footing = Math.max(0, baseY - site.edge.min);
    const skirt = baseY - range.min;
    // 楼板顶面：有楼面才抬一档（`SURFACE_LAYERS.deck`），没有就与基面齐平。
    // 产品拿这个数落板，读数与审计用的是同一个来源，不存在"板抬多少"的第二份解释。
    const deckTopY = baseY + (assembly.deck ? SURFACE_LAYERS.deck : 0);
    // 收口几何：声明了 `baseSkirt` 才由框架派生；深度取基础埋深，裙边高度取低侧落差，
    // 外挑取契约值。产品不在这里写常数——缺省 = 旧计划兼容（收口由产品自行决定）。
    const base: AssemblyBase | null = assembly.baseSkirt
      ? {
          depth: footing,
          overhang: assembly.baseSkirt.overhang,
          skirt,
        }
      : null;
    assemblies.push({
      id: assembly.id,
      baseY,
      range,
      edge: site.edge,
      skirt,
      footing,
      deckTopY,
      penetration: range.max - baseY,
      base,
    });
    const seen = new Set<string>();
    for (const part of assembly.parts) {
      if (!propsById.has(part.propId)) {
        diagnostics.push({
          severity: "warning",
          code: "ground/missing-part",
          message: `装配体 ${assembly.id} 的部件 ${part.propId} 不在 props 里`,
        });
        continue;
      }
      if (seen.has(part.propId)) {
        diagnostics.push({
          severity: "warning",
          code: "ground/duplicate-part",
          message: `装配体 ${assembly.id} 重复登记部件 ${part.propId}`,
        });
        continue;
      }
      seen.add(part.propId);
      seatByProp.set(part.propId, { baseY, localY: part.localY });
    }
  }

  const seatedIds = new Set(assemblies.map((assembly) => assembly.id));
  const props = plan.props.map((prop) => {
    const seat = seatByProp.get(prop.id);
    if (seat) {
      const y = seat.baseY + seat.localY;
      return y === prop.position.y ? prop : { ...prop, position: { ...prop.position, y } };
    }
    if (!options.seatLoose || prop.sit !== "ground") return prop;
    const localY = Number(prop.params.localY ?? 0) || 0;
    const y = surface.heightAt(prop.position.x, prop.position.z) + localY;
    return y === prop.position.y ? prop : { ...prop, position: { ...prop.position, y } };
  });

  return {
    plan: {
      ...plan,
      props,
      assemblies: plan.assemblies?.map((assembly) => {
        const seated = assemblies.find((item) => item.id === assembly.id);
        return seatedIds.has(assembly.id)
          ? {
              ...assembly,
              baseY: seated?.baseY ?? assembly.baseY,
              footing: seated?.footing ?? assembly.footing,
              // 收口契约随落位回写：基座深度/裙边高度以框架派生值为准。
              baseSkirt: seated?.base ?? assembly.baseSkirt,
            }
          : assembly;
      }),
    },
    assemblies,
    diagnostics,
  };
}

// ── 地面验收 ────────────────────────────────────────────────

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
export function auditGround(
  plan: LayoutPlan,
  surface: GroundSurface,
  options: GroundAuditOptions = {},
): GroundAuditResult {
  const penetrationTolerance = options.penetrationTolerance ?? 0.05;
  const shearTolerance = options.shearTolerance ?? 0.02;
  const padTolerance = options.padTolerance ?? 0.01;
  const drapeTolerance = options.drapeTolerance ?? 0.15;
  const issues: GroundIssue[] = [];
  const propsById = new Map(plan.props.map((prop) => [prop.id, prop] as const));

  let penetrationMax = 0;
  let footingMax = 0;
  let shearMax = 0;
  let deckMissing = 0;

  for (const assembly of plan.assemblies ?? []) {
    // 楼面：声明了的必须够厚；要求了楼面却没声明的直接判缺陷。
    // 两条都只查"声明的语义"，不猜几何——厚度是否真的建出来由产品自己的几何门禁管。
    if (assembly.deck) {
      if (!(assembly.deck.thickness >= MIN_DECK_THICKNESS)) {
        issues.push({
          code: "ground/deck-thickness",
          message:
            `装配体 ${assembly.id} 的楼板厚 ${assembly.deck.thickness.toFixed(3)}m，` +
            `低于 ${MIN_DECK_THICKNESS.toFixed(2)}m（再薄就是贴面，不是楼面）`,
          id: assembly.id,
        });
      }
    } else if (options.requireDeck && assembly.kind === "building") {
      deckMissing++;
      issues.push({
        code: "ground/no-deck",
        message: `装配体 ${assembly.id} 是建筑但没有声明楼面（deck）：楼内没有实体地板，只能靠地面与铺装`,
        id: assembly.id,
      });
    }

    const range = surface.range(assembly.rect);
    const penetration = range.max - assembly.baseY;
    if (penetration > penetrationMax) penetrationMax = penetration;
    if (penetration > penetrationTolerance) {
      issues.push({
        code: "ground/penetration",
        message:
          `装配体 ${assembly.id} 占地内地面最高 ${range.max.toFixed(2)}m，` +
          `基面 ${assembly.baseY.toFixed(2)}m，土高出基面 ${penetration.toFixed(2)}m`,
        id: assembly.id,
      });
    }

    // 基础埋深：只量声明了 `footing` 的装配体（产品回写实际几何深度）。
    // 没声明的旧计划不判——否则会把"还没建裙座"的历史数据当成缺陷刷满整张图。
    if (assembly.footing !== undefined) {
      const site = groundSiteOf(surface, assembly.rect);
      const required = Math.max(0, assembly.baseY - site.edge.min);
      if (required > footingMax) footingMax = required;
      if (assembly.base === "plinth" && required - assembly.footing > penetrationTolerance) {
        issues.push({
          code: "ground/footing",
          message:
            `装配体 ${assembly.id} 基面 ${assembly.baseY.toFixed(2)}m，外围最低 ${site.edge.min.toFixed(2)}m，` +
            `需要裙座 ${required.toFixed(2)}m，实际只有 ${assembly.footing.toFixed(2)}m`,
          id: assembly.id,
        });
      }
    }

    // 收口覆盖：声明了 `baseSkirt` 的建筑，基座/裙边必须把低侧与墙根盖住。
    // 只量契约语义，不猜几何——板是否真的铺出来由产品几何门禁管。
    if (assembly.baseSkirt && assembly.kind === "building") {
      const requiredSkirt = Math.max(0, assembly.baseY - range.min);
      if (requiredSkirt > assembly.baseSkirt.skirt + penetrationTolerance) {
        issues.push({
          code: "ground/base-skim",
          message:
            `装配体 ${assembly.id} 低侧落差 ${requiredSkirt.toFixed(2)}m，` +
            `裙边只有 ${assembly.baseSkirt.skirt.toFixed(2)}m，坡侧墙根未被盖住`,
          id: assembly.id,
        });
      }
    }

    const seen = new Set<string>();
    let shearMin = Infinity;
    let shearMaxLocal = -Infinity;
    for (const part of assembly.parts) {
      const prop = propsById.get(part.propId);
      if (!prop) {
        issues.push({
          code: "ground/missing-part",
          message: `装配体 ${assembly.id} 的部件 ${part.propId} 不在 props 里`,
          id: assembly.id,
        });
        continue;
      }
      if (seen.has(part.propId)) {
        issues.push({
          code: "ground/duplicate-part",
          message: `装配体 ${assembly.id} 重复登记部件 ${part.propId}`,
          id: assembly.id,
        });
        continue;
      }
      seen.add(part.propId);
      // 部件的"实际基面" = 落位 y − 自身堆叠高；同一装配体应当只有一个值。
      const base = prop.position.y - part.localY;
      if (base < shearMin) shearMin = base;
      if (base > shearMaxLocal) shearMaxLocal = base;
    }
    if (shearMin < Infinity && shearMaxLocal > -Infinity) {
      const shear = shearMaxLocal - shearMin;
      if (shear > shearMax) shearMax = shear;
      if (shear > shearTolerance) {
        issues.push({
          code: "ground/assembly-shear",
          message:
            `装配体 ${assembly.id} 的部件基面在 ${shearMin.toFixed(2)}~${shearMaxLocal.toFixed(2)}m 之间，` +
            `错台 ${shear.toFixed(2)}m（应共用同一基面）`,
          id: assembly.id,
        });
      }
    }
  }

  let padDropMax = 0;
  let padConflictShare = 0;
  for (const pad of plan.ground?.pads ?? []) {
    const stats = padStats(surface, pad);
    if (stats.drop > padDropMax) padDropMax = stats.drop;
    if (stats.mismatchShare > padConflictShare) padConflictShare = stats.mismatchShare;
    if (stats.drop > padTolerance) {
      issues.push({
        code: "ground/pad-flat",
        message: `平台 ${pad.id} 内高度落差 ${stats.drop.toFixed(2)}m，超过 ${padTolerance.toFixed(2)}m`,
        id: pad.id,
      });
    }
    // 被别的平台压掉：这不是"平台不平"，是两个平台抢同一块地（地块/房间重叠）。
    if (stats.mismatchShare > 0.02) {
      issues.push({
        code: "ground/pad-conflict",
        message:
          `平台 ${pad.id} 有 ${(stats.mismatchShare * 100).toFixed(0)}% 的面积被标高不同的平台覆盖` +
          `（${stats.foreignOwners.join(', ')}），要么让开、要么合并`,
        id: pad.id,
      });
    }
  }

  let surfaceDropMax = 0;
  for (const region of plan.zone?.surfaces ?? []) {
    const drop = surface.range(region.rect).drop;
    if (drop > surfaceDropMax) surfaceDropMax = drop;
    // 贴地是缺省（`drape !== false`）；这里只在"明确声明成平板却跨了坡"时报。
    if (region.drape === false && drop > drapeTolerance) {
      issues.push({
        code: "ground/drape",
        message:
          `表面分区 ${region.id} 跨 ${drop.toFixed(2)}m 落差却声明成平铺（drape:false），` +
          `单张平板会一侧埋进地、一侧悬空`,
        id: region.id,
      });
    }
  }

  // ─── 地形分区审计：陡坡露岩占比 / 分区冲突 / 边界落差 ───
  const terrain = terrainAudit(surface);
  if (terrain.bandConflictMax > drapeTolerance) {
    issues.push({
      code: "ground/band-conflict",
      message: `地形分区与坡度冲突度最大 ${terrain.bandConflictMax.toFixed(2)}：陡坡铺草或缓坡露岩，材质带与地形坡度脱节`,
    });
  }
  if (terrain.edgeDropMax > drapeTolerance) {
    issues.push({
      code: "ground/edge-drop",
      message: `高度场边界一圈最大落差 ${terrain.edgeDropMax.toFixed(2)}m，边界未平滑收边，存在垂直陡坎`,
    });
  }

  return {
    ok: issues.length === 0,
    issues,
    metrics: {
      pads: plan.ground?.pads.length ?? 0,
      assemblies: plan.assemblies?.length ?? 0,
      penetrationMax,
      footingMax,
      shearMax,
      padDropMax,
      padConflictShare,
      surfaceDropMax,
      deckMissing,
      slopeRockShare: terrain.slopeRockShare,
      bandConflictMax: terrain.bandConflictMax,
      edgeDropMax: terrain.edgeDropMax,
    },
  };
}

/**
 * 地形分区审计：扫高度场，统计陡坡露岩占比、分区—坡度冲突度、边界落差。
 *
 * 无高度场（纯平台/平地场景）时三项指标恒为 0，平地场景审计保持全绿、不按场景分叉。
 * 采样网格上限与 {@link rangeOf} 一致（64×64），不随占地放大无限加密。
 */
function terrainAudit(surface: GroundSurface): {
  slopeRockShare: number;
  bandConflictMax: number;
  edgeDropMax: number;
} {
  const field = surface.plan.field;
  if (!field) return { slopeRockShare: 0, bandConflictMax: 0, edgeDropMax: 0 };

  const { cell, x0, z0, nx, nz, heights } = field;
  if (nx <= 0 || nz <= 0 || heights.length < nx * nz) {
    return { slopeRockShare: 0, bandConflictMax: 0, edgeDropMax: 0 };
  }
  const sx = Math.max(1, Math.min(64, nx));
  const sz = Math.max(1, Math.min(64, nz));
  const criteria = field.bandCriteria;

  let rockCells = 0;
  let conflictMax = 0;
  let sampled = 0;
  // 边界一圈格高度：沿边界环顺序记录，用于量相邻格的局部突变（未平滑收边的陡坎），
  // 而不是边界一圈的全局极差——线性缓坡横贯全场时全局极差等于总高差，不代表边界有坎。
  const ring: Array<{ i: number; j: number; h: number }> = [];
  const H: number[][] = [];

  for (let j = 0; j < sz; j += 1) {
    H[j] = [];
    const z = z0 + cell * ((nz * j) / (sz - 1 || 1));
    for (let i = 0; i < sx; i += 1) {
      const x = x0 + cell * ((nx * i) / (sx - 1 || 1));
      const h = surface.heightAt(x, z);
      const slope = surface.slopeAt(x, z);
      const band = surface.bandAt(x, z);
      const kind = sampleKind(field, x, z);
      H[j][i] = h;
      sampled += 1;
      if (band === "rock") rockCells += 1;
      const conflict = bandConflictScore(band, slope, criteria, kind);
      if (conflict > conflictMax) conflictMax = conflict;
      if (i === 0 || i === sx - 1 || j === 0 || j === sz - 1) ring.push({ i, j, h });
    }
  }

  let edgeDrop = 0;
  if (ring.length > 0) {
    // 沿边界环取每条相邻边的局部高差；线性坡相邻格只差一格坡度，陡坎才会在相邻格出现突变。
    const inRing = (i: number, j: number) => i === 0 || i === sx - 1 || j === 0 || j === sz - 1;
    for (const p of ring) {
      const neighbors: Array<[number, number]> = [
        [p.i + 1, p.j],
        [p.i - 1, p.j],
        [p.i, p.j + 1],
        [p.i, p.j - 1],
      ];
      for (const [ni, nj] of neighbors) {
        if (ni < 0 || ni >= sx || nj < 0 || nj >= sz || !inRing(ni, nj)) continue;
        edgeDrop = Math.max(edgeDrop, Math.abs(H[p.j][p.i] - H[nj][ni]));
      }
    }
  }

  return {
    slopeRockShare: sampled > 0 ? rockCells / sampled : 0,
    bandConflictMax: conflictMax,
    edgeDropMax: edgeDrop,
  };
}

/**
 * 平台管辖范围内的高度统计。
 *
 * "平台内"只算**它自己**管辖的格：两块平台抢同一块地时，被压掉的那块不该报"不平"
 * （那不是地面问题，是重叠），所以分开算 `drop` 与 `foreignShare`。
 */
function padStats(
  surface: GroundSurface,
  pad: GroundPad,
): { drop: number; mismatchShare: number; foreignOwners: string[] } {
  const { rect } = pad;
  const step = surface.cell;
  const nx = Math.max(1, Math.min(64, Math.ceil((rect.max.x - rect.min.x) / step)));
  const nz = Math.max(1, Math.min(64, Math.ceil((rect.max.z - rect.min.z) / step)));
  let min = Infinity;
  let max = -Infinity;
  let total = 0;
  let mismatch = 0;
  const foreignOwners = new Set<string>();
  const ownHeight = surface.padHeight(pad.id);
  for (let j = 0; j <= nz; j++) {
    const z = rect.min.z + ((rect.max.z - rect.min.z) * j) / nz;
    for (let i = 0; i <= nx; i++) {
      const x = rect.min.x + ((rect.max.x - rect.min.x) * i) / nx;
      total += 1;
      const sample = surface.sample(x, z);
      if (sample.kind === "pad" && sample.owner !== pad.id) {
        // 同高的相邻平台互相压一格是常态（共墙、退让一格的走廊），不算冲突；
        // 只有标高不同却抢同一块地，才说明"谁该压平谁"没有答案。
        if (ownHeight === null || Math.abs(sample.h - ownHeight) > 0.01) {
          mismatch += 1;
          if (sample.owner) foreignOwners.add(sample.owner);
        }
        continue;
      }
      if (sample.h < min) min = sample.h;
      if (sample.h > max) max = sample.h;
    }
  }
  return {
    drop: min === Infinity ? 0 : max - min,
    mismatchShare: total > 0 ? mismatch / total : 0,
    foreignOwners: [...foreignOwners].sort(),
  };
}

// ── 工具 ────────────────────────────────────────────────────

/** 多个矩形并成外包矩形；空数组返回退化矩形。 */
export function unionGroundRect(rects: readonly GroundRect[]): GroundRect {
  if (rects.length === 0) return { min: { x: 0, z: 0 }, max: { x: 0, z: 0 } };
  let minX = Infinity;
  let minZ = Infinity;
  let maxX = -Infinity;
  let maxZ = -Infinity;
  for (const rect of rects) {
    if (rect.min.x < minX) minX = rect.min.x;
    if (rect.min.z < minZ) minZ = rect.min.z;
    if (rect.max.x > maxX) maxX = rect.max.x;
    if (rect.max.z > maxZ) maxZ = rect.max.z;
  }
  return { min: { x: minX, z: minZ }, max: { x: maxX, z: maxZ } };
}

export function groundRectContains(rect: GroundRect, x: number, z: number): boolean {
  return x >= rect.min.x && x <= rect.max.x && z >= rect.min.z && z <= rect.max.z;
}

export function groundRectArea(rect: GroundRect): number {
  return Math.max(0, rect.max.x - rect.min.x) * Math.max(0, rect.max.z - rect.min.z);
}

/** 区间取标高；`mid` 取区间中点（挖填平衡）。 */
export function seatValue(range: GroundRange, seat: GroundSeat): number {
  if (seat === "min") return range.min;
  if (seat === "max") return range.max;
  return (range.min + range.max) / 2;
}

/**
 * 候选占地的地形画像。
 *
 * `edge` 取占地外 `probe` 米的一圈（默认一个采样格）：平台边缘/外扩带已经落在圈外，
 * 量到的就是"楼真正站上去之后，脚边露出多少自然地面"。
 */
export function groundSiteOf(
  surface: GroundSurface,
  rect: GroundRect,
  probe = Math.max(1, surface.cell * 2.5),
): GroundSite {
  const range = surface.range(rect);
  const edge = ringRangeOf(surface, rect, probe);
  const mid = (range.min + range.max) / 2;
  // 压在哪些平台上、能不能被单块平台完整盖住：落位资格的硬条件（见 `crossesPadEdge`）。
  const touching: string[] = [];
  let covering = false;
  for (const pad of surface.plan.pads) {
    if (!groundRectsOverlap(pad.rect, rect)) continue;
    touching.push(pad.id);
    if (!covering && groundRectContainsRect(pad.rect, rect)) covering = true;
  }
  return {
    range,
    edge,
    drop: range.drop,
    midFill: Math.max(0, mid - edge.min),
    midCut: Math.max(0, edge.max - mid),
    maxSkirt: Math.max(0, range.max - edge.min),
    pads: touching,
    crossesPadEdge: touching.length > 0 && !covering,
  };
}

/** 两个矩形是否有正面积交叠（贴边不算）。 */
function groundRectsOverlap(a: GroundRect, b: GroundRect): boolean {
  return a.min.x < b.max.x && b.min.x < a.max.x && a.min.z < b.max.z && b.min.z < a.max.z;
}

/** `outer` 是否完整包住 `inner`（含贴边）。 */
function groundRectContainsRect(outer: GroundRect, inner: GroundRect): boolean {
  return (
    outer.min.x <= inner.min.x + EPS &&
    outer.min.z <= inner.min.z + EPS &&
    outer.max.x >= inner.max.x - EPS &&
    outer.max.z >= inner.max.z - EPS
  );
}

/** 沿矩形四边向外 `offset` 米的一圈高度区间（四角重复采样不影响 min/max）。 */
function ringRangeOf(surface: GroundSurface, rect: GroundRect, offset: number): GroundRange {
  const step = Math.max(0.5, surface.cell / 2);
  let min = Infinity;
  let max = -Infinity;
  let sum = 0;
  let count = 0;
  const add = (x: number, z: number): void => {
    const h = surface.heightAt(x, z);
    if (h < min) min = h;
    if (h > max) max = h;
    sum += h;
    count += 1;
  };
  for (let x = rect.min.x; x <= rect.max.x + EPS; x += step) {
    add(x, rect.min.z - offset);
    add(x, rect.max.z + offset);
  }
  for (let z = rect.min.z; z <= rect.max.z + EPS; z += step) {
    add(rect.min.x - offset, z);
    add(rect.max.x + offset, z);
  }
  if (count === 0) return { min: 0, max: 0, mean: 0, drop: 0 };
  return { min, max, mean: sum / count, drop: max - min };
}

function contains(rect: GroundRect, x: number, z: number): boolean {
  return x >= rect.min.x && x <= rect.max.x && z >= rect.min.z && z <= rect.max.z;
}

function areaOf(rect: GroundRect): number {
  return (rect.max.x - rect.min.x) * (rect.max.z - rect.min.z);
}

function distanceToRect(rect: GroundRect, x: number, z: number): number {
  const dx = Math.max(rect.min.x - x, 0, x - rect.max.x);
  const dz = Math.max(rect.min.z - z, 0, z - rect.max.z);
  return Math.hypot(dx, dz);
}

function rampHeight(ramp: GroundRamp, x: number, z: number): number {
  const min = ramp.axis === "x" ? ramp.rect.min.x : ramp.rect.min.z;
  const max = ramp.axis === "x" ? ramp.rect.max.x : ramp.rect.max.z;
  const span = max - min;
  if (span <= EPS) return ramp.from;
  const t = Math.min(1, Math.max(0, ((ramp.axis === "x" ? x : z) - min) / span));
  return ramp.from + (ramp.to - ramp.from) * t;
}

/**
 * 场采样：双线性，越界按最近格钳制（不产生外部悬崖）。
 */
function sampleField(field: GroundField, x: number, z: number): number {
  const { cell, x0, z0, nx, nz, heights } = field;
  if (nx <= 0 || nz <= 0 || heights.length < nx * nz) return 0;
  const fx = (x - x0) / cell;
  const fz = (z - z0) / cell;
  const cx = Math.min(nx - 1, Math.max(0, fx));
  const cz = Math.min(nz - 1, Math.max(0, fz));
  const i = Math.min(nx - 2 >= 0 ? nx - 2 : 0, Math.floor(cx));
  const j = Math.min(nz - 2 >= 0 ? nz - 2 : 0, Math.floor(cz));
  const tx = cx - i;
  const tz = cz - j;
  const at = (ii: number, jj: number): number => heights[jj * nx + ii];
  const i1 = Math.min(nx - 1, i + 1);
  const j1 = Math.min(nz - 1, j + 1);
  const h0 = at(i, j) + (at(i1, j) - at(i, j)) * tx;
  const h1 = at(i, j1) + (at(i1, j1) - at(i, j1)) * tx;
  return h0 + (h1 - h0) * tz;
}

/**
 * 分区掩码采样：与 {@link sampleField} 同一网格双线性插值；未给 masks 时返回中性 0.5。
 * 越界同样钳到最近格，避免边界掩码突变造成分区色带。
 */
function sampleMask(field: GroundField, x: number, z: number): number {
  const { cell, x0, z0, nx, nz, masks } = field;
  if (!masks || nx <= 0 || nz <= 0 || masks.length < nx * nz) return 0.5;
  const fx = (x - x0) / cell;
  const fz = (z - z0) / cell;
  const cx = Math.min(nx - 1, Math.max(0, fx));
  const cz = Math.min(nz - 1, Math.max(0, fz));
  const i = Math.min(nx - 2 >= 0 ? nx - 2 : 0, Math.floor(cx));
  const j = Math.min(nz - 2 >= 0 ? nz - 2 : 0, Math.floor(cz));
  const tx = cx - i;
  const tz = cz - j;
  const at = (ii: number, jj: number): number => masks[jj * nx + ii];
  const i1 = Math.min(nx - 1, i + 1);
  const j1 = Math.min(nz - 1, j + 1);
  const m0 = at(i, j) + (at(i1, j) - at(i, j)) * tx;
  const m1 = at(i, j1) + (at(i1, j1) - at(i, j1)) * tx;
  return clamp01(m0 + (m1 - m0) * tz);
}

/**
 * 结构格类型采样：最近格读取（离散标记不插值）；未给 kinds 或无法识别时返回 undefined。
 * 越界钳到最近格，与 {@link sampleField} 同一网格口径，避免边界标记突变造成分区跳变。
 */
function sampleKind(field: GroundField, x: number, z: number): CellBandKind | undefined {
  const { cell, x0, z0, nx, nz, kinds } = field;
  if (!kinds || nx <= 0 || nz <= 0 || kinds.length < nx * nz) return undefined;
  const i = Math.min(nx - 1, Math.max(0, Math.round((x - x0) / cell)));
  const j = Math.min(nz - 1, Math.max(0, Math.round((z - z0) / cell)));
  return bandCellKindOf(kinds[j * nx + i]) ?? undefined;
}

/**
 * 矩形的"内部"：四边各收进 `inset` 米。
 *
 * 用途只有一个——`h:'auto'` 取标高时避开边界过渡带。收到比半宽还窄就退化成中心十字，
 * 再窄就用中心点，保证窄条（走廊、散水）也有确定值。
 */
function interiorOf(rect: GroundRect, inset: number): GroundRect {
  const w = rect.max.x - rect.min.x;
  const d = rect.max.z - rect.min.z;
  const ix = Math.max(0, Math.min(inset, w / 2 - 1e-6));
  const iz = Math.max(0, Math.min(inset, d / 2 - 1e-6));
  return {
    min: { x: rect.min.x + ix, z: rect.min.z + iz },
    max: { x: rect.max.x - ix, z: rect.max.z - iz },
  };
}

function rangeOf(at: (x: number, z: number) => number, rect: GroundRect, cell: number): GroundRange {
  const width = Math.max(0, rect.max.x - rect.min.x);
  const depth = Math.max(0, rect.max.z - rect.min.z);
  const step = cell > 0 ? cell : DEFAULT_CELL;
  // 上限 64×64：装配体/平台都是十几米量级，1 格内 64 段已远密于任何几何精度。
  const nx = Math.max(1, Math.min(64, Math.ceil(width / step)));
  const nz = Math.max(1, Math.min(64, Math.ceil(depth / step)));
  let min = Infinity;
  let max = -Infinity;
  let sum = 0;
  let count = 0;
  for (let j = 0; j <= nz; j++) {
    const z = rect.min.z + (depth * j) / nz;
    for (let i = 0; i <= nx; i++) {
      const x = rect.min.x + (width * i) / nx;
      const h = at(x, z);
      if (h < min) min = h;
      if (h > max) max = h;
      sum += h;
      count += 1;
    }
  }
  if (count === 0) return { min: 0, max: 0, mean: 0, drop: 0 };
  return { min, max, mean: sum / count, drop: max - min };
}
