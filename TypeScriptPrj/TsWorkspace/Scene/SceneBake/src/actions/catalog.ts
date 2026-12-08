/** 动作：catalog —— 扫描工作区，产出可被 Agent 浏览的资产目录（幂等 upsert）。 */

import { join, resolve } from "node:path";
import { exists, readJson, writeJsonAtomic } from "../io.js";
import { readdirSync, statSync } from "node:fs";
import { reportPath, type ItemReport } from "./report.js";
import { assertOutputPath } from "./boundary.js";
import { type ActionResult, success } from "./types.js";

export interface CatalogEntry {
  name: string;
  glbFile: string;
  glbPath: string;
  glbSha256: string;
  planHash: string;
  triangleCount: number;
  fileBytes: number;
  verdict: string;
  previewHash: string | null;
  coverage: number[] | null;
}

interface BuildSlice {
  name?: string;
  glbPath?: string;
  glbSha256?: string;
  planHash?: string;
  stats?: { triangleCount?: number };
  fileBytes?: number;
}

interface CheckSlice {
  verdict?: string;
  preview?: { coverage: number }[];
}

interface PreviewSlice {
  previewHash?: string;
  viewsStats?: { coverage: number }[];
}

export interface CatalogParams {
  readonly rootDir: string;
  readonly outPath: string;
}

function scanEntry(workDir: string): CatalogEntry | null {
  const reportFile = reportPath(workDir);
  if (!exists(reportFile)) return null;
  const report = readJson<ItemReport>(reportFile);
  const build = (report?.build ?? {}) as BuildSlice;
  if (!build.name || !build.glbPath) return null;

  let verdict = "unknown";
  let coverage: number[] | null = null;
  const check = (report?.check ?? {}) as CheckSlice;
  if (check.verdict) verdict = check.verdict;
  if (check.preview) coverage = check.preview.map((item) => item.coverage);

  let previewHash: string | null = report?.previewHash ?? null;
  const preview = (report?.preview ?? {}) as PreviewSlice;
  if (!previewHash && preview.previewHash) previewHash = preview.previewHash;
  if (!coverage && preview.viewsStats) coverage = preview.viewsStats.map((item) => item.coverage);

  return {
    name: build.name,
    glbFile: build.glbPath.split(/[\\/]/).pop() ?? `${build.name}.glb`,
    glbPath: resolve(build.glbPath),
    glbSha256: build.glbSha256 ?? "",
    planHash: build.planHash ?? report?.planHash ?? "",
    triangleCount: build.stats?.triangleCount ?? report?.stats?.["triangleCount"] ?? 0,
    fileBytes: build.fileBytes ?? report?.stats?.["fileBytes"] ?? 0,
    verdict,
    previewHash,
    coverage,
  };
}

/**
 * 收集工作区里所有「单件目录」。
 *
 * work 目录按语义分类分两级桶（work/<domain>/<subtype>/<id>），所以不能只扫一层；
 * 判据是目录里有没有 report.json——有就是单件目录，不再往下钻。
 */
function collectItemDirs(rootDir: string): string[] {
  const dirs: string[] = [];
  for (const name of readdirSync(rootDir)) {
    const candidate = join(rootDir, name);
    if (!statSync(candidate).isDirectory()) continue;
    if (exists(reportPath(candidate))) {
      dirs.push(candidate);
      continue;
    }
    dirs.push(...collectItemDirs(candidate));
  }
  return dirs;
}

export function runCatalog(params: CatalogParams): ActionResult {
  if (!params.rootDir) throw new Error("catalog 需要 rootDir");
  if (!params.outPath) throw new Error("catalog 需要 outPath");

  const rootDir = resolve(params.rootDir);
  const entries: CatalogEntry[] = [];

  if (exists(rootDir)) {
    for (const candidate of collectItemDirs(rootDir)) {
      const entry = scanEntry(candidate);
      if (entry) entries.push(entry);
    }
  }

  entries.sort((a, b) => (a.name < b.name ? -1 : a.name > b.name ? 1 : 0));

  const outPath = resolve(params.outPath);
  assertOutputPath(outPath, "outPath");
  writeJsonAtomic(outPath, {
    schema: "scene-catalog/v1",
    generatedBy: "SceneBake/0.1.0",
    count: entries.length,
    entries,
  });

  return success(`目录已更新：${entries.length} 件`, {
    catalogPath: outPath,
    entryCount: entries.length,
    names: entries.map((entry) => entry.name),
  });
}

/** 供 batch 复用：只 upsert 已知条目，不扫全盘。 */
export function upsertCatalog(outPath: string, incoming: readonly CatalogEntry[]): number {
  const existing: CatalogEntry[] = exists(outPath)
    ? (readJson<{ entries?: CatalogEntry[] }>(outPath).entries ?? [])
    : [];

  const byName = new Map<string, CatalogEntry>();
  for (const entry of existing) byName.set(entry.name, entry);
  for (const entry of incoming) byName.set(entry.name, entry);

  const entries = [...byName.values()].sort((a, b) => (a.name < b.name ? -1 : a.name > b.name ? 1 : 0));
  writeJsonAtomic(outPath, {
    schema: "scene-catalog/v1",
    generatedBy: "SceneBake/0.1.0",
    count: entries.length,
    entries,
  });
  return entries.length;
}
