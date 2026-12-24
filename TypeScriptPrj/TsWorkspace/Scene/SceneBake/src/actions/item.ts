/**
 * 动作：bake-item —— 单件完整闭环（plan → bake → preview → check），
 * 把各阶段切片聚合进同一份 report.json 作为「这件事做完了没有」的唯一凭据。
 *
 * batch 通过子进程调用它实现隔离：一件崩了不影响整批。
 */

import { resolve, dirname, join } from "node:path";
import { readdirSync, statSync } from "node:fs";
import { readText, writeJsonAtomic } from "../io.js";
import { sha256Hex } from "../hash.js";
import { attachLodPreview, type LodDescriptor } from "../compose/lod.js";
import { buildLodChainArtifact } from "../compose/lodChainArtifact.js";
import { loadRecipe } from "../recipe/load.js";
import { runBake, type BuildSlice } from "./bake.js";
import { runCheck } from "./check.js";
import { runPlan } from "./plan.js";
import { runPreview, type PreviewSlice } from "./preview.js";
import { writeReport, reportPath, type ItemReport, type ItemReportXref } from "./report.js";
import { assertOutputPath } from "./boundary.js";
import type { ActionResult, ActionIssue } from "./types.js";
import type { PlanFile } from "../pipeline/solve.js";
import type { SurfaceLayerDecl } from "../recipe/budget.js";

export interface BakeItemParams {
  readonly recipePath: string;
  readonly workDir: string;
  readonly modelPath?: string;
  readonly baselineDir?: string;
  /** 表面层覆盖（批量试跑用）：让同一份配方能产出「开 AO / 关 AO」两套字节。 */
  readonly surface?: SurfaceLayerDecl;
}

/** 配方源字节：把 base 链一起算进摘要，模板改动必须让所有引用它的缓存失效。 */
function recipeSource(path: string, seen = new Set<string>()): string {
  if (seen.has(path)) return "";
  seen.add(path);
  const bytes = readText(path);
  let base: unknown;
  let pal: unknown;
  try {
    const parsed = JSON.parse(bytes) as Record<string, unknown>;
    base = parsed["base"];
    pal = parsed["pal"];
  } catch {
    base = undefined;
    pal = undefined;
  }
  const deps: string[] = [];
  if (typeof base === "string" && base.length > 0) {
    deps.push(`@base:${resolve(dirname(path), base)}:${recipeSource(resolve(dirname(path), base), seen)}`);
  }
  if (typeof pal === "string" && pal.length > 0) {
    deps.push(`@pal:${readText(resolve(dirname(path), pal))}`);
  }
  return deps.length > 0 ? `${bytes}\n${deps.join("\n")}` : bytes;
}

/**
 * 框架指纹：build 目录里所有 .js 的最新 mtime + 总字节数 + 文件数。
 * 摘要必须同时含「配方字节」和「框架实现」——否则改了烘焙代码、配方没动，
 * batch 会把旧 GLB 和旧 verdict 当成未变件直接复用（实测：改完 lathe 收口后仍是
 * `0 件构建 / 6 件未变`，warnings 全是上一次的）。
 */
let frameworkStamp: string | null = null;
function frameworkStampOf(): string {
  if (frameworkStamp !== null) return frameworkStamp;
  const entry = process.argv[1];
  const root = entry && entry.endsWith(".js") ? dirname(resolve(entry)) : "";
  let latest = 0;
  let total = 0;
  let count = 0;
  const walk = (dir: string): void => {
    let names: string[];
    try {
      names = readdirSync(dir);
    } catch {
      return;
    }
    for (const name of names) {
      const p = join(dir, name);
      let st;
      try {
        st = statSync(p);
      } catch {
        continue;
      }
      if (st.isDirectory()) walk(p);
      else if (name.endsWith(".js")) {
        count += 1;
        total += st.size;
        if (st.mtimeMs > latest) latest = st.mtimeMs;
      }
    }
  };
  if (root) walk(root);
  frameworkStamp = `${count}:${total}:${Math.round(latest)}`;
  return frameworkStamp;
}

export function recipeDigest(recipePath: string): string {
  const bytes = recipeSource(resolve(recipePath));
  // 0.5.2：圆角盒 UV 改为"逐片正投影 + 按片自身尺度归一"（面/棱/角各一套跨度），
  //        修掉 check/uv-degenerate：45 ft 长箱上的 5 mm 圆角按盒长归一后 UV 面积会掉到 1e-9。
  // 0.5.1：圆角盒换成真 Minkowski 内核（6 面 + 12 棱条 + 8 角块），bevelSegments 从此真的生效、
  //        默认 2；同一份配方重烘出来的顶点/三角与 0.5.0 不同，摘要必须跟着换。
  // 0.5.0：紧凑 parts 支持阵列行（line / grid / series / ring / helix），序号按节点而非行递增。
  // 0.4.3：pal 材质表 / locs / anchors / cols 进入缓存摘要；yaw 明确绕 Y 轴。
  // 0.4.2：base 模板参与缓存摘要；0.4.1：base 链 / 旋转代号修正。
  // 0.4.0：紧凑 parts / 材质表 / 预算数组。
  // 0.3.0：配方可写 vars / repeat / matrix 公式，产物不再依赖手抄坐标。
  return sha256Hex(`scene-bake/0.5.2-contract::${frameworkStampOf()}::${bytes}`);
}

/**
 * 单件缓存摘要 = 配方源摘要 + 表面层口径。
 *
 * 表面层不是配方的一部分（批次级覆盖），但会改字节：不并入摘要就会出现
 * 「同一份配方、开了 AO 却命中未开 AO 的缓存」这种静默错误。
 */
export function itemDigest(recipePath: string, surface?: SurfaceLayerDecl): string {
  const base = recipeDigest(recipePath);
  if (!surface) return base;
  return `${base}|surface:${sha256Hex(JSON.stringify(surface)).slice(0, 12)}`;
}

/** 从 ActionResult.data 取一个字段，缺失返回 undefined。 */
function pick(data: Record<string, unknown>, key: string): unknown {
  return data[key];
}

/** B1-3：取计划环节产出的 xref 段（无 xref 的配方返回 undefined）。 */
function pickXref(data: Record<string, unknown>): ItemReportXref | undefined {
  const raw = data["xref"];
  if (!raw || typeof raw !== "object" || Array.isArray(raw)) return undefined;
  const candidate = raw as ItemReportXref;
  return Array.isArray(candidate.entries) ? candidate : undefined;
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
  xref?: ItemReportXref;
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
    ...(accum.xref ? { xref: accum.xref } : {}),
  };
  writeReport(workDir, report);
}

export function runBakeItem(params: BakeItemParams): ActionResult {
  const workDir = resolve(params.workDir);
  assertOutputPath(workDir, "workDir");
  assertOutputPath(params.modelPath, "modelPath");
  const digest = itemDigest(params.recipePath, params.surface);
  const accum: ReportAccum = {
    digest,
    recipePath: resolve(params.recipePath),
    errors: [],
    warnings: [],
  };

  const plan = runPlan({ recipePath: params.recipePath, outDir: workDir, surfaceOverride: params.surface });
  if (plan.status === "failure") {
    accum.errors = plan.errors;
    accum.warnings = plan.warnings;
    accum.recipeHash = typeof plan.data["recipeHash"] === "string" ? plan.data["recipeHash"] : undefined;
    accum.planHash = typeof plan.data["planHash"] === "string" ? plan.data["planHash"] : undefined;
    accum.planSlice = pick(plan.data, "planSlice");
    accum.xref = pickXref(plan.data);
    flushReport(workDir, accum, "plan", false);
    return plan;
  }

  accum.name = typeof plan.data["name"] === "string" ? plan.data["name"] : undefined;
  accum.recipeHash = typeof plan.data["recipeHash"] === "string" ? plan.data["recipeHash"] : undefined;
  accum.planHash = typeof plan.data["planHash"] === "string" ? plan.data["planHash"] : undefined;
  accum.planSlice = pick(plan.data, "planSlice");
  accum.xref = pickXref(plan.data);
  accum.warnings = plan.warnings;

  const bake = runBake({
    recipePath: params.recipePath,
    outDir: workDir,
    modelPath: params.modelPath,
    surfaceOverride: params.surface,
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
  // 烘焙成功路径的告警同样要进报告：LOD 档位超预算 / 目标未达成 / 图集 UV 回退
  // 都只在 bake 段产生，漏掉这一步等于这些状态从来没被看见过。
  accum.warnings = [...accum.warnings, ...bake.warnings];
  const buildSlice = pick(bake.data, "buildSlice") as BuildSlice | undefined;
  accum.buildSlice = buildSlice;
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
  const previewBudget = loadRecipe(params.recipePath, { surfaceOverride: params.surface }).budget.preview;
  const preview = runPreview({
    glbPath: accum.glbPath,
    outDir: workDir,
    size: previewBudget.size,
    views: [...previewBudget.views],
    gutter: previewBudget.gutter,
    renderer: previewBudget.renderer,
    samples: previewBudget.samples,
    shadows: previewBudget.shadows,
    environmentIntensity: previewBudget.environmentIntensity,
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

  // LOD 源档的预览身份在这里回填：烘焙阶段还不知道 previewHash，预览之后才补上，
  // entryHash 不变（预览是派生物，不改变档位身份）。
  const bakedLod = pick(bake.data, "lod") as LodDescriptor | undefined;
  if (buildSlice && bakedLod && accum.previewHash) {
    accum.buildSlice = {
      ...buildSlice,
      lod: attachLodPreview(bakedLod, accum.previewHash) as unknown as Record<string, unknown>,
    };
  }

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

  // 预烘 LOD 链产物（LodChain/v1 口径，运行时 RuntimeModelSpec.lods[] 直接消费）：
  // 与预览一样是派生物；只在烘焙 + 预览都成功后落盘，失败时不留半截清单。
  let lodChainPath: string | undefined;
  if (bakedLod && accum.glbSha256 && accum.stats) {
    try {
      const lodFiles = pick(bake.data, "lodFiles") as Record<string, string> | undefined;
      const artifact = buildLodChainArtifact({
        asset: accum.name ?? "asset",
        sourceSha256: accum.glbSha256,
        sourceTriangles: Number(accum.stats["triangleCount"] ?? 0),
        lod: bakedLod,
        ...(lodFiles ? { lodFiles } : {}),
      });
      lodChainPath = join(workDir, "lod-chain.json");
      writeJsonAtomic(lodChainPath, artifact);
    } catch {
      lodChainPath = undefined;
    }
  }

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
      ...(lodChainPath ? { lodChainPath } : {}),
    },
    errors: check.errors,
    warnings: accum.warnings,
  };
}
