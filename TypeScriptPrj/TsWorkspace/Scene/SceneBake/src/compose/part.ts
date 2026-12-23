/**
 * 零件读取：把一件已烘好的 .glb 读成「可装配的零件描述」。
 *
 * 装配模式的产品仍是**一个自包含 .glb**：零件几何被复制进产物，节点各自带世界矩阵，
 * 相同零件共用同一份网格数据。因此「复用已有模型」不等于「引用外部文件」，
 * 也不会因为场景里有 20 片一样栅栏就把几何写 20 遍。
 */

import { mat4TransformPoint } from "scene-framework";
import type { SurfaceMeta } from "../recipe/materials.js";
import type { Vec3Tuple } from "../recipe/schema.js";
import { SceneBakeError } from "../errors.js";
import { parseGlbFile } from "../glb/parse.js";
import { sha256Hex } from "../hash.js";
import { readBytes } from "../io.js";

export interface PartMaterial {
  readonly id: string;
  readonly baseColor: Vec3Tuple;
  readonly metalness: number;
  readonly roughness: number;
  readonly emissive: Vec3Tuple;
  readonly doubleSided: boolean;
  readonly surface: SurfaceMeta | null;
  /** 内容指纹：同一份材质声明才算同一份（同名不同参时用它区分）。 */
  readonly digest: string;
}

export interface PartMesh {
  readonly localIndex: number;
  readonly materialId: string;
  readonly positions: Float32Array;
  readonly normals: Float32Array;
  readonly uvs: Float32Array | null;
  /** TEXCOORD_1 纹向轴（P1 收尾：装配件原样搬运，不重新解码）。 */
  readonly grain?: Float32Array | null;
  /** 几何遮罩 `_GMASK` VEC4（P2-G）：装配件原样搬运。 */
  readonly mask?: Float32Array | null;
  /** 外观随机 `_SVAR` VEC4（appearance-v1）：装配件原样搬运。 */
  readonly svar?: Float32Array | null;
  readonly tangents: Float32Array | null;
  readonly indices: Uint32Array;
}

export interface PartNode {
  readonly name: string;
  readonly id: string;
  readonly kind: string;
  readonly loc: string;
  /** 零件局部空间的世界矩阵（已含零件内部层级）。 */
  readonly matrix: readonly number[];
  readonly meshIndex: number;
  readonly tags: readonly string[];
  readonly materialId: string;
  /** 节点在源零件内的局部序号：源 GLB 同件多节点可能复用同一 `id`（退化兜底），身份键需并入序号才能区分。 */
  readonly localIndex: number;
}

export interface PartAnchor {
  readonly name: string;
  readonly id: string;
  readonly kind: string;
  readonly loc: string;
  readonly matrix: readonly number[];
  readonly tags: readonly string[];
}

export interface PartCollider {
  readonly nodeId: string;
  readonly min: Vec3Tuple;
  readonly max: Vec3Tuple;
}

export interface PartGlb {
  readonly path: string;
  readonly sha256: string;
  readonly name: string;
  readonly materials: readonly PartMaterial[];
  readonly meshes: readonly PartMesh[];
  readonly nodes: readonly PartNode[];
  readonly anchors: readonly PartAnchor[];
  readonly colliders: readonly PartCollider[];
  readonly triangleCount: number;
}

function asTuple(value: unknown, fallback: Vec3Tuple): Vec3Tuple {
  if (Array.isArray(value) && value.length >= 3) {
    const [x, y, z] = value;
    if (typeof x === "number" && typeof y === "number" && typeof z === "number") return [x, y, z];
  }
  return fallback;
}

export function readPartGlb(path: string): PartGlb {
  const bytes = readBytes(path);
  const parsed = parseGlbFile(path);
  const doc = parsed.doc;

  const materials: PartMaterial[] = (doc.materials ?? []).map((material, index) => {
    const pbr = (material.pbrMetallicRoughness ?? {}) as {
      baseColorFactor?: unknown;
      metallicFactor?: unknown;
      roughnessFactor?: unknown;
    };
    const extras = (material.extras ?? {}) as {
      surface?: {
        preset?: unknown;
        params?: unknown;
        size?: unknown;
        normalStrength?: unknown;
        wrapNormals?: unknown;
        mode?: unknown;
        layers?: unknown;
        generic?: unknown;
        channels?: unknown;
        projection?: unknown;
        mask?: unknown;
        variation?: unknown;
        macro?: unknown;
      };
    };
    const surfaceDecl = extras.surface;
    const surface: SurfaceMeta | null =
      surfaceDecl && typeof surfaceDecl.preset === "string"
        ? {
            preset: surfaceDecl.preset,
            params: (surfaceDecl.params ?? {}) as Readonly<Record<string, unknown>>,
            size: typeof surfaceDecl.size === "number" ? surfaceDecl.size : 0,
            normalStrength: typeof surfaceDecl.normalStrength === "number" ? surfaceDecl.normalStrength : 1,
            wrapNormals: surfaceDecl.wrapNormals !== false,
            mode:
              surfaceDecl.mode === "layers"
                ? ("layers" as const)
                : surfaceDecl.mode === "generic"
                  ? ("generic" as const)
                  : ("preset" as const),
            layers: surfaceDecl.layers as SurfaceMeta["layers"],
            generic: surfaceDecl.generic as SurfaceMeta["generic"],
            channels: {
              albedo: true,
              normal: true,
              orm: true,
              depth: (surfaceDecl.channels as { depth?: unknown } | undefined)?.depth === true,
            },
            // 投影声明（triplanar / grain）必须原样带进装配产物，否则着色器会退回 UV 路径。
            ...(surfaceDecl.projection !== undefined
              ? { projection: surfaceDecl.projection as SurfaceMeta["projection"] }
              : {}),
            ...(surfaceDecl.mask === true ? { mask: true } : {}),
            ...(surfaceDecl.variation ? { variation: surfaceDecl.variation as SurfaceMeta["variation"] } : {}),
            ...(surfaceDecl.macro ? { macro: surfaceDecl.macro as SurfaceMeta["macro"] } : {}),
          }
        : null;
    const entry: PartMaterial = {
      id: material.name ?? `m_${index}`,
      baseColor: asTuple(pbr.baseColorFactor, [0.72, 0.72, 0.72]),
      metalness: typeof pbr.metallicFactor === "number" ? pbr.metallicFactor : 0,
      roughness: typeof pbr.roughnessFactor === "number" ? pbr.roughnessFactor : 0.6,
      emissive: asTuple((material as { emissiveFactor?: unknown }).emissiveFactor, [0, 0, 0]),
      doubleSided: (material as { doubleSided?: unknown }).doubleSided === true,
      surface,
      digest: "",
    };
    return { ...entry, digest: sha256Hex(JSON.stringify({ ...entry, digest: undefined })).slice(0, 16) };
  });

  const materialById = new Map(materials.map((material) => [material.id, material]));

  const meshes: PartMesh[] = parsed.meshes.map((mesh, index) => {
    const material = materials[mesh.materialIndex] ?? materials[0];
    if (!material) {
      throw new SceneBakeError("compose/part-material-missing", `零件 ${path} 网格 ${index} 没有材质`);
    }
    return {
      localIndex: index,
      materialId: material.id,
      positions: mesh.positions,
      normals: mesh.normals ?? new Float32Array(mesh.positions.length),
      uvs: mesh.uvs,
      grain: mesh.uvs1,
      mask: mesh.mask,
      svar: mesh.svar ?? null,
      tangents: mesh.tangents,
      indices: mesh.indices,
    };
  });

  const nodes: PartNode[] = [];
  const anchors: PartAnchor[] = [];
  for (const node of parsed.nodes) {
    const extras = node.extras as {
      id?: unknown;
      kind?: unknown;
      loc?: unknown;
      anchorKind?: unknown;
      tags?: unknown;
    };
    const kind = typeof extras.kind === "string" ? extras.kind : "part";
    const tags = Array.isArray(extras.tags) ? (extras.tags as string[]).filter((tag) => typeof tag === "string") : [];
    if (kind === "root") continue;
    if (kind === "anchor") {
      anchors.push({
        name: node.name,
        id: typeof extras.id === "string" ? extras.id : node.name,
        kind: typeof extras.anchorKind === "string" ? extras.anchorKind : "anchor",
        loc: typeof extras.loc === "string" ? extras.loc : "static",
        matrix: node.matrix,
        tags,
      });
      continue;
    }
    if (node.meshIndex === undefined) continue;
    const mesh = meshes[node.meshIndex];
    if (!mesh) continue;
    nodes.push({
      name: node.name,
      id: typeof extras.id === "string" ? extras.id : node.name,
      kind,
      loc: typeof extras.loc === "string" ? extras.loc : "static",
      matrix: node.matrix,
      meshIndex: node.meshIndex,
      tags,
      materialId: mesh.materialId,
      localIndex: node.meshIndex,
    });
  }

  const sceneExtras = (doc.scenes?.[doc.scene ?? 0]?.extras ?? {}) as {
    colliders?: { nodeId?: unknown; min?: unknown; max?: unknown }[];
  };
  const colliders: PartCollider[] = (sceneExtras.colliders ?? [])
    .map((collider) => ({
      nodeId: typeof collider.nodeId === "string" ? collider.nodeId : "",
      min: asTuple(collider.min, [0, 0, 0]),
      max: asTuple(collider.max, [0, 0, 0]),
    }))
    .filter((collider) => collider.nodeId.length > 0);

  const triangleCount = nodes.reduce((sum, node) => sum + meshes[node.meshIndex].indices.length / 3, 0);
  const assetExtras = doc.asset.extras;
  const name = typeof assetExtras?.["name"] === "string" ? String(assetExtras["name"]) : path;

  return {
    path,
    sha256: sha256Hex(bytes),
    name,
    materials,
    meshes,
    nodes,
    anchors,
    colliders,
    triangleCount,
  };
}

/** 把零件局部 AABB 变换到世界空间（旋转/缩放后取 8 角点包围）。 */
export function transformBounds(
  matrix: readonly number[],
  min: Vec3Tuple,
  max: Vec3Tuple,
): { min: Vec3Tuple; max: Vec3Tuple } {
  const xs = [min[0], max[0]];
  const ys = [min[1], max[1]];
  const zs = [min[2], max[2]];
  const outMin: [number, number, number] = [Number.POSITIVE_INFINITY, Number.POSITIVE_INFINITY, Number.POSITIVE_INFINITY];
  const outMax: [number, number, number] = [Number.NEGATIVE_INFINITY, Number.NEGATIVE_INFINITY, Number.NEGATIVE_INFINITY];
  for (const x of xs) {
    for (const y of ys) {
      for (const z of zs) {
        const point = mat4TransformPoint(matrix, { x, y, z });
        outMin[0] = Math.min(outMin[0], point.x);
        outMin[1] = Math.min(outMin[1], point.y);
        outMin[2] = Math.min(outMin[2], point.z);
        outMax[0] = Math.max(outMax[0], point.x);
        outMax[1] = Math.max(outMax[1], point.y);
        outMax[2] = Math.max(outMax[2], point.z);
      }
    }
  }
  return { min: outMin, max: outMax };
}
