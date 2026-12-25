/**
 * 烘焙段：ScenePlan → THREE 场景 → 装配 → （可选 UV 图集重投影）→ GLB 字节。
 *
 * 全程无 I/O（除了贴图在内存里烘焙），由动作层决定落盘位置；
 * 这样 batch 可以直接在进程内复用，也便于单测。
 *
 * 04 接进来的两件事都放在「字节出口」之前、且都受配方开关控制：
 * - 图集写端 UV 重投影（`budget.atlas.enabled`）：关闭时 UV 一字节不动；
 * - LOD 档位登记（始终计算描述，只登记不产二进制，见 `compose/lod.ts`）。
 * 顺序固定「先重投影 UV，再写 GLB」——否则写出去的是旧 UV，报告却记着新 UV。
 */

import type { Diagnostic } from "scene-framework";
import { MaterialLibrary, buildScene } from "scene-framework-three";
import { assembleScene } from "../bake/assemble/assemble.js";
import { createBuiltinProps } from "../bake/assemble/props.js";
import { type LodTierBuild, buildLodTiers } from "../bake/assemble/simplifyTiers.js";
import type { BakedAsset, BakedProvenance } from "../bake/assemble/types.js";
import { applyAtlasUv, disabledAtlasUvReport, type AtlasUvReport } from "../bake/topology/uvAtlas.js";
import { applyMetricUv } from "../bake/topology/uvMetric.js";
import { applySeamPhase, type UvSeamPhaseReport } from "../bake/topology/uvSeamPhase.js";
import { applyRig } from "../bake/rig/skin.js";

/** 预算里 `uv.metersPerTile` 为 null 时保持历史行为（参数域 UV，不做重标）。 */
function applyMetricUvF<T extends Parameters<typeof applyMetricUv>[0]>(asset: T, metersPerTile: number | null): T {
  if (metersPerTile === null) return asset;
  return applyMetricUv(asset, { metersPerTile }).asset as T;
}
import { composeAsset } from "../compose/bake.js";
import { describeLod, type LodDescriptor } from "../compose/lod.js";
import { SceneBakeError } from "../errors.js";
import { sha256Hex } from "../hash.js";
import { writeGlb } from "../glb/write.js";
import type { LoadedRecipe } from "../recipe/load.js";
import { type PlannedScene } from "./solve.js";

export interface BakedBuild {
  readonly asset: BakedAsset;
  readonly bytes: Uint8Array;
  readonly gltf: Record<string, unknown>;
  readonly glbSha256: string;
  readonly diagnostics: readonly Diagnostic[];
  /** 图集写端 UV 登记（关闭时 `enabled=false`，仍写段以免让人猜）。 */
  readonly atlas: AtlasUvReport;
  /** 接缝相位对齐登记（关闭时 enabled=false 语义：offset 全 0）。 */
  readonly seamPhase: UvSeamPhaseReport;
  /** 多档 LOD 登记。 */
  readonly lod: LodDescriptor;
  /** 已产出的低模档字节（密度 ≥ 1 的档不在此列，它就是主产物）。 */
  readonly lodTiers: readonly LodTierBuild[];
}

export interface BakePlanOptions {
  /**
   * 低模档产线注入点。不给 = 走默认的网格后处理折减（QEM）。
   * 过程化配方会给「参数域重建」这一支（见 `bake/resolutionTiers.ts`）：
   * 只有配方有公式可重建时才走这条路，外部装配件仍然只能折网格。
   */
  readonly lodTierBuilder?: (asset: BakedAsset) => readonly LodTierBuild[];
  /** 贴图长边上限（低模档按密度降采样用）；不给 = 源尺寸。 */
  readonly textureSizeCap?: number;
  /** 内部递归（参数域 LOD 重建）用：先不绑定，由外层在最终写盘前统一套 rig。 */
  readonly skipRig?: boolean;
}

export function bakePlan(loaded: LoadedRecipe, planned: PlannedScene, options: BakePlanOptions = {}): BakedBuild {
  if (planned.errorCount > 0) {
    throw new SceneBakeError(
      "pipeline/plan-has-errors",
      `计划含 ${planned.errorCount} 个错误，拒绝烘焙（错误必须先在配方层修掉）`,
      { errorCount: planned.errorCount, planHash: planned.planHash },
    );
  }

  const provenance: BakedProvenance = {
    name: loaded.name,
    sceneId: planned.plan.sceneId,
    version: planned.plan.version,
    recipeHash: loaded.recipeHash,
    planHash: planned.planHash,
    pipelineHash: loaded.pipelineHash,
    materialHash: loaded.materialHash,
    seed: loaded.seed,
    profile: loaded.profile,
    scope: loaded.scope,
  };

  // 装配模式：几何来自已有零件或程序化描述器；不走 PropRegistry / buildScene。
  if (loaded.compose) {
    // 程序化件（Builder 型）描述器表随内置 Props 一起建；只借描述器，不进批次。
    const props = createBuiltinProps();
    try {
      const composed = composeAsset(loaded, provenance, props.descriptors);
    // 相位在米制重标之前定：米制是逐轴等比缩放，不影响「u=0 ↔ 世界方位 0」。
    const phased = applySeamPhase(composed, { enabled: loaded.budget.uv.seamPhase === "world" });
    const metric = applyMetricUvF(phased.asset, loaded.budget.uv.metersPerTile);
    const atlas = loaded.budget.atlas.enabled
      ? applyAtlasUv(metric, { slack: loaded.budget.atlas.slack, allowRotate: loaded.budget.atlas.allowRotate })
      : { asset: metric, report: disabledAtlasUvReport(metric) };
    const { bytes, gltf } = options.textureSizeCap
      ? writeGlb(atlas.asset, { textureSizeCap: options.textureSizeCap })
      : writeGlb(atlas.asset);
    const glbSha256 = sha256Hex(bytes);
    // 低模档先出字节，再登记：登记段里的 `built` 必须是真产物，不是估算。
    const lodTiers = options.lodTierBuilder
      ? options.lodTierBuilder(atlas.asset)
      : buildLodTiers(atlas.asset, loaded.budget.lod.tiers, {
          tangents: loaded.budget.textures === "embedded",
        });
    const lod = describeLod(atlas.asset, {
      tiers: loaded.budget.lod.tiers,
      planHash: planned.planHash,
      glbSha256,
      builtTiers: lodTiers,
    });
      return {
        asset: atlas.asset,
        bytes,
        gltf,
        glbSha256,
        diagnostics: [],
        atlas: atlas.report,
        seamPhase: phased.report,
        lod,
        lodTiers,
      };
    } finally {
      props.dispose();
    }
  }

  const props = createBuiltinProps();
  const library = new MaterialLibrary();
  for (const material of loaded.materials.items) library.register(material.id, material.three);

  let instance: ReturnType<typeof buildScene> | null = null;
  try {
    instance = buildScene(planned.plan, {
      registry: props.registry,
      materials: library,
      seed: loaded.seed,
    });

    const buildErrors = instance.diagnostics.filter((item: Diagnostic) => item.severity === "error");
    if (buildErrors.length > 0) {
      throw new SceneBakeError(
        "pipeline/build-errors",
        `构建期出现 ${buildErrors.length} 个错误（首个: ${buildErrors[0].code} ${buildErrors[0].message}）`,
        { errors: buildErrors },
      );
    }

    // 摊平是「一对象一网格」，网格数会随零件数涨；重复件（集装箱/货架）本来靠实例化
    // 复用同一份几何，摊平既超预算又不划算。超预算就退回实例化，并留一条诊断。
    const fuseSkipped = loaded.surface.fuse && planned.plan.objects.length > loaded.budget.maxMeshes;
    const surface = fuseSkipped ? { ...loaded.surface, fuse: false } : loaded.surface;
    const extraDiagnostics: Diagnostic[] = fuseSkipped
      ? [
          {
            code: "bake/surface-fuse-skipped",
            severity: "warning",
            message: `零件数 ${planned.plan.objects.length} 超过网格预算 ${loaded.budget.maxMeshes}，本件保留实例化（不摊平、不烘接触 AO）`,
          },
        ]
      : [];

    const assembled = assembleScene(instance.root, {
      plan: planned.plan,
      materials: loaded.materials,
      provenance,
      normalize: loaded.scope === "prop",
      footprintCollider: loaded.scope === "prop",
      surface,
      // 程序化模式不产贴图，也就没有法线贴图可消费切线：直接不写，省每顶点 16 B。
      tangents: loaded.budget.textures === "embedded",
    });

    // 米制 UV：把参数域 UV 重标成「一个平铺周期 = 固定米数」。
    // 必须在写 GLB 之前、atlas 重打包之前：先统一度量，再让打包器去排岛。
    const phased = applySeamPhase(assembled, { enabled: loaded.budget.uv.seamPhase === "world" });
    const metric = applyMetricUvF(phased.asset, loaded.budget.uv.metersPerTile);
    const atlas = loaded.budget.atlas.enabled
      ? applyAtlasUv(metric, { slack: loaded.budget.atlas.slack, allowRotate: loaded.budget.atlas.allowRotate })
      : { asset: metric, report: disabledAtlasUvReport(metric) };

    // 绑定必须在写盘前、LOD 折减/重建之前套到源档；LOD 档各自对重建后的网格重新算权重。
    const rig = options.skipRig ? undefined : loaded.rig;
    const finalize = (asset: Parameters<typeof applyRig>[0]): Parameters<typeof applyRig>[0] =>
      rig ? applyRig(asset, rig) : asset;
    const bound = finalize(atlas.asset);

    const { bytes, gltf } = options.textureSizeCap
      ? writeGlb(bound, { textureSizeCap: options.textureSizeCap })
      : writeGlb(bound);
    const glbSha256 = sha256Hex(bytes);
    const lodTiers = options.lodTierBuilder
      ? options.lodTierBuilder(bound)
      : buildLodTiers(bound, loaded.budget.lod.tiers, {
          tangents: loaded.budget.textures === "embedded",
          finalizeAsset: finalize,
        });
    const lod = describeLod(bound, {
      tiers: loaded.budget.lod.tiers,
      planHash: planned.planHash,
      glbSha256,
      builtTiers: lodTiers,
    });

    return {
      asset: bound,
      bytes,
      gltf,
      glbSha256,
      diagnostics: [...instance.diagnostics, ...extraDiagnostics],
      atlas: atlas.report,
      seamPhase: phased.report,
      lod,
      lodTiers,
    };
  } finally {
    instance?.dispose();
    props.dispose();
    library.dispose();
  }
}
