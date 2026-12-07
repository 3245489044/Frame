/**
 * GLB 道具构建器：把一个 SceneBake 资产接到通用 ScenePlan 上。
 *
 * 仍是「一对象一实例」：每个 plan 对象贡献 N 条实例矩阵（资产有几个零件就几条），
 * BatchCollector 按零件几何去重，最终每个零件一个 InstancedMesh。
 * 碰撞默认用资产 footprint，整模一个盒，不会只盖住被声明碰撞的那个零件。
 */

import * as THREE from "three";
import { aabbFromBox, vec3, type ScenePlanObject } from "scene-framework";
import type { BuildContext, PropBuilder } from "./context.js";
import type { AssetLibrary } from "./assets.js";

export interface GlbPropBuilderOptions {
  /** false 时不产碰撞（如沙袋这类可踩过的小件）。 */
  readonly collider?: boolean;
  readonly castShadow?: boolean;
  readonly receiveShadow?: boolean;
}

export class GlbPropBuilder implements PropBuilder {
  readonly kind: string;

  constructor(
    private readonly assets: AssetLibrary,
    readonly assetId: string,
    private readonly options: GlbPropBuilderOptions = {},
  ) {
    this.kind = assetId;
  }

  build(ctx: BuildContext, _params: Readonly<Record<string, unknown>>, object: ScenePlanObject): void {
    const prefab = this.assets.require(this.assetId);
    const world = new THREE.Matrix4().fromArray(object.matrix as number[]);

    for (let index = 0; index < prefab.parts.length; index++) {
      const part = prefab.parts[index]!;
      const batchId = `${this.assetId}#${index}`;
      ctx.batches.ensure(batchId, {
        geometry: part.geometry,
        material: part.material,
        castShadow: this.options.castShadow ?? true,
        receiveShadow: this.options.receiveShadow ?? true,
      });
      const matrix = new THREE.Matrix4().multiplyMatrices(world, new THREE.Matrix4().fromArray(part.matrix as number[]));
      ctx.batches.add(batchId, matrix.toArray());
    }

    if (this.options.collider !== false) {
      const { size, center } = prefab.footprint;
      ctx.colliders.add(
        aabbFromBox(
          world.toArray(),
          vec3(size[0], size[1], size[2]),
          vec3(center[0], center[1], center[2]),
        ),
      );
    }
  }
}
