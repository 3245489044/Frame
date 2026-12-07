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
}

/** 结构摘要：房间、门、墙。不含内容，改 loot/spawn/decor 不应改变它。 */
export function structureDigest(
  rooms: readonly LayoutRoom[],
  doors: readonly LayoutDoor[],
  walls: readonly LayoutWall[],
): string {
  return digestOf({ rooms, doors, walls });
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
