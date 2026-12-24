/** 动作：plan —— 配方 → 校验 → ScenePlan（切片并入聚合报告，不再单独落 plan.json）。 */

import { join, resolve } from "node:path";
import { SceneBakeError } from "../errors.js";
import { loadRecipe } from "../recipe/load.js";
import type { SceneBudget } from "../recipe/schema.js";
import type { SurfaceLayerDecl } from "../recipe/budget.js";
import { composePlanSlice, planRecipe, type PlannedScene } from "../pipeline/solve.js";
import { assertOutputPath } from "./boundary.js";
import { type ActionIssue, type ActionResult, failure, success } from "./types.js";

export interface PlanParams {
  readonly recipePath: string;
  readonly outDir: string;
  readonly budgetOverride?: SceneBudget;
  readonly surfaceOverride?: SurfaceLayerDecl;
  readonly nameOverride?: string;
  /** B1-3：装配 `xref.proxy` 条目只产代理占位、不读实体 GLB（预览/计划快速通道；缺省 false）。 */
  readonly proxy?: boolean;
}

function issuesFromDiagnostics(planned: PlannedScene): ActionIssue[] {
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
  assertOutputPath(params.outDir, "outDir");

  const loaded = loadRecipe(resolve(params.recipePath), { budgetOverride: params.budgetOverride, surfaceOverride: params.surfaceOverride });
  const planned = planRecipe(loaded, params.proxy === true ? { proxy: true } : {});
  const slices = composePlanSlice(planned);

  const data = {
    name: loaded.name,
    seed: loaded.seed,
    recipeHash: loaded.recipeHash,
    materialHash: loaded.materialHash,
    pipelineHash: loaded.pipelineHash,
    planHash: planned.planHash,
    planSlice: slices.plan,
    diagnosticsSlice: slices.diagnostics,
    objectCount: planned.plan.objects.length,
    anchorCount: planned.plan.anchors.length,
    colliderCount: planned.plan.colliders.length,
    errorCount: planned.errorCount,
    warningCount: planned.warningCount,
    // B1-3：外部引用解析状态（含 proxyUsed）；无 xref 的配方不带该字段（存量报告不变）。
    ...(planned.xrefs
      ? {
          xref: {
            proxyUsed: planned.xrefs.some((entry) => entry.proxyUsed),
            entries: planned.xrefs,
          },
        }
      : {}),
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
