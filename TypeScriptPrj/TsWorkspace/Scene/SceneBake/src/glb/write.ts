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
  bufferView?: number;
  componentType: number;
  count: number;
  type: "SCALAR" | "VEC2" | "VEC3" | "VEC4" | "MAT4";
  normalized?: boolean;
  min?: number[];
  max?: number[];
  sparse?: {
    count: number;
    indices: { bufferView: number; componentType: number };
    values: { bufferView: number };
  };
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

function quantizePositions(mesh: BakedMesh, center?: readonly [number, number, number], step?: number): QuantizedPositions {
  const bounds = positionBounds(mesh);
  const extent = Math.max(
    bounds.max[0] - bounds.min[0],
    bounds.max[1] - bounds.min[1],
    bounds.max[2] - bounds.min[2],
  );
  const useCenter: [number, number, number] = center
    ? [center[0], center[1], center[2]]
    : [
        (bounds.min[0] + bounds.max[0]) / 2,
        (bounds.min[1] + bounds.max[1]) / 2,
        (bounds.min[2] + bounds.max[2]) / 2,
      ];
  // 退化网格（单点/单线）没有跨度：给一个不会除零的步长，量化值全 0，位置仍由中心还原。
  const useStep = step !== undefined ? step : extent > 0 ? extent / 2 / 32767 : 1;

  const values = mesh.positions;
  const payload = new Int16Array(values.length);
  const qmin = [32767, 32767, 32767];
  const qmax = [-32768, -32768, -32768];
  for (let index = 0; index < values.length; index += 3) {
    for (let axis = 0; axis < 3; axis++) {
      const raw = Math.round((values[index + axis] - useCenter[axis]) / useStep);
      const clamped = raw < -32767 ? -32767 : raw > 32767 ? 32767 : raw;
      payload[index + axis] = clamped;
      if (clamped < qmin[axis]) qmin[axis] = clamped;
      if (clamped > qmax[axis]) qmax[axis] = clamped;
    }
  }
  return { payload, step: useStep, center: useCenter, min: qmin, max: qmax };
}

/**
 * 蒙皮资产的全局位置量化盒。
 *
 * glTF 规定 skinned mesh 节点的变换会被忽略，所以不能像普通网格那样把每个网格的
 * 去量化矩阵挂到节点上。改为：全部蒙皮顶点共享同一个世界包围盒量化（int16），
 * 关节也在同一量化坐标里；把 `T(center)·S(step)` 挂到骨架根节点上，skin 矩阵
 * 自然把量化坐标还原到世界空间。这样保住了 6 B/顶点的位置体积，也不破坏 skin。
 */
interface SkinQuant {
  readonly center: readonly [number, number, number];
  readonly step: number;
}

function computeSkinQuant(asset: BakedAsset): SkinQuant {
  const min = [Number.POSITIVE_INFINITY, Number.POSITIVE_INFINITY, Number.POSITIVE_INFINITY];
  const max = [Number.NEGATIVE_INFINITY, Number.NEGATIVE_INFINITY, Number.NEGATIVE_INFINITY];
  for (const mesh of asset.meshes) {
    if (mesh.skinJoints === undefined || mesh.skinWeights === undefined) continue;
    const values = mesh.positions;
    for (let index = 0; index < values.length; index += 3) {
      for (let axis = 0; axis < 3; axis++) {
        const value = values[index + axis] as number;
        if (value < (min[axis] as number)) min[axis] = value;
        if (value > (max[axis] as number)) max[axis] = value;
      }
    }
  }
  if (!Number.isFinite(min[0] as number)) return { center: [0, 0, 0], step: 1 };
  const extent = Math.max(
    (max[0] as number) - (min[0] as number),
    (max[1] as number) - (min[1] as number),
    (max[2] as number) - (min[2] as number),
  );
  return {
    center: [
      ((min[0] as number) + (max[0] as number)) / 2,
      ((min[1] as number) + (max[1] as number)) / 2,
      ((min[2] as number) + (max[2] as number)) / 2,
    ],
    step: extent > 0 ? extent / 2 / 32767 : 1,
  };
}

/**
 * 蒙皮位置量化（全局盒 + 1 LSB 防塌陷）。
 *
 * int16 全局量化步长约 2.5e-5 m，会把极少数微米级三角压成零面积。对这类三角，
 * 把其中一个量化顶点沿坐标轴挪 1 个 LSB（≤ 26 µm），既保住三角数与拓扑，又让
 * 门禁的退化检查读到的仍是有效三角；不会为了几个微米级三角把整张 4 万顶点头壳
 * 退回 float（那是 +285 KB 和一套额外 skin）。
 */
function quantizeSkinnedPositions(mesh: BakedMesh, center: readonly [number, number, number], step: number): QuantizedPositions {
  const values = mesh.positions;
  const payload = new Int16Array(values.length);
  const clamp = (raw: number): number => (raw < -32767 ? -32767 : raw > 32767 ? 32767 : raw);
  for (let index = 0; index < values.length; index += 3) {
    for (let axis = 0; axis < 3; axis++) {
      payload[index + axis] = clamp(Math.round((values[index + axis]! - center[axis]!) / step));
    }
  }
  const crossOf = (p: ArrayLike<number>): [number, number, number] => {
    const ux = p[3]! - p[0]!;
    const uy = p[4]! - p[1]!;
    const uz = p[5]! - p[2]!;
    const vx = p[6]! - p[0]!;
    const vy = p[7]! - p[1]!;
    const vz = p[8]! - p[2]!;
    return [uy * vz - uz * vy, uz * vx - ux * vz, ux * vy - uy * vx];
  };
  const original = [0, 0, 0, 0, 0, 0, 0, 0, 0];
  const quantized = [0, 0, 0, 0, 0, 0, 0, 0, 0];
  const offsets: readonly (readonly [number, number, number])[] = [
    [1, 0, 0],
    [-1, 0, 0],
    [0, 1, 0],
    [0, -1, 0],
    [0, 0, 1],
    [0, 0, -1],
  ];
  for (let pass = 0; pass < 3; pass++) {
    let fixed = 0;
    for (let at = 0; at + 2 < mesh.indices.length; at += 3) {
      const ia = mesh.indices[at]! * 3;
      const ib = mesh.indices[at + 1]! * 3;
      const ic = mesh.indices[at + 2]! * 3;
      for (let k = 0; k < 3; k++) {
        original[k] = values[ia + k]!;
        original[3 + k] = values[ib + k]!;
        original[6 + k] = values[ic + k]!;
        quantized[k] = payload[ia + k]!;
        quantized[3 + k] = payload[ib + k]!;
        quantized[6 + k] = payload[ic + k]!;
      }
      const o = crossOf(original);
      if (o[0] === 0 && o[1] === 0 && o[2] === 0) continue;
      const q = crossOf(quantized);
      if (!(q[0] === 0 && q[1] === 0 && q[2] === 0)) continue;
      let done = false;
      for (const offset of offsets) {
        for (let k = 0; k < 3; k++) quantized[6 + k] = clamp(quantized[6 + k]! + offset[k]!);
        const trial = crossOf(quantized);
        if (!(trial[0] === 0 && trial[1] === 0 && trial[2] === 0)) {
          for (let k = 0; k < 3; k++) payload[ic + k] = quantized[6 + k]!;
          fixed += 1;
          done = true;
          break;
        }
        for (let k = 0; k < 3; k++) quantized[6 + k] = payload[ic + k]!;
      }
      if (!done) {
        // 极端情况：三个点量化到同一位置且六个邻格都出界（几乎不可能），退回 float 兜底。
        return quantizePositions(mesh);
      }
    }
    if (fixed === 0) break;
  }
  const qmin = [32767, 32767, 32767];
  const qmax = [-32768, -32768, -32768];
  for (let index = 0; index < payload.length; index += 3) {
    for (let axis = 0; axis < 3; axis++) {
      const value = payload[index + axis]!;
      if (value < qmin[axis]) qmin[axis] = value;
      if (value > qmax[axis]) qmax[axis] = value;
    }
  }
  return { payload, step, center, min: qmin, max: qmax };
}

/** 权重归一化到 1 字节（总和 255），按最大余数分配，避免逐项四舍五入丢权重。 */
function quantizeWeights(weights: Float32Array, vertexCount: number): Uint8Array {
  const output = new Uint8Array(vertexCount * 4);
  for (let v = 0; v < vertexCount; v++) {
    const at = v * 4;
    let sum = 0;
    for (let k = 0; k < 4; k++) sum += Math.max(0, weights[at + k] as number);
    if (!(sum > 0)) {
      output[at] = 255;
      continue;
    }
    const scaled = [0, 0, 0, 0];
    const remainders = [0, 0, 0, 0];
    let floorSum = 0;
    for (let k = 0; k < 4; k++) {
      const exact = (Math.max(0, weights[at + k] as number) / sum) * 255;
      const floor = Math.floor(exact);
      scaled[k] = floor;
      remainders[k] = exact - floor;
      floorSum += floor;
    }
    let remaining = 255 - floorSum;
    while (remaining > 0) {
      let best = 0;
      for (let k = 1; k < 4; k++) {
        if ((remainders[k] as number) > (remainders[best] as number)) best = k;
      }
      scaled[best] = (scaled[best] as number) + 1;
      remainders[best] = -1;
      remaining -= 1;
    }
    for (let k = 0; k < 4; k++) output[at + k] = scaled[k] as number;
  }
  return output;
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
  const skinQuant = asset.rig && asset.rig.joints.length > 0 ? computeSkinQuant(asset) : null;

  const meshes = asset.meshes.map((mesh, meshIndex) => {
    const vertexCount = mesh.positions.length / 3;
    const skinned = mesh.skinJoints !== undefined && mesh.skinWeights !== undefined;
    let positionAccessor: number;
    let quantCenter: readonly [number, number, number];
    let quantStep: number;
    if (skinned && skinQuant) {
      // 蒙皮网格：全部顶点共享一套全局量化盒（见 computeSkinQuant），骨架根节点负责还原。
      // glTF 规定 skinned mesh node 的变换会被忽略，所以不能把去量化矩阵挂在网格节点上。
      const quantized = quantizeSkinnedPositions(mesh, skinQuant.center, skinQuant.step);
      quantCenter = skinQuant.center;
      quantStep = skinQuant.step;
      positionAccessor = addAccessor({
        bufferView: addBufferView(bytesOf(quantized.payload), TARGET.ARRAY_BUFFER),
        componentType: COMPONENT.SHORT,
        count: vertexCount,
        type: "VEC3",
        min: quantized.min,
        max: quantized.max,
      });
    } else {
      const quantized = quantizePositions(mesh);
      quantCenter = quantized.center;
      quantStep = quantized.step;
      dequantByMesh.set(meshIndex, dequantMatrix(quantized.step, quantized.center));
      positionAccessor = addAccessor({
        bufferView: addBufferView(bytesOf(quantized.payload), TARGET.ARRAY_BUFFER),
        componentType: COMPONENT.SHORT,
        count: vertexCount,
        type: "VEC3",
        min: quantized.min,
        max: quantized.max,
      });
    }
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

    if (skinned) {
      attributes["JOINTS_0"] = addAccessor({
        bufferView: addBufferView(bytesOf(mesh.skinJoints as Uint8Array), TARGET.ARRAY_BUFFER),
        componentType: COMPONENT.UNSIGNED_BYTE,
        count: vertexCount,
        type: "VEC4",
      });
      attributes["WEIGHTS_0"] = addAccessor({
        bufferView: addBufferView(quantizeWeights(mesh.skinWeights as Float32Array, vertexCount), TARGET.ARRAY_BUFFER),
        componentType: COMPONENT.UNSIGNED_BYTE,
        normalized: true,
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
    // 相对 morph targets → glTF primitive.targets[].POSITION（**位移量**，glTF 规定为相对基形的 delta）。
    // 基形 POSITION 已量化到 int16 q 空间：target 就是 delta/step 的四舍五入 int16，
    // 稀疏编码只写位移 > 10 μm 的顶点（未列出的顶点 delta=0）。
    const morphTargets = mesh.morphTargets ?? [];
    const MORPH_EPS = 1e-5;
    const morphAccessors = morphTargets.map((target) => {
      const changed: number[] = [];
      let min = [32767, 32767, 32767];
      let max = [-32768, -32768, -32768];
      const targetQ = new Int16Array(vertexCount * 3);
      for (let v = 0; v < vertexCount; v += 1) {
        let significant = false;
        for (let k = 0; k < 3; k += 1) {
          const d = target.deltas[v * 3 + k]!;
          if (Math.abs(d) > MORPH_EPS) significant = true;
          const raw = Math.round(d / quantStep);
          const q = Math.max(-32768, Math.min(32767, raw));
          targetQ[v * 3 + k] = q;
          if (q < min[k]!) min[k] = q;
          if (q > max[k]!) max[k] = q;
        }
        if (significant) changed.push(v);
      }
      const useSparse = changed.length * 8 < vertexCount * 6;
      if (useSparse) {
        const narrowIdx = vertexCount <= 0xffff;
        const idxPayload = narrowIdx ? new Uint16Array(changed.length) : new Uint32Array(changed.length);
        for (let i = 0; i < changed.length; i += 1) idxPayload[i] = changed[i]!;
        const valPayload = new Int16Array(changed.length * 3);
        for (let i = 0; i < changed.length; i += 1) {
          const v = changed[i]!;
          valPayload[i * 3] = targetQ[v * 3]!;
          valPayload[i * 3 + 1] = targetQ[v * 3 + 1]!;
          valPayload[i * 3 + 2] = targetQ[v * 3 + 2]!;
        }
        const idxView = addBufferView(bytesOf(idxPayload));
        const valView = addBufferView(bytesOf(valPayload));
        return addAccessor({
          componentType: COMPONENT.SHORT,
          count: vertexCount,
          type: "VEC3",
          min,
          max,
          sparse: {
            count: changed.length,
            indices: { bufferView: idxView, componentType: narrowIdx ? COMPONENT.UNSIGNED_SHORT : COMPONENT.UNSIGNED_INT },
            values: { bufferView: valView },
          },
        });
      }
      return addAccessor({
        bufferView: addBufferView(bytesOf(targetQ), TARGET.ARRAY_BUFFER),
        componentType: COMPONENT.SHORT,
        count: vertexCount,
        type: "VEC3",
        min,
        max,
      });
    });
    const morphTargetDefs = morphAccessors.length > 0
      ? morphAccessors.map((accessor) => ({ POSITION: accessor }))
      : undefined;
    const resolveMaterial = (materialId: string): number => {
      const matIndex = materialIndex.get(materialId);
      if (matIndex === undefined) {
        throw new Error(`GLB 写入：网格材质未出现在材质表: ${materialId}`);
      }
      return matIndex;
    };

    // 多材质槽：一个 mesh 按槽拆成多个 primitive，顶点属性共享；无槽时回退单 primitive（历史产物路径）。
    const slots = mesh.slots && mesh.slots.length > 0 ? mesh.slots : undefined;
    const primitives: {
      attributes: Record<string, number>;
      indices: number;
      material: number;
      targets?: { POSITION: number }[];
    }[] = slots
      ? slots.map((slot) => ({
          attributes,
          indices: buildIndexAccessor(slot.triangles),
          material: resolveMaterial(slot.materialId),
          ...(morphTargetDefs ? { targets: morphTargetDefs } : {}),
        }))
      : [{
          attributes,
          indices: buildIndexAccessor(mesh.indices),
          material: resolveMaterial(mesh.materialId),
          ...(morphTargetDefs ? { targets: morphTargetDefs } : {}),
        }];

    const triangleCount = slots
      ? slots.reduce((sum, slot) => sum + slot.triangles.length / 3, 0)
      : mesh.indices.length / 3;

    return {
      name: mesh.key.slice(0, 18),
      primitives,
      ...(morphTargets.length > 0
        ? {
            weights: morphTargets.map(() => 0),
            extras: {
              bakedKey: mesh.key,
              vertexCount,
              triangleCount,
              targetNames: morphTargets.map((target) => target.name),
            },
          }
        : { extras: { bakedKey: mesh.key, vertexCount, triangleCount } }),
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
    const mesh = asset.meshes[node.meshIndex];
    if (mesh && mesh.skinJoints !== undefined && mesh.skinWeights !== undefined && asset.rig) {
      // 蒙皮节点：绑定姿态已烘进顶点，节点变换按 glTF 规范被忽略，直接省略矩阵。
      nodes.push({
        name: node.key,
        mesh: node.meshIndex,
        skin: 0,
        extras,
      });
      childIndexes.push(nodes.length - 1);
      continue;
    }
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

  // ── 关节节点 / skin ─────────────────────────────────────
  // 关节只带 translation（绑定姿态无旋转）；父子链让旋转父关节自然带动子关节。
  // inverseBindMatrices = 绑定姿态关节世界矩阵的逆（纯平移，列主序）。
  let skinDefs: Record<string, unknown>[] | undefined;
  if (asset.rig && asset.rig.joints.length > 0) {
    const joints = asset.rig.joints;
    const quant = skinQuant ?? computeSkinQuant(asset);
    // 关节坐标先落到全局量化空间：q = (world - center) / step。
    const rawPositions = joints.map((joint) => [
      (joint.position[0] - quant.center[0]) / quant.step,
      (joint.position[1] - quant.center[1]) / quant.step,
      (joint.position[2] - quant.center[2]) / quant.step,
    ] as const);
    const firstJointNode = nodes.length;
    const jointNameIndex = new Map<string, number>();
    for (let index = 0; index < joints.length; index++) jointNameIndex.set(joints[index]!.name, index);
    for (let index = 0; index < joints.length; index++) {
      const joint = joints[index]!;
      const parentIndex = joint.parent === null ? undefined : jointNameIndex.get(joint.parent);
      if (joint.parent !== null && parentIndex === undefined) {
        throw new Error(`GLB 写入：关节 ${joint.name} 的父关节不存在: ${joint.parent}`);
      }
      const position = rawPositions[index]!;
      const parentPosition = parentIndex === undefined ? [0, 0, 0] : rawPositions[parentIndex]!;
      nodes.push({
        name: joint.name,
        translation: [
          round6(position[0] - parentPosition[0]),
          round6(position[1] - parentPosition[1]),
          round6(position[2] - parentPosition[2]),
        ],
        children: [] as number[],
        extras: { kind: "joint", joint: joint.name },
      });
    }
    let rootJointNode = -1;
    for (let index = 0; index < joints.length; index++) {
      const joint = joints[index]!;
      const nodeIndex = firstJointNode + index;
      if (joint.parent === null) {
        if (rootJointNode >= 0) throw new Error("GLB 写入：skin 只支持单根关节树");
        rootJointNode = nodeIndex;
        continue;
      }
      const parentIndex = jointNameIndex.get(joint.parent)!;
      (nodes[firstJointNode + parentIndex]!["children"] as number[]).push(nodeIndex);
    }

    // 骨架根节点：把量化坐标还原到资产空间（skinned mesh 节点自身不能带变换）。
    const rigRootNodeIndex = nodes.length;
    nodes.push({
      name: `${asset.provenance.name}_rigRoot`,
      matrix: compactMatrix([quant.step, 0, 0, 0, 0, quant.step, 0, 0, 0, 0, quant.step, 0, quant.center[0], quant.center[1], quant.center[2], 1]),
      children: [rootJointNode],
      extras: { kind: "rigRoot" },
    });

    const jointNodes: number[] = [];
    for (let index = 0; index < joints.length; index++) jointNodes.push(firstJointNode + index);
    const inverseBind = new Float32Array(joints.length * 16);
    for (let index = 0; index < joints.length; index++) {
      const p = rawPositions[index]!;
      const at = index * 16;
      inverseBind.set([1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, -p[0], -p[1], -p[2], 1], at);
    }
    const inverseBindAccessor = addAccessor({
      bufferView: addBufferView(bytesOf(inverseBind)),
      componentType: COMPONENT.FLOAT,
      count: joints.length,
      type: "MAT4",
    });
    skinDefs = [
      {
        name: `${asset.provenance.name}_rig`,
        joints: jointNodes,
        inverseBindMatrices: inverseBindAccessor,
        skeleton: rigRootNodeIndex,
      },
    ];
    childIndexes.push(rigRootNodeIndex);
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
    ...(skinDefs ? { skins: skinDefs } : {}),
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
