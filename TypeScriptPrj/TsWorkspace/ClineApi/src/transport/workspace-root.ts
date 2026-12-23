/**
 * workspace-root — 工作区根单一真源与路径作用域守卫。
 *
 * 优先级：AGENT_TOOL_WORKTREE_PATH > AGENT_TOOL_WORKSPACE_ROOT > 调用方/CLINE_CWD/配置 cwd。
 * 相对路径一律相对工作区根解析；绝对路径必须落在工作区根内；
 * ownedPaths/readOnlyPaths 来自宿主环境变量，写前拒绝只读/越权路径。
 */

import * as fs from "fs";
import * as path from "path";

function envText(name: string): string | undefined {
  const raw = process.env[name];
  if (typeof raw !== "string") return undefined;
  const trimmed = raw.trim();
  return trimmed.length > 0 ? trimmed : undefined;
}

/** 显式工作区根（宿主下发）：worktree 优先，其次 AGENT_TOOL_WORKSPACE_ROOT。 */
export function explicitWorkspaceRoot(): string | undefined {
  const worktree = envText("AGENT_TOOL_WORKTREE_PATH");
  if (worktree) {
    try {
      if (fs.existsSync(worktree)) return path.resolve(worktree);
    } catch {
      // 路径不可访问时继续尝试下一优先级。
    }
  }
  const root = envText("AGENT_TOOL_WORKSPACE_ROOT");
  if (root) return path.resolve(root);
  return undefined;
}

/**
 * 解析工作区根：显式环境变量优先；否则从起始目录向上回溯包含 Frame + Projects 的仓库根。
 */
export function resolveWorkspaceRoot(start?: string): string {
  const explicit = explicitWorkspaceRoot();
  if (explicit) return explicit;
  let current = path.resolve(start || envText("CLINE_CWD") || process.cwd());
  for (let i = 0; i < 12; i++) {
    try {
      if (fs.existsSync(path.join(current, "Frame")) && fs.existsSync(path.join(current, "Projects"))) {
        return current;
      }
    } catch {
      // 忽略不可访问目录。
    }
    const parent = path.dirname(current);
    if (parent === current) break;
    current = parent;
  }
  return path.resolve(start || process.env["CLINE_CWD"] || process.cwd());
}

export interface ResolvedWorkspacePath {
  ok: boolean;
  abs: string;
  rel: string;
  error?: string;
  code?: "empty_path" | "path_outside_workspace";
}

function isInsideRoot(root: string, target: string): boolean {
  const rel = path.relative(root, target);
  if (rel === "") return true;
  return !rel.startsWith("..") && !path.isAbsolute(rel);
}

/** 将输入路径解析为工作区根内的绝对路径 + 规范化相对路径（正斜杠）。 */
export function resolveWorkspacePath(input: string, workspaceRoot: string): ResolvedWorkspacePath {
  const raw = typeof input === "string" ? input.trim() : "";
  if (!raw) {
    return { ok: false, abs: "", rel: "", error: "路径为空", code: "empty_path" };
  }
  const root = path.resolve(workspaceRoot);
  const abs = path.isAbsolute(raw) ? path.resolve(raw) : path.resolve(root, raw);
  if (!isInsideRoot(root, abs)) {
    return {
      ok: false,
      abs,
      rel: raw,
      error: `路径超出工作区根（workspaceRoot=${root}）：${raw}。相对路径一律相对 workspaceRoot 解析，禁止 .. 或工作区外绝对路径。`,
      code: "path_outside_workspace",
    };
  }
  const rel = path.relative(root, abs).replace(/\\/g, "/") || ".";
  return { ok: true, abs, rel };
}

function parsePathList(raw: string | undefined): string[] {
  if (!raw) return [];
  const result: string[] = [];
  for (const part of raw.split(/[;\r\n]+/)) {
    const normalized = part.trim().replace(/\\/g, "/").replace(/^\.\//, "").replace(/\/+$/, "");
    if (!normalized) continue;
    if (!result.some((existing) => existing.toLowerCase() === normalized.toLowerCase())) {
      result.push(normalized);
    }
  }
  return result;
}

function matchesPrefix(candidate: string, prefix: string): boolean {
  const c = candidate.replace(/\\/g, "/").replace(/^\.\//, "").toLowerCase();
  const p = prefix.replace(/\\/g, "/").replace(/^\.\//, "").replace(/\/+$/, "").toLowerCase();
  if (!p) return false;
  return c === p || c.startsWith(p + "/");
}

export interface PathScopeDecision {
  allowed: boolean;
  reason?: "read_only_path" | "path_outside_owned_scope";
  ownedPaths: string[];
  readOnlyPaths: string[];
}

/** 写/读路径作用域判定：ownedPaths 非空时写仅允许落在其中；readOnlyPaths 拒绝写入。 */
export function checkPathScope(relPath: string, mode: "read" | "write"): PathScopeDecision {
  const ownedPaths = parsePathList(envText("AGENT_TOOL_OWNED_PATHS") ?? envText("AGENT_TOOL_ALLOWED_PATHS"));
  const readOnlyPaths = parsePathList(envText("AGENT_TOOL_READONLY_PATHS"));
  const canonical = relPath.replace(/\\/g, "/").replace(/^\.\//, "");
  if (readOnlyPaths.some((prefix) => matchesPrefix(canonical, prefix))) {
    return {
      allowed: mode === "read",
      reason: mode === "read" ? "read_only_path" : "read_only_path",
      ownedPaths,
      readOnlyPaths,
    };
  }
  if (mode === "write" && ownedPaths.length > 0 && !ownedPaths.some((prefix) => matchesPrefix(canonical, prefix))) {
    return { allowed: false, reason: "path_outside_owned_scope", ownedPaths, readOnlyPaths };
  }
  return { allowed: true, ownedPaths, readOnlyPaths };
}

/** 给 system prompt 注入的工作区/工具导航/预算提示（模型不再猜根路径）。 */
export function buildWorkspacePromptSection(info: {
  workspaceRoot: string;
  maxToolCalls?: number;
  maxReadFiles?: number;
  maxUniqueFiles?: number;
  maxRangeReads?: number;
  maxRangesPerFile?: number;
  maxRehydrateReads?: number;
  maxReadTokens?: number;
  maxSearchQueries?: number;
  maxIterations?: number;
  softCompressPct?: number;
  softRestrictPct?: number;
  softStopPct?: number;
  exploreDeadlinePct?: number;
  timeoutSec?: number | null;
}): string {
  const lines = [
    "[workspace]",
    `workspaceRoot: ${info.workspaceRoot}`,
    "规则：所有相对路径一律相对 workspaceRoot 解析；不确定路径时用 list_dir/glob 查询，不要使用 cline.config.json 的 cwd 或 Frame/TypeScriptPrj 作为任务根拼接路径。",
    "探索工具：list_dir 查目录；glob 按路径/扩展名找文件（如 src/**/*.ts）；read_outline 查 Markdown 标题树或代码符号；read_files 先 summary/outline 再按行段读。同一轮多个独立检索合并进一个 search_codebase 的 queries 数组，避免逐个 query 往返。",
    "文档编辑：editor 支持 append / replace_section / insert_after_heading / operations 批量 patch；写入后返回 digest、标题树与变更行范围，无需回读全文确认。",
  ];
  const budget: string[] = [];
  if (typeof info.timeoutSec === "number" && info.timeoutSec > 0) budget.push(`timeoutSec=${info.timeoutSec}`);
  if (typeof info.exploreDeadlinePct === "number") budget.push(`exploreDeadlinePct=${info.exploreDeadlinePct}`);
  if (typeof info.maxIterations === "number") budget.push(`maxIterations=${info.maxIterations}`);
  if (typeof info.maxToolCalls === "number") budget.push(`maxToolCalls=${info.maxToolCalls}`);
  if (typeof info.maxUniqueFiles === "number") budget.push(`maxUniqueFiles=${info.maxUniqueFiles}`);
  else if (typeof info.maxReadFiles === "number") budget.push(`maxReadFiles=${info.maxReadFiles}`);
  if (typeof info.maxRangeReads === "number") budget.push(`maxRangeReads=${info.maxRangeReads}`);
  if (typeof info.maxRangesPerFile === "number") budget.push(`maxRangesPerFile=${info.maxRangesPerFile}`);
  if (typeof info.maxRehydrateReads === "number") budget.push(`maxRehydrateReads=${info.maxRehydrateReads}`);
  if (typeof info.maxReadTokens === "number") budget.push(`maxReadTokens=${info.maxReadTokens}`);
  if (typeof info.maxSearchQueries === "number") budget.push(`maxSearchQueries=${info.maxSearchQueries}`);
  const soft: string[] = [];
  if (typeof info.softCompressPct === "number") soft.push(`compressPct=${info.softCompressPct}`);
  if (typeof info.softRestrictPct === "number") soft.push(`restrictPct=${info.softRestrictPct}`);
  if (typeof info.softStopPct === "number") soft.push(`stopPct=${info.softStopPct}`);
  if (budget.length > 0) {
    lines.push(`[budget] ${budget.join(", ")}${soft.length > 0 ? `; softLimits: ${soft.join(", ")}` : ""}`);
    lines.push("预算：探索额度用尽后会被拒绝新增大范围搜索/读取；达到软阈值会先压缩/收敛，再进入收尾，请优先完成编辑与验证。");
  }
  return lines.join("\n");
}
