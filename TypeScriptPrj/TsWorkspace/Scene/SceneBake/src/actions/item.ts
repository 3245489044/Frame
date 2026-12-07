/**
 * 动作：bake-item —— 单件完整闭环（plan → bake → preview → check），
 * 把各阶段切片聚合进同一份 report.json 作为「这件事做完了没有」的唯一凭据。
 *
 * batch 通过子进程调用它实现隔离：一件崩了不影响整批。
 */

import { resolve } from "node:path";
import { readText } from "../io.js";
import { sha256Hex } from "../hash.js";
import { loadRecipe } from "../recipe/load.js";
import { runBake, type BuildSlice } from "./bake.js";
import { runCheck } from "./check.js";
import { runPlan } from "./plan.js";
import { runPreview, type PreviewSlice } from "./preview.js";
import { writeReport, reportPath, type ItemReport } from "./report.js";
import type { ActionResult, ActionIssue } from "./types.js";
import type { PlanFile } from "../pipeline/solve.js";

export interface BakeItemParams {
  readonly recipePath: string;
  readonly workDir: string;
  readonly modelPath?: string;
  readonly baselineDir?: string;
}

export function recipeDigest(recipePath: string): string {
  const bytes = readText(resolve(recipePath));
  // 0.3.0：配方可写 vars / repeat / matrix 公式，产物不再依赖手抄坐标。
  return sha256Hex(`scene-bake/0.3.0-contract::${bytes}`);
}

/** 从 ActionResult.data 取一个字段，缺失返回 undefined。 */
function pick(data: Record<string, unknown>, key: string): unknown {
  return data[key];
}

/**
 * 报告里的计划只保留凭据与摘要，不再把展开后的每个节点/矩阵抄进 JSON。
 * `plan` 是烘焙的中间结果：它的价值是 planHash 与计数，不是给人读的坐标表；
 * 真正的「可编辑来源」是配方（vars / repeat / 公式）。
 */
function planForReport(planSlice: unknown): unknown {
  const file = planSlice as PlanFile | undefined;
  if (!file || !file.plan || !Array.isArray(file.plan.objects)) return planSlice;
  const kinds: Record<string, number> = {};
  for (const object of file.plan.objects) {
    const kind = String((object as { kind?: unknown }).kind ?? "unknown");
    kinds[kind] = (kinds[kind] ?? 0) + 1;
  }
  return {
    schema: file.schema,
    meta: file.meta,
    planHash: file.planHash,
    errorCount: file.errorCount,
    warningCount: file.warningCount,
    summary: {
      objectCount: file.plan.objects.length,
      anchorCount: file.plan.anchors.length,
      colliderCount: file.plan.colliders.length,
      kinds,
    },
  };
}

interface ReportAccum {
  digest: string;
  recipePath: string;
  name?: string;
  recipeHash?: string;
  planHash?: string;
  glbPath?: string;
  glbSha256?: string;
  previewHash?: string;
  verdict?: string;
  stats?: Record<string, number>;
  planSlice?: unknown;
  buildSlice?: unknown;
  previewSlice?: unknown;
  checkSlice?: unknown;
  errors: ActionIssue[];
  warnings: ActionIssue[];
}

function flushReport(workDir: string, accum: ReportAccum, stage: ItemReport["stage"], ok: boolean): void {
  const report: ItemReport = {
    schema: "scene-item-report/v1",
    name: accum.name ?? accum.recipePath.split(/[\\/]/).pop() ?? "unknown",
    stage,
    ok,
    ...(accum.verdict ? { verdict: accum.verdict } : {}),
    digest: accum.digest,
    ...(accum.recipeHash ? { recipeHash: accum.recipeHash } : {}),
    ...(accum.planHash ? { planHash: accum.planHash } : {}),
    ...(accum.glbPath ? { glbPath: accum.glbPath } : {}),
    ...(accum.glbSha256 ? { glbSha256: accum.glbSha256 } : {}),
    ...(accum.previewHash ? { previewHash: accum.previewHash } : {}),
    recipePath: accum.recipePath,
    ...(accum.stats ? { stats: accum.stats } : {}),
    errors: accum.errors,
    warnings: accum.warnings,
    ...(accum.planSlice ? { plan: planForReport(accum.planSlice) } : {}),
    ...(accum.buildSlice ? { build: accum.buildSlice } : {}),
    ...(accum.previewSlice ? { preview: accum.previewSlice } : {}),
    ...(accum.checkSlice ? { check: accum.checkSlice } : {}),
  };
  writeReport(workDir, report);
}

export function runBakeItem(params: BakeItemParams): ActionResult {
  const workDir = resolve(params.workDir);
  const digest = recipeDigest(params.recipePath);
  const accum: ReportAccum = {
    digest,
    recipePath: resolve(params.recipePath),
    errors: [],
    warnings: [],
  };

  const plan = runPlan({ recipePath: params.recipePath, outDir: workDir });
  if (plan.status === "failure") {
    accum.errors = plan.errors;
    accum.warnings = plan.warnings;
    accum.recipeHash = typeof plan.data["recipeHash"] === "string" ? plan.data["recipeHash"] : undefined;
    accum.planHash = typeof plan.data["planHash"] === "string" ? plan.data["planHash"] : undefined;
    accum.planSlice = pick(plan.data, "planSlice");
    flushReport(workDir, accum, "plan", false);
    return plan;
  }

  accum.name = typeof plan.data["name"] === "string" ? plan.data["name"] : undefined;
  accum.recipeHash = typeof plan.data["recipeHash"] === "string" ? plan.data["recipeHash"] : undefined;
  accum.planHash = typeof plan.data["planHash"] === "string" ? plan.data["planHash"] : undefined;
  accum.planSlice = pick(plan.data, "planSlice");
  accum.warnings = plan.warnings;

  const bake = runBake({
    recipePath: params.recipePath,
    outDir: workDir,
    modelPath: params.modelPath,
    planSlice: accum.planSlice as PlanFile,
  });
  if (bake.status === "failure") {
    accum.errors = bake.errors;
    accum.warnings = [...accum.warnings, ...bake.warnings];
    accum.buildSlice = pick(bake.data, "buildSlice");
    flushReport(workDir, accum, "bake", false);
    return bake;
  }

  accum.glbPath = String(bake.data["glbPath"]);
  accum.glbSha256 = String(bake.data["glbSha256"]);
  accum.buildSlice = pick(bake.data, "buildSlice");
  accum.stats = {
    triangleCount: Number(bake.data["triCount"]),
    meshCount: Number(bake.data["meshCount"]),
    nodeCount: Number(bake.data["nodeCount"]),
    anchorCount: Number(bake.data["anchorCount"]),
    textureSizeMax: Number(bake.data["textureSizeMax"]),
    fileBytes: Number(bake.data["fileBytes"]),
  };

  // 预览的尺寸/视图/间距属于配方判据的一部分（budget.preview），必须转发给渲染，
  // 否则配方写了 views 也只会渲染默认 iso/front/top，且 check 的基线比对会与实拍视图错位。
  const previewBudget = loadRecipe(params.recipePath).budget.preview;
  const preview = runPreview({
    glbPath: accum.glbPath,
    outDir: workDir,
    size: previewBudget.size,
    views: [...previewBudget.views],
    gutter: previewBudget.gutter,
  });
  if (preview.status === "failure") {
    accum.errors = preview.errors;
    accum.warnings = [...accum.warnings, ...preview.warnings];
    accum.previewSlice = pick(preview.data, "previewSlice");
    flushReport(workDir, accum, "preview", false);
    return preview;
  }

  accum.previewHash = String(preview.data["previewHash"]);
  accum.previewSlice = pick(preview.data, "previewSlice");
  accum.warnings = [...accum.warnings, ...preview.warnings];

  const check = runCheck({
    planSlice: accum.planSlice as PlanFile,
    glbPath: accum.glbPath,
    outDir: workDir,
    recipePath: params.recipePath,
    previewDir: workDir,
    previewSlice: accum.previewSlice as PreviewSlice,
    ...(params.baselineDir ? { baselineDir: params.baselineDir } : {}),
  });

  accum.verdict = typeof check.data["verdict"] === "string" ? check.data["verdict"] : undefined;
  accum.checkSlice = pick(check.data, "checkSlice");
  accum.errors = check.errors;
  accum.warnings = [...accum.warnings, ...check.warnings];
  flushReport(workDir, accum, "done", check.status === "success");

  return {
    status: check.status,
    message: `${accum.name ?? "item"}: ${String(check.message)}`,
    data: {
      ...bake.data,
      ...preview.data,
      verdict: check.data["verdict"],
      digest,
      workDir,
      reportPath: reportPath(workDir),
    },
    errors: check.errors,
    warnings: accum.warnings,
  };
}
