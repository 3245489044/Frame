/**
 * GLB 读回：预览与门禁的输入必须是「产品文件本身」，不是构建期的内存对象，
 * 这样导出层的 bug（错矩阵、丢贴图、错索引）会在预览里立刻暴露。
 *
 * 只实现本包自己会写出的子集：单一 buffer、accessor/bufferView、node 树、材质基色。
 */

import { SceneBakeError } from "../errors.js";
import { readBytes } from "../io.js";

interface GltfAccessor {
  bufferView?: number;
  byteOffset?: number;
  componentType: number;
  normalized?: boolean;
  count: number;
  type: string;
}

interface GltfBufferView {
  buffer: number;
  byteOffset?: number;
  byteLength: number;
  byteStride?: number;
}

interface GltfPrimitive {
  attributes: Record<string, number>;
  indices?: number;
  material?: number;
}

interface GltfMesh {
  primitives: GltfPrimitive[];
}

interface GltfNode {
  mesh?: number;
  children?: number[];
  matrix?: number[];
  translation?: number[];
  skin?: number;
  name?: string;
  extras?: Record<string, unknown>;
}

interface GltfSkin {
  name?: string;
  joints: number[];
  inverseBindMatrices?: number;
  skeleton?: number;
}

export interface GltfMaterial {
  name?: string;
  pbrMetallicRoughness?: {
    baseColorFactor?: number[];
    metallicFactor?: number;
    roughnessFactor?: number;
  };
  emissiveFactor?: number[];
  doubleSided?: boolean;
  alphaMode?: string;
  alphaCutoff?: number;
  /** 本包写入的扩展信息：贴图去向 / 程序化表面声明。 */
  extras?: Record<string, unknown>;
}

export interface GltfDocument {
  asset: { version: string; generator?: string; extras?: Record<string, unknown> };
  scenes?: { nodes?: number[]; extras?: Record<string, unknown> }[];
  scene?: number;
  nodes?: GltfNode[];
  meshes?: GltfMesh[];
  materials?: GltfMaterial[];
  images?: { bufferView?: number; uri?: string; mimeType?: string; name?: string }[];
  textures?: { source?: number }[];
  accessors?: GltfAccessor[];
  skins?: GltfSkin[];
  bufferViews?: GltfBufferView[];
  buffers?: { uri?: string; byteLength: number }[];
}

export interface ParsedMesh {
  readonly positions: Float32Array;
  readonly normals: Float32Array | null;
  readonly uvs: Float32Array | null;
  /** TEXCOORD_1（纹向轴 `(axisCode, sign)`）；仅 grain 材质桶的网格才有。 */
  readonly uvs1: Float32Array | null;
  /** `_GMASK`（几何遮罩 VEC4：x=凸曲率 y=边缘 z=凹槽 w=预留）；仅 surface.mask 材质桶的网格才有。 */
  readonly mask: Float32Array | null;
  /** `_SVAR`（外观随机 VEC4：x=phaseU y=phaseV z=variant+flip*0.5 w=tone）；仅 surface.variation 材质桶才有。 */
  readonly svar?: Float32Array | null;
  /** COLOR_0（线性 albedo，按 glTF 规则乘到 baseColor 上）；无则该件只有材质色。 */
  readonly colors: Float32Array | null;
  readonly tangents: Float32Array | null;
  readonly indices: Uint32Array;
  readonly materialIndex: number;
}

export interface ParsedNode {
  readonly name: string;
  readonly meshIndex: number | undefined;
  readonly matrix: readonly number[];
  readonly extras: Record<string, unknown>;
}

export interface ParsedGlb {
  readonly doc: GltfDocument;
  readonly bin: Uint8Array;
  readonly meshes: readonly ParsedMesh[];
  readonly nodes: readonly ParsedNode[];
  readonly hasExternalUri: boolean;
  readonly images: number;
  readonly triangleCount: number;
  /** Σ(每个 node 的 mesh 三角数)：实例化之后的真实绘制量。 */
  readonly drawnTriangleCount: number;
  readonly colliders: readonly { nodeId: string; placementId: string; min: number[]; max: number[] }[];
  /** scenes[0].extras.footprint；旧文件可能没有。 */
  readonly footprint: { min: number[]; max: number[]; size: number[]; center: number[] } | null;
}

const COMPONENT_SIZE: Record<number, number> = { 5120: 1, 5121: 1, 5122: 2, 5123: 2, 5125: 4, 5126: 4 };
const TYPE_SIZE: Record<string, number> = { SCALAR: 1, VEC2: 2, VEC3: 3, VEC4: 4 };

export function parseGlbFile(path: string): ParsedGlb {
  return parseGlb(readBytes(path));
}

export function parseGlb(bytes: Uint8Array): ParsedGlb {
  if (bytes.length < 12) throw new SceneBakeError("glb/truncated", "GLB 长度不足 12 字节");
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  if (view.getUint32(0, true) !== 0x46546c67) {
    throw new SceneBakeError("glb/magic-mismatch", "不是 GLB 文件（magic 不匹配）");
  }
  const version = view.getUint32(4, true);
  if (version !== 2) throw new SceneBakeError("glb/version-unsupported", `GLB 版本不支持: ${version}`);
  const totalLength = view.getUint32(8, true);
  if (totalLength !== bytes.length) {
    throw new SceneBakeError(
      "glb/length-mismatch",
      `GLB 声明长度 ${totalLength} 与实际 ${bytes.length} 不一致`,
    );
  }

  let offset = 12;
  let json: GltfDocument | null = null;
  let bin: Uint8Array = new Uint8Array(0);

  while (offset + 8 <= bytes.length) {
    const chunkLength = view.getUint32(offset, true);
    const chunkType = view.getUint32(offset + 4, true);
    const dataStart = offset + 8;
    const dataEnd = dataStart + chunkLength;
    if (dataEnd > bytes.length) {
      throw new SceneBakeError("glb/chunk-overflow", "GLB chunk 越界");
    }
    if (chunkType === 0x4e4f534a) {
      const text = decodeUtf8(bytes.subarray(dataStart, dataEnd));
      json = JSON.parse(text) as GltfDocument;
    } else if (chunkType === 0x004e4942) {
      bin = bytes.subarray(dataStart, dataEnd);
    }
    offset = dataEnd;
  }

  if (!json) throw new SceneBakeError("glb/json-missing", "GLB 缺少 JSON chunk");
  if (json.asset?.version !== "2.0") {
    throw new SceneBakeError("glb/asset-invalid", `asset.version 非法: ${String(json.asset?.version)}`);
  }

  const hasExternalUri =
    (json.buffers ?? []).some((buffer) => buffer.uri !== undefined) ||
    (json.images ?? []).some((image) => image.uri !== undefined);

  const meshes = (json.meshes ?? []).map((mesh) => readMesh(json, bin, mesh));
  const nodes = flattenNodes(json);
  const sceneExtras = json.scenes?.[json.scene ?? 0]?.extras ?? {};
  const rawColliders = (sceneExtras as { colliders?: unknown }).colliders;
  const colliders = Array.isArray(rawColliders)
    ? rawColliders.map((item) => {
        const record = item as { nodeId: string; placementId: string; min: number[]; max: number[] };
        return { nodeId: record.nodeId, placementId: record.placementId, min: record.min, max: record.max };
      })
    : [];

  const rawFootprint = (sceneExtras as { footprint?: unknown }).footprint as
    | { min?: number[]; max?: number[]; size?: number[]; center?: number[] }
    | undefined;
  const footprint =
    rawFootprint &&
    Array.isArray(rawFootprint.min) &&
    Array.isArray(rawFootprint.max) &&
    Array.isArray(rawFootprint.size) &&
    Array.isArray(rawFootprint.center)
      ? {
          min: rawFootprint.min,
          max: rawFootprint.max,
          size: rawFootprint.size,
          center: rawFootprint.center,
        }
      : null;

  let triangleCount = 0;
  for (const mesh of meshes) triangleCount += mesh.indices.length / 3;

  // 实际会被 GPU 画的三角数 = Σ(每个 node 的 mesh 三角数)。实例化资产里这与
  // 唯一网格三角数可以相差很多，预算必须按「画的」判，不能按「存的」判。
  let drawnTriangleCount = 0;
  for (const node of nodes) {
    if (node.meshIndex === undefined) continue;
    const mesh = meshes[node.meshIndex];
    if (mesh) drawnTriangleCount += mesh.indices.length / 3;
  }

  return {
    doc: json,
    bin,
    meshes,
    nodes,
    hasExternalUri,
    images: (json.images ?? []).length,
    triangleCount,
    drawnTriangleCount,
    colliders,
    footprint,
  };
}

function decodeUtf8(bytes: Uint8Array): string {
  // TextDecoder 在 Node 与浏览器都可用；不引入 Buffer 依赖。
  const decoder = new TextDecoder("utf-8");
  return decoder.decode(bytes);
}

function readAccessorView(
  doc: GltfDocument,
  bin: Uint8Array,
  accessorIndex: number,
): { accessor: GltfAccessor; byteOffset: number; stride: number; componentSize: number; components: number } {
  const accessor = doc.accessors?.[accessorIndex];
  if (!accessor) throw new SceneBakeError("glb/accessor-missing", `accessor 不存在: ${accessorIndex}`);
  if (accessor.bufferView === undefined) {
    throw new SceneBakeError("glb/accessor-invalid", `accessor ${accessorIndex} 缺少 bufferView`);
  }
  const bufferView = doc.bufferViews?.[accessor.bufferView];
  if (!bufferView) throw new SceneBakeError("glb/buffer-view-missing", `bufferView 不存在: ${accessor.bufferView}`);

  const componentSize = COMPONENT_SIZE[accessor.componentType];
  if (componentSize === undefined) {
    throw new SceneBakeError("glb/component-unsupported", `未知 componentType: ${accessor.componentType}`);
  }
  const components = TYPE_SIZE[accessor.type];
  if (components === undefined) {
    throw new SceneBakeError("glb/type-unsupported", `未知 accessor type: ${accessor.type}`);
  }

  const byteOffset = (bufferView.byteOffset ?? 0) + (accessor.byteOffset ?? 0);
  const stride = bufferView.byteStride ?? componentSize * components;
  const required = byteOffset + stride * Math.max(0, accessor.count - 1) + componentSize * components;
  if (required > bin.length) {
    throw new SceneBakeError(
      "glb/accessor-overflow",
      `accessor ${accessorIndex} 读取越界（需要 ${required}，实际 ${bin.length}）`,
    );
  }

  return { accessor, byteOffset, stride, componentSize, components };
}

function readFloatAttribute(
  doc: GltfDocument,
  bin: Uint8Array,
  accessorIndex: number,
  expectedComponents: number,
): Float32Array {
  const { accessor, byteOffset, stride, componentSize, components } = readAccessorView(
    doc,
    bin,
    accessorIndex,
  );
  // 量化几何（KHR_mesh_quantization）：法线是 normalized int8，位置是 int16。
  // 位置按「原值」返回（不除 32767），因为去量化缩放挂在 node.matrix 上——这里一除
  // 就会与节点变换叠加成双重缩放。
  const componentType = accessor.componentType;
  const supported =
    componentType === 5126 || componentType === 5120 || componentType === 5121 || componentType === 5122 || componentType === 5123;
  if (!supported) {
    throw new SceneBakeError(
      "glb/attribute-invalid",
      `属性 accessor ${accessorIndex} 的 componentType ${componentType} 不支持`,
    );
  }
  if (components !== expectedComponents) {
    throw new SceneBakeError(
      "glb/attribute-invalid",
      `属性 accessor ${accessorIndex} 分量数 ${components}，期望 ${expectedComponents}`,
    );
  }
  const view = new DataView(bin.buffer, bin.byteOffset, bin.byteLength);
  const output = new Float32Array(accessor.count * components);
  const normalized = accessor.normalized === true;
  const scale =
    componentType === 5126
      ? 1
      : normalized
        ? componentType === 5120
          ? 1 / 127
          : componentType === 5121
            ? 1 / 255
            : componentType === 5122
              ? 1 / 32767
              : 1 / 65535
        : 1;
  for (let index = 0; index < accessor.count; index++) {
    const base = byteOffset + stride * index;
    for (let axis = 0; axis < components; axis++) {
      const at = base + axis * componentSize;
      let value: number;
      if (componentType === 5126) value = view.getFloat32(at, true);
      else if (componentType === 5120) value = view.getInt8(at);
      else if (componentType === 5121) value = view.getUint8(at);
      else if (componentType === 5122) value = view.getInt16(at, true);
      else value = view.getUint16(at, true);
      output[index * components + axis] = value * scale;
    }
  }
  return output;
}

function readIndices(doc: GltfDocument, bin: Uint8Array, accessorIndex: number): Uint32Array {
  const { accessor, byteOffset, stride, componentSize } = readAccessorView(doc, bin, accessorIndex);
  const view = new DataView(bin.buffer, bin.byteOffset, bin.byteLength);
  const output = new Uint32Array(accessor.count);
  for (let index = 0; index < accessor.count; index++) {
    const at = byteOffset + stride * index;
    if (componentSize === 2) output[index] = view.getUint16(at, true);
    else if (componentSize === 4) output[index] = view.getUint32(at, true);
    else if (componentSize === 1) output[index] = view.getUint8(at);
    else throw new SceneBakeError("glb/index-unsupported", `索引分量宽不支持: ${componentSize}`);
  }
  return output;
}

function readMesh(doc: GltfDocument, bin: Uint8Array, mesh: GltfMesh): ParsedMesh {
  if (mesh.primitives.length !== 1) {
    throw new SceneBakeError(
      "glb/primitive-unsupported",
      `网格含 ${mesh.primitives.length} 个 primitive：本包只写单 primitive，读回也只支持单 primitive`,
    );
  }
  const primitive = mesh.primitives[0];
  const positionAccessor = primitive.attributes["POSITION"];
  if (positionAccessor === undefined) {
    throw new SceneBakeError("glb/position-missing", "网格缺少 POSITION 属性");
  }
  const positions = readFloatAttribute(doc, bin, positionAccessor, 3);
  const normalAccessor = primitive.attributes["NORMAL"];
  const normals = normalAccessor === undefined ? null : readFloatAttribute(doc, bin, normalAccessor, 3);
  const uvAccessor = primitive.attributes["TEXCOORD_0"];
  const uvs = uvAccessor === undefined ? null : readFloatAttribute(doc, bin, uvAccessor, 2);
  const uv1Accessor = primitive.attributes["TEXCOORD_1"];
  const uvs1 = uv1Accessor === undefined ? null : readFloatAttribute(doc, bin, uv1Accessor, 2);
  const maskAccessor = primitive.attributes["_GMASK"];
  const mask = maskAccessor === undefined ? null : readFloatAttribute(doc, bin, maskAccessor, 4);
  const svarAccessor = primitive.attributes["_SVAR"];
  const svar = svarAccessor === undefined ? null : readFloatAttribute(doc, bin, svarAccessor, 4);
  const tangentAccessor = primitive.attributes["TANGENT"];
  const tangents = tangentAccessor === undefined ? null : readFloatAttribute(doc, bin, tangentAccessor, 4);
  const colorAccessor = primitive.attributes["COLOR_0"];
  const colors = colorAccessor === undefined ? null : readFloatAttribute(doc, bin, colorAccessor, 3);

  let indices: Uint32Array;
  if (primitive.indices === undefined) {
    indices = new Uint32Array(positions.length / 3);
    for (let index = 0; index < indices.length; index++) indices[index] = index;
  } else {
    indices = readIndices(doc, bin, primitive.indices);
  }

  return { positions, normals, uvs, uvs1, mask, svar, colors, tangents, indices, materialIndex: primitive.material ?? 0 };
}

/**
 * 展开节点树并累计世界矩阵（列主序 4x4）。
 *
 * 蒙皮资产的绑定姿态等价变换：
 * - POSITION 为 int16（全局量化）的蒙皮网格 → 用 skin.skeleton 节点的世界矩阵（T(center)·S(step)）
 *   当绑定姿态变换，直接乘原始量化坐标即得世界位置；
 * - POSITION 为 float 的蒙皮网格 → 顶点本身就是世界坐标，恒等变换；
 * - 关节节点同时支持 translation（绑定姿态无旋转），关节世界矩阵 = 骨架根 × 累积平移。
 * 这样预览/门禁/包围盒对蒙皮 GLB 与普通 GLB 共用同一条「顶点 × node.matrix」读取路径。
 */
function flattenNodes(doc: GltfDocument): ParsedNode[] {
  const all = doc.nodes ?? [];
  const sceneNodes = doc.scenes?.[doc.scene ?? 0]?.nodes ?? [];

  const localMatrix = (node: GltfNode): readonly number[] => {
    if (node.matrix && node.matrix.length === 16) return node.matrix;
    const t = node.translation;
    if (Array.isArray(t) && t.length === 3) {
      return [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, t[0] ?? 0, t[1] ?? 0, t[2] ?? 0, 1];
    }
    return IDENTITY;
  };

  const worlds = new Array<readonly number[]>(all.length).fill(IDENTITY);
  const visit = (index: number, parent: readonly number[]): void => {
    const node = all[index];
    if (!node) return;
    const world = multiply(parent, localMatrix(node));
    worlds[index] = world;
    for (const child of node.children ?? []) visit(child, world);
  };
  for (const index of sceneNodes) visit(index, IDENTITY);

  const isFloatPositionMesh = (meshIndex: number | undefined): boolean => {
    if (meshIndex === undefined) return false;
    const primitives = doc.meshes?.[meshIndex]?.primitives ?? [];
    const positionAccessor = primitives[0]?.attributes["POSITION"];
    if (positionAccessor === undefined) return false;
    return doc.accessors?.[positionAccessor]?.componentType === 5126;
  };

  const output: ParsedNode[] = [];
  const walk = (index: number): void => {
    const node = all[index];
    if (!node) return;
    let matrix = worlds[index] ?? IDENTITY;
    if (node.mesh !== undefined && node.skin !== undefined) {
      const skin = doc.skins?.[node.skin];
      if (skin) {
        if (isFloatPositionMesh(node.mesh)) {
          matrix = IDENTITY;
        } else if (skin.skeleton !== undefined) {
          matrix = worlds[skin.skeleton] ?? IDENTITY;
        }
      }
    }
    output.push({
      name: node.name ?? `node_${index}`,
      meshIndex: node.mesh,
      matrix,
      extras: node.extras ?? {},
    });
    for (const child of node.children ?? []) walk(child);
  };

  for (const index of sceneNodes) walk(index);
  return output;
}

const IDENTITY: readonly number[] = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];

/** 列主序 4x4 乘法：m = a × b（先应用 b，再应用 a），与 THREE 语义一致。 */
function multiply(a: readonly number[], b: readonly number[]): number[] {
  const out = new Array<number>(16).fill(0);
  for (let column = 0; column < 4; column++) {
    for (let row = 0; row < 4; row++) {
      let sum = 0;
      for (let k = 0; k < 4; k++) sum += a[k * 4 + row] * b[column * 4 + k];
      out[column * 4 + row] = sum;
    }
  }
  return out;
}

export function transformPoint(matrix: readonly number[], x: number, y: number, z: number): [number, number, number] {
  return [
    matrix[0] * x + matrix[4] * y + matrix[8] * z + matrix[12],
    matrix[1] * x + matrix[5] * y + matrix[9] * z + matrix[13],
    matrix[2] * x + matrix[6] * y + matrix[10] * z + matrix[14],
  ];
}

export function transformDirection(matrix: readonly number[], x: number, y: number, z: number): [number, number, number] {
  const vx = matrix[0] * x + matrix[4] * y + matrix[8] * z;
  const vy = matrix[1] * x + matrix[5] * y + matrix[9] * z;
  const vz = matrix[2] * x + matrix[6] * y + matrix[10] * z;
  const length = Math.hypot(vx, vy, vz) || 1;
  return [vx / length, vy / length, vz / length];
}
