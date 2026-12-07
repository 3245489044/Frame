/**
 * 散布层：把「一批已算好的变换」变成 InstancedMesh。
 *
 * 为什么单独成层：远景天际线、背景堆场、岸桥剪影、鸟群这类内容，共同点是
 * 「数量多、样式单一、不投影、不参与反射、不需要逐帧裁剪」。各写一份 new
 * InstancedMesh + setMatrixAt 的结果是重复代码与不一致的 flag（例如只有塔身设了
 * noReflect、横臂忘了设）。这里把「布局算法」（调用方算坐标）与「批量装配」
 * （本层负责矩阵/颜色/flag）分开。
 *
 * 布局本身留给调用方：环形分布、网格堆叠、随机抖动都有各自的业务约束，
 * 塞进一个通用算法只会变成参数地狱。
 */

import * as THREE from "three";
import type { Mat4 } from "scene-framework";
import type { BatchCollector } from "./batches.js";

export interface ScatterPlacement {
  readonly x: number;
  readonly y: number;
  readonly z: number;
  readonly rotX?: number;
  readonly rotY?: number;
  readonly rotZ?: number;
  readonly scaleX?: number;
  readonly scaleY?: number;
  readonly scaleZ?: number;
  /** 0xrrggbb；同一批次里要么全给，要么全不给。 */
  readonly color?: number;
}

export interface ScatterSpec {
  readonly batchId: string;
  readonly geometry: THREE.BufferGeometry;
  readonly material: THREE.Material;
  readonly castShadow?: boolean;
  readonly receiveShadow?: boolean;
  readonly noReflect?: boolean;
  readonly frustumCulled?: boolean;
}

/**
 * 把一个批次的实例收进 collector（不立即生成 mesh）。
 * 多个批次收完后再调用一次 `collector.build(parent)`，能少建几个 InstancedMesh。
 */
export function scatterField(
  collector: BatchCollector,
  spec: ScatterSpec,
  placements: readonly ScatterPlacement[],
): void {
  const hasColor = placements.some((item) => item.color !== undefined);
  collector.ensure(spec.batchId, {
    geometry: spec.geometry,
    material: spec.material,
    castShadow: spec.castShadow ?? false,
    receiveShadow: spec.receiveShadow ?? false,
    noReflect: spec.noReflect ?? false,
    frustumCulled: spec.frustumCulled ?? true,
    instanceColors: hasColor,
  });

  const position = new THREE.Vector3();
  const euler = new THREE.Euler();
  const quaternion = new THREE.Quaternion();
  const scale = new THREE.Vector3();
  const matrix = new THREE.Matrix4();

  for (const item of placements) {
    position.set(item.x, item.y, item.z);
    euler.set(item.rotX ?? 0, item.rotY ?? 0, item.rotZ ?? 0);
    quaternion.setFromEuler(euler);
    scale.set(item.scaleX ?? 1, item.scaleY ?? 1, item.scaleZ ?? 1);
    matrix.compose(position, quaternion, scale);
    collector.add(spec.batchId, matrix.toArray() as unknown as Mat4, {}, item.color);
  }
}
