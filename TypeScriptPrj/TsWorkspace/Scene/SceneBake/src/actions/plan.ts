/** 动作：plan —— 配方 → 校验 → ScenePlan（落 plan.json / diagnostics.json）。 */

import { join, resolve } from "node:path";
import { SceneBakeError } from "../errors.js";
import { loadRecipe } from "../recipe/load.js";
import type { SceneBudget } from "../recipe/schema.js";
import { planRecipe, writePlanArtifacts } from "../pipeline/solve.js";
import { type ActionIssue, type ActionResult, failure, success } from "./types.js";

export interface PlanParams {
  readonly recipePath: string;
  readonly outDir: string;
  readonly budgetOverride?: SceneBudget;
  readonly nameOverride?: string;
}

function issuesFromDiagnostics(planned: ReturnType<typeof planRecipe>): ActionIssue[] {
  return planned.diagnostics
    .filter((item) => item.severity === "error")
    .slice(0, 20)
    .map((item) => ({
      code: item.code,
      message: item.message,
      detail: { path: item.path, loc: item.loc, nodeId: item.nodeId, placementId: item.placementId },
    }));
}

export function runPlan(params: PlanParams): ActionResult {
  if (!params.recipePath) throw new SceneBakeError("params/missing", "plan 需要 recipePath");
  if (!params.outDir) throw new SceneBakeError("params/missing", "plan 需要 outDir");

  const loaded = loadRecipe(resolve(params.recipePath), { budgetOverride: params.budgetOverride });
  const planned = planRecipe(loaded);
  const artifacts = writePlanArtifacts(resolve(params.outDir), planned);

  const data = {
    name: loaded.name,
    seed: loaded.seed,
    recipeHash: loaded.recipeHash,
    materialHash: loaded.materialHash,
    pipelineHash: loaded.pipelineHash,
    planHash: planned.planHash,
    planPath: artifacts.planPath,
    diagPath: artifacts.diagPath,
    objectCount: planned.plan.objects.length,
    anchorCount: planned.plan.anchors.length,
    colliderCount: planned.plan.colliders.length,
    errorCount: planned.errorCount,
    warningCount: planned.warningCount,
  };

  if (planned.errorCount > 0) {
    return failure(
      `计划有 ${planned.errorCount} 个错误，未产出可用计划`,
      issuesFromDiagnostics(planned),
      data,
    );
  }

  const warnings: ActionIssue[] = planned.diagnostics
    .filter((item) => item.severity === "warning")
    .slice(0, 20)
    .map((item) => ({ code: item.code, message: item.message, detail: { loc: item.loc, path: item.path } }));

  return success(
    `计划完成：${planned.plan.objects.length} 个对象 / ${planned.plan.anchors.length} 个锚点 / ${planned.plan.colliders.length} 个碰撞体`,
    data,
    warnings,
  );
}

export function planWorkDir(root: string, name: string): string {
  return join(root, name);
}
