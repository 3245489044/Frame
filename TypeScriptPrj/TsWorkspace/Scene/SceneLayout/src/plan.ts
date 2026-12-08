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

import type { NormalizedLayoutConfig, LayoutRole } from "./config.js";
import { hashSeed } from "scene-framework";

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

export interface LayoutRoofSpec {
  readonly style: "flat" | "gable" | "shed" | "none";
  /** 坡高（米）；flat/none 为 0。 */
  readonly rise: number;
  /** 女儿墙高度（米）；0 表示无。 */
  readonly parapet: number;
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
}

export interface LayoutAnchor {
  readonly id: string;
  readonly kind: LayoutAnchorKind;
  readonly roomId: string;
  readonly position: Vec3;
  readonly yaw: number;
  readonly params: Readonly<Record<string, unknown>>;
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
  /** 全部开口；doors 是其中“两侧都是房间”的子集。 */
  readonly openings?: readonly LayoutOpening[];
}

/** 结构摘要的可选扩展部分：只有非空时才进入摘要，保证退化模式逐位一致。 */
export interface StructureDigestParts {
  readonly zone?: LayoutZone;
  readonly groups?: readonly LayoutGroup[];
  readonly openings?: readonly LayoutOpening[];
}

/** 结构摘要：房间、门、墙；有围合结构时追加 zone/groups/openings。 */
export function structureDigest(
  rooms: readonly LayoutRoom[],
  doors: readonly LayoutDoor[],
  walls: readonly LayoutWall[],
  parts?: StructureDigestParts,
): string {
  return digestOf({
    rooms,
    doors,
    walls,
    zone: parts?.zone,
    groups: parts?.groups && parts.groups.length > 0 ? parts.groups : undefined,
    openings: parts?.openings && parts.openings.length > 0 ? parts.openings : undefined,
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
  const hash = hashSeed("scene-layout", canonical(value));
  return hash.toString(16).padStart(8, "0");
}

/**
 * 稳定序列化：键排序、数字四舍五入到 1e-4、跳过 undefined。
 * 同一份计划在任何机器上都应产出同一个字符串（不含浮点尾差）。
 */
export function canonical(value: unknown): string {
  if (value === null) return "null";
  if (typeof value === "number") {
    if (!Number.isFinite(value)) return "null";
    const rounded = Math.round(value * 1e4) / 1e4;
    return JSON.stringify(Object.is(rounded, -0) ? 0 : rounded);
  }
  if (typeof value === "string" || typeof value === "boolean") return JSON.stringify(value);
  if (typeof value === "undefined") return "null";
  if (Array.isArray(value)) return `[${value.map(canonical).join(",")}]`;
  if (typeof value === "object") {
    const record = value as Record<string, unknown>;
    const keys = Object.keys(record)
      .filter((key) => record[key] !== undefined)
      .sort();
    return `{${keys.map((key) => `${JSON.stringify(key)}:${canonical(record[key])}`).join(",")}}`;
  }
  return "null";
}
