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
import type { BakedAsset, BakedMesh } from "../bake/assemble/types.js";
import { ByteWriter } from "./bytes.js";
import { encodePng } from "./png.js";

const COMPONENT = {
  FLOAT: 5126,
  UNSIGNED_SHORT: 5123,
  UNSIGNED_INT: 5125,
  SHORT: 5122,
  BYTE: 5120,
  UNSIGNED_BYTE: 5121,
} as const;
const TARGET = { ARRAY_BUFFER: 34962, ELEMENT_ARRAY_BUFFER: 34963 } as const;
const FILTER = { LINEAR: 9729, LINEAR_MIPMAP_LINEAR: 9987 } as const;
const WRAP = { REPEAT: 10497 } as const;

interface AccessorDef {
  bufferView: number;
  componentType: number;
  count: number;
  type: "SCALAR" | "VEC2" | "VEC3" | "VEC4";
  normalized?: boolean;
  min?: number[];
  max?: number[];
}

interface BufferViewDef {
  buffer: number;
  byteOffset: number;
  byteLength: number;
  byteStride?: number;
  target?: number;
}

function bytesOf(array: Float32Array | Int16Array | Uint16Array | Uint32Array | Uint8Array): Uint8Array {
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

/**
 * 顶点位置量化（KHR_mesh_quantization）。
 *
 * 为什么要做：几何字节是这类资产的大头。float32 顶点 12 B，而一个 0.2 m 零件的实际
 * 精度需求是微米级——float32 在这里存了 7 位无意义尾数。改成 int16 + 每网格一个
 * 「中心 + 步长」去量化变换，位置从 12 B 降到 6 B，精度 `最长边/65534`（毫米级零件约
 * 3 µm，肉眼与法线着色都无差）。
 *
 * 为什么变换挂在 node.matrix 上：glTF 没有 accessor 级的去量化字段。KHR 的约定就是
 * 「量化值 + 节点变换负责还原」，所以这里把 T(center)·S(step) 右乘进该网格对应节点的
 * 矩阵，下游（three.js / 本包 parse）只要照常应用 node.matrix 就得到原坐标。
 *
 * 用**单一轴步长**（取三轴里最长的那个）而不是每轴各自归一化：否则非等比缩放会让形体
 * 走形，法线也只剩方向对。
 */
interface QuantizedPositions {
  readonly payload: Int16Array;
  readonly step: number;
  readonly center: readonly [number, number, number];
  readonly min: number[];
  readonly max: number[];
}

function quantizePositions(mesh: BakedMesh): QuantizedPositions {
  const bounds = positionBounds(mesh);
  const extent = Math.max(
    bounds.max[0] - bounds.min[0],
    bounds.max[1] - bounds.min[1],
    bounds.max[2] - bounds.min[2],
  );
  const center: [number, number, number] = [
    (bounds.min[0] + bounds.max[0]) / 2,
    (bounds.min[1] + bounds.max[1]) / 2,
    (bounds.min[2] + bounds.max[2]) / 2,
  ];
  // 退化网格（单点/单线）没有跨度：给一个不会除零的步长，量化值全 0，位置仍由中心还原。
  const step = extent > 0 ? extent / 2 / 32767 : 1;

  const values = mesh.positions;
  const payload = new Int16Array(values.length);
  const qmin = [32767, 32767, 32767];
  const qmax = [-32768, -32768, -32768];
  for (let index = 0; index < values.length; index += 3) {
    for (let axis = 0; axis < 3; axis++) {
      const raw = Math.round((values[index + axis] - center[axis]) / step);
      const clamped = raw < -32767 ? -32767 : raw > 32767 ? 32767 : raw;
      payload[index + axis] = clamped;
      if (clamped < qmin[axis]) qmin[axis] = clamped;
      if (clamped > qmax[axis]) qmax[axis] = clamped;
    }
  }
  return { payload, step, center, min: qmin, max: qmax };
}

/**
 * 法线量化：每分量 1 字节（normalized int8），行跨 4 字节（glTF 要求 byteStride 是 4 的倍数）。
 *
 * 精度：1/127 ≈ 0.45°，单位球上一个字节的分量误差对角度的最大影响约 1°；预览是逐三角
 * 平均着色，这个量级看不出来。视觉分界通常出现在法线贴图（那里要 10 bit 以上），
 * 顶点法线 8 bit 是业界常规做法。
 */
function quantizeNormals(mesh: BakedMesh, vertexCount: number): Uint8Array {
  const output = new Uint8Array(vertexCount * 4);
  const values = mesh.normals;
  for (let index = 0; index < vertexCount; index++) {
    for (let axis = 0; axis < 3; axis++) {
      const raw = Math.round(values[index * 3 + axis] * 127);
      const clamped = raw < -127 ? -127 : raw > 127 ? 127 : raw;
      output[index * 4 + axis] = clamped & 0xff;
    }
    output[index * 4 + 3] = 0;
  }
  return output;
}

/**
 * 顶点色量化成 UNSIGNED_BYTE（normalized）：COLOR_0 按 glTF 规则直接乘到 baseColor 上。
 *
 * 8 bit 对 albedo 够用：库里顶点色承载的是「基色 + 接触 AO」，不是渐变天空。
 * 步长 4 让 VEC3 凑满 4 字节，和法线一样对齐。
 */
function quantizeColors(mesh: BakedMesh, vertexCount: number): Uint8Array {
  const output = new Uint8Array(vertexCount * 4);
  const values = mesh.colors as Float32Array;
  for (let index = 0; index < vertexCount; index++) {
    for (let axis = 0; axis < 3; axis++) {
      const raw = Math.round(values[index * 3 + axis] * 255);
      output[index * 4 + axis] = raw < 0 ? 0 : raw > 255 ? 255 : raw;
    }
    output[index * 4 + 3] = 255;
  }
  return output;
}

/** 列主序 4x4 乘法：out = a · b。 */
function mat4Multiply(a: readonly number[], b: readonly number[]): number[] {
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

/** 量化还原矩阵：p_real = center + step · p_quant。 */
function dequantMatrix(step: number, center: readonly [number, number, number]): number[] {
  return [step, 0, 0, 0, 0, step, 0, 0, 0, 0, step, 0, center[0], center[1], center[2], 1];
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
 * 矩阵取整精度：1e-9（纳米级）。
 *
 * 这里同时装两种量：**摆放平移**（米，1e-6 就够）和**位置量化步长**
 * （step = extent / 65534，见 quantizePositions）。小件的 step 落在 1e-6 附近，
 * 若按 1e-6 取整，一次四舍五入就等于改尺寸：
 *   - extent 0.10 m → step 1.53e-6 → 记成 2e-6，件放大 31%；
 *   - extent 0.03 m → step 4.6e-7 → 记成 0，整件塌成一个点（虹膜、螺栓、扣具全没）。
 * 因此取到 1e-9：平移仍无噪声，step 的舍入误差降到 1e-9 量级（相对误差 < 0.2%）。
 * 取整本身是确定性的，不影响「同配方 → 同字节」。
 */
function round6(value: number): number {
  const rounded = Math.round(value * 1e9) / 1e9;
  return Object.is(rounded, -0) ? 0 : rounded;
}

function compactMatrix(matrix: readonly number[]): number[] {
  return matrix.map(round6);
}

export interface GlbWriteResult {
  readonly bytes: Uint8Array;
  readonly gltf: Record<string, unknown>;
}

export interface GlbWriteOptions {
  /**
   * 贴图边长上限（2 的幂）：低模档按距离缩放贴图分辨率用。
   * 缺省 = 不缩（源档产物与改动前逐位一致）。
   */
  readonly textureSizeCap?: number;
}

/** 把边长夹到 2 的幂，且不超过上限。 */
function capTextureSize(size: number, cap: number | undefined): number {
  if (cap === undefined || !(cap > 0) || cap >= size) return size;
  let result = 64;
  for (let candidate = 64; candidate <= size; candidate *= 2) {
    if (candidate <= cap) result = candidate;
  }
  return result;
}

/** 2×2 盒式降采样（RGBA，边长按 2 的幂整除）；用于低模档减贴图字节。 */
function downsampleRgba(rgba: Uint8Array, size: number, target: number): Uint8Array {
  let source = rgba;
  let current = size;
  while (current > target) {
    const half = current >> 1;
    const out = new Uint8Array(half * half * 4);
    for (let y = 0; y < half; y++) {
      for (let x = 0; x < half; x++) {
        const at = (y * half + x) * 4;
        for (let channel = 0; channel < 4; channel++) {
          const sum =
            (source[((y * 2) * current + x * 2) * 4 + channel] as number) +
            (source[((y * 2) * current + x * 2 + 1) * 4 + channel] as number) +
            (source[((y * 2 + 1) * current + x * 2) * 4 + channel] as number) +
            (source[((y * 2 + 1) * current + x * 2 + 1) * 4 + channel] as number);
          out[at + channel] = Math.round(sum / 4);
        }
      }
    }
    source = out;
    current = half;
  }
  return source;
}

export function writeGlb(asset: BakedAsset, options: GlbWriteOptions = {}): GlbWriteResult {
  const bin = new ByteWriter();
  const bufferViews: BufferViewDef[] = [];
  const accessors: AccessorDef[] = [];

  const addBufferView = (data: Uint8Array, target?: number, byteStride?: number): number => {
    bin.align(4);
    const byteOffset = bin.size;
    bin.push(data);
    const view: BufferViewDef = { buffer: 0, byteOffset, byteLength: data.length };
    if (byteStride !== undefined) view.byteStride = byteStride;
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
    // 光学行为声明：glTF 顶层写 alphaMode（半透/透射→BLEND，镂空→MASK），
    // 完整 optical 声明写 extras.optical，运行时按类注册对应 THREE 材质。
    const optical = material.optical;
    if (optical) {
      if (optical.class === "translucent" || optical.class === "transmissive") {
        extra["alphaMode"] = "BLEND";
      } else if (optical.class === "cutout") {
        extra["alphaMode"] = "MASK";
        extra["alphaCutoff"] = 0.5;
      }
    }

    if (pixels) {
      // 有贴图时把三个 PBR 因子归一到「不改变贴图」的 1：glTF 语义是
      // factor × texture，若仍写着材质自己的颜色/粗糙度，贴图会被平方一次
      // （基色越深越黑、粗糙度越乘越哑），这是贴图上线后最常见的「越贴越脏」。
      pbr["baseColorFactor"] = [1, 1, 1, 1];
      pbr["metallicFactor"] = 1;
      pbr["roughnessFactor"] = 1;
    }
    if (pixels) {
      // 低模档可以按档压贴图：源档不设上限，产物与改动前逐位一致。
      const size = capTextureSize(material.textureSize, options.textureSizeCap);
      const encode = (rgba: Uint8Array): Uint8Array =>
        encodePng({
          width: size,
          height: size,
          rgba: size === material.textureSize ? rgba : downsampleRgba(rgba, material.textureSize, size),
        });
      const channels = material.surface?.channels ?? { albedo: true, normal: true, orm: true, depth: false };
      const albedoPng = channels.albedo ? encode(rgbaBytes(pixels.albedo)) : null;
      const normalPng = channels.normal ? encode(rgbaBytes(pixels.normal)) : null;
      const ormPng = channels.orm ? encode(rgbaBytes(pixels.orm)) : null;
      const depthPng = channels.depth && pixels.depth ? encode(rgbaBytes(pixels.depth)) : null;

      let albedoImage = -1;
      let normalImage = -1;
      let ormImage = -1;
      let depthImage = -1;
      if (albedoPng) {
        albedoImage = images.push({
          bufferView: addBufferView(albedoPng),
          mimeType: "image/png",
          name: `${material.id}_albedo`,
        }) - 1;
      }
      if (normalPng) {
        normalImage = images.push({
          bufferView: addBufferView(normalPng),
          mimeType: "image/png",
          name: `${material.id}_normal`,
        }) - 1;
      }
      if (ormPng) {
        ormImage = images.push({
          bufferView: addBufferView(ormPng),
          mimeType: "image/png",
          name: `${material.id}_orm`,
        }) - 1;
      }
      if (depthPng) {
        depthImage = images.push({
          bufferView: addBufferView(depthPng),
          mimeType: "image/png",
          name: `${material.id}_depth`,
        }) - 1;
      }

      const albedoTex = albedoImage >= 0 ? textures.push({ sampler: 0, source: albedoImage }) - 1 : -1;
      const normalTex = normalImage >= 0 ? textures.push({ sampler: 0, source: normalImage }) - 1 : -1;
      const ormTex = ormImage >= 0 ? textures.push({ sampler: 0, source: ormImage }) - 1 : -1;
      // 深度图不挂标准 PBR 槽位；记录在 extras 供下游按通道声明取用。
      const depthTex = depthImage >= 0 ? textures.push({ sampler: 0, source: depthImage }) - 1 : -1;

      if (albedoTex >= 0) pbr["baseColorTexture"] = { index: albedoTex };
      // ORM 一张贴图同时挂 metallicRoughness 与 occlusion：
      // R=AO / G=rough / B=metal 与 glTF 通道约定天然一致。
      if (ormTex >= 0) pbr["metallicRoughnessTexture"] = { index: ormTex };
      if (depthTex >= 0) extra["depthTexture"] = { index: depthTex };

      materials.push({
        name: material.id,
        pbrMetallicRoughness: pbr,
        ...(normalTex >= 0 ? { normalTexture: { index: normalTex, scale: material.normalStrength } } : {}),
        ...(ormTex >= 0 ? { occlusionTexture: { index: ormTex, strength: 1 } } : {}),
        ...extra,
        // 内嵌模式下也保留表面声明：预览器不解析 PNG，它按同一份预设逐像素求值，
        // 于是「预览看到的」和「引擎贴图看到的」共用一份图案定义，不会各画各的。
        extras: {
          textureSize: size,
          ...(material.procedural ? { procedural: material.procedural } : {}),
          ...(optical ? { optical } : {}),
          ...(material.surface
            ? {
                surface: {
                  preset: material.surface.preset,
                  params: { ...material.surface.params },
                  size: material.surface.size,
                  normalStrength: material.surface.normalStrength,
                  wrapNormals: material.surface.wrapNormals,
                  ...(material.surface.repeat ? { repeat: [...material.surface.repeat] } : {}),
                  ...(material.surface.projection ? { projection: material.surface.projection } : {}),
                  ...(material.surface.mask === true ? { mask: true } : {}),
                  ...(material.surface.variation ? { variation: material.surface.variation } : {}),
                  ...(material.surface.macro ? { macro: material.surface.macro } : {}),
                  mode: material.surface.mode,
                  layers: material.surface.layers,
                  generic: material.surface.generic,
                  channels: material.surface.channels,
                  procedural: false,
                },
              }
            : {}),
        },
      });
    } else {
      // 程序化模式（budget.textures = none）：不写任何 image，只留 PBR 因子 +
      // 表面声明，下游按同一预设重新生成图案 —— 同一份视觉、体积差两个数量级。
      const extras: Record<string, unknown> = {};
      if (material.procedural) extras["procedural"] = material.procedural;
      if (optical) extras["optical"] = optical;
      if (material.surface) {
        extras["surface"] = {
          preset: material.surface.preset,
          params: { ...material.surface.params },
          size: material.surface.size,
          normalStrength: material.surface.normalStrength,
          wrapNormals: material.surface.wrapNormals,
          ...(material.surface.repeat ? { repeat: [...material.surface.repeat] } : {}),
          ...(material.surface.projection ? { projection: material.surface.projection } : {}),
          ...(material.surface.mask === true ? { mask: true } : {}),
          ...(material.surface.variation ? { variation: material.surface.variation } : {}),
          ...(material.surface.macro ? { macro: material.surface.macro } : {}),
          mode: material.surface.mode,
          layers: material.surface.layers,
          generic: material.surface.generic,
          channels: material.surface.channels,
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
  // 每网格的去量化变换（T(center)·S(step)）先记下来，写节点时右乘进 node.matrix。
  const dequantByMesh = new Map<number, number[]>();

  const meshes = asset.meshes.map((mesh, meshIndex) => {
    const vertexCount = mesh.positions.length / 3;
    const quantized = quantizePositions(mesh);
    dequantByMesh.set(meshIndex, dequantMatrix(quantized.step, quantized.center));

    const positionAccessor = addAccessor({
      bufferView: addBufferView(bytesOf(quantized.payload), TARGET.ARRAY_BUFFER),
      componentType: COMPONENT.SHORT,
      count: vertexCount,
      type: "VEC3",
      min: quantized.min,
      max: quantized.max,
    });
    const normalAccessor = addAccessor({
      bufferView: addBufferView(quantizeNormals(mesh, vertexCount), TARGET.ARRAY_BUFFER, 4),
      componentType: COMPONENT.BYTE,
      normalized: true,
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

    // 纹向轴（P0-a）：TEXCOORD_1 = (axisCode, sign)。仅 grain 材质桶的几何才带，
    // 其余产物不写该属性 → GLB 字节与改动前逐位一致。
    if (mesh.grain && mesh.grain.length === vertexCount * 2) {
      attributes["TEXCOORD_1"] = addAccessor({
        bufferView: addBufferView(bytesOf(mesh.grain), TARGET.ARRAY_BUFFER),
        componentType: COMPONENT.FLOAT,
        count: mesh.grain.length / 2,
        type: "VEC2",
      });
    }

    // 几何遮罩（P2-G）：自定义顶点属性 `_GMASK` VEC4 FLOAT（x=凸曲率 y=边缘 z=凹槽 w=预留）。
    // 仅 surface.mask 材质桶的网格才带，其余产物不写 → 旧 GLB 字节不变。
    if (mesh.mask && mesh.mask.length === vertexCount * 4) {
      attributes["_GMASK"] = addAccessor({
        bufferView: addBufferView(bytesOf(mesh.mask), TARGET.ARRAY_BUFFER),
        componentType: COMPONENT.FLOAT,
        count: vertexCount,
        type: "VEC4",
      });
    }

    // 外观随机（appearance-v1）：自定义顶点属性 `_SVAR` VEC4 FLOAT
    // （x=phaseU y=phaseV z=variant+flip*0.5 w=tone）。仅声明 surface.variation 的网格才带。
    if (mesh.svar && mesh.svar.length === vertexCount * 4) {
      attributes["_SVAR"] = addAccessor({
        bufferView: addBufferView(bytesOf(mesh.svar), TARGET.ARRAY_BUFFER),
        componentType: COMPONENT.FLOAT,
        count: vertexCount,
        type: "VEC4",
      });
    }

    // 顶点色只在几何真的带 color 属性时才写：既有配方没有这个属性，
    // 产物因此逐位不变；带它的件由 glTF 规则自动乘到 baseColor 上。
    if (mesh.colors && mesh.colors.length === vertexCount * 3) {
      attributes["COLOR_0"] = addAccessor({
        bufferView: addBufferView(quantizeColors(mesh, vertexCount), TARGET.ARRAY_BUFFER, 4),
        componentType: COMPONENT.UNSIGNED_BYTE,
        normalized: true,
        count: vertexCount,
        type: "VEC3",
      });
    }

    if (mesh.tangents && mesh.tangents.length === vertexCount * 4) {
      attributes["TANGENT"] = addAccessor({
        bufferView: addBufferView(bytesOf(mesh.tangents), TARGET.ARRAY_BUFFER),
        componentType: COMPONENT.FLOAT,
        count: vertexCount,
        type: "VEC4",
      });
    }

    const narrow = vertexCount - 1 <= 0xffff;
    const buildIndexAccessor = (indices: Uint32Array): number => {
      let indexPayload: Uint16Array | Uint32Array;
      if (narrow) {
        indexPayload = new Uint16Array(indices.length);
        for (let index = 0; index < indices.length; index++) indexPayload[index] = indices[index];
      } else {
        indexPayload = new Uint32Array(indices);
      }
      return addAccessor({
        bufferView: addBufferView(bytesOf(indexPayload), TARGET.ELEMENT_ARRAY_BUFFER),
        componentType: narrow ? COMPONENT.UNSIGNED_SHORT : COMPONENT.UNSIGNED_INT,
        count: indices.length,
        type: "SCALAR",
      });
    };
    const resolveMaterial = (materialId: string): number => {
      const matIndex = materialIndex.get(materialId);
      if (matIndex === undefined) {
        throw new Error(`GLB 写入：网格材质未出现在材质表: ${materialId}`);
      }
      return matIndex;
    };

    // 多材质槽：一个 mesh 按槽拆成多个 primitive，顶点属性共享；无槽时回退单 primitive（历史产物路径）。
    const slots = mesh.slots && mesh.slots.length > 0 ? mesh.slots : undefined;
    const primitives: { attributes: Record<string, number>; indices: number; material: number }[] = slots
      ? slots.map((slot) => ({
          attributes,
          indices: buildIndexAccessor(slot.triangles),
          material: resolveMaterial(slot.materialId),
        }))
      : [{ attributes, indices: buildIndexAccessor(mesh.indices), material: resolveMaterial(mesh.materialId) }];

    const triangleCount = slots
      ? slots.reduce((sum, slot) => sum + slot.triangles.length / 3, 0)
      : mesh.indices.length / 3;

    return {
      name: mesh.key.slice(0, 18),
      primitives,
      extras: { bakedKey: mesh.key, vertexCount, triangleCount },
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
    if (node.part) extras["part"] = node.part;
    // 量化位置要靠节点矩阵还原：M' = M · T(center) · S(step)。
    const dequant = dequantByMesh.get(node.meshIndex);
    const matrix = dequant ? mat4Multiply(node.matrix, dequant) : node.matrix;
    nodes.push({
      name: node.key,
      mesh: node.meshIndex,
      matrix: compactMatrix(matrix),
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
    // 位置=int16、法线=int8：没有这条扩展，读端会把量化值当米来解，模型会缩成一根针。
    extensionsUsed: ["KHR_mesh_quantization"],
    extensionsRequired: ["KHR_mesh_quantization"],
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
          // 资产级 footprint：运行时不用再从几何反推包围盒，落点/碰撞/相机直接读它。
          ...(asset.footprint
            ? {
                footprint: {
                  min: compactMatrix(asset.footprint.min),
                  max: compactMatrix(asset.footprint.max),
                  size: compactMatrix(asset.footprint.size),
                  center: compactMatrix(asset.footprint.center),
                },
              }
            : {}),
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
