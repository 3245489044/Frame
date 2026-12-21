/**
 * 静态网格合批的执行层：把分组计划落成 InstancedMesh，并摘掉已进批次的原节点。
 *
 * 与 `compactAssetInstances` 的分工：
 * - 后者只按资产标记（`glbId`）压实"同资产同部件"，是"事后压缩"；
 * - 本函数不依赖任何标记，直接用「几何 + 材质 + 剔除/阴影开关 + renderOrder + layer」
 *   做分组，是可复用的通用执行器；标记键只用来排除动态子树。
 *
 * 无损前提（逐条对应分组键）：
 * 1. 同几何同材质 → 顶点、索引、纹理、uniform 参数完全一致，只换 model matrix；
 * 2. 同 castShadow / receiveShadow → 阴影三遍渲染里行为一致，不会被合并抹平；
 * 3. 同 renderOrder / layer → three 的排序与相机过滤结果不变；
 * 4. 实例矩阵按原遍历顺序写入 → 叠加/半透明类物体的相对次序不被改写（且默认排除透明材质）。
 *
 * 保守排除（错了会"物体消失/不再跟随动画"，所以宁可少合）：
 * - InstancedMesh / SkinnedMesh / 多材质 / 蒙皮 / 变形目标 / 走 onBeforeRender 的对象；
 * - `userData.noBatch`，以及祖先链上任何 `userData.dynamic`（门、旋转件、可破坏残片等）；
 * - 不可见对象（保持原状，不参与合并）。
 */

import * as THREE from "three";
import { freezeStatic } from "./staticFreeze.js";
import { planMeshBatches, type BatchCandidate, type MeshBatchGroup } from "scene-framework";
import { renderPolicyOf } from "./materialBuilder.js";

export interface MeshBatchOptions {
  /** 空间分块边长（米）；0 不分块。分块越细剔除越准、批次数越多。 */
  readonly chunkSize?: number;
  /** 组内少于该数量就不建批。 */
  readonly minCount?: number;
  /** 业务侧额外判定；返回 false 的网格原样保留。 */
  readonly eligible?: (mesh: THREE.Mesh, root: THREE.Object3D) => boolean;
}

export interface MeshBatchStats {
  /** 参与评估的静态网格数。 */
  readonly candidates: number;
  /** 真正进了批次的网格数。 */
  readonly parts: number;
  /** 新增的 InstancedMesh 数（≈ 该段的绘制调用数）。 */
  readonly batches: number;
  /** 原样保留的网格数（未达 minCount 或被排除）。 */
  readonly skipped: number;
  readonly chunkSize: number;
}

const DYNAMIC_KEY = "dynamic";
const NO_BATCH_KEY = "noBatch";

/** 默认资格线：静态、可视化、单材质、非实例化/蒙皮/变形、且祖先链上没有动态标记。 */
export function isStaticEligible(mesh: THREE.Mesh): boolean {
  if (!mesh.isMesh || (mesh as THREE.SkinnedMesh).isSkinnedMesh) return false;
  if ((mesh as THREE.InstancedMesh).isInstancedMesh) return false;
  if (!mesh.visible) return false;
  if (!mesh.geometry || Array.isArray(mesh.material)) return false;
  const geometry = mesh.geometry as THREE.BufferGeometry;
  if ((geometry as THREE.InstancedBufferGeometry).isInstancedBufferGeometry) return false;
  if (Object.keys(geometry.morphAttributes ?? {}).length > 0) return false;
  const material = mesh.material as THREE.Material;
  // 合批能力位：旧材质回落 `!transparent`，带渲染策略的材质读策略（translucent 不可合批）。
  if (!renderPolicyOf(material).batchable) return false;
  // 挂着自定义渲染钩子的网格不能合：钩子依赖"这一个 Mesh 自己的"对象身份与矩阵。
  if (material.onBeforeRender !== THREE.Material.prototype.onBeforeRender) return false;
  if (mesh.onBeforeRender !== THREE.Mesh.prototype.onBeforeRender) return false;
  if (mesh.userData?.[NO_BATCH_KEY] === true) return false;

  let node: THREE.Object3D | null = mesh;
  while (node) {
    if (node.userData?.[DYNAMIC_KEY] === true || node.userData?.[NO_BATCH_KEY] === true) return false;
    node = node.parent;
  }
  return true;
}

/**
 * 把 root 下的静态网格按「几何 + 材质 + 开关 + 顺序 + layer + 空间格」合并成 InstancedMesh。
 *
 * 只摘"确实进了批次"的原节点；没进批次的（含被排除的）留在原地，避免"有这件东西却看不见"。
 */
export function batchStaticMeshes(
  root: THREE.Object3D,
  options: MeshBatchOptions = {},
): MeshBatchStats {
  const chunkSize = Math.max(0, options.chunkSize ?? 0);
  const minCount = Math.max(1, options.minCount ?? 2);
  const eligible = options.eligible ?? isStaticEligible;
  const empty: MeshBatchStats = { candidates: 0, parts: 0, batches: 0, skipped: 0, chunkSize };

  if (root.children.length === 0) return empty;
  root.updateMatrixWorld(true);

  const meshes: THREE.Mesh[] = [];
  root.traverse((object) => {
    if (object === root) return;
    const mesh = object as THREE.Mesh;
    if (!mesh.isMesh) return;
    if (!eligible(mesh, root)) return;
    meshes.push(mesh);
  });
  if (meshes.length === 0) return empty;

  const rootInverse = root.matrixWorld.clone().invert();
  const byId = new Map<string, THREE.Mesh>();
  const matrices = new Map<string, THREE.Matrix4>();
  const candidates: BatchCandidate[] = [];
  const world = new THREE.Matrix4();
  const center = new THREE.Vector3();

  meshes.forEach((mesh, index) => {
    const id = `m${index}`;
    world.multiplyMatrices(rootInverse, mesh.matrixWorld);
    matrices.set(id, world.clone());
    byId.set(id, mesh);
    center.setFromMatrixPosition(mesh.matrixWorld);
    candidates.push({
      id,
      geometry: mesh.geometry.uuid,
      material: (mesh.material as THREE.Material).uuid,
      position: { x: center.x, y: center.y, z: center.z },
      castShadow: mesh.castShadow,
      receiveShadow: mesh.receiveShadow,
      renderOrder: mesh.renderOrder ?? 0,
      layer: mesh.layers?.mask ?? 1,
    });
  });

  const plan = planMeshBatches(candidates, { chunkSize, minCount });
  let batches = 0;
  let parts = 0;

  for (const group of plan.groups) {
    const mesh = byId.get(group.ids[0]);
    if (!mesh) continue;
    const instanced = new THREE.InstancedMesh(
      mesh.geometry as THREE.BufferGeometry,
      mesh.material as THREE.Material,
      group.ids.length,
    );
    instanced.name = batchName(group, mesh);
    instanced.castShadow = group.castShadow;
    instanced.receiveShadow = group.receiveShadow;
    instanced.renderOrder = group.renderOrder;
    instanced.layers.mask = group.layer;
    instanced.frustumCulled = true;
    instanced.instanceMatrix.setUsage(THREE.StaticDrawUsage);
    group.ids.forEach((id, index) => {
      const matrix = matrices.get(id);
      if (matrix) instanced.setMatrixAt(index, matrix);
    });
    instanced.instanceMatrix.needsUpdate = true;
    instanced.computeBoundingSphere();
    root.add(instanced);
    freezeStatic(instanced);
    batches++;

    for (const id of group.ids) {
      const original = byId.get(id);
      if (!original) continue;
      const parent = original.parent;
      original.removeFromParent();
      // 空掉的中间组顺手摘掉；root 与仍有子节点的组保留（组上可能挂着交互/锚点）。
      if (parent && parent !== root && parent.children.length === 0) parent.removeFromParent();
      parts++;
    }
  }

  return {
    candidates: meshes.length,
    parts,
    batches,
    skipped: meshes.length - parts,
    chunkSize,
  };
}

function batchName(group: MeshBatchGroup, mesh: THREE.Mesh): string {
  const material = (mesh.material as THREE.Material).name || (mesh.material as THREE.Material).type;
  return `batch:${material}:${group.cellX},${group.cellZ}`;
}
