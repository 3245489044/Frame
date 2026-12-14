/**
 * 布局计划：生成器的唯一输出契约。
 *
 * 纯数据、可序列化、可做哈希：房间是格矩形，门是墙上的一段开口，墙是按门洞切好的
 * 线段，锚点/物件是房间内的世界坐标。前端（SceneFramework / 产品）只消费这份计划。
 *
 * digest 只覆盖空间结构（rooms/doors/walls），contentDigest 覆盖内容（props/anchors）；
 * 两条摘要分开，才能证明“改战利品不改布局”。
 */

import type { Diagnostic, Vec3 } from "scene-framework";
import { canonical, digestOf as digestOfScope } from "scene-framework";

import type { NormalizedLayoutConfig, LayoutRole } from "./config.js";
import type { GroundPlan, LayoutAssembly } from "./ground/ground.js";

export type LayoutAnchorKind = "entry" | "exit" | "loot" | "spawn";

export interface LayoutGridInfo {
  readonly cell: number;
  readonly width: number;
  readonly depth: number;
  readonly margin: number;
  readonly worldWidth: number;
  readonly worldDepth: number;
}

/** 格矩形，单位格；只允许整数。 */
export interface LayoutGridRect {
  readonly x: number;
  readonly z: number;
  readonly w: number;
  readonly d: number;
}

/** 世界坐标矩形（米）。 */
export interface LayoutRect {
  readonly min: { readonly x: number; readonly z: number };
  readonly max: { readonly x: number; readonly z: number };
}

/** 空间的语义类：室内房间 / 院子 / 街道。 */
export type SpaceKind = "room" | "yard" | "street";

/** 围合组：structure 有外壳（产品叫“建筑”），open 只是成组的地块。 */
export type GroupKind = "structure" | "open";

/** 墙段角色：建筑外立面 / 组内隔墙 / 场地围墙。 */
export type EnclosureRole = "facade" | "partition" | "perimeter";

export interface LayoutRoom {
  readonly id: string;
  readonly index: number;
  /** 语义角色：entry / main / branch / exit。 */
  readonly role: LayoutRole;
  readonly grid: LayoutGridRect;
  /** 世界空间平面范围（米）。 */
  readonly min: { readonly x: number; readonly z: number };
  readonly max: { readonly x: number; readonly z: number };
  readonly center: Vec3;
  readonly templateId?: string;
  readonly doorIds: readonly string[];
  readonly tags: readonly string[];
  /** 空间视图（退化模式不产出）。 */
  readonly kind?: "room";
  readonly rects?: readonly LayoutRect[];
  readonly area?: number;
  readonly groupId?: string;
  readonly contentKey?: string;
  /** 房间用途身份 id（来自 `purposes` 表）；未分配时缺省。不属于结构几何，不进结构摘要。 */
  readonly purposeId?: string;
  /** 所属空间区块实体 id（`LayoutCluster.id`）；退化模式 / 非成团房间不写。 */
  readonly clusterId?: string;
  /** 楼层层号（0 = 首层）。单层建筑不写，保证旧摘要逐位不变。 */
  readonly level?: number;
  /** 该层楼面标高（米）；单层为 0 时不写。 */
  readonly baseY?: number;
  /**
   * 竖向归属层 id（框架层锚点）：由场景侧装配竖向栈时回填，标明本空间长在地表/地下/架空/屋顶哪一层。
   * 缺省未写时由框架按 `level` / 模式回退解析；新增层形态不改变本契约形状。
   */
  readonly layerId?: string;
}

export interface LayoutDoor {
  readonly id: string;
  readonly index: number;
  readonly a: string;
  readonly b: string;
  /** 墙线方向：x 表示沿 x 延伸，z 表示沿 z 延伸。 */
  readonly wallAxis: "x" | "z";
  /** 墙线固定坐标（米）：wallAxis=x 时为 z，wallAxis=z 时为 x。 */
  readonly coord: number;
  readonly center: Vec3;
  readonly width: number;
  /** 开口沿墙线的世界区间。 */
  readonly span: readonly [number, number];
  /** 层号；单层不写。 */
  readonly level?: number;
}

export interface LayoutWall {
  readonly id: string;
  readonly index: number;
  readonly axis: "x" | "z";
  readonly coord: number;
  readonly from: number;
  readonly to: number;
  readonly thickness: number;
  readonly height: number;
  readonly center: Vec3;
  /** 该段墙归属的房间（共享墙会有多个）。 */
  readonly roomIds: readonly string[];
  /** 该墙线上被切掉的门 id，仅供调试。 */
  readonly openings: readonly string[];
  /** 围合角色；只在“有外壳的组”模式下产出，退化模式为 undefined。 */
  readonly role?: EnclosureRole;
  /** 归属的围合组 id（facade/partition）。 */
  readonly groupId?: string;
  /** 层号；单层不写。 */
  readonly level?: number;
}

/** 空间：矩形集合的可用区域。单矩形时与旧 LayoutRoom 同构。 */
export interface LayoutSpace {
  readonly id: string;
  readonly index: number;
  readonly kind: SpaceKind;
  readonly rects: readonly LayoutRect[];
  /** 并集面积（平方米），不是矩形乘积。 */
  readonly area: number;
  readonly center: Vec3;
  /** 所属围合组；户外空间指向 zone id。 */
  readonly groupId: string;
  /** 产品目录键，框架不解释。 */
  readonly contentKey?: string;
  readonly tags: readonly string[];
}

/** 屋顶族风格。 */
export type RoofStyle = "flat" | "gable" | "shed" | "hip" | "none";

/** 合法屋顶风格清单：类型与校验共用同一份，避免白名单漏档。 */
export const ROOF_STYLES: readonly RoofStyle[] = ["flat", "gable", "shed", "hip", "none"];

/**
 * 屋顶规格：纯数据契约，几何由 {@link RoofPlanner} 按族规则展开。
 *
 * 过去 gable/shed 只回传 `rise`，坡面三角形不在框架展开，下游各自斜放一块板，
 * 于是出现一平一陡、板缘插地、檐口失控。这里把坡顶几何参数收进契约：
 * 脊向、出檐、坡度、檐口高全部由框架派生，产品只选族与风格。
 */
export interface LayoutRoofSpec {
  readonly style: RoofStyle;
  /** 坡高（米）；flat/none 为 0。脊线高出檐口的垂直距离。 */
  readonly rise: number;
  /** 女儿墙高度（米）；0 表示无。仅 flat 屋面使用，坡顶用封檐 + 脊饰替代。 */
  readonly parapet: number;
  /**
   * 脊线走向：`x` = 脊沿 x 轴延伸（坡面朝 z 向两侧下）；`z` = 脊沿 z 轴延伸。
   * 缺省由围合矩形短边自动判定（脊平行于长边）。
   */
  readonly ridgeAxis?: "x" | "z";
  /** 四边出檐量（米），相对墙外皮；缺省 0.4。四边一致，禁止各边不同。 */
  readonly overhang?: number;
  /** 坡面坡度角（度）；与 `rise` 二选一，缺省按 `rise / 半跨` 派生。 */
  readonly pitchDeg?: number;
  /** 檐口相对楼面层顶的抬高（米）；缺省 0，檐口压在墙顶。 */
  readonly eaveLift?: number;
}

/** 一片坡面的几何描述：由 Planner 从围合矩形 + 族规则推出。 */
export interface RoofSlope {
  /** 坡面朝向：north / south / east / west（相对脊向）。 */
  readonly side: "north" | "south" | "east" | "west";
  /** 坡面顶点世界坐标（米，墙顶基面）；檐口边低、脊线边高。双坡为四点，四坡端坡为三角形三点。 */
  readonly corners: readonly Vec3[];
  /** 坡面坡度角（度）。 */
  readonly pitchDeg: number;
  /** 坡面水平投影宽度（米，半跨）。 */
  readonly halfSpan: number;
}

/** 屋顶展开结果：脊线、坡面、檐口线、出檐量。 */
export interface RoofPlan {
  /** 所属组 id。 */
  readonly groupId: string;
  readonly style: RoofStyle;
  /** 脊线两端世界坐标（米）；flat/none 退化为矩形中线。 */
  readonly ridge: readonly [Vec3, Vec3];
  /** 坡面列表；flat 为空数组。 */
  readonly slopes: readonly RoofSlope[];
  /** 四边出檐量（米）。 */
  readonly overhang: number;
  /** 檐口标高（米，世界）。 */
  readonly eaveY: number;
  /** 脊线标高（米，世界）。 */
  readonly ridgeY: number;
}

/** 外壳：纯数据规格，几何由产品构建。 */
export interface LayoutShell {
  readonly height: number;
  readonly roof: LayoutRoofSpec;
  /** 立面/材质档，产品解释。 */
  readonly profileKey: string;
  /** 对外开口 id。 */
  readonly openingIds: readonly string[];
}

/** 围合组：一组连通空间 + 可选外壳。 */
export interface LayoutGroup {
  readonly id: string;
  readonly index: number;
  readonly kind: GroupKind;
  readonly spaceIds: readonly string[];
  /** 空间并集（格），可 L/T 形。 */
  readonly footprint: readonly LayoutGridRect[];
  readonly shell?: LayoutShell;
  /** 层号；多楼层建筑里每组 = 一栋楼的一层。 */
  readonly level?: number;
  /** 该层楼面标高（米）；单层不写。 */
  readonly baseY?: number;
  /** 所属空间区块实体 id（`LayoutCluster.id`）；退化模式不写。 */
  readonly clusterId?: string;
}

/**
 * 空间区块一等实体：把同一槽位（envelope）下的各层组、房间、楼层、楼梯聚成一个区块。
 *
 * 层无关：地表楼栋、地牢区块都是本实体的特例。框架原先按"层组"产出 `LayoutGroup`，
 * 多层建筑每层各成一组，区块身份要靠 `index / level / stairs` 反推；本实体把这些旁挂数据
 * 在规划层成组，产品侧按一个装配单元消费，不再逐组重建身份。
 *
 * 口径：纯中性空间结构，不绑定任何风格包；外壳可选（地牢 / 开敞区块可不挂结构外壳）；
 * `formHint` 为中性形制提示，取值由布局形态推断，产品据此到包目录选形制，框架不解释取值。
 */
export interface LayoutCluster {
  readonly id: string;
  /** 区块槽位包络（格坐标）；来自放置阶段的 envelope 矩形，规划阶段保留上计划。 */
  readonly envelope: LayoutGridRect;
  /** 本区块各层组的 `LayoutGroup.id`（首层在前，层号升序）。 */
  readonly levelGroups: readonly string[];
  /** 本区块房间 id 全集。 */
  readonly roomIds: readonly string[];
  /** 楼层清单（沿用 `LayoutFloorInfo`）。 */
  readonly floors: readonly LayoutFloorInfo[];
  /** 本区块层间楼梯（沿用 `LayoutStair`）。 */
  readonly stairs: readonly LayoutStair[];
  /** 外壳规格（沿用 `LayoutShell`，中性屋面族）；可选——地牢 / 开敞区块可不挂结构外壳。 */
  readonly shell?: LayoutShell;
  /**
   * 中性形制提示（框架不绑定风格包）；缺省由产品按包内候选形制反推。
   */
  readonly formHint?: string;
}

/** @deprecated 兼容旧名：地表语境的"楼栋"即空间区块，等同 `LayoutCluster`。 */
export type LayoutBuilding = LayoutCluster;

/**
 * 层间楼梯：连接下层房间 a 与上层房间 b，`rect` 是两房重叠区的世界矩形（楼梯井）。
 *
 * 渲染侧据此在楼板上开洞并摆梯段；`width` 是梯段净宽，`rise` 是一层的高度。
 */
export interface LayoutStair {
  readonly id: string;
  readonly index: number;
  readonly a: string;
  readonly b: string;
  readonly fromLevel: number;
  readonly toLevel: number;
  /** 楼梯井（世界矩形，米）。 */
  readonly rect: LayoutRect;
  /** 梯段净宽（米）。 */
  readonly width: number;
  /** 起/止标高（米）。 */
  readonly baseY: number;
  readonly topY: number;
  /** 沿哪个轴爬升；`x` 表示沿 x 方向走。 */
  readonly axis: "x" | "z";
  readonly profileKey: string;
  /** 竖向归属层 id：经底端房间继承，缺省未写时由框架回退解析。 */
  readonly layerId?: string;
}

/** 楼层信息：层号、楼面标高与层高。 */
export interface LayoutFloorInfo {
  readonly level: number;
  readonly baseY: number;
  readonly height: number;
}

/** 开口：b 为 null 表示通向室外。 */
export interface LayoutOpening {
  readonly id: string;
  readonly index: number;
  readonly a: string;
  readonly b: string | null;
  readonly wallAxis: "x" | "z";
  readonly coord: number;
  readonly span: readonly [number, number];
  readonly width: number;
  readonly height?: number;
  /** door / shutter / gap / window，产品解释。 */
  readonly profileKey: string;
  /** 所属层号；单层不写。同一墙线每层各有一段墙，产品按这个字段认宿主。 */
  readonly level?: number;
}

export type GateSide = "west" | "east" | "north" | "south";

export interface LayoutGate {
  readonly id: string;
  readonly side: GateSide;
  readonly center: { readonly x: number; readonly z: number };
  readonly width: number;
}

/** 周长设施（角楼、灯杆等）；kind 与 params 由产品解释。 */
export interface LayoutPerimeterFeature {
  readonly id: string;
  readonly kind: string;
  readonly position: Vec3;
  readonly params: Readonly<Record<string, unknown>>;
}

/** 地面表面区域：一块矩形地面用哪种材质/脚步声；纯数据，不含 THREE。 */
export interface LayoutSurfaceRegion {
  readonly id: string;
  /** 表面键：产品侧映射到材质与脚步声（concrete/metal/asphalt/dirt/gravel/wood/water）。 */
  readonly surface: string;
  readonly rect: LayoutRect;
  /**
   * 是否按地面切开：**缺省为 `true`**（跨坡时按地面格细分这张面）。
   *
   * 为什么要翻转缺省：CAD 里"一块铺装是一张面"是常态，但在这类起伏场地上，
   * 单张平板只取一个高度，跨坡必然一侧埋土、一侧悬空。所以"贴地"才是安全缺省，
   * 只有明确知道这块面是水平的（机库地坪、室内楼板）才写 `drape: false`；
   * 那样一旦它真的跨了坡，`ground/drape` 会把它报出来。
   */
  readonly drape?: boolean;
  /** 可选渲染参数（如散布种子），原样透传给产品装配层。 */
  readonly params?: Readonly<Record<string, unknown>>;
}

/** 场地：可玩范围 + 周长设施 + 表面分区。 */
export interface LayoutZone {
  readonly id: string;
  readonly bounds: LayoutGridRect;
  readonly gates: readonly LayoutGate[];
  readonly features: readonly LayoutPerimeterFeature[];
  readonly surfaces?: readonly LayoutSurfaceRegion[];
}

export interface LayoutPropCollider {
  readonly size: Vec3;
  readonly offset?: Vec3;
}

export interface LayoutProp {
  readonly id: string;
  readonly roomId: string;
  readonly kind: string;
  readonly position: Vec3;
  readonly yaw: number;
  readonly params: Readonly<Record<string, unknown>>;
  readonly collider?: LayoutPropCollider;
  readonly templateId?: string;
  /** 占地尺寸（米，已按 yaw 旋转）：[沿 x, 沿 z]。自动排布必填，模板路径可缺省。 */
  readonly footprint?: readonly [number, number];
  /** 产出该物件的资产 id（自动排布）。 */
  readonly assetId?: string;
  /** 产出该物件的房间骨架 id（自动排布）。 */
  readonly archetypeId?: string;
  /**
   * 贴地策略：`ground` 按点高落位（散件），`deck` 已是固定楼面（一栋楼的楼板/家具），
   * `parent` 跟随装配体基面（屋顶件、女儿墙）。装配体成员由 `assemblies` 决定，这里不重复。
   */
  readonly sit?: "ground" | "deck" | "parent";
  /**
   * 竖向归属层 id：经所属房间继承，缺省未写时由框架回退解析。与房间 `layerId` 口径一致。
   */
  readonly layerId?: string;
}

export interface LayoutAnchor {
  readonly id: string;
  readonly kind: LayoutAnchorKind;
  readonly roomId: string;
  readonly position: Vec3;
  readonly yaw: number;
  readonly params: Readonly<Record<string, unknown>>;
  /** 竖向归属层 id：经所属房间继承，缺省未写时由框架回退解析。 */
  readonly layerId?: string;
}

export interface LayoutPlan {
  readonly seed: string;
  readonly digest: string;
  readonly contentDigest: string;
  readonly config: NormalizedLayoutConfig;
  readonly grid: LayoutGridInfo;
  readonly rooms: readonly LayoutRoom[];
  readonly doors: readonly LayoutDoor[];
  readonly walls: readonly LayoutWall[];
  readonly props: readonly LayoutProp[];
  readonly anchors: readonly LayoutAnchor[];
  readonly diagnostics: readonly Diagnostic[];
  /** 空间视图（含户外空间）；退化模式可缺省，房间即空间。 */
  readonly spaces?: readonly LayoutSpace[];
  /** 场地与周长设施；退化模式缺省。 */
  readonly zone?: LayoutZone;
  /** 围合组；退化模式缺省（等价于单组无外壳）。 */
  readonly groups?: readonly LayoutGroup[];
  /** 空间区块清单：同一 envelope 的各层组聚成一个区块（地表楼栋 / 地牢区块）；退化模式缺省。 */
  readonly clusters?: readonly LayoutCluster[];
  /** @deprecated 兼容旧名：等同 `clusters`。 */
  readonly buildings?: readonly LayoutCluster[];
  /** 全部开口；doors 是其中“两侧都是房间”的子集。 */
  readonly openings?: readonly LayoutOpening[];
  /**
   * 每间房分到的内容程序（roomId → id + 不透明标签）。
   * 只有配了 `contentPrograms` 才存在；不进结构摘要（内容归属不是几何）。
   */
  readonly programs?: Readonly<Record<string, LayoutRoomProgram>>;
  /**
   * 每间房分到的用途身份（roomId → purposeId）。
   * 只有配了 `purposes` 才存在；与 programs 解耦，不进结构摘要。
   */
  readonly purposes?: Readonly<Record<string, string>>;
  /** 楼层清单；单层（`levels.count` 全 1）不产出，保持旧计划形状。 */
  readonly floors?: readonly LayoutFloorInfo[];
  /** 层间楼梯；单层不产出。 */
  readonly stairs?: readonly LayoutStair[];
  /**
   * 地面：房间地坪 / 建筑地块 / 铺装压平的唯一真值。
   * 缺省表示"这张场景没有地面起伏"（平地），此时一切按 y=0 解释，旧计划形状不变。
   */
  readonly ground?: GroundPlan;
  /**
   * 装配体：必须共用同一基面的物件组（一栋楼 = 一个装配体）。
   * 缺省时不做装配体落位，逐件 y 原样消费。
   */
  readonly assemblies?: readonly LayoutAssembly[];
}

/** 房间 → 内容程序：`data` 是产品挂的不透明标签，框架原样透传。 */
export interface LayoutRoomProgram {
  readonly id: string;
  readonly data?: Readonly<Record<string, unknown>>;
}

/** 结构摘要的可选扩展部分：只有非空时才进入摘要，保证退化模式逐位一致。 */
export interface StructureDigestParts {
  readonly zone?: LayoutZone;
  readonly groups?: readonly LayoutGroup[];
  readonly openings?: readonly LayoutOpening[];
  /** 层间楼梯：多楼层时是结构的一部分（影响可走性），单层为空不入摘要。 */
  readonly stairs?: readonly LayoutStair[];
}

/** 结构摘要：房间、门、墙；有围合结构时追加 zone/groups/openings。 */
export function structureDigest(
  rooms: readonly LayoutRoom[],
  doors: readonly LayoutDoor[],
  walls: readonly LayoutWall[],
  parts?: StructureDigestParts,
): string {
  return digestOf({
    // `contentKey` / `purposeId` 是"这间房分到什么内容程序/用途身份"，属于内容归属，
    // 不是结构：算进结构摘要会让"改 program/purpose 表"看起来像改了房间几何，而实际几何一位没动。
    rooms: rooms.map(({ contentKey, purposeId, ...rest }) => rest),
    doors,
    walls,
    zone: parts?.zone,
    groups: parts?.groups && parts.groups.length > 0 ? parts.groups : undefined,
    openings: parts?.openings && parts.openings.length > 0 ? parts.openings : undefined,
    stairs: parts?.stairs && parts.stairs.length > 0 ? parts.stairs : undefined,
  });
}

/** 内容摘要：物件与锚点。 */
export function contentDigestOf(
  props: readonly LayoutProp[],
  anchors: readonly LayoutAnchor[],
): string {
  return digestOf({ props, anchors });
}

function digestOf(value: unknown): string {
  return digestOfScope("scene-layout", value);
}

/** 稳定序列化由 scene-framework 统一；包内继续公开同一符号，调用方不变。 */
export { canonical };
