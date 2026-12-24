/**
 * workspace-tools — 宿主侧代码探索原语覆盖实现：
 *   search_codebase（批量正则搜索）、read_files（读缓存/增量）、
 *   list_dir（目录树）、glob（路径匹配）、read_outline（Markdown/代码大纲）。
 *
 * 所有路径相对 workspaceRoot 解析并做作用域守卫；搜索结果按文件聚合、有界截断，
 * 默认排除构建产物与生成目录。通过 localRuntime.extraTools 注入并关闭内置同名工具。
 */

import * as crypto from "crypto";
import * as fs from "fs";
import * as path from "path";
import { spawn } from "child_process";
import {
  resolveWorkspacePath,
  resolveWorkspaceRoot,
  type ResolvedWorkspacePath,
} from "./workspace-root.js";
import { extractMarkdownSections, extractOutline, isMarkdownPath, matchesGlob } from "./outline.js";
import { resolveEffectiveToolMode } from "./runtime-policy.js";

export { resolveWorkspaceRoot } from "./workspace-root.js";

export interface WorkspaceToolLike {
  name: string;
  description: string;
  inputSchema: Record<string, unknown>;
  execute: (input: unknown) => Promise<unknown>;
}

export interface ToolBudgetStats {
  toolCalls?: number;
  readFiles?: number;
  /** 唯一文件数（新语义；readFiles 保留为兼容别名）。 */
  uniqueFilesRead?: number;
  rangeReads?: number;
  overlapRanges?: number;
  dedupedReads?: number;
  rehydratedReads?: number;
  readTokensServed?: number;
  readBudgetDenied?: number;
  contextEpoch?: number;
  compactions?: number;
  workingSetFiles?: number;
  blockedCalls?: number;
  duplicateReads?: number;
  repeatedSearches?: number;
  searchQueries?: number;
  searchFallbackScans?: number;
  searchCacheHits?: number;
  searchBudgetDenied?: number;
  noProgressCalls?: number;
  listDirCalls?: number;
  globCalls?: number;
  outlineCalls?: number;
  editorCalls?: number;
  bytesWritten?: number;
  pathGuardRejects?: number;
  toolReadsDuplicated?: number;
  /** 有界证据路径（read/search/list/glob/outline），供 Finalize 轮在会话历史丢失时还原依据。 */
  evidencePaths?: string[];
}

export interface WorkspaceToolBudget {
  /** 每任务探索工具调用上限（默认 40，可用 AGENT_TOOL_MAX_TOOL_CALLS 覆盖）。 */
  maxToolCalls?: number;
  /** 旧字段：映射到 maxUniqueFiles（新语义为唯一文件数）。 */
  maxReadFiles?: number;
  /** 每任务唯一文件数上限（默认 30，可用 AGENT_TOOL_MAX_READ_FILES 覆盖）。 */
  maxUniqueFiles?: number;
  /** 行段读取请求上限（默认 60）。 */
  maxRangeReads?: number;
  /** 单文件行段数上限（默认 8）。 */
  maxRangesPerFile?: number;
  /** 压缩后恢复读取次数上限（默认 20）。 */
  maxRehydrateReads?: number;
  /** 实际送入模型的读取内容 token 估算上限（默认 120000）。 */
  maxReadTokens?: number;
  /** 单次读取最多行数（默认 600）。 */
  maxLinesPerRead?: number;
  /** 单次读取最多字符数（默认 120000）。 */
  maxCharsPerRead?: number;
  /** 同 epoch 重复请求软上限（0 = 不限制，默认 0）。 */
  maxDuplicateReads?: number;
  /** 相同文件/范围/摘要模式且 digest 未变、内容仍在当前上下文时省略重复全文（默认 true）。 */
  dedupeReads?: boolean;
  /** 每任务搜索 query 总量上限（默认 80）。 */
  maxSearchQueries?: number;
  /** 每任务 fallback 全仓扫描次数上限（默认 30，0 = 不限制）。 */
  maxSearchFallbackScans?: number;
  /** 单 query 重复命中缓存次数上限（默认 8）。 */
  maxRepeatQueries?: number;
}

export interface ResolvedWorkspaceToolBudget {
  maxToolCalls: number;
  maxReadFiles: number;
  maxUniqueFiles: number;
  maxRangeReads: number;
  maxRangesPerFile: number;
  maxRehydrateReads: number;
  maxReadTokens: number;
  maxLinesPerRead: number;
  maxCharsPerRead: number;
  maxDuplicateReads: number;
  dedupeReads: boolean;
  maxSearchQueries: number;
  maxSearchFallbackScans: number;
  maxRepeatQueries: number;
  legacyMaxReadFilesMapped: boolean;
}

export interface WorkingSetRange {
  startLine: number;
  endLine: number;
  kind: "full" | "summary" | "head" | "slice";
  deliveredEpoch: number;
  contentTokensEstimate: number;
}

export interface WorkingSetEntry {
  path: string;
  digest: string;
  totalLines: number;
  sizeBytes: number;
  ranges: WorkingSetRange[];
  pinned: boolean;
  lastAccessedAt: number;
}

export interface WorkingSetController {
  readonly epoch: number;
  readonly compactionCount: number;
  beginNewEpoch(reason?: string): number;
  entries(): WorkingSetEntry[];
  renderSummary(maxEntries?: number): string;
}

export interface WorkspaceToolOptions {
  /** 工作区根（缺省走环境变量 / cwd 回溯）。 */
  workspaceRoot?: string;
  /** 兼容旧入参：作为 workspaceRoot 的回溯起点。 */
  cwd?: string;
  denied?: ReadonlySet<string>;
  searchTimeoutMs?: number;
  maxResults?: number;
  /**
   * 探索守卫（对象可被 sdk-transport 动态更新）：
   * - explorationBlocked: 预算软阈值 85% 后限制新增大范围探索；
   * - explorationDeadlineAt: 墙钟截止时间（毫秒），到点后为编辑/收尾预留时间；
   * - finalizeRequired: 进入 Finalize 阶段（硬上限/控制信号），工具面关闭，只允许最终答复；
   * - onFinalizeRequired: 首次进入 Finalize 时回调（sdk-transport 据此发起无工具最终答复轮）；
   * - stats: 本次运行工具预算统计（只写观测，供诊断）；
   * - workingSet: 工作集/上下文 epoch 控制器（由本工厂创建并回填）。
   */
  guard?: {
    explorationBlocked?: boolean;
    explorationDeadlineAt?: number;
    armExplorationDeadline?: () => void;
    finalizeRequired?: boolean;
    onFinalizeRequired?: (reason: string) => void;
    stats?: ToolBudgetStats;
    workingSet?: WorkingSetController;
  };
  budget?: WorkspaceToolBudget;
}

const DEFAULT_MAX_TOOL_CALLS = 40;
const DEFAULT_MAX_READ_FILES = 30;
const DEFAULT_MAX_RANGE_READS = 60;
const DEFAULT_MAX_RANGES_PER_FILE = 8;
const DEFAULT_MAX_REHYDRATE_READS = 20;
const DEFAULT_MAX_READ_TOKENS = 120_000;
const DEFAULT_MAX_LINES_PER_READ = 600;
const DEFAULT_MAX_CHARS_PER_READ = 120_000;
const DEFAULT_MAX_SEARCH_QUERIES = 80;
const DEFAULT_MAX_SEARCH_FALLBACK_SCANS = 30;
const DEFAULT_MAX_REPEAT_QUERIES = 8;
const DEFAULT_MAX_ITERATIONS = 30;

function envPositiveInt(name: string, fallback: number): number {
  const raw = process.env[name];
  if (!raw) return fallback;
  const parsed = Number.parseInt(raw, 10);
  return Number.isFinite(parsed) && parsed > 0 ? parsed : fallback;
}

function envFlag(name: string, fallback: boolean): boolean {
  const raw = process.env[name];
  if (raw === undefined) return fallback;
  return !/^(0|false|no|off)$/i.test(raw.trim());
}

export interface ResolvedRunBudgetEnv {
  maxIterations?: number;
  maxToolCalls?: number;
  reads?: Record<string, unknown>;
  search?: Record<string, unknown>;
  softLimits?: Record<string, unknown>;
  llmGate?: Record<string, unknown>;
  context?: Record<string, unknown>;
  sources?: Record<string, string>;
}

/** 读取 C# 派生的 resolvedBudget 环境载体（内部传输面，不再是调用方配置面）。 */
export function readResolvedRunBudget(): ResolvedRunBudgetEnv | null {
  const raw = process.env["AGENT_TOOL_RESOLVED_BUDGET"];
  if (!raw || !raw.trim()) return null;
  try {
    const parsed = JSON.parse(raw) as { resolvedBudget?: unknown; sources?: unknown };
    const budget = parsed && typeof parsed === "object" ? parsed.resolvedBudget : null;
    if (!budget || typeof budget !== "object") return null;
    const result = { ...(budget as ResolvedRunBudgetEnv) };
    const innerSources = (budget as ResolvedRunBudgetEnv).sources;
    const outerSources = parsed && typeof parsed.sources === "object" && parsed.sources !== null
      ? (parsed.sources as Record<string, string>)
      : undefined;
    if (!result.sources && (innerSources || outerSources)) {
      result.sources = innerSources ?? outerSources;
    }
    return result;
  } catch {
    return null;
  }
}

/** 迭代上限生效解析：显式 caller 预算（非 default 来源）优先于 payload 配置默认，其次 env/默认。 */
export function resolveEffectiveMaxIterations(payloadMaxIterations?: number): number {
  const resolved = readResolvedRunBudget();
  const resolvedMax = positiveNumber(resolved?.maxIterations);
  const source = resolved?.sources?.maxIterations;
  if (resolvedMax !== undefined && source && source !== "default") return Math.min(200, resolvedMax);
  if (typeof payloadMaxIterations === "number" && Number.isInteger(payloadMaxIterations) && payloadMaxIterations > 0)
    return Math.min(200, payloadMaxIterations);
  if (resolvedMax !== undefined) return Math.min(200, resolvedMax);
  const envValue = Number.parseInt(process.env["AGENT_TOOL_MAX_ITERATIONS"] ?? "", 10);
  if (Number.isFinite(envValue) && envValue > 0) return Math.min(200, envValue);
  return DEFAULT_MAX_ITERATIONS;
}

function positiveNumber(value: unknown): number | undefined {
  const n = typeof value === "number" ? value : typeof value === "string" ? Number(value) : Number.NaN;
  return Number.isFinite(n) && n > 0 ? Math.floor(n) : undefined;
}

function boolValue(value: unknown): boolean | undefined {
  return typeof value === "boolean" ? value : undefined;
}

export function resolveWorkspaceToolBudget(budget: WorkspaceToolBudget = {}): ResolvedWorkspaceToolBudget {
  const resolved = readResolvedRunBudget();
  const reads = resolved?.reads ?? {};
  const search = resolved?.search ?? {};
  const legacyMapped = budget.maxUniqueFiles === undefined && budget.maxReadFiles !== undefined;
  const maxUniqueFiles = budget.maxUniqueFiles
    ?? budget.maxReadFiles
    ?? positiveNumber(reads.maxUniqueFiles)
    ?? envPositiveInt("AGENT_TOOL_MAX_UNIQUE_FILES", envPositiveInt("AGENT_TOOL_MAX_READ_FILES", DEFAULT_MAX_READ_FILES));
  return {
    maxToolCalls: budget.maxToolCalls
      ?? positiveNumber(resolved?.maxToolCalls)
      ?? envPositiveInt("AGENT_TOOL_MAX_TOOL_CALLS", DEFAULT_MAX_TOOL_CALLS),
    maxReadFiles: maxUniqueFiles,
    maxUniqueFiles,
    maxRangeReads: budget.maxRangeReads
      ?? positiveNumber(reads.maxRangeReads)
      ?? envPositiveInt("AGENT_TOOL_MAX_RANGE_READS", DEFAULT_MAX_RANGE_READS),
    maxRangesPerFile: budget.maxRangesPerFile
      ?? positiveNumber(reads.maxRangesPerFile)
      ?? envPositiveInt("AGENT_TOOL_MAX_RANGES_PER_FILE", DEFAULT_MAX_RANGES_PER_FILE),
    maxRehydrateReads: budget.maxRehydrateReads
      ?? positiveNumber(reads.maxRehydrateReads)
      ?? envPositiveInt("AGENT_TOOL_MAX_REHYDRATE_READS", DEFAULT_MAX_REHYDRATE_READS),
    maxReadTokens: budget.maxReadTokens
      ?? positiveNumber(reads.maxReadTokens)
      ?? envPositiveInt("AGENT_TOOL_MAX_READ_TOKENS", DEFAULT_MAX_READ_TOKENS),
    maxLinesPerRead: budget.maxLinesPerRead
      ?? positiveNumber(reads.maxLinesPerRead)
      ?? envPositiveInt("AGENT_TOOL_MAX_LINES_PER_READ", DEFAULT_MAX_LINES_PER_READ),
    maxCharsPerRead: budget.maxCharsPerRead
      ?? positiveNumber(reads.maxCharsPerRead)
      ?? envPositiveInt("AGENT_TOOL_MAX_CHARS_PER_READ", DEFAULT_MAX_CHARS_PER_READ),
    maxDuplicateReads: budget.maxDuplicateReads
      ?? positiveNumber(reads.maxDuplicateReads)
      ?? envPositiveInt("AGENT_TOOL_MAX_DUPLICATE_READS", 0),
    dedupeReads: budget.dedupeReads
      ?? boolValue(reads.dedupeReads)
      ?? envFlag("AGENT_TOOL_DEDUPE_READS", true),
    maxSearchQueries: budget.maxSearchQueries
      ?? positiveNumber(search.maxQueries)
      ?? envPositiveInt("AGENT_TOOL_MAX_SEARCH_QUERIES", DEFAULT_MAX_SEARCH_QUERIES),
    maxSearchFallbackScans: budget.maxSearchFallbackScans
      ?? (search.maxFallbackScans === 0 ? 0 : positiveNumber(search.maxFallbackScans))
      ?? (process.env["AGENT_TOOL_MAX_SEARCH_FALLBACK_SCANS"] === "0"
        ? 0
        : envPositiveInt("AGENT_TOOL_MAX_SEARCH_FALLBACK_SCANS", DEFAULT_MAX_SEARCH_FALLBACK_SCANS)),
    maxRepeatQueries: budget.maxRepeatQueries
      ?? (search.maxRepeatQueries === 0 ? 0 : positiveNumber(search.maxRepeatQueries))
      ?? (process.env["AGENT_TOOL_MAX_REPEAT_QUERIES"] === "0"
        ? 0
        : envPositiveInt("AGENT_TOOL_MAX_REPEAT_QUERIES", DEFAULT_MAX_REPEAT_QUERIES)),
    legacyMaxReadFilesMapped: legacyMapped,
  };
}

export const DEFAULT_EXCLUDED_DIRS = new Set([
  ".git", ".VSCodeCounter", ".pnpm", ".next", ".turbo", ".cache", ".venv", "venv", "__pycache__",
  "node_modules", "vendor", "BuildOutput", "bin", "obj", "coverage", "target", "out", "Data",
]);

/** build/dist 仅在非 src 路径下视为产物目录；src 下的 build/dist 业务源码目录保留（与 C# RepoScanPolicy 同源）。 */
export const DEFAULT_CONDITIONAL_EXCLUDED_DIRS = new Set(["build", "dist"]);

export const DEFAULT_EXCLUDED_FILE_PATTERNS = [
  "!**/BuildOutput/**", "!**/node_modules/**", "!**/.pnpm/**",
  "!**/bin/**", "!**/obj/**", "!**/chunks/**", "!**/*.min.js", "!**/.VSCodeCounter/**", "!Data/**",
];

interface RepoScanPolicy {
  excludedDirs: ReadonlySet<string>;
  conditionalExcludedDirs: ReadonlySet<string>;
  keepConditionalUnderSrc: boolean;
}

let cachedRepoScanPolicy: { key: string; policy: RepoScanPolicy } | null = null;

function resolveRepoScanPolicy(): RepoScanPolicy {
  const envPath = process.env.AGENT_TOOL_REPO_SCAN_POLICY ?? "";
  const key = envPath;
  if (cachedRepoScanPolicy && cachedRepoScanPolicy.key === key) return cachedRepoScanPolicy.policy;
  let policy: RepoScanPolicy = {
    excludedDirs: DEFAULT_EXCLUDED_DIRS,
    conditionalExcludedDirs: DEFAULT_CONDITIONAL_EXCLUDED_DIRS,
    keepConditionalUnderSrc: true,
  };
  if (envPath) {
    try {
      if (fs.existsSync(envPath)) {
        const raw = JSON.parse(fs.readFileSync(envPath, "utf-8")) as Record<string, unknown>;
        const toSet = (value: unknown): ReadonlySet<string> | null =>
          Array.isArray(value)
            ? new Set(value.filter((v): v is string => typeof v === "string").map((v) => v.trim()).filter(Boolean))
            : null;
        const excluded = toSet(raw.excludedDirectories);
        const conditional = toSet(raw.conditionalExcludedDirectories);
        policy = {
          excludedDirs: excluded && excluded.size > 0 ? excluded : DEFAULT_EXCLUDED_DIRS,
          conditionalExcludedDirs: conditional && conditional.size > 0 ? conditional : DEFAULT_CONDITIONAL_EXCLUDED_DIRS,
          keepConditionalUnderSrc: raw.keepConditionalUnderSrc !== false,
        };
      }
    } catch {
      // 声明不可读时回退内置等价规则。
    }
  }
  cachedRepoScanPolicy = { key, policy };
  return policy;
}

function isExcludedDir(name: string, extra?: ReadonlySet<string>, relPath?: string): boolean {
  const policy = resolveRepoScanPolicy();
  if (policy.excludedDirs.has(name)) return true;
  if (extra?.has(name)) return true;
  if (name === ".VSCodeCounter") return true;
  if (policy.conditionalExcludedDirs.has(name)) {
    if (!policy.keepConditionalUnderSrc) return true;
    if (!relPath) return true;
    const segments = relPath.replace(/\\/g, "/").split("/").filter(Boolean);
    return !segments.some((seg) => seg.toLowerCase() === "src");
  }
  return false;
}

function isExcludedFile(relPath: string): boolean {
  const normalized = relPath.replace(/\\/g, "/");
  if (normalized.endsWith(".min.js")) return true;
  const policy = resolveRepoScanPolicy();
  const segments = normalized.split("/").filter(Boolean);
  if (segments.some((seg) => policy.excludedDirs.has(seg))) return true;
  const hasConditional = segments.some((seg) => policy.conditionalExcludedDirs.has(seg));
  if (!hasConditional) return false;
  if (!policy.keepConditionalUnderSrc) return true;
  return !segments.some((seg) => seg.toLowerCase() === "src");
}

// ── 搜索 ────────────────────────────────────────────────────────────────────

interface SearchQuery {
  pattern: string;
  path?: string;
  glob?: string;
  literal?: boolean;
}

function normalizeQueryObject(value: unknown): SearchQuery | null {
  if (!value || typeof value !== "object") return null;
  const obj = value as Record<string, unknown>;
  const pattern = obj.pattern ?? obj.query ?? obj.regex ?? obj.q;
  if (typeof pattern !== "string" || !pattern.trim()) return null;
  const subPath = typeof obj.path === "string" ? obj.path : undefined;
  const glob = typeof obj.glob === "string" ? obj.glob
    : typeof obj.include === "string" ? obj.include : undefined;
  const literal = typeof obj.literal === "boolean" ? obj.literal : undefined;
  return { pattern, path: subPath, glob, literal };
}

function normalizeQueries(input: unknown): SearchQuery[] {
  if (typeof input === "string") return [{ pattern: input }];
  if (Array.isArray(input)) {
    return input
      .map((item) => (typeof item === "string" ? { pattern: item } : normalizeQueryObject(item)))
      .filter((q): q is SearchQuery => !!q && q.pattern.trim().length > 0);
  }
  if (input && typeof input === "object") {
    const obj = input as Record<string, unknown>;
    const sharedPath = typeof obj.path === "string" ? obj.path : undefined;
    const sharedGlob = typeof obj.glob === "string" ? obj.glob : undefined;
    const rawQueries = Array.isArray(obj.queries)
      ? obj.queries
      : typeof obj.queries === "string"
        ? [obj.queries]
        : undefined;
    if (rawQueries) {
      return rawQueries
        .map((item) => (typeof item === "string" ? { pattern: item } : normalizeQueryObject(item)))
        .filter((q): q is SearchQuery => !!q && q.pattern.trim().length > 0)
        .map((q) => ({
          ...q,
          path: q.path ?? sharedPath,
          glob: q.glob ?? sharedGlob,
        }));
    }
    const single = normalizeQueryObject(obj);
    return single ? [single] : [];
  }
  return [];
}

function escapeRegExp(text: string): string {
  return text.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
}

function searchablePattern(query: SearchQuery): string {
  return query.literal ? escapeRegExp(query.pattern) : query.pattern;
}

function validateSearchRegex(query: SearchQuery): string | null {
  const pattern = searchablePattern(query);
  try {
    new RegExp(pattern);
    return null;
  } catch (err) {
    const looksLikeGlobPath = /\*/.test(pattern) && (/[\\/]/.test(pattern) || /^\*\.\w+$/.test(pattern));
    const hint = looksLikeGlobPath
      ? `看起来像路径/文件 glob：请改用 glob 工具（如 glob({pattern:"${query.pattern}"})）；正则中 * 需写作 .*。`
      : "请检查正则语法（字面量搜索可传 literal:true）。";
    return `无效的正则 pattern「${query.pattern}」：${err instanceof Error ? err.message : String(err)}。${hint}`;
  }
}

function runRg(
  query: SearchQuery,
  workspaceRoot: string,
  maxResults: number,
  timeoutMs: number
): Promise<{ ok: boolean; stdout: string; stderr: string }> {
  return new Promise((resolve) => {
    const target = query.path
      ? path.isAbsolute(query.path) ? query.path : path.join(workspaceRoot, query.path)
      : workspaceRoot;
    const args = [
      "--json", "--context=1", "--max-count=8",
      ...DEFAULT_EXCLUDED_FILE_PATTERNS.flatMap((g) => ["-g", g]),
      ...(query.glob ? ["-g", query.glob] : []),
      "--", searchablePattern(query), target,
    ];
    const child = spawn("rg", args, { cwd: workspaceRoot, stdio: ["ignore", "pipe", "pipe"], windowsHide: true });
    let stdout = "";
    let stderr = "";
    let done = false;
    const finish = (ok: boolean) => {
      if (done) return;
      done = true;
      clearTimeout(timer);
      resolve({ ok, stdout, stderr });
    };
    const timer = setTimeout(() => {
      try { if (!child.killed) child.kill("SIGTERM"); } catch { /* ignore */ }
      finish(false);
    }, timeoutMs);
    child.stdout.on("data", (d) => { if (stdout.length < 4_000_000) stdout += String(d); });
    child.stderr.on("data", (d) => { stderr += String(d); });
    child.on("error", () => finish(false));
    child.on("close", (code) => finish(code === 0 || code === 1));
  });
}

interface SearchMatch {
  file: string;
  line: number;
  column: number;
  text: string;
}

function parseRgJson(stdout: string, workspaceRoot: string, maxResults: number): SearchMatch[] {
  const matches: SearchMatch[] = [];
  for (const rawLine of stdout.split(/\r?\n/)) {
    const line = rawLine.trim();
    if (!line) continue;
    let obj: any;
    try { obj = JSON.parse(line); } catch { continue; }
    if (obj.type !== "match") continue;
    if (matches.length >= maxResults) break;
    const rel = String(obj.data?.path?.text ?? "").replace(/\\/g, "/");
    const abs = path.isAbsolute(rel) ? rel : path.join(workspaceRoot, rel);
    const file = path.relative(workspaceRoot, abs).replace(/\\/g, "/");
    if (isExcludedFile(file)) continue;
    const lineNo = Number(obj.data?.line_number ?? 0);
    const sub = Array.isArray(obj.data?.submatches) && obj.data.submatches.length > 0
      ? Number(obj.data.submatches[0].start ?? 0) + 1 : 1;
    const text = String(obj.data?.lines?.text ?? "").replace(/[\r\n]+$/, "").trim().slice(0, 300);
    matches.push({ file, line: lineNo, column: sub, text });
  }
  return matches;
}

async function walkFiles(
  dir: string,
  out: string[],
  options: { maxFiles?: number; maxDepth?: number; ignore?: ReadonlySet<string>; workspaceRoot?: string } = {},
  depth = 0
): Promise<void> {
  const maxFiles = options.maxFiles ?? 6000;
  const maxDepth = options.maxDepth ?? 16;
  if (depth > maxDepth || out.length >= maxFiles) return;
  let entries: fs.Dirent[];
  try { entries = await fs.promises.readdir(dir, { withFileTypes: true }); } catch { return; }
  entries.sort((a, b) => a.name.localeCompare(b.name));
  for (const entry of entries) {
    if (out.length >= maxFiles) return;
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) {
      const rel = options.workspaceRoot ? path.relative(options.workspaceRoot, full).replace(/\\/g, "/") : undefined;
      if (isExcludedDir(entry.name, options.ignore, rel)) continue;
      await walkFiles(full, out, options, depth + 1);
    } else if (entry.isFile()) {
      if (entry.name.endsWith(".min.js")) continue;
      out.push(full);
    }
  }
}

async function fallbackSearch(
  query: SearchQuery,
  workspaceRoot: string,
  maxResults: number
): Promise<{ matches: SearchMatch[]; searchedFiles: number; scanTruncated: boolean }> {
  const pattern = searchablePattern(query);
  let regex: RegExp;
  try { regex = new RegExp(pattern, "gim"); } catch (err) {
    throw new Error(`Invalid regex pattern: ${query.pattern}. ${err instanceof Error ? err.message : String(err)}`);
  }
  const files: string[] = [];
  const baseResolved = query.path
    ? resolveWorkspacePath(query.path, workspaceRoot)
    : { ok: true, abs: workspaceRoot, rel: "." };
  if (!baseResolved.ok) throw new Error(baseResolved.error);
  try {
    const stat = await fs.promises.stat(baseResolved.abs);
    if (stat.isFile()) files.push(baseResolved.abs);
    else await walkFiles(baseResolved.abs, files, { maxFiles: 4000, workspaceRoot });
  } catch { /* ignore missing base */ }
  const scanTruncated = files.length >= 4000;
  const matches: SearchMatch[] = [];
  let searched = 0;
  for (const file of files) {
    if (matches.length >= maxResults) break;
    const rel = path.relative(workspaceRoot, file).replace(/\\/g, "/");
    if (isExcludedFile(rel)) continue;
    if (query.glob && !matchesGlob(rel, query.glob)) continue;
    try {
      const stat = await fs.promises.stat(file);
      if (stat.size > 1_500_000) continue;
      const content = await fs.promises.readFile(file, "utf8");
      if (content.includes("\u0000")) continue;
      searched++;
      const lines = content.split(/\r?\n/);
      for (let i = 0; i < lines.length; i++) {
        regex.lastIndex = 0;
        const hit = regex.exec(lines[i]);
        if (!hit) continue;
        matches.push({ file: rel, line: i + 1, column: hit.index + 1, text: lines[i].trim().slice(0, 300) });
        if (matches.length >= maxResults) break;
      }
    } catch { /* skip unreadable */ }
  }
  return { matches, searchedFiles: searched, scanTruncated };
}

const MAX_SEARCH_RESULT_CHARS = 24_000;
const MAX_MATCHES_PER_FILE = 12;

function formatSearchResult(query: SearchQuery, matches: SearchMatch[], meta: string): {
  text: string;
  matchedFiles: number;
  truncated: boolean;
} {
  const files = new Set(matches.map((m) => m.file));
  if (matches.length === 0) {
    return {
      text: `No results found for pattern: ${query.pattern}\n${meta}\n` +
        "tip: 搜索根覆盖 Product/Projects/Docs/Frame；已忽略 .gitignore、BuildOutput、node_modules、dist、build、.VSCodeCounter 等。若找路径/扩展名请用 glob 工具。",
      matchedFiles: 0,
      truncated: false,
    };
  }
  const lines: string[] = [`Found ${matches.length} match${matches.length === 1 ? "" : "es"} across ${files.size} file${files.size === 1 ? "" : "s"} for pattern: ${query.pattern}`, meta, ""];
  const perFile = new Map<string, number>();
  let truncated = false;
  for (const m of matches) {
    const count = perFile.get(m.file) ?? 0;
    if (count >= MAX_MATCHES_PER_FILE) {
      truncated = true;
      continue;
    }
    perFile.set(m.file, count + 1);
    const line = `${m.file}:${m.line}:${m.column}: ${m.text}`;
    if (lines.join("\n").length + line.length > MAX_SEARCH_RESULT_CHARS) {
      truncated = true;
      break;
    }
    lines.push(line);
  }
  if (truncated) lines.push("(结果已截断：缩小 path/glob 或改用更精确的 pattern 继续定向查询。)");
  return { text: lines.join("\n"), matchedFiles: files.size, truncated };
}

async function searchOne(
  query: SearchQuery,
  workspaceRoot: string,
  maxResults: number,
  timeoutMs: number
): Promise<{
  query: string;
  success: boolean;
  matchedFiles?: number;
  totalMatches?: number;
  truncated?: boolean;
  engine?: string;
  result: string;
  error?: string;
  hint?: string;
}> {
  const invalid = validateSearchRegex(query);
  if (invalid) {
    return { query: query.pattern, success: false, result: "", error: invalid, hint: "语法不接受路径 glob；请改用 glob 工具。" };
  }
  if (query.path) {
    const resolvedBase = resolveWorkspacePath(query.path, workspaceRoot);
    if (!resolvedBase.ok) {
      return {
        query: query.pattern,
        success: false,
        result: "",
        error: `search path 超出工作区根：${query.path}（${resolvedBase.error}）`,
      };
    }
    query = { ...query, path: resolvedBase.abs };
  }
  try {
    const rg = await runRg(query, workspaceRoot, maxResults, timeoutMs);
    let matches: SearchMatch[] = [];
    let meta: string;
    let engine: string;
    if (rg.ok) {
      matches = parseRgJson(rg.stdout, workspaceRoot, maxResults);
      engine = "rg";
      meta = `workspace=${workspaceRoot} (rg, ${matches.length} match${matches.length === 1 ? "" : "es"})`;
    } else {
      const fallback = await fallbackSearch(query, workspaceRoot, maxResults);
      matches = fallback.matches;
      engine = "fallback";
      meta = `workspace=${workspaceRoot} (fallback scan, searched ${fallback.searchedFiles} files${fallback.scanTruncated ? ", capped at 4000" : ""})`;
    }
    const formatted = formatSearchResult(query, matches, meta);
    const truncated = formatted.truncated || matches.length >= maxResults;
    return {
      query: query.pattern,
      success: true,
      matchedFiles: formatted.matchedFiles,
      totalMatches: matches.length,
      truncated,
      engine,
      result: formatted.text,
    };
  } catch (err) {
    return {
      query: query.pattern,
      success: false,
      result: "",
      error: `Search failed: ${err instanceof Error ? err.message : String(err)}`,
    };
  }
}

// ── 读文件 / 缓存 ────────────────────────────────────────────────────────────

const digestCache = new Map<string, { mtimeMs: number; size: number; digest: string }>();

/** 写文件后显式失效（避免同 mtime/大小窗口命中旧 digest）。 */
export function invalidateWorkspaceFileCache(filePath: string): void {
  const normalized = path.resolve(filePath);
  digestCache.delete(normalized);
}

async function fileDigest(filePath: string, stat: fs.Stats): Promise<string> {
  const normalized = path.resolve(filePath);
  const cached = digestCache.get(normalized);
  if (cached && cached.mtimeMs === stat.mtimeMs && cached.size === stat.size) return cached.digest;
  const data = await fs.promises.readFile(normalized);
  const digest = "sha256:" + crypto.createHash("sha256").update(data).digest("hex");
  digestCache.set(normalized, { mtimeMs: stat.mtimeMs, size: stat.size, digest });
  return digest;
}

interface ReadFileRequest {
  path: string;
  start_line?: number | null;
  end_line?: number | null;
  summary?: boolean | null;
}

function normalizeReadObject(value: unknown): ReadFileRequest | null {
  if (!value || typeof value !== "object") return null;
  const obj = value as Record<string, unknown>;
  const p = typeof obj.path === "string" ? obj.path
    : typeof obj.file_path === "string" ? obj.file_path
    : typeof obj.filePath === "string" ? obj.filePath : undefined;
  if (!p) return null;
  const num = (v: unknown) => typeof v === "number" && Number.isInteger(v) && v > 0 ? v : undefined;
  return {
    path: p,
    start_line: num(obj.start_line) ?? num(obj.startLine) ?? null,
    end_line: num(obj.end_line) ?? num(obj.endLine) ?? null,
    summary: typeof obj.summary === "boolean" ? obj.summary : null,
  };
}

function normalizeReadRequests(input: unknown): ReadFileRequest[] {
  if (typeof input === "string") return [{ path: input }];
  if (Array.isArray(input)) {
    return input
      .map((item) => (typeof item === "string" ? { path: item } : normalizeReadObject(item)))
      .filter((r): r is ReadFileRequest => !!r && r.path.trim().length > 0);
  }
  if (!input || typeof input !== "object") return [];
  const obj = input as Record<string, unknown>;
  if (Array.isArray(obj.files)) {
    return obj.files
      .map((item) => (typeof item === "string" ? { path: item } : normalizeReadObject(item)))
      .filter((r): r is ReadFileRequest => !!r && r.path.trim().length > 0);
  }
  if (Array.isArray(obj.paths)) {
    return obj.paths
      .map((item) => (typeof item === "string" ? { path: item } : normalizeReadObject(item)))
      .filter((r): r is ReadFileRequest => !!r && r.path.trim().length > 0);
  }
  const single = normalizeReadObject(obj);
  return single ? [single] : [];
}

function splitLines(raw: string): string[] {
  const lines = raw.split(/\r?\n/);
  if (lines.length > 0 && lines[lines.length - 1] === "") lines.pop();
  return lines;
}

async function readOneFile(
  req: ReadFileRequest,
  resolved: ResolvedWorkspacePath,
  workspaceRoot: string,
  limits?: { maxLines?: number; maxChars?: number }
): Promise<Record<string, unknown>> {
  const displayPath = resolved.rel;
  try {
    const stat = await fs.promises.stat(resolved.abs);
    if (!stat.isFile()) return { path: displayPath, ok: false, error: `Path is not a file: ${resolved.abs}`, workspaceRoot };
    if (stat.size > 4_000_000) {
      return { path: displayPath, ok: false, error: `File too large (${stat.size} bytes; max 4000000)` };
    }
    const digest = await fileDigest(resolved.abs, stat);
    const raw = await fs.promises.readFile(resolved.abs, "utf8");
    if (raw.slice(0, 8000).includes("\u0000")) {
      return { path: displayPath, ok: false, error: "Binary file is not supported", digest };
    }
    const lines = splitLines(raw);
    const totalLines = lines.length;
    const summaryMode = req.summary === true || (req.start_line == null && req.end_line == null && totalLines > 400);
    if (summaryMode) {
      const headCount = Math.min(40, totalLines);
      const head = lines.slice(0, headCount);
      const outline = extractOutline(displayPath, lines, 80);
      const sections = isMarkdownPath(displayPath) ? extractMarkdownSections(lines, 60) : undefined;
      return {
        path: displayPath,
        ok: true,
        digest,
        summary: true,
        totalLines,
        bytes: stat.size,
        head,
        outline,
        ...(sections ? { sections } : {}),
        truncated: totalLines > headCount,
        hint: `summary view: 用 read_outline 看结构，或用 start_line/end_line 读取指定范围（共 ${totalLines} 行）`,
      };
    }
    let start = req.start_line ?? 1;
    let end = req.end_line ?? totalLines;
    start = Math.max(1, Math.min(totalLines || 1, start));
    end = Math.max(start, Math.min(totalLines || 1, end));
    const capLines = Math.max(1, limits?.maxLines ?? DEFAULT_MAX_LINES_PER_READ);
    const cappedEnd = Math.min(end, start + capLines - 1);
    const slice = lines.slice(start - 1, cappedEnd);
    const maxChars = Math.max(1, limits?.maxChars ?? DEFAULT_MAX_CHARS_PER_READ);
    let content = slice.join("\n");
    let truncated = cappedEnd < end;
    if (content.length > maxChars) {
      content = content.slice(0, maxChars);
      truncated = true;
    }
    const sectionIndex = isMarkdownPath(displayPath)
      ? extractMarkdownSections(lines, 80).map((s) => ({ line: s.line, level: s.level, title: s.title }))
      : undefined;
    return {
      path: displayPath,
      ok: true,
      digest,
      range: { start_line: start, end_line: cappedEnd, requested_end_line: end },
      totalLines,
      bytes: stat.size,
      content,
      truncated,
      ...(sectionIndex ? { sectionIndex } : {}),
    };
  } catch (err: any) {
    const message = err && typeof err.code === "string" ? `${err.code}: ${err.message}` : err instanceof Error ? err.message : String(err);
    return { path: displayPath, ok: false, error: message };
  }
}

// ── 目录 / glob / outline ────────────────────────────────────────────────────

function clampInt(value: unknown, fallback: number, min: number, max: number): number {
  if (typeof value !== "number" || !Number.isFinite(value)) return fallback;
  return Math.max(min, Math.min(max, Math.trunc(value)));
}

function parseIgnoreList(value: unknown): Set<string> {
  const result = new Set<string>();
  if (Array.isArray(value)) {
    for (const item of value) if (typeof item === "string" && item.trim()) result.add(item.trim());
  } else if (typeof value === "string") {
    for (const item of value.split(/[,\s]+/)) if (item.trim()) result.add(item.trim());
  }
  return result;
}

interface ListDirEntry {
  path: string;
  type: "dir" | "file";
  bytes?: number;
}

async function collectDir(
  workspaceRoot: string,
  absDir: string,
  depth: number,
  ignore: ReadonlySet<string>,
  out: ListDirEntry[],
  limit: number
): Promise<boolean> {
  let entries: fs.Dirent[];
  try { entries = await fs.promises.readdir(absDir, { withFileTypes: true }); } catch { return false; }
  entries.sort((a, b) => {
    if (a.isDirectory() !== b.isDirectory()) return a.isDirectory() ? -1 : 1;
    return a.name.localeCompare(b.name);
  });
  let truncated = false;
  for (const entry of entries) {
    if (out.length >= limit) return true;
    const full = path.join(absDir, entry.name);
    const rel = path.relative(workspaceRoot, full).replace(/\\/g, "/");
    if (entry.isDirectory()) {
      if (isExcludedDir(entry.name, ignore, rel)) continue;
      out.push({ path: rel + "/", type: "dir" });
      if (depth > 1) {
        if (await collectDir(workspaceRoot, full, depth - 1, ignore, out, limit)) truncated = true;
      }
    } else if (entry.isFile()) {
      if (entry.name.endsWith(".min.js")) continue;
      let bytes: number | undefined;
      try { bytes = (await fs.promises.stat(full)).size; } catch { /* ignore */ }
      out.push({ path: rel, type: "file", bytes });
    }
  }
  return truncated;
}

// ── 工具构造 ────────────────────────────────────────────────────────────────

export function createWorkspaceTools(options: WorkspaceToolOptions = {}): WorkspaceToolLike[] {
  const workspaceRoot = resolveWorkspaceRoot(options.workspaceRoot ?? options.cwd);
  const denied = new Set(Array.from(options.denied ?? []).map((n) => n.trim().toLowerCase()));
  const maxResults = options.maxResults ?? 100;
  const timeoutMs = options.searchTimeoutMs ?? 30000;
  const budget = resolveWorkspaceToolBudget(options.budget);
  const {
    maxToolCalls, maxUniqueFiles, maxRangeReads, maxRangesPerFile, maxRehydrateReads,
    maxReadTokens, maxLinesPerRead, maxCharsPerRead, maxDuplicateReads, dedupeReads,
    maxSearchQueries, maxSearchFallbackScans, maxRepeatQueries,
  } = budget;
  const maxNoProgressCalls = envPositiveInt("AGENT_TOOL_MAX_NO_PROGRESS_CALLS", 16);
  const stats: ToolBudgetStats = options.guard?.stats ?? {};
  if (options.guard) options.guard.stats = stats;
  let toolCalls = 0;
  let dedupedReads = 0;
  let duplicateReadRequests = 0;
  let rangeReads = 0;
  let overlapRanges = 0;
  let rehydratedReads = 0;
  let readTokensServed = 0;
  let readBudgetDenied = 0;
  let contextEpoch = 0;
  let compactionCount = 0;
  let lastWorkingSetEpochShown = 0;
  const uniqueFilesRead = new Set<string>();
  const workingSet = new Map<string, WorkingSetEntry>();
  // 仅缓存 summary 结果用于同 epoch 去重（正文绝不跨 epoch 复用，必然 rehydrate 重新读取）。
  const summaryCache = new Map<string, { digest: string; result: Record<string, unknown> }>();
  const recentQueries = new Set<string>();
  const searchCache = new Map<string, string>();
  const searchRepeatCounts = new Map<string, number>();
  let searchQueries = 0;
  let searchFallbackScans = 0;
  let searchCacheHits = 0;
  let searchBudgetDenied = 0;

  const formatTokens = (value: number): string =>
    value >= 1000 ? `${(value / 1000).toFixed(1).replace(/\.0$/, "")}k` : String(value);
  const budgetSummary = (): string =>
    `uniqueFiles=${uniqueFilesRead.size}/${maxUniqueFiles} ranges=${rangeReads}/${maxRangeReads} ` +
    `rehydrate=${rehydratedReads}/${maxRehydrateReads} readTokens=${formatTokens(readTokensServed)}/${formatTokens(maxReadTokens)} ` +
    `searchQueries=${searchQueries}/${maxSearchQueries} toolCalls=${toolCalls}/${maxToolCalls}`;
  const syncReadStats = (): void => {
    stats.readFiles = uniqueFilesRead.size;
    stats.uniqueFilesRead = uniqueFilesRead.size;
    stats.rangeReads = rangeReads;
    stats.overlapRanges = overlapRanges;
    stats.dedupedReads = dedupedReads;
    stats.rehydratedReads = rehydratedReads;
    stats.readTokensServed = readTokensServed;
    stats.readBudgetDenied = readBudgetDenied;
    stats.contextEpoch = contextEpoch;
    stats.compactions = compactionCount;
    stats.workingSetFiles = workingSet.size;
  };
  const renderWorkingSet = (maxEntries = 8): string => {
    const entries = Array.from(workingSet.values())
      .sort((a, b) => b.lastAccessedAt - a.lastAccessedAt)
      .slice(0, Math.max(1, maxEntries));
    const lines = ["[working-set]", `epoch=${contextEpoch} compacted=${compactionCount}`];
    if (entries.length === 0) {
      lines.push("files: (none)");
    } else {
      lines.push("files:");
      for (const entry of entries) {
        const ranges = entry.ranges.slice(-6)
          .map((r) => `${r.kind}(${r.startLine}-${r.endLine})`).join(",");
        const inContext = entry.ranges.some((r) => r.deliveredEpoch === contextEpoch) ? "yes" : "no";
        const digestShort = entry.digest.replace(/^sha256:/, "").slice(0, 8);
        lines.push(`  ${entry.path} digest=${digestShort} ranges=[${ranges}] content_in_context=${inContext}`);
      }
    }
    lines.push(`budget: ${budgetSummary()}`);
    lines.push("next: 需要旧 epoch 的行段时调用 read_files(path,start,end)，会按 rehydrate 计费且不增加 uniqueFiles");
    return lines.join("\n");
  };
  const workingSetController: WorkingSetController = {
    get epoch() { return contextEpoch; },
    get compactionCount() { return compactionCount; },
    beginNewEpoch(_reason?: string): number {
      contextEpoch += 1;
      compactionCount += 1;
      lastWorkingSetEpochShown = 0;
      // 历史 range 保留 deliveredEpoch；新 epoch 无 deliveredEpoch===contextEpoch 的 range，内容视为不在上下文。
      syncReadStats();
      return contextEpoch;
    },
    entries: () => Array.from(workingSet.values()),
    renderSummary: (maxEntries?: number) => renderWorkingSet(maxEntries),
  };
  if (options.guard) options.guard.workingSet = workingSetController;
  const bodyRanges = (entry: WorkingSetEntry): WorkingSetRange[] =>
    entry.ranges.filter((r) => r.kind !== "summary");
  const bodyCoveredInEpoch = (entry: WorkingSetEntry, start: number, end: number): boolean =>
    entry.ranges.some((r) => r.kind !== "summary" && r.deliveredEpoch === contextEpoch
      && start >= r.startLine && end <= r.endLine);
  const bodyCoveredAnyEpoch = (entry: WorkingSetEntry, start: number, end: number): boolean =>
    entry.ranges.some((r) => r.kind !== "summary" && start >= r.startLine && end <= r.endLine);
  const summaryInEpoch = (entry: WorkingSetEntry): boolean =>
    entry.ranges.some((r) => r.kind === "summary" && r.deliveredEpoch === contextEpoch);
  const appendWorkingSetIfNewEpoch = (payload: Record<string, unknown>): void => {
    if (contextEpoch > 0 && lastWorkingSetEpochShown !== contextEpoch) {
      payload.workingSet = renderWorkingSet(8);
      lastWorkingSetEpochShown = contextEpoch;
    }
  };
  const tools: WorkspaceToolLike[] = [];
  const normalizeAttachmentPath = (value: string): string =>
    value.replace(/\\/g, "/").trim().replace(/^\.\//, "");
  const attachmentPaths = new Set(
    (process.env.AGENT_TOOL_ATTACHMENT_PATHS ?? "")
      .split(/[;,]/)
      .map(normalizeAttachmentPath)
      .filter(Boolean)
  );
  const toolMode = resolveEffectiveToolMode()
    ?? ((process.env.AGENT_TOOL_TOOL_MODE ?? "auto").trim().toLowerCase() || "auto");

  interface BudgetDenied {
    code: string;
    message: string;
    finalizeRequired?: boolean;
  }

  const enterFinalize = (reason: string): void => {
    const guard = options.guard;
    if (!guard || guard.finalizeRequired) return;
    guard.finalizeRequired = true;
    guard.explorationBlocked = true;
    try { guard.onFinalizeRequired?.(reason); } catch { /* 观测回调不阻断工具面 */ }
  };

  const budgetDenied = (): BudgetDenied | null => {
    const deadline = options.guard?.explorationDeadlineAt;
    if (typeof deadline === "number" && deadline > 0 && Date.now() >= deadline) {
      enterFinalize("explore_deadline");
      return {
        code: "explore_deadline_exhausted",
        finalizeRequired: true,
        message: "探索阶段时间预算已用尽（后半程预留给编辑/验证）：已限制继续搜索/读取；请基于已有证据立即编辑、验证并收敛输出。",
      };
    }
    if (options.guard?.finalizeRequired) {
      return {
        code: "tool_budget_exhausted",
        finalizeRequired: true,
        message: `工具调用预算已用尽（${toolCalls}/${maxToolCalls}）：已进入收敛阶段，请停止调用工具并直接输出最终结论/未完成项。`,
      };
    }
    if (options.guard?.explorationBlocked) {
      return {
        code: "budget_restricted",
        message: "预算阈值已达 85%：已限制新增大范围搜索/读取；请基于已有结果收敛并输出当前结论/未完成项。",
      };
    }
    if (toolCalls > maxToolCalls) {
      enterFinalize("tool_calls");
      return {
        code: "tool_budget_exhausted",
        finalizeRequired: true,
        message: `工具调用预算已用尽（${toolCalls}/${maxToolCalls}）：请停止继续探索，基于已有证据直接编辑/验证并输出结论。`,
      };
    }
    return null;
  };
  const deniedPayload = (denied: BudgetDenied): Record<string, unknown> => ({
    code: denied.code,
    error: denied.message,
    ...(denied.finalizeRequired ? { finalizeRequired: true } : {}),
  });
  const toolModeDenied = (): BudgetDenied | null =>
    toolMode === "attachments-only"
      ? {
          code: "attachments_only",
          message: "attachments-only 模式：仓库探索工具已禁用，请直接使用已随 prompt 注入的附件。",
        }
      : null;
  const recordBlocked = (): void => {
    stats.blockedCalls = (stats.blockedCalls ?? 0) + 1;
  };
  const recordEvidence = (entry: string): void => {
    if (!entry) return;
    const list = stats.evidencePaths ?? (stats.evidencePaths = []);
    if (list.length < 32 && !list.includes(entry)) list.push(entry);
  };
  // 所有工具入口先计数再判定：被预算拒绝的调用同样计入 toolCalls，与 journal ledger 同口径。
  const beginToolCall = (): void => {
    toolCalls++;
    stats.toolCalls = toolCalls;
    try { options.guard?.armExplorationDeadline?.(); } catch { /* 截止布防失败不阻断工具调用 */ }
  };

  if (!denied.has("search_codebase")) {
    tools.push({
      name: "search_codebase",
      description:
        "Regex search across the repository workspace (Product/Projects/Docs/Frame). " +
        "Respects .gitignore and excludes build artifacts and generated folders (BuildOutput/node_modules/dist/build/Data/.VSCodeCounter). " +
        "Prefer batching independent queries in one call: queries:[{pattern,path?,glob?}]; use glob tool for path/extension patterns instead of regex. " +
        "Results are grouped/compact with matchedFiles/totalMatches/truncated metadata.",
      inputSchema: {
        type: "object",
        properties: {
          queries: {
            oneOf: [
              {
                type: "array",
                items: {
                  oneOf: [
                    { type: "string" },
                    {
                      type: "object",
                      properties: {
                        pattern: { type: "string" },
                        path: { type: "string" },
                        glob: { type: "string" },
                        literal: { type: "boolean" },
                      },
                      required: ["pattern"],
                    },
                  ],
                },
              },
              { type: "string" },
            ],
            description: "Regex (or literal) patterns to search; put all independent patterns of a round into this one array.",
          },
          path: { type: "string", description: "Optional workspace-relative subdirectory/file to search." },
          glob: { type: "string", description: "Optional glob filter such as src/**/*.ts (not part of pattern)." },
        },
        required: ["queries"],
      },
      async execute(input: unknown): Promise<unknown> {
        const queries = normalizeQueries(input);
        if (queries.length === 0) return JSON.stringify([{ query: "", success: false, error: "queries 不能为空" }]);
        beginToolCall();
        const modeDeny = toolModeDenied();
        if (modeDeny) {
          recordBlocked();
          const payload = deniedPayload(modeDeny);
          return JSON.stringify(queries.map((q) => ({ query: q.pattern, success: false, ...payload })));
        }
        const budgetDeny = budgetDenied();
        if (budgetDeny) {
          recordBlocked();
          const payload = deniedPayload(budgetDeny);
          return JSON.stringify(queries.map((q) => ({
            query: q.pattern,
            success: false,
            ...payload,
          })));
        }
        if (searchQueries + queries.length > maxSearchQueries) {
          recordBlocked();
          enterFinalize("search_budget_exhausted");
          searchBudgetDenied++;
          stats.searchBudgetDenied = searchBudgetDenied;
          const payload = {
            code: "search_budget_exhausted",
            error: `搜索预算耗尽：已用 ${searchQueries}/${maxSearchQueries} 次 query，请基于已有证据收敛并完成最终答复。`,
          };
          return JSON.stringify(queries.map((q) => ({ query: q.pattern, success: false, ...payload })));
        }
        if (maxSearchFallbackScans > 0 && searchFallbackScans >= maxSearchFallbackScans) {
          recordBlocked();
          enterFinalize("search_fallback_budget_exhausted");
          searchBudgetDenied++;
          stats.searchBudgetDenied = searchBudgetDenied;
          const payload = {
            code: "search_fallback_budget_exhausted",
            error: `fallback 全仓扫描预算耗尽（${searchFallbackScans}/${maxSearchFallbackScans}），请改用 read_files/read_outline 或直接基于已有证据作答。`,
          };
          return JSON.stringify(queries.map((q) => ({ query: q.pattern, success: false, ...payload })));
        }
        searchQueries += queries.length;
        stats.searchQueries = searchQueries;
        const results: Array<Record<string, unknown>> = new Array(queries.length);
        const pending: Array<{ index: number; query: SearchQuery; key: string }> = [];
        for (let i = 0; i < queries.length; i++) {
          const q = queries[i];
          const key = `${searchablePattern(q)}|${q.path ?? ""}|${q.glob ?? ""}|${q.literal ? 1 : 0}`;
          const repeated = recentQueries.has(key);
          if (repeated) stats.repeatedSearches = (stats.repeatedSearches ?? 0) + 1;
          recentQueries.add(key);
          recordEvidence("search:" + q.pattern + (q.path ? " @" + q.path : ""));
          const cached = searchCache.get(key);
          if (cached !== undefined) {
            const repeatCount = (searchRepeatCounts.get(key) ?? 0) + 1;
            searchRepeatCounts.set(key, repeatCount);
            if (maxRepeatQueries > 0 && repeatCount > maxRepeatQueries) {
              enterFinalize("search_repeat_budget_exhausted");
              results[i] = {
                query: q.pattern,
                success: false,
                code: "search_repeat_budget_exhausted",
                error: `同一查询重复次数超限（${repeatCount}/${maxRepeatQueries}），请改用已有结果或换更精确的检索方向。`,
              };
              continue;
            }
            searchCacheHits++;
            stats.searchCacheHits = searchCacheHits;
            try {
              results[i] = { ...(JSON.parse(cached) as Record<string, unknown>), cached: true };
              continue;
            } catch {
              searchCache.delete(key);
            }
          }
          pending.push({ index: i, query: q, key });
        }
        const executed = await Promise.all(
          pending.map((item) => searchOne(item.query, workspaceRoot, maxResults, timeoutMs))
        );
        for (let p = 0; p < pending.length; p++) {
          const item = pending[p];
          const res = executed[p] as unknown as Record<string, unknown>;
          results[item.index] = res;
          searchCache.set(item.key, JSON.stringify(res));
          if (res.engine === "fallback") searchFallbackScans++;
        }
        stats.searchFallbackScans = searchFallbackScans;
        stats.searchBudgetDenied = searchBudgetDenied;
        return JSON.stringify(results);
      },
    });
  }

  if (!denied.has("read_files")) {
    tools.push({
      name: "read_files",
      description:
        "Read text files at workspace-relative (preferred) or in-workspace absolute paths. Each file returns " +
        "{path, ok, error, digest, range, content|summary}. summary=true returns head + outline/sections. " +
        "Repeated unchanged reads (same or covered range) return unchanged/covered digest without re-sending content; " +
        "Markdown results include sectionIndex. Prefer read_outline first for large files, then page with line ranges.",
      inputSchema: {
        type: "object",
        properties: {
          files: {
            type: "array",
            items: {
              type: "object",
              properties: {
                path: { type: "string" },
                start_line: { type: ["integer", "null"] },
                end_line: { type: ["integer", "null"] },
                summary: { type: ["boolean", "null"] },
              },
              required: ["path"],
            },
          },
        },
        required: ["files"],
      },
      async execute(input: unknown): Promise<unknown> {
        const requests = normalizeReadRequests(input);
        if (requests.length === 0) return JSON.stringify([{ path: "", ok: false, error: "files 不能为空" }]);
        beginToolCall();
        const budgetDeny = budgetDenied();
        if (budgetDeny) {
          recordBlocked();
          const payload = deniedPayload(budgetDeny);
          return JSON.stringify(requests.map((req) => ({
            path: req.path,
            ok: false,
            ...payload,
          })));
        }
        const results: Record<string, unknown>[] = [];
        for (const req of requests) {
          const resolved = resolveWorkspacePath(req.path, workspaceRoot);
          if (!resolved.ok) {
            stats.pathGuardRejects = (stats.pathGuardRejects ?? 0) + 1;
            results.push({
              path: req.path,
              ok: false,
              code: resolved.code,
              error: resolved.error,
              workspaceRoot,
            });
            continue;
          }
          const resolvedKey = resolved.abs;
          if (attachmentPaths.has(normalizeAttachmentPath(resolved.rel))) {
            stats.toolReadsDuplicated = (stats.toolReadsDuplicated ?? 0) + 1;
            let digest: string | undefined;
            try {
              const stat = await fs.promises.stat(resolved.abs);
              if (stat.isFile() && stat.size <= 4_000_000) digest = await fileDigest(resolved.abs, stat);
            } catch { /* 附件缺失时仍返回注入标记 */ }
            results.push({
              path: resolved.rel,
              ok: true,
              injected: true,
              ...(digest ? { digest } : {}),
              summary: "已随 prompt 注入全文",
            });
            continue;
          }
          if (toolMode === "attachments-only") {
            recordBlocked();
            results.push({
              path: req.path,
              ok: false,
              code: "attachments_only",
              error: "attachments-only 模式：仅允许读取已注入附件，已拒绝仓库文件读取。",
            });
            continue;
          }
          const cacheKey = [
            resolvedKey,
            req.start_line ?? "",
            req.end_line ?? "",
            req.summary === true ? "summary" : req.summary === false ? "full" : "auto",
          ].join("|");
          let currentDigest: string | undefined;
          let currentStatSize: number | undefined;
          try {
            const stat = await fs.promises.stat(resolved.abs);
            currentStatSize = stat.size;
            if (stat.isFile() && stat.size <= 4_000_000) currentDigest = await fileDigest(resolved.abs, stat);
          } catch {
            // 交给正常读取路径返回 ENOENT 等显式错误。
          }

          let entry = workingSet.get(resolvedKey);
          if (entry && currentDigest !== undefined && entry.digest !== currentDigest) {
            // 文件变化：旧行段覆盖失效；唯一文件已计入，不重复消耗唯一文件预算。
            entry.digest = currentDigest;
            entry.ranges = [];
            entry.sizeBytes = currentStatSize ?? entry.sizeBytes;
            summaryCache.delete(cacheKey);
          }
          const sameDigest = entry !== undefined && currentDigest !== undefined && entry.digest === currentDigest;
          const looksSummary = req.summary === true
            || (req.start_line == null && req.end_line == null && (entry?.totalLines ?? 0) > 400);

          // 1) 同 epoch 去重：仅当内容仍在当前上下文（deliveredEpoch === contextEpoch）时才省略正文。
          if (dedupeReads && sameDigest && looksSummary) {
            const cached = summaryCache.get(cacheKey);
            if (cached && cached.digest === currentDigest && entry && summaryInEpoch(entry)) {
              duplicateReadRequests++;
              dedupedReads++;
              stats.duplicateReads = (stats.duplicateReads ?? 0) + 1;
              syncReadStats();
              const dupPayload: Record<string, unknown> = {
                path: cached.result.path,
                ok: true,
                digest: cached.digest,
                deduped: true,
                unchanged: true,
                contentInContext: true,
                summary: true,
                totalLines: cached.result.totalLines,
                bytes: cached.result.bytes,
                outline: cached.result.outline,
                budget: budgetSummary(),
                note: `摘要内容仍在当前上下文（digest=${cached.digest}，epoch=${contextEpoch}），已省略重复内容；如确需正文请使用 start_line/end_line。`,
              };
              appendWorkingSetIfNewEpoch(dupPayload);
              results.push(dupPayload);
              continue;
            }
          }
          if (dedupeReads && sameDigest && entry && req.summary !== true && !looksSummary) {
            const start = req.start_line ?? 1;
            const end = req.end_line ?? entry.totalLines;
            if (bodyCoveredInEpoch(entry, start, end)) {
              if (maxDuplicateReads > 0 && duplicateReadRequests >= maxDuplicateReads) {
                recordBlocked();
                readBudgetDenied++;
                syncReadStats();
                results.push({
                  path: req.path,
                  ok: false,
                  code: "read_duplicate_budget_exhausted",
                  error: `同 epoch 重复读取次数已达上限（${duplicateReadRequests}/${maxDuplicateReads}）：请直接使用上下文中已有内容。`,
                  budget: budgetSummary(),
                  workingSet: renderWorkingSet(8),
                });
                continue;
              }
              duplicateReadRequests++;
              dedupedReads++;
              stats.duplicateReads = (stats.duplicateReads ?? 0) + 1;
              syncReadStats();
              const dupPayload: Record<string, unknown> = {
                path: resolved.rel,
                ok: true,
                digest: currentDigest,
                deduped: true,
                unchanged: true,
                contentInContext: true,
                range: { start_line: start, end_line: Math.min(end, entry.totalLines) },
                budget: budgetSummary(),
                note: `请求范围仍在当前上下文（digest=${currentDigest}，epoch=${contextEpoch}）；请直接使用已读内容。`,
              };
              appendWorkingSetIfNewEpoch(dupPayload);
              results.push(dupPayload);
              continue;
            }
          }

          // 2) 压缩后重读（旧 epoch）：返回正文并计 rehydrate，不增加 unique file。
          const rehydrateStart = req.start_line ?? 1;
          const rehydrateEnd = req.end_line ?? entry?.totalLines ?? rehydrateStart;
          const isRehydrate = dedupeReads && sameDigest && entry !== undefined
            && req.summary !== true && !looksSummary
            && bodyCoveredAnyEpoch(entry, rehydrateStart, rehydrateEnd)
            && !bodyCoveredInEpoch(entry, rehydrateStart, rehydrateEnd);
          if (isRehydrate && rehydratedReads >= maxRehydrateReads) {
            recordBlocked();
            readBudgetDenied++;
            syncReadStats();
            results.push({
              path: req.path,
              ok: false,
              code: "read_rehydrate_budget_exhausted",
              finalizeRequired: true,
              error: `压缩后恢复读取预算已用尽（${rehydratedReads}/${maxRehydrateReads}）：请基于当前上下文中已有内容收敛输出。`,
              budget: budgetSummary(),
              workingSet: renderWorkingSet(8),
            });
            continue;
          }

          // 3) 唯一文件 / 行段 / 单文件行段预算。
          const isNewUniqueFile = !uniqueFilesRead.has(resolvedKey);
          if (isNewUniqueFile && uniqueFilesRead.size >= maxUniqueFiles) {
            recordBlocked();
            enterFinalize("read_files");
            readBudgetDenied++;
            syncReadStats();
            results.push({
              path: req.path,
              ok: false,
              code: "read_budget_exhausted",
              finalizeRequired: true,
              error: `唯一文件预算已用尽（${uniqueFilesRead.size}/${maxUniqueFiles}）：请复用已读内容并收敛输出，避免继续扩大读取范围。`,
              budget: budgetSummary(),
              workingSet: renderWorkingSet(8),
            });
            continue;
          }
          const perFileRangeCount = entry ? bodyRanges(entry).length : 0;
          const addsBodyRange = !looksSummary && req.summary !== true && !isRehydrate;
          if (addsBodyRange && entry && perFileRangeCount >= maxRangesPerFile) {
            recordBlocked();
            readBudgetDenied++;
            syncReadStats();
            results.push({
              path: req.path,
              ok: false,
              code: "read_range_budget_exhausted",
              finalizeRequired: true,
              error: `单文件行段预算已用尽（${perFileRangeCount}/${maxRangesPerFile}）：请合并行段或复用已读内容。`,
              budget: budgetSummary(),
              workingSet: renderWorkingSet(8),
            });
            continue;
          }
          if (rangeReads >= maxRangeReads) {
            recordBlocked();
            enterFinalize("read_ranges");
            readBudgetDenied++;
            syncReadStats();
            results.push({
              path: req.path,
              ok: false,
              code: "read_range_budget_exhausted",
              finalizeRequired: true,
              error: `行段读取预算已用尽（${rangeReads}/${maxRangeReads}）：请复用已读内容并收敛输出。`,
              budget: budgetSummary(),
              workingSet: renderWorkingSet(8),
            });
            continue;
          }

          // 4) 执行读取 → token 预算校验 → 记账。
          const result = await readOneFile(req, resolved, workspaceRoot, {
            maxLines: maxLinesPerRead,
            maxChars: maxCharsPerRead,
          });
          if (result.ok === true && typeof result.digest === "string") {
            const servedText = typeof result.content === "string"
              ? result.content
              : JSON.stringify({ head: result.head, outline: result.outline });
            const tokenEstimate = Math.max(1, Math.ceil(servedText.length / 4));
            if (readTokensServed + tokenEstimate > maxReadTokens) {
              recordBlocked();
              readBudgetDenied++;
              syncReadStats();
              results.push({
                path: req.path,
                ok: false,
                code: "read_token_budget_exhausted",
                finalizeRequired: true,
                error: `读取内容 token 预算已用尽（已用 ${readTokensServed} + 本次 ${tokenEstimate} > 上限 ${maxReadTokens}）：请缩小行段或基于已有证据收敛输出。`,
                budget: budgetSummary(),
                workingSet: renderWorkingSet(8),
              });
              continue;
            }
            const digest = result.digest;
            const isSummaryResult = result.summary === true;
            const totalLines = typeof result.totalLines === "number" ? result.totalLines : (entry?.totalLines ?? 0);
            const sizeBytes = typeof result.bytes === "number" ? result.bytes : (currentStatSize ?? entry?.sizeBytes ?? 0);
            if (!entry) {
              entry = {
                path: resolved.rel,
                digest,
                totalLines,
                sizeBytes,
                ranges: [],
                pinned: false,
                lastAccessedAt: Date.now(),
              };
              workingSet.set(resolvedKey, entry);
            } else {
              entry.path = resolved.rel;
              entry.digest = digest;
              entry.totalLines = totalLines;
              entry.sizeBytes = sizeBytes;
              entry.lastAccessedAt = Date.now();
            }
            uniqueFilesRead.add(resolvedKey);
            rangeReads++;
            if (isRehydrate) rehydratedReads++;
            readTokensServed += tokenEstimate;
            if (isSummaryResult) {
              const headEnd = typeof result.totalLines === "number"
                ? Math.min(40, result.totalLines)
                : Math.max(1, entry.totalLines);
              entry.ranges.push({
                startLine: 1,
                endLine: Math.max(1, headEnd),
                kind: "summary",
                deliveredEpoch: contextEpoch,
                contentTokensEstimate: tokenEstimate,
              });
              summaryCache.set(cacheKey, { digest, result });
            } else {
              const range = result.range as { start_line: number; end_line: number } | undefined;
              const rangeStart = range?.start_line ?? req.start_line ?? 1;
              const rangeEnd = range?.end_line ?? req.end_line ?? Math.max(1, totalLines);
              if (dedupeReads && !isRehydrate) {
                const hadOverlap = entry.ranges.some((r) => r.kind !== "summary" && r.deliveredEpoch === contextEpoch
                  && rangeStart <= r.endLine && rangeEnd >= r.startLine);
                if (hadOverlap) {
                  overlapRanges++;
                  result.overlap = true;
                }
              }
              const kind: WorkingSetRange["kind"] = rangeStart <= 1 && rangeEnd >= totalLines ? "full" : "slice";
              if (isRehydrate) {
                for (const r of entry.ranges) {
                  if (r.kind !== "summary" && rangeStart <= r.endLine && rangeEnd >= r.startLine)
                    r.deliveredEpoch = contextEpoch;
                }
              }
              entry.ranges.push({
                startLine: rangeStart,
                endLine: rangeEnd,
                kind,
                deliveredEpoch: contextEpoch,
                contentTokensEstimate: tokenEstimate,
              });
              if (entry.ranges.length > 32) entry.ranges = entry.ranges.slice(-32);
            }
            result.contentInContext = true;
            result.budget = budgetSummary();
            if (isRehydrate) result.rehydrate = true;
            recordEvidence("read:" + resolved.rel);
            syncReadStats();
            appendWorkingSetIfNewEpoch(result);
          }
          results.push(result);
        }
        return JSON.stringify(results);
      },
    });
  }

  if (!denied.has("list_dir")) {
    tools.push({
      name: "list_dir",
      description:
        "List a workspace directory tree (dirs first). Excludes .git/node_modules/BuildOutput/Data/.VSCodeCounter by default. " +
        "Use this instead of shell/powershell commands to explore directories.",
      inputSchema: {
        type: "object",
        properties: {
          path: { type: "string", description: "Workspace-relative directory (default '.')." },
          depth: { type: "integer", description: "Recursion depth 1..4 (default 1)." },
          ignore: { type: "array", items: { type: "string" }, description: "Extra directory names to ignore." },
          max_entries: { type: "integer", description: "Entry cap 1..500 (default 200)." },
        },
      },
      async execute(input: unknown): Promise<unknown> {
        const obj = input && typeof input === "object" ? input as Record<string, unknown> : {};
        beginToolCall();
        const modeDeny = toolModeDenied();
        if (modeDeny) {
          recordBlocked();
          return JSON.stringify({ ok: false, ...deniedPayload(modeDeny) });
        }
        const budgetDeny = budgetDenied();
        if (budgetDeny) {
          recordBlocked();
          return JSON.stringify({ ok: false, ...deniedPayload(budgetDeny) });
        }
        const rawPath = typeof obj.path === "string" && obj.path.trim() ? obj.path.trim() : ".";
        const resolved = resolveWorkspacePath(rawPath, workspaceRoot);
        if (!resolved.ok) {
          stats.pathGuardRejects = (stats.pathGuardRejects ?? 0) + 1;
          return JSON.stringify({ ok: false, path: rawPath, code: resolved.code, error: resolved.error, workspaceRoot });
        }
        stats.listDirCalls = (stats.listDirCalls ?? 0) + 1;
        recordEvidence("list_dir:" + resolved.rel);
        const depth = clampInt(obj.depth, 1, 1, 4);
        const limit = clampInt(obj.max_entries, 200, 1, 500);
        const ignore = parseIgnoreList(obj.ignore);
        let stat: fs.Stats;
        try { stat = await fs.promises.stat(resolved.abs); } catch (err: any) {
          return JSON.stringify({ ok: false, path: resolved.rel, workspaceRoot, error: err?.code ? `${err.code}: ${err.message}` : String(err) });
        }
        if (!stat.isDirectory()) {
          return JSON.stringify({ ok: false, path: resolved.rel, workspaceRoot, error: "Path is not a directory" });
        }
        const entries: ListDirEntry[] = [];
        const truncated = await collectDir(workspaceRoot, resolved.abs, depth, ignore, entries, limit);
        return JSON.stringify({
          ok: true,
          workspaceRoot,
          path: resolved.rel,
          depth,
          entryCount: entries.length,
          truncated,
          entries,
        });
      },
    });
  }

  if (!denied.has("glob")) {
    tools.push({
      name: "glob",
      description:
        "Find files by path glob under the workspace (supports **, *, ?, {a,b}). Example: {pattern:'src/modules/sample/**/*.ts'}. " +
        "Excludes build/generated folders. Returns workspace-relative file paths.",
      inputSchema: {
        type: "object",
        properties: {
          pattern: { type: "string", description: "Glob pattern relative to workspaceRoot (or relative to path when path is provided)." },
          path: { type: "string", description: "Optional workspace-relative base directory." },
          max_results: { type: "integer", description: "Result cap 1..1000 (default 300)." },
        },
        required: ["pattern"],
      },
      async execute(input: unknown): Promise<unknown> {
        const obj = input && typeof input === "object" ? input as Record<string, unknown> : {};
        const pattern = typeof obj.pattern === "string" ? obj.pattern.trim() : "";
        if (!pattern) return JSON.stringify({ ok: false, error: "pattern 不能为空" });
        beginToolCall();
        const modeDeny = toolModeDenied();
        if (modeDeny) {
          recordBlocked();
          return JSON.stringify({ ok: false, ...deniedPayload(modeDeny) });
        }
        const budgetDeny = budgetDenied();
        if (budgetDeny) {
          recordBlocked();
          return JSON.stringify({ ok: false, ...deniedPayload(budgetDeny) });
        }
        const baseRaw = typeof obj.path === "string" && obj.path.trim() ? obj.path.trim() : ".";
        const resolved = resolveWorkspacePath(baseRaw, workspaceRoot);
        if (!resolved.ok) {
          stats.pathGuardRejects = (stats.pathGuardRejects ?? 0) + 1;
          return JSON.stringify({ ok: false, pattern, path: baseRaw, code: resolved.code, error: resolved.error, workspaceRoot });
        }
        stats.globCalls = (stats.globCalls ?? 0) + 1;
        recordEvidence("glob:" + pattern + " @" + resolved.rel);
        const limit = clampInt(obj.max_results, 300, 1, 1000);
        const baseIsDir = await fs.promises.stat(resolved.abs).then((s) => s.isDirectory()).catch(() => false);
        if (!baseIsDir && !resolved.rel.toLowerCase().endsWith(".md") && pattern.includes("*")) {
          return JSON.stringify({ ok: false, pattern, path: resolved.rel, workspaceRoot, error: "base path 不是目录" });
        }
        const files: string[] = [];
        if (baseIsDir) {
          await walkFiles(resolved.abs, files, { maxFiles: 6000, workspaceRoot });
        } else {
          files.push(resolved.abs);
        }
        const matched: string[] = [];
        let truncated = false;
        const baseRel = resolved.rel === "." ? "" : resolved.rel + "/";
        for (const file of files) {
          const wsRel = path.relative(workspaceRoot, file).replace(/\\/g, "/");
          if (isExcludedFile(wsRel)) continue;
          const localRel = baseRel && wsRel.startsWith(baseRel) ? wsRel.slice(baseRel.length) : wsRel;
          if (!matchesGlob(localRel, pattern) && !matchesGlob(wsRel, pattern)) continue;
          if (matched.length >= limit) {
            truncated = true;
            break;
          }
          matched.push(wsRel);
        }
        matched.sort();
        return JSON.stringify({
          ok: true,
          workspaceRoot,
          pattern,
          base: resolved.rel,
          count: matched.length,
          truncated,
          files: matched,
        });
      },
    });
  }

  if (!denied.has("read_outline")) {
    tools.push({
      name: "read_outline",
      description:
        "Return a lightweight outline of a file: Markdown heading tree with line numbers (and first-line previews), " +
        "or TS/JS/C# exported symbols/classes/functions/methods with line numbers. Prefer this before reading large files.",
      inputSchema: {
        type: "object",
        properties: { path: { type: "string", description: "Workspace-relative file path." } },
        required: ["path"],
      },
      async execute(input: unknown): Promise<unknown> {
        const obj = input && typeof input === "object" ? input as Record<string, unknown> : {};
        const rawPath = typeof obj.path === "string" ? obj.path.trim() : "";
        if (!rawPath) return JSON.stringify({ ok: false, error: "path 不能为空" });
        beginToolCall();
        const modeDeny = toolModeDenied();
        if (modeDeny) {
          recordBlocked();
          return JSON.stringify({ ok: false, path: rawPath, ...deniedPayload(modeDeny) });
        }
        const budgetDeny = budgetDenied();
        if (budgetDeny) {
          recordBlocked();
          return JSON.stringify({ ok: false, path: rawPath, ...deniedPayload(budgetDeny) });
        }
        const resolved = resolveWorkspacePath(rawPath, workspaceRoot);
        if (!resolved.ok) {
          stats.pathGuardRejects = (stats.pathGuardRejects ?? 0) + 1;
          return JSON.stringify({ ok: false, path: rawPath, code: resolved.code, error: resolved.error, workspaceRoot });
        }
        stats.outlineCalls = (stats.outlineCalls ?? 0) + 1;
        recordEvidence("outline:" + resolved.rel);
        try {
          const stat = await fs.promises.stat(resolved.abs);
          if (!stat.isFile()) return JSON.stringify({ ok: false, path: resolved.rel, error: "Path is not a file" });
          if (stat.size > 4_000_000) return JSON.stringify({ ok: false, path: resolved.rel, error: `File too large (${stat.size} bytes)` });
          const digest = await fileDigest(resolved.abs, stat);
          const raw = await fs.promises.readFile(resolved.abs, "utf8");
          if (raw.slice(0, 8000).includes("\u0000")) return JSON.stringify({ ok: false, path: resolved.rel, error: "Binary file is not supported" });
          const lines = splitLines(raw);
          const markdown = isMarkdownPath(resolved.rel);
          const outline = extractOutline(resolved.rel, lines, 200);
          return JSON.stringify({
            ok: true,
            workspaceRoot,
            path: resolved.rel,
            digest,
            kind: markdown ? "markdown" : path.extname(resolved.rel).slice(1).toLowerCase() || "text",
            totalLines: lines.length,
            outline,
            ...(markdown ? { sections: extractMarkdownSections(lines, 80) } : {}),
            truncated: false,
          });
        } catch (err: any) {
          return JSON.stringify({ ok: false, path: resolved.rel, workspaceRoot, error: err?.code ? `${err.code}: ${err.message}` : String(err) });
        }
      },
    });
  }

  // ProgressSupervisor：连续无进展调用（未新增唯一文件/行段/编辑写入）触发收敛，避免纯搜索空转烧到 maxIterations。
  const progressVector = (): string => JSON.stringify([
    uniqueFilesRead.size,
    rangeReads,
    rehydratedReads,
    stats.editorCalls ?? 0,
    stats.bytesWritten ?? 0,
  ]);
  let lastProgressVector = progressVector();
  let noProgressCalls = 0;
  const wrapped = tools.map((tool) => ({
    ...tool,
    async execute(input: unknown): Promise<unknown> {
      const result = await tool.execute(input);
      const nowVector = progressVector();
      if (nowVector !== lastProgressVector) {
        lastProgressVector = nowVector;
        noProgressCalls = 0;
      } else {
        noProgressCalls += 1;
        stats.noProgressCalls = noProgressCalls;
        if (maxNoProgressCalls > 0 && noProgressCalls >= maxNoProgressCalls) {
          enterFinalize("progress_stalled");
        }
      }
      return result;
    },
  }));
  return wrapped;
}
