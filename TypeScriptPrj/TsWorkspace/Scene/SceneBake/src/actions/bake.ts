/** 动作：bake —— 计划段（或现算）→ 单文件 GLB；build 段并入聚合报告。 */

import { join, resolve } from "node:path";
import { SceneBakeError } from "../errors.js";
import { writeBytesAtomic } from "../io.js";
import { bakePlan } from "../pipeline/bake.js";
import { lodIssues } from "../compose/lod.js";
import { planFileFromReport, planRecipe, type PlanFile } from "../pipeline/solve.js";
import { loadRecipe } from "../recipe/load.js";
import type { SceneBudget } from "../recipe/schema.js";
import type { SurfaceLayerDecl } from "../recipe/budget.js";
import { assertOutputPath } from "./boundary.js";
import { type ActionResult, type ActionIssue, failure, success } from "./types.js";

export interface BakeParams {
  readonly recipePath: string;
  readonly outDir: string;
  /** 聚合报告里的 plan 段；缺省时在进程内现算（batch 用这条路径，省一次进程启动）。 */
  readonly planSlice?: PlanFile;
  /** 缺省 = <outDir>/<name>.glb。 */
  readonly modelPath?: string;
  readonly budgetOverride?: SceneBudget;
  readonly surfaceOverride?: SurfaceLayerDecl;
}

export interface BuildSlice {
  readonly schema: string;
  readonly name: string;
  readonly planHash: string;
  readonly recipeHash: string;
  readonly materialHash: string;
  readonly pipelineHash: string;
  readonly glbPath: string;
  readonly glbSha256: string;
  readonly stats: Record<string, number>;
  readonly fileBytes: number;
  readonly generatedBy: string;
  /** 图集写端 UV 登记（04-C）：关闭时 enabled=false，回退逐网格留痕。 */
  readonly atlas?: Record<string, unknown>;
  /** 多档 LOD 登记（04-B）：档位 / 预算 / 折减集 / 共享复用对账。 */
  readonly lod?: Record<string, unknown>;
}

export function runBake(params: BakeParams): ActionResult {
  if (!params.recipePath) throw new SceneBakeError("params/missing", "bake 需要 recipePath");
  if (!params.outDir) throw new SceneBakeError("params/missing", "bake 需要 outDir");

  const outDir = resolve(params.outDir);
  assertOutputPath(outDir, "outDir");
  assertOutputPath(params.modelPath, "modelPath");
  const loaded = loadRecipe(resolve(params.recipePath), { budgetOverride: params.budgetOverride, surfaceOverride: params.surfaceOverride });

  let planned;
  if (params.planSlice) {
    const file = planFileFromReport(params.planSlice) ?? params.planSlice;
    if (file.meta.recipeHash !== loaded.recipeHash) {
      throw new SceneBakeError(
        "pipeline/plan-stale",
        "计划段与当前配方不一致（recipeHash 不同），必须先重跑 plan",
        { planRecipeHash: file.meta.recipeHash, recipeHash: loaded.recipeHash },
      );
    }
    planned = {
      plan: file.plan,
      meta: file.meta,
      planHash: file.planHash,
      diagnostics: [],
      errorCount: file.errorCount,
      warningCount: file.warningCount,
    };
  } else {
    planned = planRecipe(loaded);
  }

  const build = bakePlan(loaded, planned);

  const modelPath = resolve(params.modelPath ?? join(outDir, `${loaded.name}.glb`));
  writeBytesAtomic(modelPath, build.bytes);

  const stats: Record<string, number> = { ...build.asset.stats };
  const data = {
    name: loaded.name,
    glbPath: modelPath,
    glbSha256: build.glbSha256,
    planHash: planned.planHash,
    triCount: build.asset.stats.triangleCount,
    meshCount: build.asset.stats.meshCount,
    nodeCount: build.asset.stats.nodeCount,
    anchorCount: build.asset.stats.anchorCount,
    colliderCount: build.asset.stats.colliderCount,
    materialCount: build.asset.stats.materialCount,
    textureSizeMax: build.asset.stats.textureSizeMax,
    fileBytes: build.bytes.length,
  };

  const buildSlice: BuildSlice = {
    schema: "scene-build/v1",
    name: loaded.name,
    planHash: planned.planHash,
    recipeHash: loaded.recipeHash,
    materialHash: loaded.materialHash,
    pipelineHash: loaded.pipelineHash,
    glbPath: modelPath,
    glbSha256: build.glbSha256,
    stats,
    fileBytes: build.bytes.length,
    generatedBy: "SceneBake/0.1.0",
    atlas: { ...build.atlas },
    lod: { ...build.lod },
  };

  // 档位超预算 / 图集装不下：都是「必须被看见」的状态，进告警而不是塞进日志。
  const warnings: ActionIssue[] = [];
  for (const issue of lodIssues(build.lod)) {
    warnings.push({ code: issue.code, message: issue.message, detail: issue.detail });
  }
  if (build.atlas.enabled && build.atlas.fallbackMeshes > 0) {
    const reasons = new Set(build.atlas.meshes.filter((item) => item.reason).map((item) => item.reason as string));
    warnings.push({
      code: "atlas/uv-fallback",
      message: `${build.atlas.fallbackMeshes} 个网格的图集 UV 重投影回退原始 UV（${[...reasons].join(" / ")}）`,
      detail: { fallbackMeshes: build.atlas.fallbackMeshes, reasons: [...reasons] },
    });
  }

  if (planned.errorCount > 0) {
    return failure(
      `计划含 ${planned.errorCount} 个错误，未产出模型`,
      [{ code: "pipeline/plan-has-errors", message: `plan errorCount=${planned.errorCount}`, detail: { planHash: planned.planHash } }],
      { ...data, buildSlice },
    );
  }

  return success(
    `已烘焙 ${loaded.name}.glb（${build.asset.stats.triangleCount} 三角 / ${build.bytes.length} 字节）`,
    {
      ...data,
      buildSlice,
      // 动作层把登记段单独带出来：闭环在预览后要回填源档的 previewHash。
      lod: build.lod,
    },
    warnings,
  );
}
