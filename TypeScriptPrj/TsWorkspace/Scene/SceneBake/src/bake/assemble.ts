/**
 * 装配：把 THREE 场景（buildScene 产物）转成「单文件产品」的内存形态。
 *
 * 关键点：实例 → 声明对象的身份映射不能靠猜。做法是按 plan.objects 顺序重算
 * 批次键（与 Props 共用 propBatchKey），再对同名 InstancedMesh 的实例按序一一对应；
 * 数量不符直接失败——不允许「对着错的对象写 extras」。
 */

import * as THREE from "three";
import type { ScenePlan, ScenePlanAnchor, ScenePlanCollider, ScenePlanObject } from "scene-framework";
import { SceneBakeError } from "../errors.js";
import { sha256Hex } from "../hash.js";
import type { BakeMaterial, ResolvedMaterials } from "../recipe/materials.js";
import { propBatchKey } from "./props.js";
import type {
  BakedAnchor,
  BakedAsset,
  BakedCollider,
  BakedMesh,
  BakedNode,
  BakedProvenance,
} from "./types.js";

interface GeometryPayload {
  readonly positions: Float32Array;
  readonly normals: Float32Array;
  readonly uvs: Float32Array | null;
  readonly indices: Uint32Array;
}

function readAttribute(geometry: THREE.BufferGeometry, name: string): Float32Array | null {
  const attribute = geometry.getAttribute(name) as THREE.BufferAttribute | undefined;
  if (!attribute) return null;
  const source = attribute.array;
  if (Array.isArray(source) || !(source instanceof Float32Array)) {
    throw new SceneBakeError(
      "bake/attribute-unsupported",
      `几何属性 ${name} 不是 Float32Array（暂不支持交错缓冲）`,
      { name },
    );
  }
  return Float32Array.from(source);
}

function readIndices(geometry: THREE.BufferGeometry): Uint32Array {
  const index = geometry.getIndex();
  if (!index) {
    const position = geometry.getAttribute("position");
    const count = position ? position.count : 0;
    const sequential = new Uint32Array(count);
    for (let i = 0; i < count; i++) sequential[i] = i;
    return sequential;
  }
  return Uint32Array.from(index.array as ArrayLike<number>);
}

function payloadOf(geometry: THREE.BufferGeometry, withUv: boolean): GeometryPayload {
  const positions = readAttribute(geometry, "position");
  if (!positions) {
    throw new SceneBakeError("bake/position-missing", "几何缺少 position 属性");
  }
  const normals = readAttribute(geometry, "normal");
  if (!normals) {
    throw new SceneBakeError("bake/normal-missing", "几何缺少 normal 属性（产品必须是实心可着色网格）");
  }
  const uvs = withUv ? readAttribute(geometry, "uv") : null;
  if (withUv && !uvs) {
    throw new SceneBakeError(
      "bake/uv-missing",
      "材质声明了表面贴图，但几何缺少 uv（不可静默丢贴图）",
    );
  }
  const indices = readIndices(geometry);
  if (indices.length % 3 !== 0) {
    throw new SceneBakeError("bake/topology-invalid", `索引数不是 3 的倍数: ${indices.length}`);
  }
  const vertexCount = positions.length / 3;
  for (const value of indices) {
    if (value >= vertexCount) {
      throw new SceneBakeError(
        "bake/index-out-of-range",
        `索引 ${value} 超出顶点数 ${vertexCount}`,
      );
    }
  }
  return { positions, normals, uvs, indices };
}

function hashGeometry(payload: GeometryPayload): string {
  const parts: Uint8Array[] = [
    new Uint8Array(payload.positions.buffer, payload.positions.byteOffset, payload.positions.byteLength),
    new Uint8Array(payload.normals.buffer, payload.normals.byteOffset, payload.normals.byteLength),
  ];
  if (payload.uvs) {
    parts.push(new Uint8Array(payload.uvs.buffer, payload.uvs.byteOffset, payload.uvs.byteLength));
  }
  parts.push(new Uint8Array(payload.indices.buffer, payload.indices.byteOffset, payload.indices.byteLength));

  const total = parts.reduce((sum, part) => sum + part.length, 0);
  const joined = new Uint8Array(total);
  let offset = 0;
  for (const part of parts) {
    joined.set(part, offset);
    offset += part.length;
  }
  return sha256Hex(joined);
}

interface BatchPlanEntry {
  readonly object: ScenePlanObject;
}

export interface AssembleOptions {
  readonly plan: ScenePlan;
  readonly materials: ResolvedMaterials;
  readonly provenance: BakedProvenance;
}

export function assembleScene(root: THREE.Object3D, options: AssembleOptions): BakedAsset {
  const { plan, materials, provenance } = options;

  // ① 声明对象按批次归位（顺序 = 实例顺序）。
  const expected = new Map<string, BatchPlanEntry[]>();
  for (const object of plan.objects) {
    const key = propBatchKey(object.kind, object.params);
    const list = expected.get(key.batchId) ?? [];
    list.push({ object });
    expected.set(key.batchId, list);
  }

  root.updateMatrixWorld(true);

  const meshes: BakedMesh[] = [];
  const meshIndexByKey = new Map<string, number>();
  const nodes: BakedNode[] = [];
  const usedMaterials = new Map<string, BakeMaterial>();

  const registerMaterial = (material: THREE.Material): BakeMaterial => {
    const found = materials.items.find((item) => item.three === material);
    if (!found) {
      throw new SceneBakeError(
        "bake/material-unowned",
        "发现非配方声明的材质（构建器必须从 MaterialLibrary 取材质）",
      );
    }
    usedMaterials.set(found.id, found);
    return found;
  };

  const addMesh = (geometry: THREE.BufferGeometry, material: BakeMaterial): number => {
    const payload = payloadOf(geometry, material.pixels() !== null);
    const geometryKey = hashGeometry(payload);
    const key = `${geometryKey}|${material.id}`;
    const existing = meshIndexByKey.get(key);
    if (existing !== undefined) return existing;

    const mesh: BakedMesh = {
      key,
      materialId: material.id,
      positions: payload.positions,
      normals: payload.normals,
      uvs: payload.uvs,
      indices: payload.indices,
    };
    meshes.push(mesh);
    meshIndexByKey.set(key, meshes.length - 1);
    return meshes.length - 1;
  };

  const instanceMatrix = new THREE.Matrix4();
  const worldMatrix = new THREE.Matrix4();

  root.traverse((child) => {
    const instanced = child as THREE.InstancedMesh;
    if ((instanced as unknown as { isInstancedMesh?: boolean }).isInstancedMesh === true) {
      const entries = expected.get(child.name);
      if (!entries) {
        throw new SceneBakeError(
          "bake/batch-unknown",
          `发现未在计划中的实例批次: ${child.name || "(无名)"}`,
          { batchId: child.name },
        );
      }
      const count = instanced.count;
      if (count !== entries.length) {
        throw new SceneBakeError(
          "bake/instance-mismatch",
          `批次 ${child.name} 实例数 ${count} 与计划对象数 ${entries.length} 不一致（PropBuilder 必须一对象一实例）`,
          { batchId: child.name, instances: count, planned: entries.length },
        );
      }
      const material = registerMaterial(instanced.material as THREE.Material);
      const meshIndex = addMesh(instanced.geometry, material);

      for (let index = 0; index < count; index++) {
        instanceMatrix.fromArray(instanced.instanceMatrix.array as unknown as ArrayLike<number>, index * 16);
        worldMatrix.multiplyMatrices(instanced.matrixWorld, instanceMatrix);
        const object = entries[index].object;
        nodes.push({
          key: object.key,
          id: object.id,
          kind: object.kind,
          loc: object.loc,
          placementId: object.placementId,
          tags: [...object.tags],
          matrix: worldMatrix.toArray(),
          meshIndex,
        });
      }
      return;
    }

    const mesh = child as THREE.Mesh;
    if ((mesh as unknown as { isMesh?: boolean }).isMesh === true && mesh.geometry) {
      if (Array.isArray(mesh.material)) {
        throw new SceneBakeError(
          "bake/multi-material-unsupported",
          `网格 ${mesh.name} 使用多材质数组：v1 只支持单材质网格`,
          { name: mesh.name },
        );
      }
      const material = registerMaterial(mesh.material as THREE.Material);
      const meshIndex = addMesh(mesh.geometry, material);
      nodes.push({
        key: `mesh/${mesh.name || `#${nodes.length}`}`,
        id: mesh.name || `mesh_${nodes.length}`,
        kind: "mesh",
        loc: "",
        placementId: "",
        tags: [],
        matrix: mesh.matrixWorld.toArray(),
        meshIndex,
      });
    }
  });

  if (nodes.length === 0) {
    throw new SceneBakeError(
      "bake/empty",
      "构建结果不含任何网格（检查 kind 是否已注册、loc 是否反解成功）",
      { planned: plan.objects.length },
    );
  }

  const anchors: BakedAnchor[] = plan.anchors.map((anchor: ScenePlanAnchor) => ({
    key: anchor.key,
    id: anchor.id,
    kind: anchor.kind,
    loc: anchor.loc,
    placementId: anchor.placementId,
    tags: [...anchor.tags],
    matrix: [...anchor.matrix],
  }));

  const colliders: BakedCollider[] = plan.colliders.map((collider: ScenePlanCollider) => ({
    nodeId: collider.nodeId,
    placementId: collider.placementId,
    min: [collider.min.x, collider.min.y, collider.min.z],
    max: [collider.max.x, collider.max.y, collider.max.z],
  }));

  const materialList = [...usedMaterials.values()].sort((a, b) => (a.id < b.id ? -1 : a.id > b.id ? 1 : 0));

  const uniqueTriangleCount = meshes.reduce((sum, mesh) => sum + mesh.indices.length / 3, 0);
  // 预算判的是绘制量：一个网格被 N 个对象共用，就按 N 份算。
  const drawnTriangleCount = nodes.reduce((sum, node) => {
    const mesh = meshes[node.meshIndex];
    return sum + (mesh ? mesh.indices.length / 3 : 0);
  }, 0);
  let vertexCount = 0;
  for (const mesh of meshes) {
    vertexCount += mesh.positions.length / 3;
  }
  const textured = materialList.filter((material) => material.pixels() !== null);
  const textureSizeMax = textured.reduce((max, material) => Math.max(max, material.textureSize), 0);

  return {
    provenance,
    meshes,
    nodes,
    anchors,
    colliders,
    materials: materialList,
    stats: {
      triangleCount: drawnTriangleCount,
      uniqueTriangleCount,
      vertexCount,
      meshCount: meshes.length,
      nodeCount: nodes.length,
      anchorCount: anchors.length,
      colliderCount: colliders.length,
      materialCount: materialList.length,
      textureCount: textured.length * 3,
      textureSizeMax,
    },
  };
}
