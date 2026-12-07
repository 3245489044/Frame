/**
 * 动作：bake-item —— 单件完整闭环（plan → bake → preview → check），
 * 写 _manifest.json 作为「这件事做完了没有」的唯一凭据。
 *
 * batch 通过子进程调用它实现隔离：一件崩了不影响整批。
 */

import { join, resolve } from "node:path";
import { readText, writeJsonAtomic } from "../io.js";
import { sha256Hex } from "../hash.js";
import { loadRecipe } from "../recipe/load.js";
import { runBake } from "./bake.js";
import { runCheck } from "./check.js";
import { runPlan } from "./plan.js";
import { runPreview } from "./preview.js";
import type { ActionResult } from "./types.js";

export interface BakeItemParams {
  readonly recipePath: string;
  readonly workDir: string;
  readonly modelPath?: string;
  readonly baselineDir?: string;
}

export function recipeDigest(recipePath: string): string {
  const bytes = readText(resolve(recipePath));
  return sha256Hex(`scene-bake/0.1.0::${bytes}`);
}

export function runBakeItem(params: BakeItemParams): ActionResult {
  const workDir = resolve(params.workDir);
  const digest = recipeDigest(params.recipePath);

  const plan = runPlan({ recipePath: params.recipePath, outDir: workDir });
  if (plan.status === "failure") {
    writeJsonAtomic(join(workDir, "_manifest.json"), {
      schema: "scene-item-manifest/v1",
      digest,
      stage: "plan",
      ok: false,
      errors: plan.errors,
    });
    return plan;
  }

  const bake = runBake({ recipePath: params.recipePath, outDir: workDir, modelPath: params.modelPath });
  if (bake.status === "failure") {
    writeJsonAtomic(join(workDir, "_manifest.json"), {
      schema: "scene-item-manifest/v1",
      digest,
      stage: "bake",
      ok: false,
      errors: bake.errors,
    });
    return bake;
  }

  // 预览的尺寸/视图/间距属于配方判据的一部分（budget.preview），必须转发给渲染，
  // 否则配方写了 views 也只会渲染默认 iso/front/top，且 check 的基线比对会与实拍视图错位。
  const previewBudget = loadRecipe(params.recipePath).budget.preview;
  const preview = runPreview({
    glbPath: String(bake.data["glbPath"]),
    outDir: workDir,
    size: previewBudget.size,
    views: [...previewBudget.views],
    gutter: previewBudget.gutter,
  });
  if (preview.status === "failure") {
    writeJsonAtomic(join(workDir, "_manifest.json"), {
      schema: "scene-item-manifest/v1",
      digest,
      stage: "preview",
      ok: false,
      errors: preview.errors,
    });
    return preview;
  }

  const check = runCheck({
    planPath: String(plan.data["planPath"]),
    glbPath: String(bake.data["glbPath"]),
    outDir: workDir,
    recipePath: params.recipePath,
    previewDir: workDir,
    ...(params.baselineDir ? { baselineDir: params.baselineDir } : {}),
  });

  writeJsonAtomic(join(workDir, "_manifest.json"), {
    schema: "scene-item-manifest/v1",
    digest,
    name: bake.data["name"],
    stage: "done",
    ok: check.status === "success",
    recipePath: resolve(params.recipePath),
    recipeHash: plan.data["recipeHash"],
    planHash: plan.data["planHash"],
    glbPath: bake.data["glbPath"],
    glbSha256: bake.data["glbSha256"],
    previewHash: preview.data["previewHash"],
    verdict: check.data["verdict"],
    stats: {
      triangleCount: bake.data["triCount"],
      meshCount: bake.data["meshCount"],
      nodeCount: bake.data["nodeCount"],
      anchorCount: bake.data["anchorCount"],
      textureSizeMax: bake.data["textureSizeMax"],
      fileBytes: bake.data["fileBytes"],
    },
    errors: check.errors,
    warnings: check.warnings,
  });

  return {
    status: check.status,
    message: `${bake.data["name"]}: ${String(check.message)}`,
    data: {
      ...bake.data,
      ...preview.data,
      verdict: check.data["verdict"],
      digest,
      workDir,
      reportPath: check.data["reportPath"],
    },
    errors: check.errors,
    warnings: [...bake.warnings, ...preview.warnings, ...check.warnings],
  };
}
