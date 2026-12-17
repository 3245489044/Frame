/**
 * workspace-tools — 宿主侧 search_codebase / read_files 覆盖实现。
 *
 * 目标：搜索根覆盖整个仓库（Product/Projects/Docs/Frame 等），尊重 .gitignore 并排除构建产物；
 * read_files 逐文件返回 {path, ok, error, digest, range, content/summary}，不因单文件失败拖垮整批。
 * 两个工具兼容 SDK 内置工具名与主要输入形状，通过 localRuntime.extraTools 注入并关闭内置同名工具。
 */

import * as crypto from "crypto";
import * as fs from "fs";
import * as path from "path";
import { spawn } from "child_process";

export interface WorkspaceToolLike {
  name: string;
  description: string;
  inputSchema: Record<string, unknown>;
  execute: (input: unknown) => Promise<unknown>;
}

export interface ToolBudgetStats {
  toolCalls?: number;
  readFiles?: number;
  dedupedReads?: number;
  blockedCalls?: number;
}

export interface WorkspaceToolBudget {
  /** 每任务 search_codebase + read_files 调用上限（默认 40，可用 AGENT_TOOL_MAX_TOOL_CALLS 覆盖）。 */
  maxToolCalls?: number;
  /** 每任务 read_files 文件请求上限（默认 30，可用 AGENT_TOOL_MAX_READ_FILES 覆盖）。 */
  maxReadFiles?: number;
  /** 相同文件/范围/摘要模式且 digest 未变时省略重复全文（默认 true）。 */
  dedupeReads?: boolean;
}

export interface WorkspaceToolOptions {
  cwd?: string;
  denied?: ReadonlySet<string>;
  searchTimeoutMs?: number;
  maxResults?: number;
  /**
   * 探索守卫（对象可被 sdk-transport 动态更新）：
   * - explorationBlocked: 预算软阈值 85% 后限制新增大范围探索；
   * - explorationDeadlineAt: 墙钟截止时间（毫秒），到点后为编辑/收尾预留时间；
   * - stats: 本次运行工具预算统计（只写观测，供诊断）。
   */
  guard?: {
    explorationBlocked?: boolean;
    explorationDeadlineAt?: number;
    stats?: ToolBudgetStats;
  };
  budget?: WorkspaceToolBudget;
}

const DEFAULT_MAX_TOOL_CALLS = 40;
const DEFAULT_MAX_READ_FILES = 30;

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

const EXCLUDED_DIRS = new Set([
  ".git", "node_modules", "vendor", "dist", "build", "BuildOutput", "bin", "obj",
  ".next", "coverage", ".turbo", ".cache", "target", "out", "Data", ".venv", "venv", "__pycache__",
]);
const EXCLUDED_FILE_PATTERNS = [
  "!**/BuildOutput/**", "!**/node_modules/**", "!**/dist/**", "!**/build/**",
  "!**/bin/**", "!**/obj/**", "!**/chunks/**", "!**/*.min.js", "!Data/**",
];

export function resolveWorkspaceRoot(start?: string): string {
  let current = path.resolve(start || process.cwd());
  for (let i = 0; i < 12; i++) {
    if (fs.existsSync(path.join(current, "Frame")) && fs.existsSync(path.join(current, "Projects"))) {
      return current;
    }
    const parent = path.dirname(current);
    if (parent === current) break;
    current = parent;
  }
  return path.resolve(start || process.cwd());
}

interface SearchQuery {
  pattern: string;
  path?: string;
  glob?: string;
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
    if (Array.isArray(obj.queries)) {
      return obj.queries
        .map((item) => (typeof item === "string" ? { pattern: item } : normalizeQueryObject(item)))
        .filter((q): q is SearchQuery => !!q && q.pattern.trim().length > 0);
    }
    if (typeof obj.queries === "string") return [{ pattern: obj.queries }];
    const single = normalizeQueryObject(obj);
    return single ? [single] : [];
  }
  return [];
}

function normalizeQueryObject(value: unknown): SearchQuery | null {
  if (!value || typeof value !== "object") return null;
  const obj = value as Record<string, unknown>;
  const pattern = obj.pattern ?? obj.query ?? obj.regex ?? obj.q;
  if (typeof pattern !== "string" || !pattern.trim()) return null;
  const subPath = typeof obj.path === "string" ? obj.path : undefined;
  const glob = typeof obj.glob === "string" ? obj.glob : undefined;
  return { pattern, path: subPath, glob };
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
      "--json", "--context=2", "--max-count=1", "-i",
      ...EXCLUDED_FILE_PATTERNS.flatMap((g) => ["-g", g]),
      ...(query.glob ? ["-g", query.glob] : []),
      query.pattern, target,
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

interface RgMatch {
  file: string;
  line: number;
  column: number;
  context: string[];
}

function parseRgJson(stdout: string, workspaceRoot: string, maxResults: number): RgMatch[] {
  const matches: RgMatch[] = [];
  const byFileLine = new Map<string, RgMatch>();
  for (const rawLine of stdout.split(/\r?\n/)) {
    const line = rawLine.trim();
    if (!line) continue;
    let obj: any;
    try { obj = JSON.parse(line); } catch { continue; }
    if (obj.type === "match") {
      if (matches.length >= maxResults) break;
      const rel = String(obj.data?.path?.text ?? "").replace(/\\/g, "/");
      const abs = path.isAbsolute(rel) ? rel : path.join(workspaceRoot, rel);
      const file = path.relative(workspaceRoot, abs).replace(/\\/g, "/");
      const lineNo = Number(obj.data?.line_number ?? 0);
      const sub = Array.isArray(obj.data?.submatches) && obj.data.submatches.length > 0
        ? Number(obj.data.submatches[0].start ?? 0) + 1 : 1;
      const text = String(obj.data?.lines?.text ?? "").replace(/\r?\n$/, "");
      const match: RgMatch = { file, line: lineNo, column: sub, context: [`> ${lineNo}: ${text}`] };
      matches.push(match);
      byFileLine.set(`${file}:${lineNo}`, match);
    } else if (obj.type === "context") {
      const rel = String(obj.data?.path?.text ?? "").replace(/\\/g, "/");
      const abs = path.isAbsolute(rel) ? rel : path.join(workspaceRoot, rel);
      const file = path.relative(workspaceRoot, abs).replace(/\\/g, "/");
      const lineNo = Number(obj.data?.line_number ?? 0);
      const text = String(obj.data?.lines?.text ?? "").replace(/\r?\n$/, "");
      for (let i = matches.length - 1; i >= 0 && i >= matches.length - 8; i--) {
        const m = matches[i];
        if (m.file === file && Math.abs(m.line - lineNo) <= 2) {
          if (lineNo < m.line) m.context.unshift(`  ${lineNo}: ${text}`);
          else m.context.push(`  ${lineNo}: ${text}`);
          break;
        }
      }
    }
  }
  return matches;
}

async function walkFiles(dir: string, out: string[], depth = 0): Promise<void> {
  if (depth > 16 || out.length > 25000) return;
  let entries: fs.Dirent[];
  try { entries = await fs.promises.readdir(dir, { withFileTypes: true }); } catch { return; }
  for (const entry of entries) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) {
      if (EXCLUDED_DIRS.has(entry.name)) continue;
      await walkFiles(full, out, depth + 1);
    } else if (entry.isFile()) {
      if (entry.name.endsWith(".min.js")) continue;
      out.push(full);
    }
  }
}

async function fallbackSearch(
  query: SearchQuery, workspaceRoot: string, maxResults: number
): Promise<{ matches: RgMatch[]; searchedFiles: number }> {
  let regex: RegExp;
  try { regex = new RegExp(query.pattern, "gim"); } catch (err) {
    throw new Error(`Invalid regex pattern: ${query.pattern}. ${err instanceof Error ? err.message : String(err)}`);
  }
  const files: string[] = [];
  const base = query.path ? path.resolve(workspaceRoot, query.path) : workspaceRoot;
  try {
    const stat = await fs.promises.stat(base);
    if (stat.isFile()) files.push(base);
    else await walkFiles(base, files);
  } catch { /* ignore */ }
  const matches: RgMatch[] = [];
  let searched = 0;
  for (const file of files) {
    if (matches.length >= maxResults) break;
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
        const from = Math.max(0, i - 2);
        const to = Math.min(lines.length - 1, i + 2);
        const context: string[] = [];
        for (let j = from; j <= to; j++) {
          context.push(`${j === i ? ">" : " "} ${j + 1}: ${lines[j].slice(0, 400)}`);
        }
        matches.push({
          file: path.relative(workspaceRoot, file).replace(/\\/g, "/"),
          line: i + 1,
          column: hit.index + 1,
          context,
        });
        if (matches.length >= maxResults) break;
      }
    } catch { /* skip unreadable */ }
  }
  return { matches, searchedFiles: searched };
}

async function searchOne(
  query: SearchQuery, workspaceRoot: string, maxResults: number, timeoutMs: number
): Promise<{ query: string; result: string; success: boolean; error?: string }> {
  try {
    const rg = await runRg(query, workspaceRoot, maxResults, timeoutMs);
    let matches: RgMatch[] = [];
    let searchedText = "";
    if (rg.ok) {
      matches = parseRgJson(rg.stdout, workspaceRoot, maxResults);
      searchedText = `workspace=${workspaceRoot} (rg, ${matches.length} match${matches.length === 1 ? "" : "es"})`;
    } else {
      const fallback = await fallbackSearch(query, workspaceRoot, maxResults);
      matches = fallback.matches;
      searchedText = `workspace=${workspaceRoot} (fallback scan, searched ${fallback.searchedFiles} files)`;
    }
    if (matches.length === 0) {
      return {
        query: query.pattern,
        success: true,
        result: `No results found for pattern: ${query.pattern}\n${searchedText}\n` +
          `tip: 搜索根覆盖 Product/Projects/Docs/Frame；已忽略 .gitignore、BuildOutput、node_modules、dist、build 等构建产物。`,
      };
    }
    const lines: string[] = [`Found ${matches.length} result${matches.length === 1 ? "" : "s"} for pattern: ${query.pattern}`, searchedText, ""];
    for (const m of matches) {
      lines.push(`${m.file}:${m.line}:${m.column}`);
      lines.push(...m.context);
      lines.push("");
    }
    if (matches.length >= maxResults) lines.push(`(Showing first ${maxResults} results. Refine your search or narrow path.)`);
    return { query: query.pattern, success: true, result: lines.join("\n") };
  } catch (err) {
    return {
      query: query.pattern,
      success: false,
      result: "",
      error: `Search failed: ${err instanceof Error ? err.message : String(err)}`,
    };
  }
}

const digestCache = new Map<string, { mtimeMs: number; size: number; digest: string }>();

async function fileDigest(filePath: string, stat: fs.Stats): Promise<string> {
  const cached = digestCache.get(filePath);
  if (cached && cached.mtimeMs === stat.mtimeMs && cached.size === stat.size) return cached.digest;
  const data = await fs.promises.readFile(filePath);
  const digest = "sha256:" + crypto.createHash("sha256").update(data).digest("hex");
  digestCache.set(filePath, { mtimeMs: stat.mtimeMs, size: stat.size, digest });
  return digest;
}

interface ReadFileRequest {
  path: string;
  start_line?: number | null;
  end_line?: number | null;
  summary?: boolean | null;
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

async function readOneFile(req: ReadFileRequest, workspaceRoot: string): Promise<Record<string, unknown>> {
  const resolved = path.isAbsolute(req.path) ? path.normalize(req.path) : path.resolve(workspaceRoot, req.path);
  const displayPath = path.relative(workspaceRoot, resolved).replace(/\\/g, "/") || resolved;
  try {
    const stat = await fs.promises.stat(resolved);
    if (!stat.isFile()) return { path: displayPath, ok: false, error: `Path is not a file: ${resolved}` };
    if (stat.size > 4_000_000) {
      return { path: displayPath, ok: false, error: `File too large (${stat.size} bytes; max 4000000)` };
    }
    const digest = await fileDigest(resolved, stat);
    const raw = await fs.promises.readFile(resolved, "utf8");
    if (raw.slice(0, 8000).includes("\u0000")) {
      return { path: displayPath, ok: false, error: "Binary file is not supported", digest };
    }
    const lines = raw.split(/\r?\n/);
    if (lines.length > 0 && lines[lines.length - 1] === "") lines.pop();
    const totalLines = lines.length;
    const summaryMode = req.summary === true || (req.start_line == null && req.end_line == null && totalLines > 400);
    if (summaryMode) {
      const headCount = Math.min(60, totalLines);
      const head = lines.slice(0, headCount);
      const symbolLines: string[] = [];
      const symbolRe = /^\s*(export\s+|declare\s+)?(async\s+)?(function|class|interface|type|enum|struct|public|private|protected|def|const|let|var)\b/;
      for (let i = 0; i < lines.length && symbolLines.length < 40; i++) {
        if (symbolRe.test(lines[i])) symbolLines.push(`${i + 1}: ${lines[i].trim().slice(0, 200)}`);
      }
      return {
        path: displayPath,
        ok: true,
        digest,
        summary: true,
        totalLines,
        bytes: stat.size,
        head,
        symbols: symbolLines,
        truncated: totalLines > headCount,
        hint: `summary view: 用 start_line/end_line 读取指定范围（共 ${totalLines} 行）`,
      };
    }
    let start = req.start_line ?? 1;
    let end = req.end_line ?? totalLines;
    start = Math.max(1, Math.min(totalLines || 1, start));
    end = Math.max(start, Math.min(totalLines || 1, end));
    const capLines = 600;
    const cappedEnd = Math.min(end, start + capLines - 1);
    const slice = lines.slice(start - 1, cappedEnd);
    const maxChars = 120_000;
    let content = slice.join("\n");
    let truncated = cappedEnd < end;
    if (content.length > maxChars) {
      content = content.slice(0, maxChars);
      truncated = true;
    }
    return {
      path: displayPath,
      ok: true,
      digest,
      range: { start_line: start, end_line: cappedEnd, requested_end_line: end },
      totalLines,
      bytes: stat.size,
      content,
      truncated,
    };
  } catch (err: any) {
    const message = err && typeof err.code === "string" ? `${err.code}: ${err.message}` : err instanceof Error ? err.message : String(err);
    return { path: displayPath, ok: false, error: message };
  }
}

export function createWorkspaceTools(options: WorkspaceToolOptions = {}): WorkspaceToolLike[] {
  const workspaceRoot = resolveWorkspaceRoot(options.cwd);
  const denied = new Set(Array.from(options.denied ?? []).map((n) => n.trim().toLowerCase()));
  const maxResults = options.maxResults ?? 100;
  const timeoutMs = options.searchTimeoutMs ?? 30000;
  const maxToolCalls = options.budget?.maxToolCalls ?? envPositiveInt("AGENT_TOOL_MAX_TOOL_CALLS", DEFAULT_MAX_TOOL_CALLS);
  const maxReadFiles = options.budget?.maxReadFiles ?? envPositiveInt("AGENT_TOOL_MAX_READ_FILES", DEFAULT_MAX_READ_FILES);
  const dedupeReads = options.budget?.dedupeReads ?? envFlag("AGENT_TOOL_DEDUPE_READS", true);
  const stats: ToolBudgetStats = options.guard?.stats ?? {};
  if (options.guard) options.guard.stats = stats;
  let toolCalls = 0;
  let readFiles = 0;
  let dedupedReads = 0;
  const readCache = new Map<string, { digest: string; result: Record<string, unknown> }>();
  const tools: WorkspaceToolLike[] = [];

  const budgetDeniedReason = (): string | null => {
    if (options.guard?.explorationBlocked) {
      return "预算阈值已达 85%：已限制新增大范围搜索/读取；请基于已有结果收敛并输出当前结论/未完成项。";
    }
    const deadline = options.guard?.explorationDeadlineAt;
    if (typeof deadline === "number" && deadline > 0 && Date.now() >= deadline) {
      return "探索阶段时间预算已用尽（后半程预留给编辑/验证）：已限制继续搜索/读取；请基于已有证据立即编辑、验证并收敛输出。";
    }
    if (toolCalls >= maxToolCalls) {
      return `工具调用预算已用尽（${toolCalls}/${maxToolCalls}）：请停止继续探索，基于已有证据直接编辑/验证并输出结论。`;
    }
    return null;
  };
  const recordBlocked = (): void => {
    stats.blockedCalls = (stats.blockedCalls ?? 0) + 1;
  };
  const beginToolCall = (): void => {
    toolCalls++;
    stats.toolCalls = toolCalls;
  };

  if (!denied.has("search_codebase")) {
    tools.push({
      name: "search_codebase",
      description:
        "Perform regex pattern searches across the entire repository workspace (Product/Projects/Docs/Frame). " +
        "Respects .gitignore and excludes build artifacts (BuildOutput/node_modules/dist/build). " +
        "Returns file:line:column with surrounding context lines; supports parallel queries. " +
        "Bounded by per-task tool-call and exploration-time budgets; reuse prior results before re-searching.",
      inputSchema: {
        type: "object",
        properties: {
          queries: {
            oneOf: [
              { type: "array", items: { type: "string" } },
              { type: "string" },
            ],
            description: "Regex patterns to search; prefer multiple queries in one call.",
          },
        },
        required: ["queries"],
      },
      async execute(input: unknown): Promise<unknown> {
        const queries = normalizeQueries(input);
        if (queries.length === 0) return JSON.stringify([{ query: "", success: false, error: "queries 不能为空" }]);
        const deniedReason = budgetDeniedReason();
        if (deniedReason) {
          recordBlocked();
          return JSON.stringify(queries.map((q) => ({
            query: q.pattern,
            success: false,
            error: deniedReason,
          })));
        }
        beginToolCall();
        return JSON.stringify(await Promise.all(queries.map((q) => searchOne(q, workspaceRoot, maxResults, timeoutMs))));
      },
    });
  }

  if (!denied.has("read_files")) {
    tools.push({
      name: "read_files",
      description:
        "Read text files at absolute or workspace-relative paths. Each file returns an independent result " +
        "{path, ok, error, digest, range, content|summary}. Supports start_line/end_line (1-based inclusive) " +
        "and summary=true (head + symbol outline + line count). Large files default to summary; page with line ranges. " +
        "Repeated identical reads with unchanged digest are deduplicated; bounded by per-task file/tool/time budgets.",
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
        const deniedReason = budgetDeniedReason();
        if (deniedReason) {
          recordBlocked();
          return JSON.stringify(requests.map((req) => ({
            path: req.path,
            ok: false,
            error: deniedReason,
          })));
        }
        beginToolCall();
        const results: Record<string, unknown>[] = [];
        for (const req of requests) {
          const resolved = path.isAbsolute(req.path) ? path.normalize(req.path) : path.resolve(workspaceRoot, req.path);
          const cacheKey = [
            resolved,
            req.start_line ?? "",
            req.end_line ?? "",
            req.summary === true ? "summary" : req.summary === false ? "full" : "auto",
          ].join("|");
          if (dedupeReads && readCache.has(cacheKey)) {
            const cached = readCache.get(cacheKey)!;
            try {
              const stat = await fs.promises.stat(resolved);
              if (stat.isFile() && stat.size <= 4_000_000 && (await fileDigest(resolved, stat)) === cached.digest) {
                dedupedReads++;
                stats.dedupedReads = dedupedReads;
                results.push({
                  path: cached.result.path,
                  ok: true,
                  digest: cached.digest,
                  deduped: true,
                  ...(cached.result.summary === true ? { summary: true, totalLines: cached.result.totalLines, bytes: cached.result.bytes } : {}),
                  ...(cached.result.range ? { range: cached.result.range } : {}),
                  ...(cached.result.truncated !== undefined ? { truncated: cached.result.truncated } : {}),
                  note: `内容未变化（digest=${cached.digest}），已省略重复全文；如确需重读请调整 start_line/end_line 或 summary。`,
                });
                continue;
              }
            } catch {
              // 文件不可访问/已不存在：回落正常读取并返回显式错误。
            }
          }
          if (readFiles >= maxReadFiles) {
            recordBlocked();
            results.push({
              path: req.path,
              ok: false,
              error: `读取文件预算已用尽（${readFiles}/${maxReadFiles}）：请复用已读 digest 内容并收敛输出，避免继续扩大读取范围。`,
            });
            continue;
          }
          readFiles++;
          stats.readFiles = readFiles;
          const result = await readOneFile(req, workspaceRoot);
          if (result.ok === true && typeof result.digest === "string") {
            readCache.set(cacheKey, { digest: result.digest, result });
          }
          results.push(result);
        }
        return JSON.stringify(results);
      },
    });
  }

  return tools;
}
