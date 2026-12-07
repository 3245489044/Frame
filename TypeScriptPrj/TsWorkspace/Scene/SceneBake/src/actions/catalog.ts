/** 动作：catalog —— 扫描工作区，产出可被 Agent 浏览的资产目录（幂等 upsert）。 */

import { join, resolve } from "node:path";
import { exists, readJson, writeJsonAtomic } from "../io.js";
import { readdirSync, statSync } from "node:fs";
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

interface BuildFile {
  name: string;
  glbPath: string;
  glbSha256: string;
  planHash: string;
  stats?: { triangleCount?: number };
  fileBytes?: number;
}

interface CheckFile {
  verdict?: string;
  preview?: { coverage: number }[];
}

interface PreviewFile {
  previewHash?: string;
  viewsStats?: { coverage: number }[];
}

export interface CatalogParams {
  readonly rootDir: string;
  readonly outPath: string;
}

function scanEntry(workDir: string): CatalogEntry | null {
  const buildFile = join(workDir, "build.json");
  if (!exists(buildFile)) return null;
  const build = readJson<BuildFile>(buildFile);
  if (!build.name || !build.glbPath) return null;

  let verdict = "unknown";
  let coverage: number[] | null = null;
  const checkFile = join(workDir, "check.json");
  if (exists(checkFile)) {
    const check = readJson<CheckFile>(checkFile);
    verdict = check.verdict ?? "unknown";
    if (check.preview) coverage = check.preview.map((item) => item.coverage);
  }

  let previewHash: string | null = null;
  const previewFile = join(workDir, "preview.json");
  if (exists(previewFile)) {
    const preview = readJson<PreviewFile>(previewFile);
    previewHash = preview.previewHash ?? null;
    if (!coverage && preview.viewsStats) coverage = preview.viewsStats.map((item) => item.coverage);
  }

  return {
    name: build.name,
    glbFile: build.glbPath.split(/[\\/]/).pop() ?? `${build.name}.glb`,
    glbPath: resolve(build.glbPath),
    glbSha256: build.glbSha256,
    planHash: build.planHash,
    triangleCount: build.stats?.triangleCount ?? 0,
    fileBytes: build.fileBytes ?? 0,
    verdict,
    previewHash,
    coverage,
  };
}

export function runCatalog(params: CatalogParams): ActionResult {
  if (!params.rootDir) throw new Error("catalog 需要 rootDir");
  if (!params.outPath) throw new Error("catalog 需要 outPath");

  const rootDir = resolve(params.rootDir);
  const entries: CatalogEntry[] = [];

  if (exists(rootDir)) {
    for (const name of readdirSync(rootDir)) {
      const candidate = join(rootDir, name);
      if (!statSync(candidate).isDirectory()) continue;
      const entry = scanEntry(candidate);
      if (entry) entries.push(entry);
    }
  }

  entries.sort((a, b) => (a.name < b.name ? -1 : a.name > b.name ? 1 : 0));

  const outPath = resolve(params.outPath);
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
