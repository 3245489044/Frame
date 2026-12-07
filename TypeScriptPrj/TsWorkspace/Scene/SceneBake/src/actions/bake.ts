/** 动作：bake —— 计划段（或现算）→ 单文件 GLB；build 段并入聚合报告。 */

import { join, resolve } from "node:path";
import { SceneBakeError } from "../errors.js";
import { writeBytesAtomic } from "../io.js";
import { bakePlan } from "../pipeline/bake.js";
import { planFileFromReport, planRecipe, type PlanFile } from "../pipeline/solve.js";
import { loadRecipe } from "../recipe/load.js";
import type { SceneBudget } from "../recipe/schema.js";
import { type ActionResult, failure, success } from "./types.js";

export interface BakeParams {
  readonly recipePath: string;
  readonly outDir: string;
  /** 聚合报告里的 plan 段；缺省时在进程内现算（batch 用这条路径，省一次进程启动）。 */
  readonly planSlice?: PlanFile;
  /** 缺省 = <outDir>/<name>.glb。 */
  readonly modelPath?: string;
  readonly budgetOverride?: SceneBudget;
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
}

export function runBake(params: BakeParams): ActionResult {
  if (!params.recipePath) throw new SceneBakeError("params/missing", "bake 需要 recipePath");
  if (!params.outDir) throw new SceneBakeError("params/missing", "bake 需要 outDir");

  const outDir = resolve(params.outDir);
  const loaded = loadRecipe(resolve(params.recipePath), { budgetOverride: params.budgetOverride });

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
  };

  if (planned.errorCount > 0) {
    return failure(
      `计划含 ${planned.errorCount} 个错误，未产出模型`,
      [{ code: "pipeline/plan-has-errors", message: `plan errorCount=${planned.errorCount}`, detail: { planHash: planned.planHash } }],
      { ...data, buildSlice },
    );
  }

  return success(`已烘焙 ${loaded.name}.glb（${build.asset.stats.triangleCount} 三角 / ${build.bytes.length} 字节）`, {
    ...data,
    buildSlice,
  });
}
