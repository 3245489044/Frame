/**
 * Builder 型零件桥接：把注册表程序化件描述器（PartDescriptor）产出的 BufferGeometry
 * 适配成标准 `PartGlb`，与 GLB 型零件在下游装配 / 节点 / 网格 / 门禁链路同构。
 *
 * 纪律：
 * - 几何由描述器现场构出，不读运行时会话上下文；材质从配方 `materials` 按 id 取固定 PBR 因子。
 * - 描述器产出的几何已平移到零件局部坐标，节点矩阵取单位阵；偏移不另写矩阵特例。
 * - 指纹由 `kind + params` 内容哈希生成（不复用文件哈希），供网格去重与身份对账。
 */

import type * as THREE from "three";
import { SceneBakeError } from "../errors.js";
import { contentHash, sha256Hex } from "../hash.js";
import type { ResolvedMaterials } from "../recipe/materials.js";
import type { PartCollider, PartGlb, PartMaterial, PartMesh, PartNode } from "./part.js";
import type { PartDescriptor } from "../content/props/shared.js";

const IDENTITY_MATRIX: readonly number[] = [
  1, 0, 0, 0,
  0, 1, 0, 0,
  0, 0, 1, 0,
  0, 0, 0, 1,
];

function asFloat32(array: ArrayLike<number> | undefined, fallbackLength: number): Float32Array {
  if (array instanceof Float32Array) return array;
  if (array) return Float32Array.from(array);
  return new Float32Array(fallbackLength);
}

/** 非索引几何按顶点顺序生成三角索引；索引几何原样取用。 */
function readIndex(geometry: THREE.BufferGeometry): Uint32Array {
  const index = geometry.index;
  if (index) return Uint32Array.from(index.array);
  const count = geometry.attributes.position.count;
  const indices = new Uint32Array(count);
  for (let i = 0; i < count; i += 1) indices[i] = i;
  return indices;
}

function resolveMaterial(
  materials: ResolvedMaterials,
  materialId: string,
  materialById: Map<string, PartMaterial>,
): PartMaterial {
  const cached = materialById.get(materialId);
  if (cached) return cached;
  const source = materials.byId(materialId);
  const entry: PartMaterial = {
    id: source.id,
    baseColor: source.baseColor,
    metalness: source.metalness,
    roughness: source.roughness,
    emissive: source.emissive,
    doubleSided: source.doubleSided,
    // 整体透传 SurfaceMeta（含 projection / channels / layers 等），不逐个字段抄写，避免新增字段静默丢失。
    surface: source.surface ? { ...source.surface } : null, // mask 随 SurfaceMeta 整体透传（上方已拷贝）
    digest: "",
  };
  const digest = sha256Hex(JSON.stringify({ ...entry, digest: undefined })).slice(0, 16);
  const resolved: PartMaterial = { ...entry, digest };
  materialById.set(materialId, resolved);
  return resolved;
}

/**
 * 由描述器现场构一件 PartGlb。
 *
 * @param kind 程序化件名（描述器 kind）。
 * @param params Builder 型条目参数（尺寸 / 材质 id）。
 * @param materials 配方解析材质表。
 * @param descriptor 命中的描述器。
 */
export function buildPartFromDescriptor(
  kind: string,
  params: Readonly<Record<string, unknown>>,
  materials: ResolvedMaterials,
  descriptor: PartDescriptor,
): PartGlb {
  const spec = descriptor.describe(params);

  const materialById = new Map<string, PartMaterial>();
  const meshes: PartMesh[] = [];
  const nodes: PartNode[] = [];

  spec.meshes.forEach((meshSpec, localIndex) => {
    const geometry = meshSpec.geometry;
    const position = geometry.attributes.position;
    if (!position) {
      throw new SceneBakeError("compose/part-geometry-empty", `程序化件 ${kind} 网格 ${localIndex} 无顶点`);
    }
    const material = resolveMaterial(materials, meshSpec.materialId, materialById);
    const indices = readIndex(geometry);
    const mesh: PartMesh = {
      localIndex,
      materialId: material.id,
      positions: asFloat32(position.array, position.count * 3),
      normals: asFloat32(geometry.attributes.normal?.array, position.count * 3),
      uvs: geometry.attributes.uv ? Float32Array.from(geometry.attributes.uv.array) : null,
      grain: geometry.attributes.aGrain ? asFloat32(geometry.attributes.aGrain.array, position.count * 2) : null,
      mask: geometry.attributes.aGMask ? asFloat32(geometry.attributes.aGMask.array, position.count * 4) : null,
      svar: geometry.attributes._SVAR ? asFloat32(geometry.attributes._SVAR.array, position.count * 4) : null,
      tangents: null,
      indices,
    };
    meshes.push(mesh);

    nodes.push({
      name: `${kind}_${localIndex}`,
      id: `${kind}_${localIndex}`,
      kind: "part",
      loc: "static",
      matrix: IDENTITY_MATRIX,
      meshIndex: localIndex,
      tags: [],
      materialId: material.id,
      localIndex,
    });
  });

  if (meshes.length === 0) {
    throw new SceneBakeError("compose/part-empty", `程序化件 ${kind} 未产出任何网格`);
  }

  const colliders: PartCollider[] = spec.collider
    ? [{ nodeId: `${kind}_collider`, min: spec.collider.min, max: spec.collider.max }]
    : [];

  const triangleCount = nodes.reduce((sum, node) => sum + meshes[node.meshIndex].indices.length / 3, 0);
  const sha256 = contentHash({ kind, params }).slice(0, 64);

  return {
    path: `builder://${kind}`,
    sha256,
    name: spec.name,
    materials: [...materialById.values()],
    meshes,
    nodes,
    anchors: [],
    colliders,
    triangleCount,
  };
}

