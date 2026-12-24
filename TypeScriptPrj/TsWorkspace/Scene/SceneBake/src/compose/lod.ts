/**
 * 多档 LOD 产物登记（切片 04-B）。
 *
 * 这里只登记「档位 + 三角预算 + 保留/塌除集 + 复用对账」，不产多档 GLB：
 * 简化拓扑的执行端还没定稿，硬造三份 GLB 只会把「描述」当「产物」卖。
 *
 * 三条硬规则：
 * 1. **一份报告**：LOD 段并进同一份 `report.json` 的 `build` 段，不另拆 JSON 文件
 *    （产物登记收敛规则：一次烘焙只留一行报告，多档不是多份报告）。
 * 2. **超预算显式拒绝**：某档目标超出该档预算时状态记 `rejected-budget` 并进告警，
 *    不降级放行、不四舍五入到「差不多」。
 * 3. **档位哈希与路径无关**：`entryHash` 只由档位声明与折减描述算出，同一配方在两个
 *    目录烘焙得到同一个值，可作跨件一致性对账值。
 */

import { planLodTiers, planSimplification, type LodTier } from "scene-framework";
import type { BakedAsset } from "../bake/assemble/types.js";
import { sha256Hex } from "../hash.js";
import type { ResolvedLodTier } from "../recipe/budget.js";
import { lodTierTargetTriangles } from "../recipe/budget.js";

export type LodTierStatus =
  /** 密度 1：就是烘焙出来的那份 GLB，登记它的真实身份。 */
  | "source"
  /** 已产出该档低模 GLB（`bake/simplifyTiers.ts` 执行端），哈希是那一份自己的。 */
  | "built"
  /** 只有档位描述，没有对应二进制（执行端拒绝或该档几何不可折）。 */
  | "descriptor-only"
  /** 目标超出该档预算：显式拒绝，不产该档。 */
  | "rejected-budget";

/** 折减描述：由 FW 的 `planSimplification` 出的纯计算结论。 */
export interface LodReduction {
  /** 可塌候选边数。 */
  readonly candidateEdges: number;
  /** 不作为任何可塌边端点的顶点数（拓扑合并后必须留住）。 */
  readonly keepVertices: number;
  /** 一条塌边按 2 个三角折减估算出的可达三角数。 */
  readonly estimatedTriangles: number;
  /** 候选是否够降到本档目标。 */
  readonly achievable: boolean;
}

export interface LodTierProducts {
  /** 该档 GLB 的字节身份；`descriptor-only` 档为 null（绝不拿源档哈希冒充）。 */
  readonly glbSha256: string | null;
  readonly planHash: string;
  /** 源档的预览身份；由动作层在预览完成后回填，其余档为 null。 */
  readonly previewHash: string | null;
}

/** 已产出的低模档：真实字节身份 + 真实几何量（不用估算值冒充）。 */
export interface LodBuiltTier {
  readonly name: string;
  readonly glbSha256: string;
  readonly triangleCount: number;
  readonly vertexCount: number;
  readonly fileBytes: number;
  readonly collapsedEdges: number;
  readonly rejectedCollapses: number;
  readonly skippedMeshes: number;
  readonly reachedTarget: boolean;
  /** 产线策略：参数域重建（过程化配方）还是网格后处理折减（外部/装配资产）。 */
  readonly strategy: "mesh" | "resolution";
}

export interface LodTierEntry {
  readonly name: string;
  readonly density: number;
  readonly maxTriangles: number | null;
  /** 绘制口径的目标（预算按绘制量算，实例化后这才是真实开销）。 */
  readonly targetTriangles: number;
  /** 唯一网格口径的目标（拓扑折减对象是去重后的几何）。 */
  readonly uniqueTargetTriangles: number;
  readonly withinBudget: boolean | null;
  readonly status: LodTierStatus;
  readonly products: LodTierProducts;
  readonly reduction: LodReduction;
  /** 该档真实产物的几何量；`descriptor-only` / `rejected-budget` 档没有。 */
  readonly built: LodBuiltTier | null;
  /** 档位条目哈希：与目录、时间、路径无关。 */
  readonly entryHash: string;
}

/** 共享网格复用对账：实例多、网格少才叫复用；重复同 key 的网格是缺陷。 */
export interface LodReuseSummary {
  readonly meshCount: number;
  readonly nodeCount: number;
  /** 多个对象引用同一网格而被省掉的份数（nodeCount - meshCount）。 */
  readonly sharedReferences: number;
  /** 同一网格 key 出现多次的个数（去重失效时为 > 0）。 */
  readonly duplicatedMeshKeys: number;
  readonly uniqueTriangleCount: number;
  readonly drawnTriangleCount: number;
}

export interface LodDescriptor {
  readonly schema: "scene-lod/v1";
  readonly reuse: LodReuseSummary;
  readonly tiers: readonly LodTierEntry[];
  /** 全部档位条目哈希的汇总值：同配方双目录必须相等。 */
  readonly planDigest: string;
  readonly rejectedCount: number;
  readonly descriptorOnlyCount: number;
}

export interface DescribeLodOptions {
  readonly tiers: readonly ResolvedLodTier[];
  readonly planHash: string;
  readonly glbSha256?: string | null;
  readonly previewHash?: string | null;
  /** 已产出的低模档（按 name 对齐）；缺省 = 执行端没产出，档位只能记描述。 */
  readonly builtTiers?: readonly LodBuiltTier[];
}

export interface LodIssue {
  readonly code: string;
  readonly message: string;
  readonly detail?: unknown;
}

/** 把去重网格拼成一份扁平数组：折减描述要对「唯一几何」整体算，而不是逐网格各算一遍。 */
function flattenMeshes(asset: BakedAsset): { positions: Float32Array; indices: Uint32Array; normals: Float32Array } {
  let vertexTotal = 0;
  let indexTotal = 0;
  for (const mesh of asset.meshes) {
    vertexTotal += mesh.positions.length;
    indexTotal += mesh.indices.length;
  }

  const positions = new Float32Array(vertexTotal);
  const normals = new Float32Array(vertexTotal);
  const indices = new Uint32Array(indexTotal);

  let vertexOffset = 0;
  let indexOffset = 0;
  for (const mesh of asset.meshes) {
    positions.set(mesh.positions, vertexOffset);
    if (mesh.normals.length === mesh.positions.length) normals.set(mesh.normals, vertexOffset);
    for (let at = 0; at < mesh.indices.length; at++) {
      indices[indexOffset + at] = mesh.indices[at] + vertexOffset / 3;
    }
    vertexOffset += mesh.positions.length;
    indexOffset += mesh.indices.length;
  }

  return { positions, indices, normals };
}

function reuseSummaryOf(asset: BakedAsset): LodReuseSummary {
  const keys = new Map<string, number>();
  for (const mesh of asset.meshes) keys.set(mesh.key, (keys.get(mesh.key) ?? 0) + 1);

  let duplicatedMeshKeys = 0;
  for (const count of keys.values()) if (count > 1) duplicatedMeshKeys++;

  return {
    meshCount: asset.meshes.length,
    nodeCount: asset.nodes.length,
    sharedReferences: Math.max(0, asset.nodes.length - asset.meshes.length),
    duplicatedMeshKeys,
    uniqueTriangleCount: asset.stats.uniqueTriangleCount,
    drawnTriangleCount: asset.stats.triangleCount,
  };
}

function tierHashInput(entry: Omit<LodTierEntry, "entryHash">): string {
  // 只列「影响档位身份」的量：声明 + 折减结论 + 产物身份。路径、时间、目录名一律不进。
  return JSON.stringify({
    schema: "scene-lod-tier/v1",
    name: entry.name,
    density: entry.density,
    maxTriangles: entry.maxTriangles,
    targetTriangles: entry.targetTriangles,
    uniqueTargetTriangles: entry.uniqueTargetTriangles,
    withinBudget: entry.withinBudget,
    status: entry.status,
    glbSha256: entry.products.glbSha256,
    planHash: entry.products.planHash,
    candidateEdges: entry.reduction.candidateEdges,
    keepVertices: entry.reduction.keepVertices,
    estimatedTriangles: entry.reduction.estimatedTriangles,
    achievable: entry.reduction.achievable,
    // 真的产出了就按真实几何入账：折减率不是估算值说了算。
    builtTriangles: entry.built?.triangleCount ?? null,
    builtReachedTarget: entry.built?.reachedTarget ?? null,
    builtStrategy: entry.built?.strategy ?? null,
  });
}

/**
 * 生成 LOD 登记段。
 *
 * @param asset 烘焙后的内存资产（取复用关系、唯一/绘制三角数）。
 * @param options 档位表、计划哈希、GLB 身份。
 */
export function describeLod(asset: BakedAsset, options: DescribeLodOptions): LodDescriptor {
  const tiers = options.tiers;
  if (tiers.length === 0) {
    throw new Error("LOD 档位表为空：至少需要一个档位");
  }

  const reuse = reuseSummaryOf(asset);
  const flat = flattenMeshes(asset);
  const builtByName = new Map<string, LodBuiltTier>();
  for (const build of options.builtTiers ?? []) {
    // 只挑登记字段：执行端对象还带着整段 GLB 字节，直接塞进报告会把报告撑成几百 MB。
    builtByName.set(build.name, {
      name: build.name,
      glbSha256: build.glbSha256,
      triangleCount: build.triangleCount,
      vertexCount: build.vertexCount,
      fileBytes: build.fileBytes,
      collapsedEdges: build.collapsedEdges,
      rejectedCollapses: build.rejectedCollapses,
      skippedMeshes: build.skippedMeshes,
      reachedTarget: build.reachedTarget,
      strategy: build.strategy,
    });
  }

  // 绘制口径判预算，唯一口径定折减目标：两者都是真实量，混用会把预算判成假的。
  // 声明了 simplify.target 的档按唯一三角目标等比例折算回绘制口径（未声明的档沿用 density 估算，逐位不变）。
  const explicitDrawnTargets = new Map<string, number>();
  for (const tier of tiers) {
    if (!tier.simplify?.target) continue;
    const uniqueSource = asset.stats.uniqueTriangleCount;
    const uniqueTarget = Math.max(0, lodTierTargetTriangles(tier, uniqueSource));
    explicitDrawnTargets.set(
      tier.name,
      uniqueSource > 0 ? Math.round(asset.stats.triangleCount * (uniqueTarget / uniqueSource)) : uniqueTarget,
    );
  }
  const drawnPlan = planLodTiers(
    asset.stats.triangleCount,
    tiers.map((tier) => toFwTier(tier, explicitDrawnTargets.get(tier.name))),
  );

  const entries: LodTierEntry[] = drawnPlan.tiers.map((plan, index) => {
    const tier = tiers[index];
    const uniqueTarget = Math.max(0, lodTierTargetTriangles(tier, asset.stats.uniqueTriangleCount));

    const reduction: LodReduction =
      tier.density >= 1 || flat.indices.length === 0
        ? {
            candidateEdges: 0,
            keepVertices: 0,
            estimatedTriangles: asset.stats.uniqueTriangleCount,
            achievable: true,
          }
        : (() => {
            const simplification = planSimplification(flat.positions, flat.indices, uniqueTarget, {
              normals: flat.normals,
            });
            return {
              candidateEdges: simplification.removable.length,
              keepVertices: simplification.keep.length,
              // 一条内部塌边折掉 2 个三角；候选不够时如实给出可达值。
              estimatedTriangles: Math.min(
                asset.stats.uniqueTriangleCount,
                asset.stats.uniqueTriangleCount - simplification.removable.length * 2,
              ),
              achievable: asset.stats.uniqueTriangleCount - simplification.removable.length * 2 <= uniqueTarget,
            };
          })();

    const rejected = plan.withinBudget === false;
    const built = rejected ? null : (builtByName.get(tier.name) ?? null);
    const status: LodTierStatus = rejected
      ? "rejected-budget"
      : tier.density >= 1
        ? "source"
        : built
          ? "built"
          : "descriptor-only";

    const products: LodTierProducts = {
      // 源档指认烘焙出的那份 GLB；built 档指认自己那份；其余档没有二进制，就明说没有。
      glbSha256:
        status === "source"
          ? (options.glbSha256 ?? null)
          : status === "built"
            ? (built?.glbSha256 ?? null)
            : null,
      planHash: options.planHash,
      previewHash: status === "source" ? (options.previewHash ?? null) : null,
    };

    const partial = {
      name: tier.name,
      density: tier.density,
      maxTriangles: tier.maxTriangles,
      targetTriangles: plan.targetTriangles,
      uniqueTargetTriangles: uniqueTarget,
      withinBudget: plan.withinBudget,
      status,
      products,
      reduction,
      built,
    } satisfies Omit<LodTierEntry, "entryHash">;

    return { ...partial, entryHash: sha256Hex(tierHashInput(partial)) };
  });

  const planDigest = sha256Hex(entries.map((entry) => entry.entryHash).join("|"));

  return {
    schema: "scene-lod/v1",
    reuse,
    tiers: entries,
    planDigest,
    rejectedCount: entries.filter((entry) => entry.status === "rejected-budget").length,
    descriptorOnlyCount: entries.filter((entry) => entry.status === "descriptor-only").length,
  };
}

/** 预览完成后回填源档的预览身份；`entryHash` 不变（预览是派生物，不改变档位身份）。 */
export function attachLodPreview(lod: LodDescriptor, previewHash: string | null): LodDescriptor {
  if (previewHash === null) return lod;
  return {
    ...lod,
    tiers: lod.tiers.map((entry) =>
      entry.status === "source" ? { ...entry, products: { ...entry.products, previewHash } } : entry,
    ),
  };
}

/** 档位问题 → 报告告警：超预算拒绝、去重失效都要能被看见。 */
export function lodIssues(lod: LodDescriptor): LodIssue[] {
  const issues: LodIssue[] = [];

  for (const entry of lod.tiers) {
    if (entry.status === "rejected-budget") {
      issues.push({
        code: "lod/tier-over-budget",
        message: `档位 ${entry.name} 目标 ${entry.targetTriangles} 超出预算 ${entry.maxTriangles ?? ""}，已显式拒绝该档`,
        detail: { tier: entry.name, targetTriangles: entry.targetTriangles, maxTriangles: entry.maxTriangles },
      });
    }
    if (entry.status === "built" && entry.built && !entry.built.reachedTarget) {
      issues.push({
        code: "lod/target-missed",
        message: `档位 ${entry.name} 目标 ${entry.uniqueTargetTriangles} 三角，实际 ${entry.built.triangleCount}（合法性检查拒掉 ${entry.built.rejectedCollapses} 次塌边）`,
        detail: {
          tier: entry.name,
          targetTriangles: entry.uniqueTargetTriangles,
          achievedTriangles: entry.built.triangleCount,
          rejectedCollapses: entry.built.rejectedCollapses,
        },
      });
    }
  }

  if (lod.reuse.duplicatedMeshKeys > 0) {
    issues.push({
      code: "lod/duplicate-mesh-keys",
      message: `有 ${lod.reuse.duplicatedMeshKeys} 个网格 key 重复出现，共享网格没有只存一份`,
      detail: { duplicatedMeshKeys: lod.reuse.duplicatedMeshKeys },
    });
  }

  return issues;
}

function toFwTier(tier: ResolvedLodTier, drawnTarget?: number): LodTier {
  return {
    name: tier.name,
    density: tier.density,
    ...(tier.maxTriangles === null ? {} : { maxTriangles: tier.maxTriangles }),
    ...(drawnTarget === undefined ? {} : { targetTriangles: drawnTarget }),
  };
}
