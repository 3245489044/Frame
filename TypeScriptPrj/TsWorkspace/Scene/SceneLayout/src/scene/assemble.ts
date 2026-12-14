/**
 * 计划 → SceneDecl 桥。
 *
 * 这是布局进入渲染管线的最小接缝：房间出地板节点，墙段出带碰撞的墙节点，门出洞口节点，
 * 物件与锚点原样映射。kind 全部可配置，默认值只是占位词表，不绑定任何产品素材。
 *
 * 产物可以直接交给 scene-framework 的 planScene()，与现有 ScenePlan 消费链一致。
 *
 * 实体族映射已下沉到 `assemble-*` 子模块；本入口只负责持有 matrix/locs 落点表、
 * 按原顺序编排各实体族映射并汇总 SceneDecl。
 */

import type { AnchorDecl, NodeDecl, SceneDecl, TransformDecl } from "scene-framework";

import type { LayoutPlan } from "../plan.js";
import { createRegistrar, type LayoutSceneOptions } from "./assemble-types.js";
import { pushDoors, pushFloors, pushSurfaces, pushWalls } from "./assemble-spaces.js";
import { pushAnchors, pushProps } from "./assemble-items.js";
import { pushGateSlots, pushGroups, pushStairs } from "./assemble-structure.js";

export function layoutToSceneDecl(plan: LayoutPlan, options: LayoutSceneOptions = {}): SceneDecl {
  const matrix: Record<string, TransformDecl> = {};
  const locs: Record<string, { at: string }> = {};
  const nodes: NodeDecl[] = [];
  const anchors: AnchorDecl[] = [];
  const place = createRegistrar(matrix, locs);

  // 编排顺序与原桥逐字一致：地板 → 表面分区 → 墙 → 门 → 物件 → 楼组 → 大门槽位 → 楼梯 → 锚点。
  pushFloors(plan, options, place, nodes);
  pushSurfaces(plan, place, nodes);
  pushWalls(plan, options, place, nodes);
  pushDoors(plan, options, place, nodes);
  pushProps(plan, options, place, nodes);
  pushGroups(plan, options, place, nodes);
  pushGateSlots(plan, options, place, nodes);
  pushStairs(plan, options, place, nodes);
  pushAnchors(plan, options, place, anchors);

  return {
    id: options.id ?? "scene.layout",
    version: options.version ?? 1,
    matrix,
    locs,
    nodes,
    anchors,
  };
}

/**
 * 外壳顶面与屋顶板片统一在 `shell.ts`：声明节点和出壳几何必须同一口径，
 * 否则"节点写着 9 米、屋顶画在 6 米"这种账，只有在截图里才看得出来。
 */

export type { LayoutSceneOptions } from "./assemble-types.js";
