/**
 * 场景声明契约。
 *
 * `loc` 是逻辑落点，不是身份：节点只声明“放什么 + 落在哪个 loc”，
 * 具体坐标由 LocProvider 反解。`matrix` 是命名坐标表，供 loc/placement 引用；
 * 框架禁止在节点上直接写坐标。
 */

import type { Vec3Input } from "./math/vec3.js";
import type { SlotRule } from "./geometry/slots.js";

/** 局部变换声明：位置、欧拉角（XYZ 弧度）、缩放。 */
export interface TransformDecl {
  pos?: Vec3Input;
  rot?: Vec3Input;
  scale?: Vec3Input;
}

/** 碰撞盒声明，尺寸为局部 AABB，offset 为局部中心偏移。 */
export interface ColliderDecl {
  size: Vec3Input;
  offset?: Vec3Input;
  /** 默认 true；false 时计划中不产出碰撞体。 */
  enabled?: boolean;
}

/**
 * 逻辑落点声明。二选一：
 * - `at`：直接给出坐标（内联变换或引用 matrix 名称），产生一个落点；
 * - `placements`：引用 placement id 数组，产生多个落点（多落点必须显式列出）。
 */
export interface LocDecl {
  at?: string | TransformDecl;
  placements?: readonly string[];
  /** 落点默认参数，会被 PlacementDecl.params 覆盖。 */
  params?: Readonly<Record<string, unknown>>;
  tags?: readonly string[];
}

/**
 * 具体落点。parent 指向另一个 placement，坐标按父级链合成。
 * params 会覆盖 loc 与 node 的参数。
 */
export interface PlacementDecl {
  id: string;
  parent?: string;
  transform: TransformDecl;
  params?: Readonly<Record<string, unknown>>;
  tags?: readonly string[];
}

/** 内容节点：kind 对应适配层的 PropBuilder。 */
export interface NodeDecl {
  id: string;
  loc: string;
  kind: string;
  params?: Readonly<Record<string, unknown>>;
  tags?: readonly string[];
  collider?: ColliderDecl;
  /**
   * 面组分槽规则：把本节点网格的三角按顶点标签 / 法线朝向分到材质槽。
   * `slot` 即目标材质（槽位）id；规则靠前优先命中，未命中归默认槽。
   * 装配层据此调槽位桥接拆 primitive；纯声明，不携带函数。
   */
  slots?: readonly SlotRule[];
}

/** 语义锚点：出生点、撤离点、中继、搜刮箱等。 */
export interface AnchorDecl {
  id: string;
  loc: string;
  /** 语义类型，默认 "anchor"。 */
  kind?: string;
  params?: Readonly<Record<string, unknown>>;
  tags?: readonly string[];
}

/** 一个场景的完整声明。 */
export interface SceneDecl {
  id: string;
  version: number;
  /**
   * 场景级能力位（如 `fixed-layout` / `procgen` / `destructible`）。
   *
   * 框架不解释这些字符串，只保证它们随计划透传到装配层——装配层据此选分支，
   * 而不是再由调用方另传一个参数（那会让"这张图是什么"出现两份来源）。
   */
  capabilities?: readonly string[];
  /** 命名坐标表。loc.at / placement 可引用，避免坐标散落在节点里。 */
  matrix?: Readonly<Record<string, TransformDecl>>;
  /** 逻辑落点词表。 */
  locs: Readonly<Record<string, LocDecl>>;
  /** 具名落点定义，可被 loc 引用，也可互相嵌套。 */
  placements?: readonly PlacementDecl[];
  nodes: readonly NodeDecl[];
  anchors?: readonly AnchorDecl[];
}
