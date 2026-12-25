/**
 * 参数域 LOD：低模档不是「把烘好的网格折一遍」，而是「按低密度把配方重建一遍」。
 *
 * 为什么这是过程化管线的正解（而不是网格后处理）：
 * - 网格折减丢的是**造型信息**——裙褶、护板棱这些外形骨架在 QEM 眼里几乎不涨代价，
 *   于是先被塌掉，看上去就是「裙面变成槽、头发变成锥」。
 * - 参数域重建丢的是**采样密度**——`sides`/`refine` 降一半，形体公式一模一样，
 *   褶皱数、甲片分件、接缝位置全都还在，只是每个圆周更方一点。
 * - 顺带解决三件网格折减修不了的事：UV 接缝不会因为塌点漂移、薄壳件不会互穿、
 *   也不需要贴图接力（低模的细节全部来自同一套公式）。
 *
 * 代价：每档一次完整烘焙（本例三档共约十几秒），换每档拓扑干净。
 * 外部资产（`compose` 装配件）没有公式可重建，仍走 `simplifyTiers` 的网格折减。
 */

import { sha256Hex } from "../../hash.js";
import { writeGlb } from "../../glb/write.js";
import { applyRig } from "../rig/skin.js";
import { bakePlan } from "../../pipeline/bake.js";
import { planRecipe } from "../../pipeline/solve.js";
import type { ResolvedLodTier } from "../../recipe/budget.js";
import type { LoadedRecipe } from "../../recipe/load.js";
import type { BakedAsset } from "./types.js";
import type { SceneDecl } from "scene-framework";
import { buildLodTiers, type LodTierBuild } from "./simplifyTiers.js";

/**
 * 采样密度参数表：只有「控制同一形体被采样多细」的键才缩放，造型参数一个不动。
 *
 * 判断标准很简单：把它的值加大，形体形状不变、只是更顺滑 —— 这类才是密度。
 * 半径、厚度、弧度、高度改了会改形，永远不缩放。
 */
const RESOLUTION_KEYS: Readonly<Record<string, { readonly min: number; readonly max: number }>> = {
  // 下限取各 kind 校验器的最严公共下限：低于它烘焙会直接 `props/param-invalid`。
  // 注意：`segments` 跨 kind 有三套合法下限——椭球 6–128，其余圆截面（柱/管/穹壳/车旋）3–128，
  // 盒体倒角分段（solidSet box / bakeBox）1–8；盒体下限在下面单独覆盖，椭球走最严 6。
  sides: { min: 3, max: 64 },
  segments: { min: 6, max: 128 },
  segs: { min: 4, max: 64 },
  rings: { min: 3, max: 128 },
  samples: { min: 4, max: 48 },
  sections: { min: 6, max: 40 },
  stations: { min: 3, max: 24 },
  bevelSegments: { min: 1, max: 8 },
  curveSegments: { min: 1, max: 24 },
  refine: { min: 1, max: 6 },
  // 隐式场（`implicit`）：`resolution` 是每轴格数，三角数按格距平方走 ——
  // 它是纯度最高的密度旋钮（改它不动任何造型参数）。漏掉它，低档就跟源档一模一样，
  // `lod/target-missed` 必然报「目标减半、实际没动」。
  resolution: { min: 4, max: 256 },
};

/** 盒体算子（solidSet box / bakeBox）专用下限：倒角分段合法区间 1–8。 */
const BOX_SEGMENTS_RULE = { min: 1, max: 8 } as const;
/** 椭球算子专用下限：segments 合法区间 6–128。 */
const ELLIPSOID_SEGMENTS_RULE = { min: 6, max: 128 } as const;
/** strandAlong 的 sides 下限是 4（不是通用圆截面的 3）：LOD 降低密度时不能跌破校验。 */
const STRAND_SIDES_RULE = { min: 4, max: 16 } as const;

export interface ResolutionScaleReport {
  readonly decl: SceneDecl;
  /** 被缩放的参数个数（配方级对账用）。 */
  readonly scaledParams: number;
  /** 被缩放后仍保留的褶皱周期数分布（用于判断低档是否还有褶）。 */
  readonly minRippleCycles: number | null;
}

/** 按密度重建声明：深度克隆后只缩放采样类参数。 */
export function scaleDeclResolution(decl: SceneDecl, scale: number): ResolutionScaleReport {
  const clone = JSON.parse(JSON.stringify(decl)) as SceneDecl;
  const counter = { scaledParams: 0, minRippleCycles: null as number | null };

  /** 缩放一个对象上的密度旋钮；返回本对象是否命中过密度键（用于对账）。 */
  const scaleObject = (node: Record<string, unknown>, kindHint: string): boolean => {
    let hit = false;
    const kind = typeof node["kind"] === "string" ? (node["kind"] as string) : kindHint;
    // 容限模式（同一个对象里带 `maxSagitta`）：这一层的「密度旋钮」是**容限**，不是站数。
    // `samples` 在容限模式下只是站数上限，按比例压上限不加多半点好处，却会把容限生生逼爆
    // （低档要求「0.3 mm 只能给 24 站」→ `geometry/sample-budget`）。所以：容限按密度放宽，
    // 站数上限原样保留——低档顺理成章地变粗，而不是变不可能。
    const sagitta = node["maxSagitta"];
    const toleranceMode = typeof sagitta === "number" && sagitta > 0;
    if (toleranceMode) {
      node["maxSagitta"] = Math.max(1e-5, Math.min(0.05, sagitta / scale));
      counter.scaledParams += 1;
    }
    const op = typeof node["op"] === "string" ? (node["op"] as string) : "";
    for (const [key, raw] of Object.entries(node)) {
      if (typeof raw === "number") {
        let rule = RESOLUTION_KEYS[key];
        if (!rule) continue;
        // 盒体 `segments` 是倒角分段（1–8）、椭球是环向分段（≥6），与通用圆截面下限不同，按 op 取专用规则。
        if (key === "segments" && op === "box") rule = BOX_SEGMENTS_RULE;
        else if (key === "segments" && op === "ellipsoid") rule = ELLIPSOID_SEGMENTS_RULE;
        else if (key === "sides" && kind === "strandAlong") rule = STRAND_SIDES_RULE;
        if (key === "samples" && toleranceMode) continue;
        node[key] = clampSample(raw, scale, rule.min, rule.max);
        counter.scaledParams += 1;
        hit = true;
        continue;
      }
      // 表面加工层：`ripple.cycles` 是「一圈里几道褶」。圆周采样降了一半还留同样多的褶，
      // 结果就是锯齿状暗条；按同一密度缩放，低档变成更少更宽的褶 —— 比糊成脏条真实。
      if (key === "ripple" && raw && typeof raw === "object") {
        const ripple = raw as Record<string, unknown>;
        if (typeof ripple["cycles"] === "number") {
          const cycles = clampSample(ripple["cycles"], scale, 1, 48);
          ripple["cycles"] = cycles;
          counter.scaledParams += 1;
          hit = true;
          counter.minRippleCycles =
            counter.minRippleCycles === null ? cycles : Math.min(counter.minRippleCycles, cycles);
        }
        continue;
      }
    }
    return hit;
  };

  const walk = (value: unknown, kindHint: string): void => {
    if (Array.isArray(value)) {
      for (const item of value) walk(item, kindHint);
      return;
    }
    if (!value || typeof value !== "object") return;
    const node = value as Record<string, unknown>;
    const kind = typeof node["kind"] === "string" ? (node["kind"] as string) : kindHint;
    // 每个对象只在进入时缩放一次：parts 零件由下面的分支显式命中，不再回落到这里重复缩放。
    scaleObject(node, kind);
    for (const [key, raw] of Object.entries(node)) {
      // `solidSet` 的密度旋钮嵌在 `params.parts[]` 内层（parts 零件把自身字段当 params），
      // 顶层遍历够不到；这里显式下钻零件数组，否则建筑/陈设类 solidSet 配方 LOD 折不动。
      if (key === "parts" && Array.isArray(raw)) {
        for (const part of raw) walk(part, kind);
        continue;
      }
      walk(raw, kind);
    }
  };

  walk(clone, "");

  return { decl: clone, scaledParams: counter.scaledParams, minRippleCycles: counter.minRippleCycles };
}

function clampSample(value: number, scale: number, min: number, max: number): number {
  return Math.max(min, Math.min(max, Math.round(value * scale)));
}

export interface BuildResolutionTiersOptions {
  /** 源档唯一三角数：档位目标是源档 × 密度。 */
  readonly sourceTriangles: number;
  /** 是否写切线（与源档同口径）。 */
  readonly tangents?: boolean;
  /** 写盘前统一收尾（绑定/重算权重）；缺省按 loaded.rig 自动套。 */
  readonly finalizeAsset?: (asset: BakedAsset) => BakedAsset;
}

/**
 * 逐档重建并出字节。密度 ≥ 1 的档跳过（它就是主产物）；超 `maxTriangles` 的档不出，
 * 由 `describeLod` 记 `rejected-budget`（这里返回的档位会被它的预算判据自然过滤）。
 *
 * **密度不是尺度**。`density: 0.5` 是「三角数减到一半」，不是「采样参数乘 0.5」：
 * `refine` 与 `sides` 是两条正交旋钮，同时乘 0.5 三角数会掉到四分之一（实测 27.9k
 * 对目标 53.3k，白丢一半预算）。所以这里在**尺度**上做一步求解：先按 density 试，
 * 量到真实三角数后按 `√(target/actual)` 校正再试一次（三角数约随尺度平方走）。
 */
export function buildResolutionTiers(
  loaded: LoadedRecipe,
  tiers: readonly ResolvedLodTier[],
  options: BuildResolutionTiersOptions,
): LodTierBuild[] {
  const builds: LodTierBuild[] = [];
  const finalize = options.finalizeAsset ?? ((asset: BakedAsset) => (loaded.rig ? applyRig(asset, loaded.rig) : asset));
  const bakeAt = (scale: number, density: number) => {
    const scaled = scaleDeclResolution(loaded.decl, scale);
    const tierLoaded: LoadedRecipe = { ...loaded, decl: scaled.decl };
    const tierPlanned = planRecipe(tierLoaded);
    // 递归保护：档位自身的烘焙不再产档（档里不产档）；绑定也留到本函数最后统一套。
    // 贴图长边按同一密度降采样：只降几何不降贴图，体积几乎不动。
    return bakePlan(tierLoaded, tierPlanned, {
      lodTierBuilder: () => [],
      skipRig: true,
      textureSizeCap: Math.max(64, Math.round(loaded.budget.maxTextureSize * density)),
    });
  };

  for (const tier of tiers) {
    if (tier.density >= 1) continue;
    const targetTriangles = Math.max(4, Math.round(options.sourceTriangles * tier.density));

    let scale = tier.density;
    let best = bakeAt(scale, tier.density);
    let bestError = Math.abs(best.asset.stats.uniqueTriangleCount - targetTriangles);
    // 至多再校两次：够紧就停，避免「为了 3% 预算多烘一遍」。
    // 三角数随尺度大致按 s^1.7 走（`refine` 管纵向、`sides` 管横向，两者同时缩），
    // 所以按 1/1.7 次方反解比纯平方反解更不容易停在预算一半的位置。
    for (let pass = 0; pass < 3; pass++) {
      const actual = best.asset.stats.uniqueTriangleCount;
      // 预算对低模是**上限**：超了是真实成本，欠了是白丢质量。落在 90%–100% 才算解决。
      if (actual <= targetTriangles && actual >= targetTriangles * 0.9) break;
      const ratio = targetTriangles / Math.max(1, actual);
      const next = Math.max(0.2, Math.min(0.98, scale * Math.pow(ratio, 1 / 1.7)));
      if (Math.abs(next - scale) < 0.02) break;
      scale = next;
      const attempt = bakeAt(scale, tier.density);
      const error = Math.abs(attempt.asset.stats.uniqueTriangleCount - targetTriangles);
      if (error < bestError) {
        best = attempt;
        bestError = error;
      } else {
        break;
      }
    }

    // 低密重建出的资产还没套绑定；在写盘前统一补上（与主产物同一套 rig 参数）。
    const finalized = finalize(best.asset);
    const finalBytes =
      finalized === best.asset
        ? best.bytes
        : writeGlb(finalized, {
            textureSizeCap: Math.max(64, Math.round(loaded.budget.maxTextureSize * tier.density)),
          }).bytes;

    let built: LodTierBuild = {
      name: tier.name,
      density: tier.density,
      targetTriangles,
      triangleCount: finalized.stats.uniqueTriangleCount,
      vertexCount: finalized.stats.vertexCount,
      bytes: finalBytes,
      glbSha256: sha256Hex(finalBytes),
      fileBytes: finalBytes.length,
      collapsedEdges: 0,
      rejectedCollapses: 0,
      skippedMeshes: 0,
      skippedMeshKeys: [],
      reachedTarget: finalized.stats.uniqueTriangleCount <= Math.round(targetTriangles * 1.05),
      strategy: "resolution",
    };

    // 参数域重建触到采样下限仍超目标（盒体/挤压件无可再压的密度旋钮）：退回网格后处理，
    // 对重建出的低密资产再折一道兜底；网格折减若真的降了三角，整档改采 mesh 产物。
    if (built.triangleCount > Math.round(targetTriangles * 1.05)) {
      const meshTier = buildLodTiers(best.asset, [tier], {
        tangents: options.tangents,
        targetTriangles,
        finalizeAsset: finalize,
      })[0];
      if (meshTier && meshTier.triangleCount < built.triangleCount) {
        built = meshTier;
      }
    }

    builds.push(built);
  }

  return builds;
}
