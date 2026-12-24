/**
 * 装配烘焙：零件几何 → 单个 BakedAsset（一个自包含 .glb）。
 *
 * 纪律：
 * - 相同零件、相同网格只写一份几何，多个实例靠节点矩阵复用（这才是「不重复构建」）。
 * - 材质按「声明内容」归并：不同零件里的同名材质若参数一致就合成一份。
 * - 节点 key 与 plan 的 object.key 一一对应，门禁的 node-count 比对才有意义。
 */

import * as THREE from "three";
import { type BakedTexture, bakeTexture, mat4Multiply, resolveSurface } from "scene-framework";
import type {
  BakedAnchor,
  BakedAsset,
  BakedCollider,
  BakedMesh,
  BakedNode,
  BakedProvenance,
} from "../bake/assemble/types.js";
import { SceneBakeError } from "../errors.js";
import type { BakeMaterial } from "../recipe/materials.js";
import { type LoadedRecipe } from "../recipe/load.js";
import type { Vec3Tuple } from "../recipe/schema.js";
import { itemName, placementTag, resolveCompose } from "./plan.js";
import { transformBounds } from "./part.js";
import type { PartDescriptorRegistry } from "../content/props/shared.js";

interface MaterialSeed {
  id: string;
  baseColor: Vec3Tuple;
  metalness: number;
  roughness: number;
  emissive: Vec3Tuple;
  doubleSided: boolean;
  surface: BakeMaterial["surface"];
}

function makeBakeMaterial(seed: MaterialSeed, textureMode: "none" | "embedded"): BakeMaterial {
  const surface = seed.surface;
  let cached: BakedTexture | null | undefined;
  return {
    id: seed.id,
    three: new THREE.MeshStandardMaterial({
      color: new THREE.Color(seed.baseColor[0], seed.baseColor[1], seed.baseColor[2]),
      roughness: seed.roughness,
      metalness: seed.metalness,
      emissive: new THREE.Color(seed.emissive[0], seed.emissive[1], seed.emissive[2]),
      side: seed.doubleSided ? THREE.DoubleSide : THREE.FrontSide,
    }),
    baseColor: seed.baseColor,
    roughness: seed.roughness,
    metalness: seed.metalness,
    emissive: seed.emissive,
    doubleSided: seed.doubleSided,
    normalStrength: surface?.normalStrength ?? 1,
    textureSize: surface?.size ?? 0,
    surface,
    // 贴图去向跟着配方的 budget 走：默认不内嵌，需要时按同一份声明重烘一次。
    pixels(): BakedTexture | null {
      if (cached === undefined) {
        if (textureMode === "embedded" && surface) {
          const resolveResult = resolveSurface({
            mode: surface.mode,
            preset: surface.preset,
            params: surface.params,
            layers: surface.layers as never,
            generic: surface.generic as never,
          });
          cached = resolveResult.ok
            ? bakeTexture(
                surface.size,
                resolveResult.fn!,
                surface.wrapNormals,
                surface.normalStrength,
                surface.channels as never,
              )
            : null;
        } else {
          cached = null;
        }
      }
      return cached;
    },
  };
}

export function composeAsset(
  loaded: LoadedRecipe,
  provenance: BakedProvenance,
  descriptors?: PartDescriptorRegistry,
): BakedAsset {
  const assembly = resolveCompose(loaded, undefined, descriptors);

  const materials: BakeMaterial[] = [];
  const materialByDigest = new Map<string, BakeMaterial>();
  const overrideMaterialsById = new Map<string, BakeMaterial>();
  const usedIds = new Set<string>();

  const meshes: BakedMesh[] = [];
  const meshIndexByKey = new Map<string, number>();

  const nodes: BakedNode[] = [];
  const anchors: BakedAnchor[] = [];
  const colliders: BakedCollider[] = [];

  for (const item of assembly.items) {
    const modelName = itemName(item.decl);
    // B1-3：`overrides.material.slot.<槽 id> = <材质 id>` —— 把零件里该槽材质换成配方/材质库声明的那份
    // （目标材质 id 不存在时 `loaded.materials.byId` 抛 `bake/material-missing`，不静默保留原材质）。
    const slotOverrides = item.decl.overrides?.material?.slot ?? {};
    const overrideKeySuffix = Object.keys(slotOverrides).length > 0 ? "|ovr" : "";

    // 本零件内部：材质 id → 归并后的材质（跨零件同名不同参时加指纹后缀）。
    const byPartMaterial = new Map<string, BakeMaterial>();
    for (const partMaterial of item.part.materials) {
      const targetId = slotOverrides[partMaterial.id];
      if (targetId !== undefined) {
        let overrideMaterial = overrideMaterialsById.get(targetId);
        if (!overrideMaterial) {
          const source = loaded.materials.byId(targetId);
          let id = source.id;
          if (usedIds.has(id)) id = `${id}~ovr${targetId}`;
          usedIds.add(id);
          overrideMaterial = id === source.id ? source : { ...source, id };
          materials.push(overrideMaterial);
          overrideMaterialsById.set(targetId, overrideMaterial);
        }
        byPartMaterial.set(partMaterial.id, overrideMaterial);
        continue;
      }
      let material = materialByDigest.get(partMaterial.digest);
      if (!material) {
        let id = partMaterial.id;
        if (usedIds.has(id)) id = `${id}~${partMaterial.digest.slice(0, 6)}`;
        usedIds.add(id);
        material = makeBakeMaterial(
          {
            id,
            baseColor: partMaterial.baseColor,
            metalness: partMaterial.metalness,
            roughness: partMaterial.roughness,
            emissive: partMaterial.emissive,
            doubleSided: partMaterial.doubleSided,
            surface: partMaterial.surface ? { ...partMaterial.surface } : null,
          },
          loaded.budget.textures,
        );
        materials.push(material);
        materialByDigest.set(partMaterial.digest, material);
      }
      byPartMaterial.set(partMaterial.id, material);
    }

    // 零件网格按「零件内容 + 局部序号」去重：同一件引用 20 次也只有一份几何。
    const partMeshByLocal = new Map<number, number>();
    for (const mesh of item.part.meshes) {
      const cached = partMeshByLocal.get(mesh.localIndex);
      if (cached !== undefined) continue;
      const key = `${item.part.sha256.slice(0, 16)}:${mesh.localIndex}${overrideKeySuffix}`;
      const existing = meshIndexByKey.get(key);
      if (existing !== undefined) {
        partMeshByLocal.set(mesh.localIndex, existing);
        continue;
      }
      const material = byPartMaterial.get(mesh.materialId);
      if (!material) {
        throw new SceneBakeError(
          "compose/material-unresolved",
          `零件 ${modelName} 网格 ${mesh.localIndex} 的材质 ${mesh.materialId} 未解析`,
        );
      }
      const index = meshes.length;
      meshes.push({
        key,
        materialId: material.id,
        positions: mesh.positions,
        normals: mesh.normals,
        uvs: mesh.uvs,
        grain: mesh.grain ?? null,
        mask: mesh.mask ?? null,
        tangents: mesh.tangents,
        indices: mesh.indices,
      });
      meshIndexByKey.set(key, index);
      partMeshByLocal.set(mesh.localIndex, index);
    }

    for (const placement of item.placements) {
      for (const node of item.part.nodes) {
        nodes.push({
          key: `${node.id}#${node.localIndex}::${item.decl.id ?? modelName}#${placement.id}`,
          id: node.id,
          kind: `part:${item.part.name}`,
          loc: item.decl.loc ?? "static",
          placementId: placementTag(item.decl, modelName, placement.id),
          tags: [...(item.decl.tags ?? []), ...node.tags],
          matrix: mat4Multiply(placement.matrix, node.matrix),
          meshIndex: partMeshByLocal.get(node.meshIndex) ?? 0,
        });
      }
      for (const anchor of item.part.anchors) {
        anchors.push({
          key: `${anchor.name}::${item.decl.id ?? modelName}#${placement.id}`,
          id: anchor.id,
          kind: anchor.kind,
          loc: item.decl.loc ?? "static",
          placementId: placementTag(item.decl, modelName, placement.id),
          tags: [...(item.decl.tags ?? []), ...anchor.tags],
          matrix: mat4Multiply(placement.matrix, anchor.matrix),
        });
      }
      for (const collider of item.part.colliders) {
        const bounds = transformBounds(placement.matrix, collider.min, collider.max);
        colliders.push({
          nodeId: collider.nodeId,
          placementId: placementTag(item.decl, modelName, placement.id),
          min: bounds.min,
          max: bounds.max,
        });
      }
    }
  }

  if (nodes.length === 0) {
    throw new SceneBakeError("compose/empty", "装配结果不含任何节点（检查 compose.items 是否为空）");
  }

  const uniqueTriangleCount = meshes.reduce((sum, mesh) => sum + mesh.indices.length / 3, 0);
  const drawnTriangleCount = nodes.reduce((sum, node) => sum + meshes[node.meshIndex].indices.length / 3, 0);
  let vertexCount = 0;
  for (const mesh of meshes) vertexCount += mesh.positions.length / 3;
  const textured = materials.filter((material) => material.pixels() !== null);

  return {
    provenance,
    meshes,
    nodes,
    anchors,
    colliders,
    materials,
    stats: {
      triangleCount: drawnTriangleCount,
      uniqueTriangleCount,
      vertexCount,
      meshCount: meshes.length,
      nodeCount: nodes.length,
      anchorCount: anchors.length,
      colliderCount: colliders.length,
      materialCount: materials.length,
      textureCount: textured.length * 3,
      textureSizeMax: textured.reduce((max, material) => Math.max(max, material.textureSize), 0),
    },
  };
}
