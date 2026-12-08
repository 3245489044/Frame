/**
 * ScenePlan：声明 + LocProvider 反解后的纯数据结果。
 *
 * 适配层只消费这里的数据，不再读取 SceneDecl，也不重新计算坐标。
 * objects 是 (node × placement) 的连接结果；同一节点在多个落点会产出多条。
 */

import type { Diagnostic } from "./diagnostics.js";
import type { SlotRule } from "./geometry/slots.js";
import type { Mat4 } from "./math/mat4.js";
import type { Vec3 } from "./math/vec3.js";

export interface ScenePlanObject {
  /** 计划内唯一：`${nodeId}::${placementId}`。 */
  key: string;
  /** 节点 id，多落点时重复。 */
  id: string;
  kind: string;
  loc: string;
  placementId: string;
  matrix: Mat4;
  position: Vec3;
  /** 节点参数 + 落点参数（落点覆盖节点）。 */
  params: Readonly<Record<string, unknown>>;
  tags: readonly string[];
  /**
   * 面组分槽规则（来自 `NodeDecl.slots`）。计划是适配层唯一的数据来源，
   * 因此必须随对象一起透传——否则声明里的槽位在装配层读到之前就丢了。
   */
  slots?: readonly SlotRule[];
}

export interface ScenePlanAnchor {
  key: string;
  id: string;
  kind: string;
  loc: string;
  placementId: string;
  matrix: Mat4;
  position: Vec3;
  params: Readonly<Record<string, unknown>>;
  tags: readonly string[];
}

export interface ScenePlanCollider {
  nodeId: string;
  placementId: string;
  /** 世界空间 AABB。 */
  min: Vec3;
  max: Vec3;
}

export interface ScenePlan {
  sceneId: string;
  version: number;
  /**
   * 场景能力位（来自 `SceneDecl.capabilities`，原样透传）。
   *
   * 装配层只能从这里判断"这张图是固定布局还是随机布局、能不能破坏"-- 不许
   * 自己再挂一个旁路参数，否则同一事实会有两份来源。
   */
  capabilities?: readonly string[];
  objects: readonly ScenePlanObject[];
  anchors: readonly ScenePlanAnchor[];
  colliders: readonly ScenePlanCollider[];
  diagnostics: readonly Diagnostic[];
}
