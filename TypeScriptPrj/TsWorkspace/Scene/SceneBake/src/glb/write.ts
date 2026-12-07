/**
 * 确定性 GLB 写入器（glTF 2.0 单文件）。
 *
 * 为什么不用 three 的 GLTFExporter：它依赖 document.createElement('canvas')、Blob、
 * FileReader，在 Node 里不可用；即使造半个 DOM，贴图编码路径也无法保证字节稳定。
 *
 * 确定性约束：
 * - JSON 用 stableStringify（键排序、数字规范），数组顺序由数据决定。
 * - 二进制块按固定顺序追加，4 字节对齐，无时间戳。
 * - PNG 由本包自编码（固定压缩级别），不引入原生依赖。
 * - JSON chunk 用空格（0x20）补齐、BIN chunk 用 0 补齐（glTF 规范要求）。
 */

import { stableStringify } from "../hash.js";
import type { BakedAsset, BakedMesh } from "../bake/types.js";
import { ByteWriter } from "./bytes.js";
import { encodePng } from "./png.js";

const COMPONENT = { FLOAT: 5126, UNSIGNED_SHORT: 5123, UNSIGNED_INT: 5125 } as const;
const TARGET = { ARRAY_BUFFER: 34962, ELEMENT_ARRAY_BUFFER: 34963 } as const;
const FILTER = { LINEAR: 9729, LINEAR_MIPMAP_LINEAR: 9987 } as const;
const WRAP = { REPEAT: 10497 } as const;

interface AccessorDef {
  bufferView: number;
  componentType: number;
  count: number;
  type: "SCALAR" | "VEC2" | "VEC3";
  min?: number[];
  max?: number[];
}

interface BufferViewDef {
  buffer: number;
  byteOffset: number;
  byteLength: number;
  target?: number;
}

function bytesOf(array: Float32Array | Uint16Array | Uint32Array): Uint8Array {
  return new Uint8Array(array.buffer, array.byteOffset, array.byteLength);
}

function rgbaBytes(pixels: Uint8ClampedArray): Uint8Array {
  return new Uint8Array(pixels.buffer, pixels.byteOffset, pixels.byteLength);
}

function positionBounds(mesh: BakedMesh): { min: number[]; max: number[] } {
  const min = [Number.POSITIVE_INFINITY, Number.POSITIVE_INFINITY, Number.POSITIVE_INFINITY];
  const max = [Number.NEGATIVE_INFINITY, Number.NEGATIVE_INFINITY, Number.NEGATIVE_INFINITY];
  const values = mesh.positions;
  for (let index = 0; index < values.length; index += 3) {
    for (let axis = 0; axis < 3; axis++) {
      const value = values[index + axis];
      if (value < min[axis]) min[axis] = value;
      if (value > max[axis]) max[axis] = value;
    }
  }
  return { min, max };
}

function padTo(value: Uint8Array, boundary: number, filler: number): Uint8Array {
  const remainder = value.length % boundary;
  if (remainder === 0) return value;
  const output = new Uint8Array(value.length + (boundary - remainder));
  output.set(value, 0);
  output.fill(filler, value.length);
  return output;
}

/**
 * 摆放精度固定到 1e-6（微米级，远低于任何建模意义）。
 *
 * 双精度尾数（0.029999999329447746）纯属 JSON 噪声：一个 16 元矩阵能吃掉 200 字节。
 * 取整本身是确定性的，因此不影响「同配方 → 同字节」。
 */
function round6(value: number): number {
  const rounded = Math.round(value * 1e6) / 1e6;
  return Object.is(rounded, -0) ? 0 : rounded;
}

function compactMatrix(matrix: readonly number[]): number[] {
  return matrix.map(round6);
}

export interface GlbWriteResult {
  readonly bytes: Uint8Array;
  readonly gltf: Record<string, unknown>;
}

export function writeGlb(asset: BakedAsset): GlbWriteResult {
  const bin = new ByteWriter();
  const bufferViews: BufferViewDef[] = [];
  const accessors: AccessorDef[] = [];

  const addBufferView = (data: Uint8Array, target?: number): number => {
    bin.align(4);
    const byteOffset = bin.size;
    bin.push(data);
    const view: BufferViewDef = { buffer: 0, byteOffset, byteLength: data.length };
    if (target !== undefined) view.target = target;
    bufferViews.push(view);
    return bufferViews.length - 1;
  };

  const addAccessor = (accessor: AccessorDef): number => {
    accessors.push(accessor);
    return accessors.length - 1;
  };

  // ── 材质 / 贴图（先建，网格的 material 索引随后可确定性引用）──────
  const samplers = [
    {
      magFilter: FILTER.LINEAR,
      minFilter: FILTER.LINEAR_MIPMAP_LINEAR,
      wrapS: WRAP.REPEAT,
      wrapT: WRAP.REPEAT,
    },
  ];

  const images: { bufferView: number; mimeType: string; name: string }[] = [];
  const textures: { sampler: number; source: number }[] = [];
  const materials: Record<string, unknown>[] = [];
  const materialIndex = new Map<string, number>();

  for (const material of asset.materials) {
    materialIndex.set(material.id, materials.length);
    const pixels = material.pixels();

    const pbr: Record<string, unknown> = {
      baseColorFactor: [material.baseColor[0], material.baseColor[1], material.baseColor[2], 1],
      metallicFactor: material.metalness,
      roughnessFactor: material.roughness,
    };

    const extra: Record<string, unknown> = {};
    if (material.doubleSided) extra["doubleSided"] = true;
    if (material.emissive[0] + material.emissive[1] + material.emissive[2] > 0) {
      extra["emissiveFactor"] = [material.emissive[0], material.emissive[1], material.emissive[2]];
    }

    if (pixels) {
      const size = material.textureSize;
      const albedoPng = encodePng({ width: size, height: size, rgba: rgbaBytes(pixels.albedo) });
      const normalPng = encodePng({ width: size, height: size, rgba: rgbaBytes(pixels.normal) });
      const ormPng = encodePng({ width: size, height: size, rgba: rgbaBytes(pixels.orm) });

      const albedoImage = images.push({
        bufferView: addBufferView(albedoPng),
        mimeType: "image/png",
        name: `${material.id}_albedo`,
      }) - 1;
      const normalImage = images.push({
        bufferView: addBufferView(normalPng),
        mimeType: "image/png",
        name: `${material.id}_normal`,
      }) - 1;
      const ormImage = images.push({
        bufferView: addBufferView(ormPng),
        mimeType: "image/png",
        name: `${material.id}_orm`,
      }) - 1;

      const albedoTex = textures.push({ sampler: 0, source: albedoImage }) - 1;
      const normalTex = textures.push({ sampler: 0, source: normalImage }) - 1;
      const ormTex = textures.push({ sampler: 0, source: ormImage }) - 1;

      pbr["baseColorTexture"] = { index: albedoTex };
      // ORM 一张贴图同时挂 metallicRoughness 与 occlusion：
      // R=AO / G=rough / B=metal 与 glTF 通道约定天然一致。
      pbr["metallicRoughnessTexture"] = { index: ormTex };

      materials.push({
        name: material.id,
        pbrMetallicRoughness: pbr,
        normalTexture: { index: normalTex, scale: material.normalStrength },
        occlusionTexture: { index: ormTex, strength: 1 },
        ...extra,
        extras: { textureSize: size },
      });
    } else {
      // 程序化模式（budget.textures = none）：不写任何 image，只留 PBR 因子 +
      // 表面声明，下游按同一预设重新生成图案 —— 同一份视觉、体积差两个数量级。
      const extras: Record<string, unknown> = {};
      if (material.surface) {
        extras["surface"] = {
          preset: material.surface.preset,
          params: { ...material.surface.params },
          size: material.surface.size,
          normalStrength: material.surface.normalStrength,
          wrapNormals: material.surface.wrapNormals,
          procedural: true,
        };
      }
      materials.push({
        name: material.id,
        pbrMetallicRoughness: pbr,
        ...extra,
        ...(Object.keys(extras).length > 0 ? { extras } : {}),
      });
    }
  }

  // ── 网格 ────────────────────────────────────────────────
  const meshes = asset.meshes.map((mesh) => {
    const vertexCount = mesh.positions.length / 3;
    const bounds = positionBounds(mesh);

    const positionAccessor = addAccessor({
      bufferView: addBufferView(bytesOf(mesh.positions), TARGET.ARRAY_BUFFER),
      componentType: COMPONENT.FLOAT,
      count: vertexCount,
      type: "VEC3",
      min: bounds.min,
      max: bounds.max,
    });
    const normalAccessor = addAccessor({
      bufferView: addBufferView(bytesOf(mesh.normals), TARGET.ARRAY_BUFFER),
      componentType: COMPONENT.FLOAT,
      count: vertexCount,
      type: "VEC3",
    });

    const attributes: Record<string, number> = {
      NORMAL: normalAccessor,
      POSITION: positionAccessor,
    };

    if (mesh.uvs) {
      attributes["TEXCOORD_0"] = addAccessor({
        bufferView: addBufferView(bytesOf(mesh.uvs), TARGET.ARRAY_BUFFER),
        componentType: COMPONENT.FLOAT,
        count: mesh.uvs.length / 2,
        type: "VEC2",
      });
    }

    const narrow = vertexCount - 1 <= 0xffff;
    let indexPayload: Uint16Array | Uint32Array;
    if (narrow) {
      const payload = new Uint16Array(mesh.indices.length);
      for (let index = 0; index < mesh.indices.length; index++) payload[index] = mesh.indices[index];
      indexPayload = payload;
    } else {
      indexPayload = new Uint32Array(mesh.indices);
    }

    const indexAccessor = addAccessor({
      bufferView: addBufferView(bytesOf(indexPayload), TARGET.ELEMENT_ARRAY_BUFFER),
      componentType: narrow ? COMPONENT.UNSIGNED_SHORT : COMPONENT.UNSIGNED_INT,
      count: mesh.indices.length,
      type: "SCALAR",
    });

    const matIndex = materialIndex.get(mesh.materialId);
    if (matIndex === undefined) {
      throw new Error(`GLB 写入：网格材质未出现在材质表: ${mesh.materialId}`);
    }

    return {
      name: mesh.key.slice(0, 18),
      primitives: [{ attributes, indices: indexAccessor, material: matIndex }],
      extras: { bakedKey: mesh.key, vertexCount, triangleCount: mesh.indices.length / 3 },
    };
  });

  // ── 节点 ────────────────────────────────────────────────
  const nodes: Record<string, unknown>[] = [];
  const childIndexes: number[] = [];

  for (const node of asset.nodes) {
    const extras: Record<string, unknown> = {
      id: node.id,
      kind: node.kind,
      loc: node.loc,
      placementId: node.placementId,
    };
    if (node.tags.length > 0) extras["tags"] = [...node.tags];
    nodes.push({
      name: node.key,
      mesh: node.meshIndex,
      matrix: compactMatrix(node.matrix),
      extras,
    });
    childIndexes.push(nodes.length - 1);
  }

  for (const anchor of asset.anchors) {
    const extras: Record<string, unknown> = {
      id: anchor.id,
      kind: "anchor",
      anchorKind: anchor.kind,
      loc: anchor.loc,
      placementId: anchor.placementId,
    };
    if (anchor.tags.length > 0) extras["tags"] = [...anchor.tags];
    nodes.push({
      name: anchor.key,
      matrix: compactMatrix(anchor.matrix),
      extras,
    });
    childIndexes.push(nodes.length - 1);
  }

  const rootNodeIndex = nodes.length;
  nodes.push({
    name: asset.provenance.sceneId,
    children: childIndexes,
    extras: { kind: "root", sceneId: asset.provenance.sceneId },
  });

  const gltf: Record<string, unknown> = {
    asset: {
      version: "2.0",
      generator: "SceneBake/0.1.0",
      // 溯源信息只写一处；scenes 里不再重复一份（重复即体积）。
      extras: { ...asset.provenance, stats: { ...asset.stats } },
    },
    scene: 0,
    scenes: [
      {
        name: asset.provenance.sceneId,
        nodes: [rootNodeIndex],
        extras: {
          colliders: asset.colliders.map((collider) => ({
            nodeId: collider.nodeId,
            placementId: collider.placementId,
            min: compactMatrix(collider.min),
            max: compactMatrix(collider.max),
          })),
        },
      },
    ],
    nodes,
    meshes,
    materials,
    textures,
    images,
    samplers,
    accessors,
    bufferViews,
    buffers: [{ byteLength: bin.size }],
  };

  // ── GLB 打包 ────────────────────────────────────────────
  const json = stableStringify(gltf);
  const jsonBytes = new Uint8Array(json.length);
  for (let index = 0; index < json.length; index++) jsonBytes[index] = json.charCodeAt(index) & 0xff;

  const jsonChunk = padTo(jsonBytes, 4, 0x20);
  const binChunk = padTo(bin.toUint8Array(), 4, 0);
  const totalLength = 12 + 8 + jsonChunk.length + 8 + binChunk.length;

  const glb = new ByteWriter();
  glb.pushUint32LE(0x46546c67); // "glTF"
  glb.pushUint32LE(2);
  glb.pushUint32LE(totalLength);

  glb.pushUint32LE(jsonChunk.length);
  glb.pushUint32LE(0x4e4f534a); // "JSON"
  glb.push(jsonChunk);

  glb.pushUint32LE(binChunk.length);
  glb.pushUint32LE(0x004e4942); // "BIN\0"
  glb.push(binChunk);

  return { bytes: glb.toUint8Array(), gltf };
}
