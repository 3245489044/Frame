/**
 * 批处理收集器：把重复几何 + 材质的实例矩阵与自定义实例属性集中起来，
 * 最终生成 THREE.InstancedMesh。
 *
 * 支持 aSlBox / aSlId 这类逐实例属性：在 BatchSpec.instanceAttributes 中声明
 * name + itemSize，add 时按实例传入同长度数组。
 */

import * as THREE from "three";
import type { Mat4 } from "scene-framework";

export interface InstanceAttributeSpec {
  name: string;
  itemSize: number;
}

export interface BatchSpec {
  geometry: THREE.BufferGeometry;
  material: THREE.Material;
  castShadow?: boolean;
  receiveShadow?: boolean;
  /** 逐实例颜色（0xrrggbb），用于远景/堆场这类需要色板区分的批量。 */
  instanceColors?: boolean;
  /** 生成后打 `userData.noReflect = true`，平面反射会跳过该批次。 */
  noReflect?: boolean;
  /** 默认 true；远景批量常设 false，避免每帧逐实例裁剪。 */
  frustumCulled?: boolean;
  /** 逐实例属性声明，例如 aSlBox(vec4)、aSlId(float)。 */
  instanceAttributes?: readonly InstanceAttributeSpec[];
}

interface BatchState {
  spec: BatchSpec;
  matrices: Mat4[];
  attributes: Map<string, number[]>;
  colors: number[];
}

export class BatchCollector {
  private readonly states = new Map<string, BatchState>();

  /** 首次使用 batch 时声明规格；重复声明必须使用同一 geometry/material。 */
  ensure(batchId: string, spec: BatchSpec): void {
    const existing = this.states.get(batchId);
    if (existing) {
      if (existing.spec.geometry !== spec.geometry || existing.spec.material !== spec.material) {
        throw new Error(`batch 规格冲突: ${batchId}`);
      }
      return;
    }

    const attributes = new Map<string, number[]>();
    for (const attribute of spec.instanceAttributes ?? []) {
      if (!attribute.name) throw new Error(`batch ${batchId} 的实例属性缺少 name`);
      if (!(attribute.itemSize > 0)) throw new Error(`batch ${batchId} 的实例属性 itemSize 非法`);
      if (attributes.has(attribute.name)) {
        throw new Error(`batch ${batchId} 的实例属性重复: ${attribute.name}`);
      }
      attributes.set(attribute.name, []);
    }

    this.states.set(batchId, { spec, matrices: [], attributes, colors: [] });
  }

  /** 追加一个实例。attributes 必须覆盖 batch 声明的全部实例属性。 */
  add(
    batchId: string,
    matrix: Mat4,
    attributes: Readonly<Record<string, readonly number[]>> = {},
    color?: number,
  ): void {
    const batch = this.states.get(batchId);
    if (!batch) throw new Error(`batch 未初始化: ${batchId}，先调用 ensure`);
    if (matrix.length !== 16) throw new Error(`batch ${batchId} 收到非 4x4 矩阵`);

    // 先完整校验，避免失败调用留下半截实例。
    for (const [name, values] of Object.entries(attributes)) {
      const spec = batch.spec.instanceAttributes?.find((item) => item.name === name);
      if (!batch.attributes.has(name)) throw new Error(`batch ${batchId} 未声明实例属性: ${name}`);
      if (!spec || values.length !== spec.itemSize) {
        throw new Error(`batch ${batchId} 的实例属性 ${name} 需要 ${spec?.itemSize} 个分量`);
      }
    }
    for (const name of batch.attributes.keys()) {
      if (!(name in attributes)) {
        throw new Error(`batch ${batchId} 缺少实例属性: ${name}`);
      }
    }

    batch.matrices.push(matrix);
    for (const [name, values] of Object.entries(attributes)) {
      const target = batch.attributes.get(name)!;
      for (const value of values) target.push(value);
    }
    if (batch.spec.instanceColors) {
      if (typeof color !== 'number') throw new Error(`batch ${batchId} 需要实例颜色`);
      batch.colors.push(color);
    }
  }

  has(batchId: string): boolean {
    return this.states.has(batchId);
  }

  count(batchId: string): number {
    return this.states.get(batchId)?.matrices.length ?? 0;
  }

  get batchCount(): number {
    return this.states.size;
  }

  /** 生成 InstancedMesh 并挂到 parent；空批次跳过。 */
  build(parent: THREE.Object3D): THREE.InstancedMesh[] {
    const meshes: THREE.InstancedMesh[] = [];
    const matrix = new THREE.Matrix4();

    for (const [batchId, batch] of this.states) {
      if (batch.matrices.length === 0) continue;

      const mesh = new THREE.InstancedMesh(
        batch.spec.geometry,
        batch.spec.material,
        batch.matrices.length,
      );
      mesh.name = batchId;
      mesh.castShadow = batch.spec.castShadow ?? false;
      mesh.receiveShadow = batch.spec.receiveShadow ?? false;
      mesh.frustumCulled = batch.spec.frustumCulled ?? true;
      if (batch.spec.noReflect) mesh.userData.noReflect = true;

      batch.matrices.forEach((value, index) => {
        matrix.fromArray(Array.from(value));
        mesh.setMatrixAt(index, matrix);
      });
      mesh.instanceMatrix.needsUpdate = true;

      if (batch.spec.instanceColors && batch.colors.length > 0) {
        const color = new THREE.Color();
        batch.colors.forEach((hex, index) => mesh.setColorAt(index, color.setHex(hex)));
        if (mesh.instanceColor) mesh.instanceColor.needsUpdate = true;
      }

      for (const [name, values] of batch.attributes) {
        const spec = batch.spec.instanceAttributes?.find((item) => item.name === name);
        if (!spec) continue;
        batch.spec.geometry.setAttribute(
          name,
          new THREE.InstancedBufferAttribute(new Float32Array(values), spec.itemSize),
        );
      }

      parent.add(mesh);
      meshes.push(mesh);
    }

    return meshes;
  }

  clear(): void {
    this.states.clear();
  }
}
