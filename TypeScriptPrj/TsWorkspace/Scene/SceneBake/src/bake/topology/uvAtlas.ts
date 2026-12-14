/**
 * 图集写端 UV 重投影（切片 04-C）。
 *
 * 把「接缝/岛屿规划 → 槽位排布 → 逐岛 UV 映射」这条链真正接到写端：
 * 逐岛 UV 经 `projectIslandToSlot` 映射进 `packAtlasRotating` 给的槽位，装箱结果带旋转名单，
 * 旋转岛按同一朝向映射——**装箱端与重投影端必须用同一份旋转结论**，否则纹理整块错位。
 *
 * 三条纪律：
 * 1. **不静默挤压**：装箱装不下（溢出）或映射失真越界，整网格回退原始 UV 并把原因写进报告；
 *    绝不把岛硬塞进一个更小的格子来「凑合」。
 * 2. **写回前先过门禁**：逐三角算映射的奇异值比（各向异性）与面积比，各向异性落在
 *    `[1/ratio, ratio]` 才算通过，退化三角单独计数。这里用的是「形状畸变」而不是
 *    「面积绝对比」——整张图集归一化到 [0,1] 会等比缩放所有岛，用绝对面积比会把每次重排
 *    都误判成越界，那是假阳性。
 * 3. **开关关闭即一字节不动**：`atlas.enabled=false` 时不进这段逻辑，既有配方 UV 与产物
 *    逐位一致（用例靠 `uvDigest` 证明）。
 */

import {
  QUALITY_GATE,
  computeTangents,
  packAtlasRotating,
  projectIslandToSlot,
  rectsOverlap,
  type AtlasRect,
  type AtlasSlot,
} from "scene-framework";
import type { BakedAsset, BakedMesh } from "../assemble/types.js";
import { sha256Hex } from "../../hash.js";

/** 装不下的岛、越界的失真都在这里留痕。 */
export type AtlasMeshStatus = "repacked" | "fallback" | "no-uv";

export interface AtlasMeshReport {
  readonly meshKey: string;
  readonly status: AtlasMeshStatus;
  readonly islandCount: number;
  readonly packedIslands: number;
  readonly rotatedIslands: number;
  /** 装不下的岛 id（非空即整网格回退）。 */
  readonly overflowIslands: readonly string[];
  readonly triangles: number;
  /** 逐三角映射的最大各向异性（1 = 保形）。 */
  readonly maxAnisotropy: number;
  /** 映射后最小三角面积（UV 单位）。 */
  readonly minUvArea: number;
  /** 回退原因（`atlas/overflow` / `atlas/distortion-out-of-gate` / `atlas/overlap` 等）。 */
  readonly reason?: string;
  /** 该网格最终 UV 的字节身份（回退时等于原 UV，可用于证明「没动过」）。 */
  readonly uvSha256: string;
}

export interface AtlasUvReport {
  readonly schema: "scene-atlas/v1";
  readonly enabled: boolean;
  readonly slack: number;
  readonly allowRotate: boolean;
  readonly maxAnisotropy: number;
  readonly repackedMeshes: number;
  readonly fallbackMeshes: number;
  /** UV 字节确实变了的网格数：它与「GLB 是否变化」必须一一对应。 */
  readonly changedMeshes: number;
  readonly meshes: readonly AtlasMeshReport[];
  /** 全资产 UV 汇总身份：开关关闭与回退路径都要与改动前一致。 */
  readonly uvDigest: string;
}

export interface AtlasUvOptions {
  /** 容量余量：容量 = √(岛总面积) × slack。 */
  readonly slack: number;
  readonly allowRotate: boolean;
  /** 各向异性上限，缺省取门禁的 3。 */
  readonly maxAnisotropy?: number;
}

export interface AtlasUvResult {
  readonly asset: BakedAsset;
  readonly report: AtlasUvReport;
}

interface UvIsland {
  readonly triangles: number[];
  readonly vertices: number[];
  readonly minU: number;
  readonly minV: number;
  readonly maxU: number;
  readonly maxV: number;
}

/** UV 角点量化位数：1e-6 足够区分真实角点，又能焊住「同一点被拆成两个索引」的接缝。 */
const UV_WELD_DIGITS = 6;
/** 岛尺寸下限：零宽岛给一个极小矩形，避免除零，同时让它在容量里仍可被排布。 */
const MIN_RECT_SIZE = 1e-6;

function quantize(value: number): string {
  // -0 与 0 是同一个点：toFixed 会把 -0 写成 "-0.000000"，先归一化再量化。
  const normalized = Object.is(value, -0) ? 0 : value;
  return normalized.toFixed(UV_WELD_DIGITS);
}

/** 按「共享同一 UV 角点」切岛：连通分量即一块岛（接缝处角点被拆开，自然断开）。 */
function splitUvIslands(uvs: Float32Array, indices: Uint32Array): UvIsland[] {
  const triangleCount = indices.length / 3;
  const parent = new Int32Array(triangleCount);
  for (let i = 0; i < triangleCount; i++) parent[i] = i;

  const find = (index: number): number => {
    let root = index;
    while (parent[root] !== root) root = parent[root];
    while (parent[index] !== root) {
      const next = parent[index];
      parent[index] = root;
      index = next;
    }
    return root;
  };
  const union = (a: number, b: number): void => {
    const rootA = find(a);
    const rootB = find(b);
    if (rootA !== rootB) parent[rootB] = rootA;
  };

  const cornerOwner = new Map<string, number>();
  for (let tri = 0; tri < triangleCount; tri++) {
    for (let corner = 0; corner < 3; corner++) {
      const vertex = indices[tri * 3 + corner];
      const key = `${quantize(uvs[vertex * 2])}|${quantize(uvs[vertex * 2 + 1])}`;
      const owner = cornerOwner.get(key);
      if (owner === undefined) {
        cornerOwner.set(key, tri);
      } else {
        union(tri, owner);
      }
    }
  }

  const buckets = new Map<number, number[]>();
  for (let tri = 0; tri < triangleCount; tri++) {
    const root = find(tri);
    const bucket = buckets.get(root);
    if (bucket) bucket.push(tri);
    else buckets.set(root, [tri]);
  }

  const islands: UvIsland[] = [];
  for (const triangles of buckets.values()) {
    const vertexSet = new Set<number>();
    let minU = Number.POSITIVE_INFINITY;
    let minV = Number.POSITIVE_INFINITY;
    let maxU = Number.NEGATIVE_INFINITY;
    let maxV = Number.NEGATIVE_INFINITY;
    for (const tri of triangles) {
      for (let corner = 0; corner < 3; corner++) {
        const vertex = indices[tri * 3 + corner];
        vertexSet.add(vertex);
        const u = uvs[vertex * 2];
        const v = uvs[vertex * 2 + 1];
        if (u < minU) minU = u;
        if (u > maxU) maxU = u;
        if (v < minV) minV = v;
        if (v > maxV) maxV = v;
      }
    }
    // 顺序由最小三角号定，保证同一网格每次切出的岛顺序一致（可复现）。
    const sorted = [...triangles].sort((a, b) => a - b);
    islands.push({
      triangles: sorted,
      vertices: [...vertexSet].sort((a, b) => a - b),
      minU,
      minV,
      maxU,
      maxV,
    });
  }

  return islands.sort((a, b) => a.triangles[0] - b.triangles[0]);
}

/** 逐三角 2×2 线性映射的奇异值比与面积比：形状畸变的直接度量。 */
function triangleDistortion(
  oldUvs: Float32Array,
  newUvs: Float32Array,
  a: number,
  b: number,
  c: number,
): { areaRatio: number; anisotropy: number; newArea: number; degenerate: boolean } {
  const e1x = oldUvs[b * 2] - oldUvs[a * 2];
  const e1y = oldUvs[b * 2 + 1] - oldUvs[a * 2 + 1];
  const e2x = oldUvs[c * 2] - oldUvs[a * 2];
  const e2y = oldUvs[c * 2 + 1] - oldUvs[a * 2 + 1];
  const oldArea = 0.5 * Math.abs(e1x * e2y - e1y * e2x);

  const f1x = newUvs[b * 2] - newUvs[a * 2];
  const f1y = newUvs[b * 2 + 1] - newUvs[a * 2 + 1];
  const f2x = newUvs[c * 2] - newUvs[a * 2];
  const f2y = newUvs[c * 2 + 1] - newUvs[a * 2 + 1];
  const newArea = 0.5 * Math.abs(f1x * f2y - f1y * f2x);

  if (oldArea < QUALITY_GATE.degenerateArea) {
    return { areaRatio: 1, anisotropy: 1, newArea, degenerate: true };
  }

  // 解 M·e1 = f1、M·e2 = f2：M = F · E⁻¹（E 的列是 e1、e2）。
  const det = e1x * e2y - e1y * e2x;
  if (Math.abs(det) < QUALITY_GATE.degenerateArea) {
    return { areaRatio: 1, anisotropy: 1, newArea, degenerate: true };
  }
  const m00 = (f1x * e2y - f2x * e1y) / det;
  const m01 = (f2x * e1x - f1x * e2x) / det;
  const m10 = (f1y * e2y - f2y * e1y) / det;
  const m11 = (f2y * e1x - f1y * e2x) / det;

  // 奇异值：MᵀM 的特征值开方（2×2 有闭式解）。
  const a2 = m00 * m00 + m10 * m10;
  const b2 = m00 * m01 + m10 * m11;
  const c2 = m01 * m01 + m11 * m11;
  const trace = a2 + c2;
  const diff = Math.sqrt(Math.max(0, (a2 - c2) * (a2 - c2) + 4 * b2 * b2));
  const lambdaMax = Math.max(0, (trace + diff) / 2);
  const lambdaMin = Math.max(0, (trace - diff) / 2);
  const sigmaMax = Math.sqrt(lambdaMax);
  const sigmaMin = Math.sqrt(lambdaMin);
  const anisotropy = sigmaMin > 1e-12 ? sigmaMax / sigmaMin : Number.POSITIVE_INFINITY;

  return { areaRatio: newArea / oldArea, anisotropy, newArea, degenerate: false };
}

function uvBytesDigest(uvs: Float32Array | null): string {
  if (!uvs) return "none";
  // 直接按字节视图哈希：避免把 Float32 转成十进制字符串（那会引入格式化口径差异）。
  return sha256Hex(new Uint8Array(uvs.buffer, uvs.byteOffset, uvs.byteLength));
}

/** 重投影单个网格；任何一条门禁不过就整网格回退，返回原始 mesh 引用。 */
function repackMesh(
  mesh: BakedMesh,
  options: Required<AtlasUvOptions>,
): { mesh: BakedMesh; report: AtlasMeshReport } {
  const originalUvSha = uvBytesDigest(mesh.uvs);
  const uvs = mesh.uvs;
  const baseReport: Omit<AtlasMeshReport, "status" | "islandCount" | "packedIslands" | "rotatedIslands" | "overflowIslands" | "maxAnisotropy" | "minUvArea" | "reason"> = {
    meshKey: mesh.key,
    triangles: mesh.indices.length / 3,
    uvSha256: originalUvSha,
  };

  if (!uvs) {
    return {
      mesh,
      report: {
        ...baseReport,
        status: "no-uv",
        islandCount: 0,
        packedIslands: 0,
        rotatedIslands: 0,
        overflowIslands: [],
        maxAnisotropy: 1,
        minUvArea: 0,
      },
    };
  }

  const islands = splitUvIslands(uvs, mesh.indices);
  const rects: AtlasRect[] = islands.map((island, index) => ({
    id: `island-${index}`,
    width: Math.max(MIN_RECT_SIZE, island.maxU - island.minU),
    height: Math.max(MIN_RECT_SIZE, island.maxV - island.minV),
  }));

  const totalArea = rects.reduce((sum, rect) => sum + rect.width * rect.height, 0);
  const capacity = Math.max(MIN_RECT_SIZE, Math.sqrt(Math.max(totalArea, MIN_RECT_SIZE)) * options.slack);
  const packed = packAtlasRotating(rects, capacity);

  const fallback = (
    reason: string,
    extra: { readonly maxAnisotropy?: number; readonly minUvArea?: number } = {},
  ): { mesh: BakedMesh; report: AtlasMeshReport } => ({
    mesh,
    report: {
      ...baseReport,
      status: "fallback",
      islandCount: islands.length,
      packedIslands: packed.slots.length,
      rotatedIslands: packed.rotated.length,
      overflowIslands: packed.overflow,
      maxAnisotropy: extra.maxAnisotropy ?? 1,
      minUvArea: extra.minUvArea ?? 0,
      reason,
    },
  });

  if (packed.overflow.length > 0) {
    // 不把岛硬塞进小格子：整网格回退，溢出名单给出原因。
    return fallback("atlas/overflow");
  }

  // 排版长宽比也要在门禁内：归一化到 [0,1] 时，长宽比会原样变成整张图集的各向异性拉伸。
  const layoutAspect =
    Math.max(packed.totalWidth, packed.totalHeight) / Math.max(MIN_RECT_SIZE, Math.min(packed.totalWidth, packed.totalHeight));
  if (layoutAspect > options.maxAnisotropy) {
    return fallback("atlas/aspect-out-of-gate", { maxAnisotropy: layoutAspect });
  }

  const slotById = new Map<string, AtlasSlot>(packed.slots.map((slot) => [slot.id, slot]));
  const rotatedIds = new Set<string>(packed.rotated);

  for (let left = 0; left < packed.slots.length; left++) {
    for (let right = left + 1; right < packed.slots.length; right++) {
      if (rectsOverlap(packed.slots[left], packed.slots[right])) {
        return fallback("atlas/overlap");
      }
    }
  }

  const nextUvs = new Float32Array(uvs.length);
  nextUvs.set(uvs);

  for (let index = 0; index < islands.length; index++) {
    const island = islands[index];
    const slot = slotById.get(rects[index].id);
    if (!slot) return fallback("atlas/overflow");
    const islandUv = island.vertices.map((vertex) => [uvs[vertex * 2], uvs[vertex * 2 + 1]] as [number, number]);
    const projected = projectIslandToSlot(islandUv, slot, rotatedIds.has(slot.id));
    if (projected.length !== island.vertices.length) {
      return fallback("atlas/island-vertex-mismatch");
    }
    for (let at = 0; at < island.vertices.length; at++) {
      const vertex = island.vertices[at];
      nextUvs[vertex * 2] = projected[at][0];
      nextUvs[vertex * 2 + 1] = projected[at][1];
    }
  }

  // 写回前门禁：逐三角各向异性 + 退化面积。
  let maxAnisotropy = 1;
  let minUvArea = Number.POSITIVE_INFINITY;
  const triangleCount = mesh.indices.length / 3;
  for (let tri = 0; tri < triangleCount; tri++) {
    const a = mesh.indices[tri * 3];
    const b = mesh.indices[tri * 3 + 1];
    const c = mesh.indices[tri * 3 + 2];
    const distortion = triangleDistortion(uvs, nextUvs, a, b, c);
    if (Number.isFinite(distortion.anisotropy) && distortion.anisotropy > maxAnisotropy) {
      maxAnisotropy = distortion.anisotropy;
    }
    if (!distortion.degenerate && distortion.newArea < minUvArea) minUvArea = distortion.newArea;
    if (!Number.isFinite(distortion.anisotropy) || distortion.anisotropy > options.maxAnisotropy) {
      return fallback("atlas/distortion-out-of-gate", {
        maxAnisotropy,
        minUvArea: Number.isFinite(minUvArea) ? minUvArea : 0,
      });
    }
    if (distortion.newArea < QUALITY_GATE.degenerateArea) {
      return fallback("atlas/degenerate-uv-area", { maxAnisotropy, minUvArea: distortion.newArea });
    }
  }

  // 单岛且已铺满 [0,1] 的网格，重投影就是恒等映射：此时连切线都不重算，
  // 否则会凭空改掉一份本来正确的 GLB（报告说「重投影过」，文件却只多了噪声）。
  const nextUvSha = uvBytesDigest(nextUvs);
  if (nextUvSha === originalUvSha) {
    return {
      mesh,
      report: {
        ...baseReport,
        status: "repacked",
        islandCount: islands.length,
        packedIslands: packed.slots.length,
        rotatedIslands: packed.rotated.length,
        overflowIslands: [],
        maxAnisotropy,
        minUvArea: Number.isFinite(minUvArea) ? minUvArea : 0,
      },
    };
  }

  // UV 变了，切线必须跟着重算，否则法线贴图会按旧切线打光。
  const tangents = mesh.tangents
    ? computeTangents({ positions: mesh.positions, normals: mesh.normals, uvs: nextUvs, indices: mesh.indices }).tangents
    : null;

  const nextMesh: BakedMesh = {
    ...mesh,
    uvs: nextUvs,
    tangents,
  };

  return {
    mesh: nextMesh,
    report: {
      ...baseReport,
      status: "repacked",
      islandCount: islands.length,
      packedIslands: packed.slots.length,
      rotatedIslands: packed.rotated.length,
      overflowIslands: [],
      maxAnisotropy,
      minUvArea: Number.isFinite(minUvArea) ? minUvArea : 0,
      uvSha256: nextUvSha,
    },
  };
}

/**
 * 对整个资产做图集写端重投影。
 *
 * 返回的资产里，`repacked` 的网格换了 UV（并重算切线）；`fallback` / `no-uv` 的网格原样返回，
 * 逐网格 `uvSha256` 保留原始 UV 的字节身份，因此「没动过」是可以被验证的，而不是口头承诺。
 */
export function applyAtlasUv(asset: BakedAsset, options: AtlasUvOptions): AtlasUvResult {
  const resolved: Required<AtlasUvOptions> = {
    slack: options.slack,
    allowRotate: options.allowRotate,
    maxAnisotropy: options.maxAnisotropy ?? QUALITY_GATE.uvStretchRatio,
  };

  const meshes = asset.meshes.map((mesh) => repackMesh(mesh, resolved));
  const repackedMeshes = meshes.filter((item) => item.report.status === "repacked").length;
  const fallbackMeshes = meshes.filter((item) => item.report.status === "fallback").length;

  const uvDigest = sha256Hex(meshes.map((item) => item.report.uvSha256).join("|"));
  const maxAnisotropy = meshes.reduce((max, item) => Math.max(max, item.report.maxAnisotropy), 1);

  // 逐网格比对「改前 / 改后」字节：这是报告与 GLB 字节是否变化之间的唯一桥。
  let changedMeshes = 0;
  for (let index = 0; index < meshes.length; index++) {
    const before = uvBytesDigest(asset.meshes[index].uvs);
    if (uvBytesDigest(meshes[index].mesh.uvs) !== before) changedMeshes++;
  }

  return {
    asset: { ...asset, meshes: meshes.map((item) => item.mesh) },
    report: {
      schema: "scene-atlas/v1",
      enabled: true,
      slack: resolved.slack,
      allowRotate: resolved.allowRotate,
      maxAnisotropy,
      repackedMeshes,
      fallbackMeshes,
      changedMeshes,
      meshes: meshes.map((item) => item.report),
      uvDigest,
    },
  };
}

/** 开关关闭时的登记段：明确写「未启用」，而不是留一个空段让人猜。 */
export function disabledAtlasUvReport(asset: BakedAsset): AtlasUvReport {
  return {
    schema: "scene-atlas/v1",
    enabled: false,
    slack: 0,
    allowRotate: false,
    maxAnisotropy: 1,
    repackedMeshes: 0,
    fallbackMeshes: 0,
    changedMeshes: 0,
    meshes: [],
    uvDigest: sha256Hex(asset.meshes.map((mesh) => uvBytesDigest(mesh.uvs)).join("|")),
  };
}
