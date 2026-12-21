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
import { parseGlbFile } from "../glb/parse.js";
import { fileSize } from "../io.js";
import { type ActionResult, type ActionIssue, success } from "./types.js";
import { type BakeItemParams, itemDigest, recipeDigest, runBakeItem } from "./item.js";
import type { SurfaceLayerDecl } from "../recipe/budget.js";
import { readReport, writeReport, type ItemReport } from "./report.js";
import { assetClassOf, itemWorkDir } from "./layout.js";
import { assertOutputPath } from "./boundary.js";
import { ContentAddressedStore, type DdcStats } from "../cache/ddc.js";

interface BatchItemDecl {
  name?: string;
  recipe: string;
  baseline?: string;
}

interface BatchManifest {
  schema?: string;
  /** 逐条声明（v1）：name 可省，省则取配方文件名。 */
  items?: BatchItemDecl[];
  /** 简写（v2）：只写相对 recipeRoot 的子路径，名字一律取文件名。 */
  list?: string[];
  /** 简写（v2）的统一路径前缀，相对清单所在目录。 */
  recipeRoot?: string;
  jobs?: number;
  modelsDir?: string;
  continueOnFail?: boolean;
  /** 整批统一的表面层口径（fuse / 折痕 / AO / 焊接）；缺省全关。参数级 surface 优先。 */
  surface?: SurfaceLayerDecl;
}

type ItemManifest = ItemReport;

export interface BatchParams {
  readonly manifestPath: string;
  readonly outDir: string;
  readonly jobs?: number;
  readonly modelsDir?: string;
  /** 参数级表面层口径：同一条目列表可跑多套口径，覆盖清单里的 surface。 */
  readonly surface?: SurfaceLayerDecl;
  /** 内容寻址产物缓存（DDC）根目录；缺省 `<outDir>/.ddc`。 */
  readonly cacheDir?: string;
}

interface ItemOutcome {
  name: string;
  /** built = 本次真跑了烘焙（含 DDC 还原命中，此时 cacheHit = true）；unchanged = 配方摘要未变直接复用。 */
  status: "built" | "unchanged" | "failed";
  verdict?: string;
  glbSha256?: string;
  triangleCount?: number;
  fileBytes?: number;
  /** true = 本次没有重跑烘焙，产物由 DDC 还原（增量命中）。 */
  cacheHit?: boolean;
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
  const hasItems = Array.isArray(manifest.items) && manifest.items.length > 0;
  const hasList = Array.isArray(manifest.list) && manifest.list.length > 0;
  if (!hasItems && !hasList) {
    throw new Error(`manifest 既没有 items 也没有 list: ${manifestPath}`);
  }

  const baseDir = dirname(manifestPath);
  const outDir = resolve(params.outDir);
  // 清单里的 modelsDir 相对**配方所在目录**（与 item.recipe 同一基准），不能按 outDir 解析。
  const modelsDir = params.modelsDir
    ? resolve(params.modelsDir)
    : manifest.modelsDir
      ? resolve(baseDir, manifest.modelsDir)
      : join(outDir, "models");
  // modelsDir 是清单唯一能指到「源码树里」的出口：outDir 合法（比如 BuildOutput\library-bake）
  // 而 modelsDir 写成 "." 时，模型会静默铺进清单所在的 recipes\，整批仍然全 success。
  // 边界判在这里：解析之后、动手之前。
  assertOutputPath(outDir, "outDir");
  assertOutputPath(modelsDir, "modelsDir");
  const jobs = Math.max(1, Math.min(params.jobs ?? manifest.jobs ?? 4, availableParallelism(), 16));

  const cliPath = process.argv[1] ?? "";
  const useSubprocess = cliPath.endsWith("cli.js") && exists(cliPath);

  // v2 简写解析：recipeRoot 是统一前缀，list 只写相对子路径，名字一律取文件名——
  // 1043 条清单里的 {name, recipe} 对象有大半是重复前缀与重复字符串。
  const recipeRootDir = manifest.recipeRoot ? resolve(baseDir, manifest.recipeRoot) : baseDir;
  const declarations: { recipe: string; recipePath: string; name: string; baseline?: string }[] = hasList
    ? (manifest.list ?? []).map((rel) => {
        const recipePath = resolve(recipeRootDir, rel);
        return { recipe: rel, recipePath, name: defaultName(recipePath) };
      })
    : (manifest.items ?? []).map((item) => {
        const recipePath = resolve(baseDir, item.recipe);
        const name = item.name ?? defaultName(recipePath);
        return { ...item, recipePath, name };
      });

  // 表面层口径：参数级优先（同一份条目列表可跑 plain / 折痕 / AO 多套口径），清单级保留兼容。
  const surface = params.surface ?? manifest.surface;

  // 内容寻址产物缓存：键 = f(配方源摘要, 表面层参数, builderVersion)，与运行时 LOD 链同算法同版本表。
  const cacheDir = resolve(params.cacheDir ?? join(outDir, ".ddc"));
  assertOutputPath(cacheDir, "cacheDir");
  const ddc = new ContentAddressedStore({ root: cacheDir, kind: "bake" });
  const ddcParams = { surface: surface ?? null };

  const outcomes: ItemOutcome[] = [];
  type PendingDecl = (typeof declarations)[number] & { ddcKey?: string };
  const pending: PendingDecl[] = [];

  // 先排缓存命中（只读、成本极低）。
  for (const decl of declarations) {
    const started = Date.now();
    const workDir = itemWorkDir(outDir, decl.name);
    const digest = itemDigest(decl.recipePath, surface);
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

    // 二级缓存：内容寻址（DDC）。工作目录被清 / 换输出目录 / 清批次产物时，键一致即可还原、不重烘。
    const ddcKey = ddc.keyFor(recipeDigest(decl.recipePath), ddcParams);
    const record = ddc.lookup(ddcKey.key);
    if (record && ddc.restore(ddcKey.key, workDir, { "__model__.glb": join(modelsDir, `${decl.name}.glb`) })) {
      const restored = readItemManifest(workDir);
      if (restored && restored.ok !== false && restored.glbPath && restored.glbSha256) {
        const modelPath = join(modelsDir, `${decl.name}.glb`);
        if (restored.glbPath !== modelPath) writeReport(workDir, { ...restored, glbPath: modelPath });
        outcomes.push({
          name: decl.name,
          status: "built",
          cacheHit: true,
          verdict: restored.verdict,
          glbSha256: restored.glbSha256,
          triangleCount: restored.stats?.["triangleCount"],
          fileBytes: restored.stats?.["fileBytes"],
          durationMs: Date.now() - started,
          errors: [],
          warnings: restored.warnings ?? [],
          workDir,
        });
        continue;
      }
    }
    pending.push({ ...decl, ddcKey: ddcKey.key });
  }

  const runItem = async (decl: PendingDecl): Promise<ItemOutcome> => {
    const started = Date.now();
    const workDir = itemWorkDir(outDir, decl.name);
    const modelPath = join(modelsDir, `${decl.name}.glb`);
    const itemParams: BakeItemParams = {
      recipePath: decl.recipePath,
      workDir,
      modelPath,
      ...(decl.baseline ? { baselineDir: resolve(baseDir, decl.baseline) } : {}),
      ...(surface ? { surface } : {}),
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

    // 成功件写入 DDC（供后续换目录 / 清产物后的增量还原）；写缓存失败不影响本次烘焙结论。
    if (result.status === "success" && decl.ddcKey) {
      try {
        const glbSha256 = typeof result.data["glbSha256"] === "string" ? result.data["glbSha256"] : undefined;
        ddc.storeDirectory(
          decl.ddcKey,
          workDir,
          {
            inputHash: recipeDigest(decl.recipePath),
            paramsHash: ddc.keyFor(recipeDigest(decl.recipePath), ddcParams).paramsHash,
            name: decl.name,
            glbSha256: glbSha256 ?? null,
          },
          exists(modelPath) ? [{ archivePath: "__model__.glb", sourcePath: modelPath }] : [],
        );
      } catch {
        // 缓存写失败降级为「下次重烘」，不把成功件改判失败
      }
    }

    return {
      name: decl.name,
      status: result.status === "success" ? "built" : "failed",
      cacheHit: false,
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
    workDir: itemWorkDir(outDir, decl.name),
  }));

  return finishBatch(outDir, modelsDir, outcomes.concat(results), declarations.length, ddc.stats());
}

/** 资产目录：把「哪个 GLB 能用、多大、什么 footprint/材质」写进一个运行时文件。 */
function buildCatalog(outDir: string, outcomes: readonly ItemOutcome[]): { path: string; hash: string; count: number } {
  const assets: Record<string, unknown>[] = [];
  for (const item of [...outcomes].sort((a, b) => (a.name < b.name ? -1 : a.name > b.name ? 1 : 0))) {
    if (item.status === "failed") continue;
    const report = readReport(item.workDir);
    if (!report?.glbPath || !exists(report.glbPath)) continue;

    const parsed = parseGlbFile(report.glbPath);
    const planMeta = (report.plan as { meta?: { scope?: string; version?: number } } | undefined)?.meta;
    const materials = (parsed.doc.materials ?? []).map((material) => {
      const extras = (material as { extras?: Record<string, unknown> }).extras ?? {};
      const surface = extras["surface"] as { preset?: string; params?: Record<string, unknown> } | undefined;
      // 光学行为声明（optical 维度）进目录摘要，便于按类审计/统计（旧件为 null）。
      const optical = extras["optical"] ?? null;
      return {
        name: material.name ?? "",
        surface: surface?.preset ?? null,
        params: surface?.params ?? null,
        ...(optical ? { optical } : {}),
        baseColor: material.pbrMetallicRoughness?.baseColorFactor ?? null,
        metallic: material.pbrMetallicRoughness?.metallicFactor ?? 1,
        roughness: material.pbrMetallicRoughness?.roughnessFactor ?? 1,
      };
    });

    const cls = assetClassOf(outDir, item.name);

    assets.push({
      id: item.name,
      url: `models/${basename(report.glbPath)}`,
      glb: basename(report.glbPath),
      ...(cls
        ? { category: `${cls.domain}/${cls.subtype}`, domain: cls.domain, subtype: cls.subtype }
        : { category: null, domain: null, subtype: null }),
      scope: planMeta?.scope ?? null,
      version: planMeta?.version ?? null,
      recipeHash: report.recipeHash ?? null,
      planHash: report.planHash ?? null,
      sha256: report.glbSha256 ?? sha256Hex(readBytes(report.glbPath)),
      bytes: fileSize(report.glbPath),
      stats: report.stats ?? null,
      footprint: parsed.footprint,
      colliders: parsed.colliders.length,
      materials,
    });
  }

  const catalog = { schema: "scene-catalog/v1.1", assets };
  const text = JSON.stringify(catalog, null, 2);
  const path = join(outDir, "catalog.json");
  writeJsonAtomic(path, catalog);
  return { path, hash: sha256Hex(text), count: assets.length };
}

function finishBatch(
  outDir: string,
  modelsDir: string,
  outcomes: readonly ItemOutcome[],
  declared: number,
  ddcStats: DdcStats,
): ActionResult {
  const built = outcomes.filter((item) => item.status === "built").length;
  const unchanged = outcomes.filter((item) => item.status === "unchanged").length;
  const failed = outcomes.filter((item) => item.status === "failed").length;
  const attempts = ddcStats.hits + ddcStats.misses;
  const cache = {
    hits: ddcStats.hits,
    misses: ddcStats.misses,
    stores: ddcStats.stores,
    entries: ddcStats.entries,
    hitRate: attempts === 0 ? 0 : ddcStats.hits / attempts,
  };

  const catalog = buildCatalog(outDir, outcomes);

  const reportPath = join(outDir, "batchReport.json");
  writeJsonAtomic(reportPath, {
    schema: "scene-batch-report/v1",
    declared,
    built,
    unchanged,
    failed,
    cache,
    modelsDir,
    catalogPath: catalog.path,
    catalogHash: catalog.hash,
    catalogAssets: catalog.count,
    items: outcomes.map((item) => ({
      name: item.name,
      status: item.status,
      ...(item.cacheHit !== undefined ? { cacheHit: item.cacheHit } : {}),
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
    catalogPath: catalog.path,
    catalogHash: catalog.hash,
    declared,
    built,
    unchanged,
    failed,
    cache,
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
