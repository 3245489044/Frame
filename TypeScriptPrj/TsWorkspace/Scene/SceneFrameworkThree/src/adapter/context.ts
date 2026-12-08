/**
 * Three 适配层的构建上下文。
 *
 * PropBuilder 只做“往上下文里加内容”，不直接管理场景生命周期：
 * 实例矩阵进 BatchCollector，碰撞进 ColliderSink，材质从 MaterialLibrary 取，
 * 逐帧逻辑通过 addUpdate 注册，释放逻辑通过 addDisposer 注册。
 */

import type { DiagnosticBag, Rng, ScenePlanObject } from "scene-framework";
import type { BatchCollector } from "./batches.js";
import type { MaterialLibrary } from "./materials.js";
import type { PlacementContext } from "./placement.js";

export type UpdateFn = (dt: number) => void;

/** 构建上下文同时满足 `PlacementContext`：可直接用 placeProp / placeAsset / placePart。 */
export interface BuildContext extends PlacementContext {
  readonly materials: MaterialLibrary;
  readonly batches: BatchCollector;
  readonly rng: Rng;
  readonly diagnostics: DiagnosticBag;
  addUpdate(update: UpdateFn): void;
  addDisposer(dispose: () => void): void;
}

/** kind → 内容构建器。未注册的 kind 只产生诊断，不产出任何对象。 */
export interface PropBuilder {
  readonly kind: string;
  build(
    ctx: BuildContext,
    params: Readonly<Record<string, unknown>>,
    object: ScenePlanObject,
  ): void;
}
