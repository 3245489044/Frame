/**
 * 动作：batch —— 批量出量。两件事决定它能不能扛住：
 * ① 逐件隔离（子进程），一件崩了不影响整批；② 内容摘要缓存（配方文件字节 + 版本），
 * 没变的件不重跑，直接从缓存发布。
 */

import { basename, dirname, extname, join, resolve } from "node:path";
import { spawn } from "node:child_process";
import { availableParallelism, tmpdir } from "node:os";
import { removeIfExists, exists, publishFile, readBytes, readJson, writeJsonAtomic } from "../io.js";
import { sha256Hex } from "../hash.js";
import { type ActionResult, type ActionIssue, success } from "./types.js";
import { type BakeItemParams, recipeDigest, runBakeItem } from "./item.js";
import { readReport, type ItemReport } from "./report.js";

interface BatchItemDecl {
  name?: string;
  recipe: string;
  baseline?: string;
}

interface BatchManifest {
  schema?: string;
  items: BatchItemDecl[];
  jobs?: number;
  modelsDir?: string;
  continueOnFail?: boolean;
}

type ItemManifest = ItemReport;

export interface BatchParams {
  readonly manifestPath: string;
  readonly outDir: string;
  readonly jobs?: number;
  readonly modelsDir?: string;
}

interface ItemOutcome {
  name: string;
  status: "built" | "unchanged" | "failed";
  verdict?: string;
  glbSha256?: string;
  triangleCount?: number;
  fileBytes?: number;
  durationMs: number;
  errors: ActionIssue[];
  warnings: ActionIssue[];
  workDir: string;
}

function readItemManifest(workDir: string): ItemManifest | null {
  return readReport(workDir);
}

function defaultName(recipePath: string): string {
  return basename(recipePath, extname(recipePath));
}

function runOneWithProcess(
  cliPath: string,
  params: BakeItemParams,
  workDir: string,
): Promise<{ result: ActionResult | null; message: string }> {
  // 隔离信封走系统临时目录（按 workDir + 条目名兜底命名），不留在交付的 work 目录里，
  // 保证工作目录里的 JSON 凭据只有一份聚合报告 report.json。
  const stamp = `${process.pid}-${basename(workDir)}`;
  const paramsPath = join(tmpdir(), `_scene-item-${stamp}-params.json`);
  const resultPath = join(tmpdir(), `_scene-item-${stamp}-result.json`);
  writeJsonAtomic(paramsPath, params);

  return new Promise((resolvePromise) => {
    const child = spawn(process.execPath, [cliPath, "bake-item", "--in", paramsPath, "--out", resultPath], {
      stdio: "pipe",
    });
    let stderr = "";
    child.stderr?.on("data", (chunk: unknown) => {
      stderr += String(chunk);
    });
    child.on("error", (error: Error) => {
      removeIfExists(paramsPath);
      removeIfExists(resultPath);
      resolvePromise({ result: null, message: `子进程启动失败: ${error.message}` });
    });
    child.on("exit", (code: number | null) => {
      let result: ActionResult | null = null;
      if (exists(resultPath)) {
        try {
          result = readJson<ActionResult>(resultPath);
        } catch {
          result = null;
        }
      }
      removeIfExists(paramsPath);
      removeIfExists(resultPath);
      resolvePromise({
        result,
        message: result ? result.message : stderr.trim().slice(-400) || `子进程退出码 ${String(code)}`,
      });
    });
  });
}

function runPool<TIn, TOut>(
  items: readonly TIn[],
  jobs: number,
  worker: (item: TIn) => Promise<TOut>,
  onError: (item: TIn, error: unknown) => TOut,
): Promise<TOut[]> {
  const queue = [...items];
  const results: TOut[] = [];
  let active = 0;

  return new Promise((resolvePromise) => {
    if (queue.length === 0) {
      resolvePromise(results);
      return;
    }
    const pump = (): void => {
      while (active < jobs && queue.length > 0) {
        const item = queue.shift() as TIn;
        active++;
        worker(item)
          .then((value) => results.push(value))
          .catch((error: unknown) => results.push(onError(item, error)))
          .finally(() => {
            active--;
            if (queue.length === 0 && active === 0) resolvePromise(results);
            else pump();
          });
      }
    };
    pump();
  });
}

export async function runBatch(params: BatchParams): Promise<ActionResult> {
  if (!params.manifestPath) throw new Error("batch 需要 manifestPath");
  if (!params.outDir) throw new Error("batch 需要 outDir");

  const manifestPath = resolve(params.manifestPath);
  const manifest = readJson<BatchManifest>(manifestPath);
  if (!Array.isArray(manifest.items) || manifest.items.length === 0) {
    throw new Error(`manifest 没有 items: ${manifestPath}`);
  }

  const baseDir = dirname(manifestPath);
  const outDir = resolve(params.outDir);
  // 清单里的 modelsDir 相对**配方所在目录**（与 item.recipe 同一基准），不能按 outDir 解析。
  const modelsDir = params.modelsDir
    ? resolve(params.modelsDir)
    : manifest.modelsDir
      ? resolve(baseDir, manifest.modelsDir)
      : join(outDir, "models");
  const jobs = Math.max(1, Math.min(params.jobs ?? manifest.jobs ?? 4, availableParallelism(), 16));

  const cliPath = process.argv[1] ?? "";
  const useSubprocess = cliPath.endsWith("cli.js") && exists(cliPath);

  const declarations = manifest.items.map((item) => {
    const recipePath = resolve(baseDir, item.recipe);
    const name = item.name ?? defaultName(recipePath);
    return { ...item, recipePath, name };
  });

  const outcomes: ItemOutcome[] = [];
  const pending: typeof declarations = [];

  // 先排缓存命中（只读、成本极低）。
  for (const decl of declarations) {
    const started = Date.now();
    const workDir = join(outDir, "work", decl.name);
    const digest = recipeDigest(decl.recipePath);
    const previous = readItemManifest(workDir);
    if (previous && previous.digest === digest && previous.ok !== false && previous.glbPath && exists(previous.glbPath)) {
      const target = join(modelsDir, `${decl.name}.glb`);
      if (!exists(target) || sha256Hex(readBytes(target)) !== previous.glbSha256) {
        publishFile(previous.glbPath, target);
      }
      outcomes.push({
        name: decl.name,
        status: "unchanged",
        verdict: previous.verdict,
        glbSha256: previous.glbSha256,
        triangleCount: previous.stats?.["triangleCount"],
        fileBytes: previous.stats?.["fileBytes"],
        durationMs: Date.now() - started,
        errors: [],
        warnings: previous.warnings ?? [],
        workDir,
      });
      continue;
    }
    pending.push(decl);
  }

  const runItem = async (decl: (typeof declarations)[number]): Promise<ItemOutcome> => {
    const started = Date.now();
    const workDir = join(outDir, "work", decl.name);
    const modelPath = join(modelsDir, `${decl.name}.glb`);
    const itemParams: BakeItemParams = {
      recipePath: decl.recipePath,
      workDir,
      modelPath,
      ...(decl.baseline ? { baselineDir: resolve(baseDir, decl.baseline) } : {}),
    };

    let result: ActionResult | null = null;
    let message = "";

    if (useSubprocess) {
      const outcome = await runOneWithProcess(cliPath, itemParams, workDir);
      result = outcome.result;
      message = outcome.message;
    } else {
      try {
        result = runBakeItem(itemParams);
        message = result.message;
      } catch (error) {
        message = error instanceof Error ? error.message : String(error);
      }
    }

    if (!result) {
      return {
        name: decl.name,
        status: "failed",
        durationMs: Date.now() - started,
        errors: [{ code: "batch/item-crashed", message }],
        warnings: [],
        workDir,
      };
    }

    return {
      name: decl.name,
      status: result.status === "success" ? "built" : "failed",
      verdict: typeof result.data["verdict"] === "string" ? result.data["verdict"] : undefined,
      glbSha256: typeof result.data["glbSha256"] === "string" ? result.data["glbSha256"] : undefined,
      triangleCount: typeof result.data["triCount"] === "number" ? result.data["triCount"] : undefined,
      fileBytes: typeof result.data["fileBytes"] === "number" ? result.data["fileBytes"] : undefined,
      durationMs: Date.now() - started,
      errors: result.errors,
      warnings: result.warnings,
      workDir,
    };
  };

  const results = await runPool(pending, jobs, runItem, (decl, error) => ({
    name: decl.name,
    status: "failed" as const,
    durationMs: 0,
    errors: [{ code: "batch/worker-error", message: String(error) }],
    warnings: [],
    workDir: join(outDir, "work", decl.name),
  }));

  return finishBatch(outDir, modelsDir, outcomes.concat(results), declarations.length);
}

function finishBatch(
  outDir: string,
  modelsDir: string,
  outcomes: readonly ItemOutcome[],
  declared: number,
): ActionResult {
  const built = outcomes.filter((item) => item.status === "built").length;
  const unchanged = outcomes.filter((item) => item.status === "unchanged").length;
  const failed = outcomes.filter((item) => item.status === "failed").length;

  const reportPath = join(outDir, "batchReport.json");
  writeJsonAtomic(reportPath, {
    schema: "scene-batch-report/v1",
    declared,
    built,
    unchanged,
    failed,
    modelsDir,
    items: outcomes.map((item) => ({
      name: item.name,
      status: item.status,
      verdict: item.verdict ?? null,
      glbSha256: item.glbSha256 ?? null,
      triangleCount: item.triangleCount ?? null,
      fileBytes: item.fileBytes ?? null,
      durationMs: item.durationMs,
      workDir: item.workDir,
      errors: item.errors,
      warnings: item.warnings,
    })),
  });

  const data = {
    reportPath,
    declared,
    built,
    unchanged,
    failed,
    modelsDir,
  };

  if (failed > 0) {
    const errors = outcomes
      .filter((item) => item.status === "failed")
      .flatMap((item) => item.errors.map((error) => ({ ...error, detail: { name: item.name } })));
    return {
      status: "failure",
      message: `批量完成但 ${failed} 件失败（built=${built} unchanged=${unchanged}）`,
      data,
      errors,
      warnings: [],
    };
  }

  return success(`批量完成：${built} 件构建 / ${unchanged} 件未变 / 0 件失败`, data);
}
