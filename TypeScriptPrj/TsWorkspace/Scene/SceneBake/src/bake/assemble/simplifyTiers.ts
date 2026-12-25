/**
 * LOD 档位执行端：把「档位登记」变成真的低模 GLB。
 *
 * `compose/lod.ts` 一直只能登记描述（`descriptor-only`），因为拓扑重写没有执行端。
 * 本模块接上 `scene-framework` 的 `simplifyMesh`，逐网格折减到该档目标三角数，
 * 再按同一套写端（`glb/write.ts`）出字节，于是每档都有独立哈希、独立文件。
 *
 * 三条纪律：
 * 1. **逐网格折减、节点结构不动**：LOD 变的是几何密度，不是装配关系。节点/落点/材质槽
 *    原样保留，消费端换文件即可，不需要第二套节点表。
 * 2. **折不动的网格原样保留**：多材质槽网格默认整件跳过（历史行为）；档位显式声明
 *    `simplify` 后按 `preserve.materialBoundaries` 锁住跨槽边、按槽重建 primitive
 *    （ProOptimizer 的 preserve material boundaries 语义）。分组映射不上或折后为空的
 *    网格跳过并在报告里留痕，绝不悄悄产出一份错槽的低模。
 * 3. **目标达成如实登记**：折减率受合法性检查限制，达不到目标就记真实三角数，
 *    由 `lodIssues` 归到告警，不四舍五入成「差不多」。
 */

import { computeTangents, simplifyMesh } from "scene-framework";
import { writeGlb } from "../../glb/write.js";
import { sha256Hex } from "../../hash.js";
import { lodTierTargetTriangles, type ResolvedLodSimplify, type ResolvedLodTier } from "../../recipe/budget.js";
import type { BakedAsset, BakedMesh, BakedStats, MeshSlot } from "./types.js";

/** 单档产物（未落盘）。 */
export interface LodTierBuild {
  readonly name: string;
  readonly density: number;
  /** 该档目标三角数（按唯一几何算）。 */
  readonly targetTriangles: number;
  /** 实际达成的三角数（唯一几何口径）。 */
  readonly triangleCount: number;
  readonly vertexCount: number;
  readonly bytes: Uint8Array;
  readonly glbSha256: string;
  readonly fileBytes: number;
  readonly collapsedEdges: number;
  readonly rejectedCollapses: number;
  /** 被跳过的网格数（多槽 / 顶点色）与它们的键，供报告对账。 */
  readonly skippedMeshes: number;
  readonly skippedMeshKeys: readonly string[];
  readonly reachedTarget: boolean;
  /** 产线策略：`mesh` = 网格后处理折减（外部/装配资产）；`resolution` = 参数域重建（过程化配方）。 */
  readonly strategy: "mesh" | "resolution";
}

export interface BuildLodTiersOptions {
  /** 是否写切线（与源档同口径：贴图内嵌时才需要）。 */
  readonly tangents?: boolean;
  /** 显式覆盖目标三角数；缺省按 源档唯一三角数 × 档密度 反推。 */
  readonly targetTriangles?: number;
  /** 折减后、写盘前的统一收尾（绑定/重算蒙皮权重）；缺省不改资产。 */
  readonly finalizeAsset?: (asset: BakedAsset) => BakedAsset;
}

/**
 * 面积配额（water-filling）：按表面积比例分预算，碰到「不该再压」的件就把余额
 * 让给还能压的件，直到预算分完或全部顶到上限。
 *
 * 之所以不直接 `share × budget`：碎件（纽扣、指节、徽记）面积占比极小而三角数
 * 有个保底，硬按比例给会把它们的份额压到保底以下，剩下的预算就白扔了 —— 实测
 * 下手那一版 medium 档只剩 39.6k / 目标 53.3k，等于白白丢掉四分之一质量。
 */
function allocateQuotas(areas: readonly number[], sourceTriangles: readonly number[], budget: number): number[] {
  const count = areas.length;
  const floor = 24;
  const caps = sourceTriangles.map((tris) => Math.max(floor, Math.round(tris * 0.95)));
  const quotas = sourceTriangles.map(() => floor);
  const open = new Set<number>();
  let remaining = Math.max(0, budget - floor * count);
  for (let index = 0; index < count; index++) {
    if ((caps[index] as number) > floor) open.add(index);
  }

  while (open.size > 0 && remaining > 0) {
    let weightSum = 0;
    for (const index of open) weightSum += areas[index] as number;
    if (!(weightSum > 0)) {
      // 全零面积（退化件）：按件均分。
      weightSum = open.size;
    }
    let spent = 0;
    const capped: number[] = [];
    for (const index of open) {
      const weight = weightSum > 0 && (areas[index] as number) > 0 ? (areas[index] as number) : 1;
      const want = (remaining * weight) / (weightSum > 0 ? weightSum : open.size);
      const next = Math.min(caps[index] as number, quotas[index] as number + Math.floor(want));
      spent += next - (quotas[index] as number);
      quotas[index] = next;
      if (next >= (caps[index] as number)) capped.push(index);
    }
    remaining -= spent;
    for (const index of capped) open.delete(index);
    // 浮点或整数取整导致分不动了就收手，别死循环。
    if (spent === 0) break;
  }

  return quotas;
}

/** 网格表面积（三角面积求和）：面积配额的分母。 */
function meshArea(mesh: BakedMesh): number {
  const { positions, indices } = mesh;
  let area = 0;
  for (let at = 0; at + 2 < indices.length; at += 3) {
    const a = (indices[at] as number) * 3;
    const b = (indices[at + 1] as number) * 3;
    const c = (indices[at + 2] as number) * 3;
    const ux = (positions[b] as number) - (positions[a] as number);
    const uy = (positions[b + 1] as number) - (positions[a + 1] as number);
    const uz = (positions[b + 2] as number) - (positions[a + 2] as number);
    const vx = (positions[c] as number) - (positions[a] as number);
    const vy = (positions[c + 1] as number) - (positions[a + 1] as number);
    const vz = (positions[c + 2] as number) - (positions[a + 2] as number);
    area += 0.5 * Math.hypot(uy * vz - uz * vy, uz * vx - ux * vz, ux * vy - uy * vx);
  }
  return area;
}

/** 逐三角材质槽分组：整组 `indices` 的三角顺序 → 槽下标（供 simplifyMesh 的 triangleGroups 用）。
 * 槽三角表按顶点三元组匹配；任一三角匹配不上返回 null（上层按「跳过并留痕」处理，不猜分组）。 */
function slotTriangleGroups(
  mesh: BakedMesh,
  slots: readonly MeshSlot[],
): { groups: Uint8Array; materialIds: string[] } | null {
  const triCount = Math.floor(mesh.indices.length / 3);
  const lookup = new Map<string, number>();
  for (let slotIndex = 0; slotIndex < slots.length; slotIndex++) {
    const tris = (slots[slotIndex] as MeshSlot).triangles;
    for (let at = 0; at + 2 < tris.length; at += 3) {
      lookup.set(`${tris[at]},${tris[at + 1]},${tris[at + 2]}`, slotIndex);
    }
  }
  const groups = new Uint8Array(triCount);
  for (let tri = 0; tri < triCount; tri++) {
    const key = `${mesh.indices[tri * 3]},${mesh.indices[tri * 3 + 1]},${mesh.indices[tri * 3 + 2]}`;
    const slotIndex = lookup.get(key);
    if (slotIndex === undefined) return null;
    groups[tri] = slotIndex;
  }
  return { groups, materialIds: slots.map((slot) => slot.materialId) };
}

/** 按保留项的缺省口径传参：缺省与 simplifyMesh 默认一致（all true），只显式传 false。 */
function simplifyPreserveOptions(preserve: ResolvedLodSimplify["preserve"] | undefined): {
  preserveMaterialBoundaries?: boolean;
  preserveBoundary?: boolean;
  lockFeatureEdges?: boolean;
} {
  if (!preserve) return {};
  return {
    ...(preserve.materialBoundaries === false ? { preserveMaterialBoundaries: false } : {}),
    ...(preserve.boundary === false ? { preserveBoundary: false } : {}),
    ...(preserve.featureEdges === false ? { lockFeatureEdges: false } : {}),
  };
}

function simplifyMeshOf(
  mesh: BakedMesh,
  targetTriangles: number,
  options: BuildLodTiersOptions,
  preserve: ResolvedLodSimplify["preserve"] | undefined,
): { mesh: BakedMesh; skipped: boolean; hardSkip: boolean; collapsedEdges: number; rejectedCollapses: number } {
  const sourceTriangles = mesh.indices.length / 3;
  if (sourceTriangles <= 8 || targetTriangles >= sourceTriangles) {
    return { mesh, skipped: true, hardSkip: false, collapsedEdges: 0, rejectedCollapses: 0 };
  }

  const slots = mesh.slots && mesh.slots.length > 0 ? mesh.slots : null;
  // 多材质槽网格走约束简化是**显式选择**：档位没声明 `simplify` 时按历史行为整件跳过，存量 LOD 档字节不变。
  if (slots && preserve === undefined) {
    return { mesh, skipped: true, hardSkip: true, collapsedEdges: 0, rejectedCollapses: 0 };
  }
  const grouping = slots ? slotTriangleGroups(mesh, slots) : null;
  if (slots && !grouping) {
    // 槽三角表与整组索引对不上（分组语义不可信）：整件跳过并留痕，不猜测槽归属。
    return { mesh, skipped: true, hardSkip: true, collapsedEdges: 0, rejectedCollapses: 0 };
  }

  const simplified = simplifyMesh(
    {
      positions: mesh.positions,
      indices: mesh.indices,
      uvs: mesh.uvs,
      colors: mesh.colors ?? null,
      vec2s: mesh.grain ? { aGrain: mesh.grain } : null,
      vec4s: {
        ...(mesh.mask ? { aGMask: mesh.mask } : {}),
        ...(mesh.svar ? { aSVAR: mesh.svar } : {}),
      },
      ...(grouping ? { triangleGroups: grouping.groups } : {}),
    },
    { targetTriangles, ...simplifyPreserveOptions(preserve) },
  );
  if (simplified.triangleCount === 0) {
    return { mesh, skipped: true, hardSkip: true, collapsedEdges: 0, rejectedCollapses: 0 };
  }

  // 多材质槽：按输出三角的分组重建槽表（塌边不跨槽边，故每槽三角数只降不串）。
  let outSlots: MeshSlot[] | undefined;
  if (grouping && simplified.triangleGroups) {
    const byGroup: number[][] = grouping.materialIds.map(() => []);
    const out = simplified.indices;
    for (let tri = 0; tri < simplified.triangleGroups.length; tri++) {
      const bucket = byGroup[simplified.triangleGroups[tri] as number];
      if (!bucket) continue;
      bucket.push(out[tri * 3] as number, out[tri * 3 + 1] as number, out[tri * 3 + 2] as number);
    }
    outSlots = grouping.materialIds
      .map((materialId, index) => ({ materialId, triangles: Uint32Array.from(byGroup[index] as number[]) }))
      .filter((slot) => slot.triangles.length > 0);
    if (outSlots.length === 0) outSlots = undefined;
  }

  const tangents =
    options.tangents === true && simplified.uvs
      ? computeTangents({
          positions: simplified.positions,
          normals: simplified.normals,
          uvs: simplified.uvs,
          indices: simplified.indices,
        }).tangents
      : null;

  return {
    mesh: {
      key: `${mesh.key}|lod`,
      materialId: mesh.materialId,
      positions: simplified.positions,
      normals: simplified.normals,
      uvs: simplified.uvs,
      colors: simplified.colors,
      grain: simplified.vec2s?.aGrain ?? null,
      mask: simplified.vec4s?.aGMask ?? null,
      svar: simplified.vec4s?.aSVAR ?? null,
      tangents,
      indices: simplified.indices,
      ...(outSlots ? { slots: outSlots } : {}),
    },
    skipped: false,
    hardSkip: false,
    collapsedEdges: simplified.collapsedEdges,
    rejectedCollapses: simplified.rejectedCollapses,
  };
}

function restats(asset: BakedAsset, meshes: readonly BakedMesh[]): BakedStats {
  let uniqueTriangles = 0;
  let vertices = 0;
  const triangleByMesh: number[] = [];
  for (const mesh of meshes) {
    const triangles = mesh.indices.length / 3;
    triangleByMesh.push(triangles);
    uniqueTriangles += triangles;
    vertices += mesh.positions.length / 3;
  }
  let drawn = 0;
  for (const node of asset.nodes) {
    const triangles = triangleByMesh[node.meshIndex];
    if (triangles !== undefined) drawn += triangles;
  }
  return {
    ...asset.stats,
    triangleCount: drawn,
    uniqueTriangleCount: uniqueTriangles,
    vertexCount: vertices,
    meshCount: meshes.length,
  };
}

/**
 * 按档位表产出低模资产与字节。
 *
 * 密度 ≥ 1 的档就是源档，不在这里出（它的身份是烘焙主产物）；超预算档也不出，
 * 由 `compose/lod.ts` 记 `rejected-budget`。
 */
export function buildLodTiers(
  asset: BakedAsset,
  tiers: readonly ResolvedLodTier[],
  options: BuildLodTiersOptions = {},
): LodTierBuild[] {
  const builds: LodTierBuild[] = [];

  for (const tier of tiers) {
    if (tier.density >= 1) continue;
    const preserve = tier.simplify?.preserve;
    const target = Math.max(
      4,
      options.targetTriangles ?? lodTierTargetTriangles(tier, asset.stats.uniqueTriangleCount),
    );
    if (tier.maxTriangles !== null && target > tier.maxTriangles) continue;

    const meshes: BakedMesh[] = [];
    const skippedMeshes: string[] = [];
    let collapsedEdges = 0;
    let rejectedCollapses = 0;

    // 配额按表面积分：三角预算的本质是「外形要花多少面」，不是「每个件都砍一半」。
    // 逐件同比例会把大面（裙面、外套）和碎件（纽扣、指节）一起砍，裙褶这种
    // 保形全靠面密度的部位先烂，而指甲盖大小的件砍掉 3/4 也没人看得出来。
    const quotas = allocateQuotas(
      asset.meshes.map((mesh) => meshArea(mesh)),
      asset.meshes.map((mesh) => mesh.indices.length / 3),
      target,
    );

    for (let index = 0; index < asset.meshes.length; index++) {
      const mesh = asset.meshes[index] as BakedMesh;
      const meshTarget = quotas[index] as number;
      const result = simplifyMeshOf(mesh, meshTarget, options, preserve);
      if (result.hardSkip) skippedMeshes.push(mesh.key);
      meshes.push(result.mesh);
      collapsedEdges += result.collapsedEdges;
      rejectedCollapses += result.rejectedCollapses;
    }

    const stats = restats(asset, meshes);
    const tierAsset: BakedAsset = options.finalizeAsset
      ? options.finalizeAsset({ ...asset, meshes, stats })
      : { ...asset, meshes, stats };
    // 贴图也跟着档位降：低模档看的是距离，纹理密度按同一比例缩，字节才不会全被 24 张 PNG 占着。
    const textureSizeCap = Math.max(64, Math.round(asset.stats.textureSizeMax * tier.density));
    const { bytes } = writeGlb(tierAsset, { textureSizeCap });

    builds.push({
      name: tier.name,
      density: tier.density,
      targetTriangles: target,
      triangleCount: stats.uniqueTriangleCount,
      vertexCount: stats.vertexCount,
      bytes,
      glbSha256: sha256Hex(bytes),
      fileBytes: bytes.length,
      collapsedEdges: collapsedEdges,
      rejectedCollapses,
      skippedMeshes: skippedMeshes.length,
      skippedMeshKeys: skippedMeshes,
      // 达成判据按全档唯一三角数算（逐网格守恒不成立：小网格有最小三角数下限）。
      reachedTarget: stats.uniqueTriangleCount <= Math.round(target * 1.05),
      strategy: "mesh",
    });
  }

  return builds;
}
