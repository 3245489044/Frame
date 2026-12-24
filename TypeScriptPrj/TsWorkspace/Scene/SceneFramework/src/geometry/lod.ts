/**
 * LOD 档位与预算探针 —— 引擎无关纯计算。
 *
 * 现状产物只有一套密度：高/中/低梯度模型尚未生成，也没有按档位分配三角预算的通道。
 * 本模块先把「档位声明 + 各档目标三角数估算 + 预算对账」拆成纯计算协议：
 * 适配器/写端后续拿方案去做网格简化（边缘折减、塌边规则），这里不创建 THREE 对象、
 * 不执行任何简化，只给出每档的目标密度与是否落在预算内。
 *
 * 纯计算层不做拓扑简化；简化算法本身属第三批重投入，验证收益后再排期。
 */

import { FrameworkError } from "../errors.js";

/** LOD 档位声明：密度系数相对源模型折减，可选该档三角预算上限。 */
export interface LodTier {
  /** 档位名（high / medium / low / 自定义），同一份方案内唯一。 */
  readonly name: string;
  /** 三角密度系数 0..1：1 = 源模型密度，0.5 = 估算保留一半三角。 */
  readonly density: number;
  /** 该档预算上限；不传则不做预算对账。 */
  readonly maxTriangles?: number;
  /** 显式目标三角数（覆盖 density 估算；不传则按 density × source 估算）。 */
  readonly targetTriangles?: number;
}

/** 单档方案：估算目标三角数 + 折减比例 + 预算判定。 */
export interface LodTierPlan {
  readonly name: string;
  readonly density: number;
  /** 折减后估算目标三角数（向上取整，至少 0）。 */
  readonly targetTriangles: number;
  /** 折减比例 0..1：1 - target / source；源为 0 时记 0。 */
  readonly reductionRatio: number;
  /** 有预算时判定是否在预算内；未给预算为 null。 */
  readonly withinBudget: boolean | null;
}

export interface LodPlanResult {
  readonly sourceTriangles: number;
  readonly tiers: readonly LodTierPlan[];
}

/** LOD 层错误：稳定 code，供上层门禁/诊断归类。 */
export class LodError extends FrameworkError {}

/** 内置三档：高精度保留全部，中折半，低留四分之一。 */
export const DEFAULT_LOD_TIERS: readonly LodTier[] = [
  { name: "high", density: 1 },
  { name: "medium", density: 0.5 },
  { name: "low", density: 0.25 },
];

function assertTier(tier: LodTier, seen: Set<string>): void {
  if (typeof tier.name !== "string" || tier.name.trim() === "") {
    throw new LodError("lod/invalid-tier", "LOD 档位名不能为空", { tier });
  }
  if (seen.has(tier.name)) {
    throw new LodError("lod/duplicate-tier", `LOD 档位名重复: ${tier.name}`, { name: tier.name });
  }
  seen.add(tier.name);
  if (typeof tier.density !== "number" || !Number.isFinite(tier.density) || tier.density < 0 || tier.density > 1) {
    throw new LodError("lod/invalid-tier", `档位 ${tier.name} 的 density 必须在 0..1，实际: ${String(tier.density)}`, {
      name: tier.name,
      density: tier.density,
    });
  }
  if (tier.maxTriangles !== undefined && (!Number.isFinite(tier.maxTriangles) || tier.maxTriangles < 0)) {
    throw new LodError("lod/invalid-tier", `档位 ${tier.name} 的 maxTriangles 必须是非负有限数`, {
      name: tier.name,
      maxTriangles: tier.maxTriangles,
    });
  }
  if (tier.targetTriangles !== undefined && (!Number.isFinite(tier.targetTriangles) || tier.targetTriangles < 0)) {
    throw new LodError("lod/invalid-tier", `档位 ${tier.name} 的 targetTriangles 必须是非负有限数`, {
      name: tier.name,
      targetTriangles: tier.targetTriangles,
    });
  }
}

/**
 * 按档位密度系数估算各档目标三角数，并与预算对账。
 *
 * @param sourceTriangles 源模型唯一网格三角数（非负有限）。
 * @param tiers 档位表；缺省用 {@link DEFAULT_LOD_TIERS}。
 */
export function planLodTiers(sourceTriangles: number, tiers: readonly LodTier[] = DEFAULT_LOD_TIERS): LodPlanResult {
  if (!Number.isFinite(sourceTriangles) || sourceTriangles < 0) {
    throw new LodError("lod/invalid-source", "源三角数必须是非负有限数", { sourceTriangles });
  }
  if (!Array.isArray(tiers) || tiers.length === 0) {
    throw new LodError("lod/invalid-tiers", "LOD 档位表不能为空");
  }

  const seen = new Set<string>();
  const plans = tiers.map((tier) => {
    assertTier(tier, seen);
    const target =
      tier.targetTriangles !== undefined
        ? Math.max(0, Math.round(tier.targetTriangles))
        : Math.max(0, Math.round(sourceTriangles * tier.density));
    const reductionRatio = sourceTriangles > 0 ? 1 - target / sourceTriangles : 0;
    const withinBudget = tier.maxTriangles === undefined ? null : target <= tier.maxTriangles;
    const plan: LodTierPlan = {
      name: tier.name,
      density: tier.density,
      targetTriangles: target,
      reductionRatio,
      withinBudget,
    };
    return plan;
  });

  return { sourceTriangles, tiers: plans };
}
