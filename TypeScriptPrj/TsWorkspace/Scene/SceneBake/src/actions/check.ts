/** 动作：check —— 预算 / 自包含 / 一致性 / 互穿 / 可达 / 预览 / 基线差异。 */

import { join, resolve } from "node:path";
import type { ViewName } from "../preview/camera.js";
import { decodePng } from "../glb/decode.js";
import { parseGlbFile } from "../glb/parse.js";
import { fileSize, readJson, readBytes, writeJsonAtomic, exists } from "../io.js";
import { renderPreview } from "../pipeline/preview.js";
import { readPlanFile } from "../pipeline/solve.js";
import { type GateIssue, runGates } from "../check/gates.js";
import type { PreviewSnapshot } from "../check/diff.js";
import { type PreviewSummary, type GateReport } from "../check/gates.js";
import { loadRecipe } from "../recipe/load.js";
import { DEFAULT_BUDGET, mergeBudget } from "../recipe/budget.js";
import type { SceneBudget } from "../recipe/schema.js";
import { type ActionResult, failure, success } from "./types.js";

interface PreviewFile {
  schema: string;
  glbPath: string;
  previewHash: string;
  size: number;
  gutter: number;
  views: ViewName[];
  width: number;
  height: number;
  viewsStats: PreviewSummary[];
}

export interface CheckParams {
  readonly planPath: string;
  readonly glbPath: string;
  readonly outDir: string;
  /** 给出则用配方里的预算；否则用默认预算（判据会变宽，仅用于快速自检）。 */
  readonly recipePath?: string;
  readonly budgetOverride?: SceneBudget;
  /** 预览目录：读 preview.png + preview.json；缺省则现场渲染。 */
  readonly previewDir?: string;
  /** 基线目录：含 preview.png + preview.json。 */
  readonly baselineDir?: string;
}

function snapshotFrom(dir: string): PreviewSnapshot {
  const png = join(dir, "preview.png");
  const meta = join(dir, "preview.json");
  if (!exists(png) || !exists(meta)) {
    throw new Error(`预览目录缺少 preview.png 或 preview.json: ${dir}`);
  }
  const file = readJson<PreviewFile>(meta);
  const decoded = decodePng(readBytes(png));
  return {
    width: decoded.width,
    height: decoded.height,
    rgba: decoded.rgba,
    size: file.size,
    gutter: file.gutter,
    views: file.views,
    stats: file.viewsStats.map((item) => ({ view: item.view as ViewName, coverage: item.coverage, hash: item.hash })),
  };
}

export function runCheck(params: CheckParams): ActionResult {
  if (!params.planPath) throw new Error("check 需要 planPath");
  if (!params.glbPath) throw new Error("check 需要 glbPath");
  if (!params.outDir) throw new Error("check 需要 outDir");

  const planFile = readPlanFile(resolve(params.planPath));
  const budget = params.recipePath
    ? loadRecipe(resolve(params.recipePath), { budgetOverride: params.budgetOverride }).budget
    : mergeBudget(DEFAULT_BUDGET, params.budgetOverride);

  const glbPath = resolve(params.glbPath);
  const parsed = parseGlbFile(glbPath);
  const bytes = fileSize(glbPath);

  let preview: { snapshot: PreviewSnapshot; summary: PreviewSummary[] };
  if (params.previewDir) {
    const snapshot = snapshotFrom(resolve(params.previewDir));
    const meta = readJson<PreviewFile>(join(resolve(params.previewDir), "preview.json"));
    preview = { snapshot, summary: meta.viewsStats };
  } else {
    const output = renderPreview(glbPath, {
      size: budget.preview.size,
      views: budget.preview.views,
      gutter: budget.preview.gutter,
      shading: budget.preview.shading,
      ao: budget.preview.ao,
    });
    preview = {
      snapshot: {
        width: output.render.width,
        height: output.render.height,
        rgba: output.render.rgba,
        size: output.render.size,
        gutter: output.render.gutter,
        views: output.render.views.map((item) => item.view),
        stats: output.render.views.map((item) => ({
          view: item.view,
          coverage: item.coverage,
          hash: item.hash,
        })),
      },
      summary: output.render.views.map((item) => ({
        view: item.view,
        coverage: item.coverage,
        bbox: item.bbox,
        meanDepth: item.meanDepth,
        hash: item.hash,
      })),
    };
  }

  const golden = params.baselineDir ? snapshotFrom(resolve(params.baselineDir)) : undefined;

  const upstreamErrors: GateIssue[] = [];
  if (planFile.errorCount > 0) {
    upstreamErrors.push({
      code: "check/plan-errors",
      severity: "error",
      message: `计划含 ${planFile.errorCount} 个错误（planHash=${planFile.planHash}）`,
      detail: { planHash: planFile.planHash },
    });
  }

  const report: GateReport = runGates({
    budget,
    plan: planFile.plan,
    parsed,
    fileBytes: bytes,
    preview,
    golden,
    upstreamErrors,
  });

  const reportPath = join(resolve(params.outDir), "check.json");
  writeJsonAtomic(reportPath, {
    schema: "scene-check/v1",
    name: planFile.meta.name,
    planHash: planFile.planHash,
    glbPath,
    verdict: report.verdict,
    budget: { ...budget, preview: { ...budget.preview } },
    issues: report.issues,
    data: report.data,
    preview: preview.summary,
    baseline: params.baselineDir ? resolve(params.baselineDir) : null,
  });

  const data = {
    verdict: report.verdict,
    reportPath,
    planHash: planFile.planHash,
    errorCount: report.data["errorCount"],
    warningCount: report.data["warningCount"],
    triangleCount: parsed.drawnTriangleCount,
    uniqueTriangleCount: parsed.triangleCount,
    fileBytes: bytes,
  };

  const errors = report.issues
    .filter((issue) => issue.severity === "error")
    .map((issue) => ({ code: issue.code, message: issue.message, detail: issue.detail }));
  const warnings = report.issues
    .filter((issue) => issue.severity === "warning")
    .map((issue) => ({ code: issue.code, message: issue.message, detail: issue.detail }));

  if (report.verdict === "fail") {
    return failure(`门禁未通过：${errors.length} 个错误`, errors, data);
  }
  return success(
    report.verdict === "warn" ? `门禁通过（${warnings.length} 个警告）` : "门禁通过",
    data,
    warnings,
  );
}
