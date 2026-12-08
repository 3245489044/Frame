/**
 * 场景实例：消费 ScenePlan，构建 THREE.Group，并管理逐帧更新与释放。
 *
 * 适配层不读取 SceneDecl，也不重新计算坐标——所有落点来自 plan.objects。
 */

import * as THREE from "three";
import {
  type Diagnostic,
  DiagnosticBag,
  type ScenePlan,
  createRng,
  hashSeed,
} from "scene-framework";
import { BatchCollector } from "./batches.js";
import type { BuildContext, PropBuilder, UpdateFn } from "./context.js";
import { MaterialLibrary } from "./materials.js";
import type { AssetLibrary } from "./assets.js";
import { PropRegistry } from "./registry.js";
import { type ColliderSink, ArrayColliderSink } from "../physics/sink.js";

export interface BuildSceneOptions {
  registry: PropRegistry;
  materials: MaterialLibrary;
  /** GLB 资产库；提供后 GLB 道具可用，且其几何/材质不随 SceneInstance 释放。 */
  assets?: AssetLibrary;
  /** 碰撞输出；默认收集到内部数组，可通过 SceneInstance.colliders 读取。 */
  colliders?: ColliderSink;
  /** 过程化行为种子；默认由 sceneId + version 派生。 */
  seed?: number;
  /** 共享单位盒；省略时由实例创建并在 dispose 释放。 */
  unitBox?: THREE.BoxGeometry;
}

export interface SceneInstance {
  readonly root: THREE.Group;
  readonly colliders: ColliderSink;
  readonly diagnostics: readonly Diagnostic[];
  update(dt: number): void;
  dispose(): void;
}

/** 把纯数据 ScenePlan 构建成 THREE 场景实例。 */
export function buildScene(plan: ScenePlan, options: BuildSceneOptions): SceneInstance {
  const root = new THREE.Group();
  root.name = plan.sceneId;

  const diagnostics = new DiagnosticBag();
  diagnostics.merge(plan.diagnostics);

  const batches = new BatchCollector();
  const colliders = options.colliders ?? new ArrayColliderSink();
  const unitBox = options.unitBox ?? new THREE.BoxGeometry(1, 1, 1);
  const ownsUnitBox = options.unitBox === undefined;
  const rng = createRng(options.seed ?? hashSeed(plan.sceneId, plan.version));
  const updaters: UpdateFn[] = [];
  const disposers: Array<() => void> = [];

  const ctx: BuildContext = {
    root,
    materials: options.materials,
    ...(options.assets ? { assets: options.assets } : {}),
    batches,
    colliders,
    unitBox,
    rng,
    diagnostics,
    addUpdate(update) {
      updaters.push(update);
    },
    addDisposer(dispose) {
      disposers.push(dispose);
    },
  };

  for (const object of plan.objects) {
    const builder: PropBuilder | undefined = options.registry.get(object.kind);
    if (!builder) {
      diagnostics.error("build/unknown-kind", `没有注册 kind 的 PropBuilder: ${object.kind}`, {
        nodeId: object.id,
        loc: object.loc,
        placementId: object.placementId,
      });
      continue;
    }
    builder.build(ctx, object.params, object);
  }

  for (const collider of plan.colliders) {
    colliders.add({ min: collider.min, max: collider.max });
  }

  batches.build(root);

  let disposed = false;

  return {
    root,
    colliders,
    get diagnostics() {
      return diagnostics.toArray();
    },
    update(dt: number) {
      if (disposed) return;
      for (const update of updaters) update(dt);
    },
    dispose() {
      if (disposed) return;
      disposed = true;

      for (const dispose of disposers) dispose();

      const geometries = new Set<THREE.BufferGeometry>();
      root.traverse((object) => {
        const renderable = object as THREE.Object3D & {
          geometry?: THREE.BufferGeometry;
          material?: THREE.Material | THREE.Material[];
        };
        if (renderable.geometry) geometries.add(renderable.geometry);
        const materials = renderable.material
          ? Array.isArray(renderable.material)
            ? renderable.material
            : [renderable.material]
          : [];
        for (const material of materials) {
          // 库内材质由调用方统一释放；资产材质与几何同理，归 AssetLibrary。
          if (!ctx.materials.owns(material) && !ctx.assets?.ownsMaterial(material)) material.dispose();
        }
      });
      for (const geometry of geometries) {
        // 资产库几何跨场景共享，由 AssetLibrary.dispose() 统一释放。
        if (ctx.assets?.ownsGeometry(geometry)) continue;
        geometry.dispose();
      }
      if (ownsUnitBox && !geometries.has(unitBox)) unitBox.dispose();

      batches.clear();
      root.removeFromParent();
      root.clear();
    },
  };
}
