/** 动作：check —— 预算 / 自包含 / 一致性 / 互穿 / 可达 / 预览 / 基线差异。 */

import { join, resolve } from "node:path";
import type { ViewName } from "../preview/camera.js";
import { SceneBakeError } from "../errors.js";
import { decodePng } from "../glb/decode.js";
import { parseGlbFile } from "../glb/parse.js";
import { fileSize, readJson, readBytes, exists } from "../io.js";
import { renderPreview } from "../pipeline/preview.js";
import { readPlanFile, planFileFromReport, type PlanFile } from "../pipeline/solve.js";
import { type GateIssue, runGates } from "../check/gates.js";
import type { PreviewSnapshot } from "../check/diff.js";
import { type PreviewSummary, type GateReport } from "../check/gates.js";
import { loadRecipe } from "../recipe/load.js";
import { DEFAULT_BUDGET, mergeBudget } from "../recipe/budget.js";
import type { SceneBudget } from "../recipe/schema.js";
import type { SurfaceLayerDecl } from "../recipe/budget.js";
import { assertOutputPath } from "./boundary.js";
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

/** 从预览段（宽松 JSON 形状）还原门禁摘要。 */
function toSummary(items: readonly Record<string, unknown>[]): PreviewSummary[] {
  return items.map((item) => ({
    view: String(item["view"]),
    coverage: Number(item["coverage"]),
    bbox: (item["bbox"] as readonly [number, number, number, number]) ?? [0, 0, 0, 0],
    meanDepth: typeof item["meanDepth"] === "number" ? item["meanDepth"] : null,
    hash: String(item["hash"]),
  }));
}

interface PreviewSliceShape {
  size: number;
  gutter: number;
  views: ViewName[];
  viewsStats: readonly Record<string, unknown>[];
}

export interface CheckParams {
  /** 聚合报告里的 plan 段（与旧 planPath 二选一；报告收敛后优先传段）。 */
  readonly planSlice?: PlanFile;
  readonly planPath?: string;
  readonly glbPath: string;
  readonly outDir: string;
  /** 给出则用配方里的预算；否则用默认预算（判据会变宽，仅用于快速自检）。 */
  readonly recipePath?: string;
  readonly budgetOverride?: SceneBudget;
  readonly surfaceOverride?: SurfaceLayerDecl;
  /** 预览目录：读 preview.png + report.json 的 preview 段；缺省则现场渲染。 */
  readonly previewDir?: string;
  /** 预览段（由闭环直接传入，避免回读报告）。 */
  readonly previewSlice?: PreviewSliceShape;
  /** 基线目录：含 preview.png；基线快照从目录内 report.json 的 preview 段读取。 */
  readonly baselineDir?: string;
}

function snapshotFrom(dir: string): PreviewSnapshot {
  const png = join(dir, "preview.png");
  const meta = join(dir, "report.json");
  if (!exists(png) || !exists(meta)) {
    throw new Error(`预览目录缺少 preview.png 或 report.json: ${dir}`);
  }
  const report = readJson<{ preview?: PreviewFile }>(meta);
  const file = report.preview;
  if (!file) throw new Error(`report.json 缺少 preview 段: ${dir}`);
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
  if (!params.glbPath) throw new SceneBakeError("params/missing", "check 需要 glbPath");
  if (!params.outDir) throw new SceneBakeError("params/missing", "check 需要 outDir");
  assertOutputPath(params.outDir, "outDir");

  // 计划身份：优先报告 plan 段；兼容旧 planPath 回读。
  let planFile: PlanFile;
  if (params.planSlice) {
    planFile = planFileFromReport(params.planSlice) ?? params.planSlice;
  } else if (params.planPath) {
    planFile = readPlanFile(resolve(params.planPath));
  } else {
    throw new SceneBakeError("params/missing", "check 需要 planSlice 或 planPath");
  }

  const recipe = params.recipePath ? loadRecipe(resolve(params.recipePath), { budgetOverride: params.budgetOverride, surfaceOverride: params.surfaceOverride }) : null;
  const budget = recipe ? recipe.budget : mergeBudget(DEFAULT_BUDGET, params.budgetOverride);

  const glbPath = resolve(params.glbPath);
  const parsed = parseGlbFile(glbPath);
  const bytes = fileSize(glbPath);

  let preview: { snapshot: PreviewSnapshot; summary: PreviewSummary[] };
  if (params.previewSlice) {
    const png = join(resolve(params.previewDir ?? params.outDir), "preview.png");
    const decoded = decodePng(readBytes(png));
    const meta = params.previewSlice;
    const summary = toSummary(meta.viewsStats);
    preview = {
      snapshot: {
        width: decoded.width,
        height: decoded.height,
        rgba: decoded.rgba,
        size: meta.size,
        gutter: meta.gutter,
        views: meta.views,
        stats: summary.map((item) => ({ view: item.view as ViewName, coverage: item.coverage, hash: item.hash })),
      },
      summary,
    };
  } else if (params.previewDir) {
    const dir = resolve(params.previewDir);
    const snapshot = snapshotFrom(dir);
    const meta = readJson<{ preview?: PreviewFile }>(join(dir, "report.json")).preview;
    if (!meta) throw new Error(`report.json 缺少 preview 段: ${dir}`);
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
    scope: planFile.meta.scope,
    preview,
    golden,
    upstreamErrors,
    silhouette: recipe?.silhouette,
  });

  const checkSlice = {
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
  };

  const data = {
    verdict: report.verdict,
    checkSlice,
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
