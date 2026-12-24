/**
 * document-tools — 宿主侧 editor 覆盖实现（写前路径守卫 + 文档编辑原语）。
 *
 * 兼容 SDK editor 的 {path, old_text, new_text, insert_line} 形状，并新增：
 *   - mode: append / replace_section / insert_after_heading / create / batch
 *   - operations: 一次 tool call 内按顺序提交多个 patch
 * 写前校验 workspace/readOnly/ownedPaths，原子写盘；写后只回执摘要（digest、标题树、
 * 变更行范围、剩余占位符），不再要求模型回读全文。
 */

import * as crypto from "crypto";
import * as fs from "fs";
import * as path from "path";
import type { ToolBudgetStats, WorkspaceToolLike } from "./workspace-tools.js";
import { invalidateWorkspaceFileCache } from "./workspace-tools.js";
import { resolveWorkspacePath, resolveWorkspaceRoot, checkPathScope } from "./workspace-root.js";
import { extractHeadings, extractOutline, isMarkdownPath } from "./outline.js";
import { resolveEffectiveToolMode } from "./runtime-policy.js";

export interface DocumentToolOptions {
  workspaceRoot?: string;
  cwd?: string;
  denied?: ReadonlySet<string>;
  guard?: {
    stats?: ToolBudgetStats;
    finalizeRequired?: boolean;
  };
}

interface PatchOperation {
  op: string;
  heading?: string;
  old_text?: string;
  new_text: string;
  insert_line?: number | null;
}

interface PatchResult {
  ok: boolean;
  text?: string;
  code?: string;
  error?: string;
}

function splitText(text: string): string[] {
  if (text.length === 0) return [];
  const lines = text.split(/\r?\n/);
  if (lines.length > 0 && lines[lines.length - 1] === "") lines.pop();
  return lines;
}

function joinLines(lines: string[], trailingNewline: boolean): string {
  const body = lines.join("\n");
  if (!trailingNewline) return body;
  return body.length === 0 ? "" : body + "\n";
}

function normalizeHeadingText(value: string): string {
  return value.trim().replace(/^#+\s*/, "").replace(/\s+#+\s*$/, "").trim().toLowerCase();
}

function countOccurrences(haystack: string, needle: string): number {
  if (!needle) return 0;
  let count = 0;
  let index = 0;
  while (index <= haystack.length) {
    const found = haystack.indexOf(needle, index);
    if (found < 0) break;
    count++;
    index = found + needle.length;
  }
  return count;
}

function applyReplace(text: string, op: PatchOperation): PatchResult {
  if (typeof op.old_text !== "string" || op.old_text.length === 0) {
    return { ok: false, code: "missing_old_text", error: "replace 需要非空 old_text。" };
  }
  const count = countOccurrences(text, op.old_text);
  if (count === 0) {
    return { ok: false, code: "old_text_not_found", error: "old_text 在文件中未找到；请用 read_outline/read_files 确认当前内容（可使用 replace_section 或 append）。" };
  }
  if (count > 1) {
    return { ok: false, code: "old_text_not_unique", error: `old_text 在文件中出现 ${count} 次，无法唯一定位；请提供更长上下文或改用 replace_section。` };
  }
  const at = text.indexOf(op.old_text);
  return { ok: true, text: text.slice(0, at) + op.new_text + text.slice(at + op.old_text.length) };
}

function applyInsertLine(text: string, op: PatchOperation): PatchResult {
  const trailing = text.length === 0 ? true : /\r?\n$/.test(text);
  const lines = splitText(text);
  const lineNo = op.insert_line;
  if (typeof lineNo !== "number" || !Number.isInteger(lineNo) || lineNo < 1 || lineNo > lines.length + 1) {
    return { ok: false, code: "invalid_insert_line", error: `insert_line 必须在 1..${lines.length + 1} 之间（当前文件共 ${lines.length} 行）。` };
  }
  const inserted = splitText(op.new_text);
  const next = [...lines.slice(0, lineNo - 1), ...inserted, ...lines.slice(lineNo - 1)];
  return { ok: true, text: joinLines(next, trailing || op.new_text.endsWith("\n")) };
}

function applyAppend(text: string, op: PatchOperation): PatchResult {
  if (text.length === 0) return { ok: true, text: op.new_text };
  let next = text;
  if (!next.endsWith("\n")) next += "\n";
  next += op.new_text;
  if (!next.endsWith("\n")) next += "\n";
  return { ok: true, text: next };
}

function locateSection(text: string, heading: string | undefined): { ok: true; lines: string[]; startIndex: number; endIndex: number } | { ok: false; code: string; error: string } {
  if (typeof heading !== "string" || !heading.trim()) {
    return { ok: false, code: "missing_heading", error: "需要 heading（Markdown 标题文本，可带或不带 # 前缀）。" };
  }
  const lines = splitText(text);
  const headings = extractHeadings(lines);
  if (headings.length === 0) {
    return { ok: false, code: "heading_not_found", error: "目标文件没有 Markdown 标题（# ...）。" };
  }
  const target = normalizeHeadingText(heading);
  const match = headings.find((h) => normalizeHeadingText(h.title) === target);
  if (!match) {
    const available = headings.slice(0, 30).map((h) => `L${h.line} ${"#".repeat(h.level)} ${h.title}`).join("; ");
    return {
      ok: false,
      code: "heading_not_found",
      error: `未找到标题「${heading}」（精确匹配忽略 # 前缀与大小写）。可用标题：${available}`,
    };
  }
  const next = headings.find((h) => h.line > match.line && h.level <= match.level);
  const startIndex = match.line - 1;
  const endIndex = next ? next.line - 1 : lines.length;
  return { ok: true, lines, startIndex, endIndex };
}

function applyReplaceSection(text: string, op: PatchOperation): PatchResult {
  const located = locateSection(text, op.heading);
  if (!located.ok) return located;
  const replacement = splitText(op.new_text);
  const next = [...located.lines.slice(0, located.startIndex), ...replacement, ...located.lines.slice(located.endIndex)];
  return { ok: true, text: joinLines(next, true) };
}

function applyInsertAfterHeading(text: string, op: PatchOperation): PatchResult {
  const located = locateSection(text, op.heading);
  if (!located.ok) return located;
  const inserted = splitText(op.new_text);
  const next = [...located.lines.slice(0, located.endIndex), ...inserted, ...located.lines.slice(located.endIndex)];
  if (located.endIndex > 0 && (next[located.endIndex - 1] ?? "").trim().length > 0) {
    next.splice(located.endIndex, 0, "");
  }
  return { ok: true, text: joinLines(next, true) };
}

function applyOperation(text: string, exists: boolean, op: PatchOperation): PatchResult {
  switch (op.op) {
    case "create":
      if (exists) return { ok: false, code: "file_exists", error: "create 模式要求文件不存在；修改现有文件请用 replace/append/replace_section。" };
      return { ok: true, text: op.new_text };
    case "replace":
    case "replace_text":
      return applyReplace(text, op);
    case "insert_line":
    case "insert_at_line":
      return applyInsertLine(text, op);
    case "append":
      return applyAppend(text, op);
    case "replace_section":
      return applyReplaceSection(text, op);
    case "insert_after_heading":
      return applyInsertAfterHeading(text, op);
    default:
      return { ok: false, code: "unsupported_operation", error: `不支持的文档操作：${op.op}` };
  }
}

function normalizeOperation(value: unknown): PatchOperation | { error: string } {
  if (!value || typeof value !== "object") return { error: "operation 必须为对象" };
  const obj = value as Record<string, unknown>;
  const rawOp = typeof obj.op === "string" ? obj.op : typeof obj.mode === "string" ? obj.mode : "";
  const op = rawOp.trim().toLowerCase();
  const newTextRaw = obj.new_text ?? obj.newText ?? obj.content;
  if (typeof newTextRaw !== "string") return { error: "operation 缺少字符串 new_text" };
  const heading = typeof obj.heading === "string" ? obj.heading : typeof obj.section === "string" ? obj.section : undefined;
  const oldText = typeof obj.old_text === "string" ? obj.old_text : typeof obj.oldText === "string" ? obj.oldText : undefined;
  const insertLine = typeof obj.insert_line === "number" ? obj.insert_line : typeof obj.insertLine === "number" ? obj.insertLine : null;
  return { op, heading, old_text: oldText, new_text: newTextRaw, insert_line: insertLine };
}

function diffSummary(oldLines: string[], newLines: string[]): {
  addedLines: number;
  removedLines: number;
  changedRange?: { start_line: number; end_line: number };
} {
  let prefix = 0;
  while (prefix < oldLines.length && prefix < newLines.length && oldLines[prefix] === newLines[prefix]) prefix++;
  let suffix = 0;
  while (
    suffix < oldLines.length - prefix &&
    suffix < newLines.length - prefix &&
    oldLines[oldLines.length - 1 - suffix] === newLines[newLines.length - 1 - suffix]
  ) suffix++;
  const removed = oldLines.length - prefix - suffix;
  const added = newLines.length - prefix - suffix;
  const changedRange = added > 0
    ? { start_line: prefix + 1, end_line: prefix + added }
    : removed > 0
      ? { start_line: prefix + 1, end_line: prefix + 1 }
      : undefined;
  return { addedLines: added, removedLines: removed, changedRange };
}

function extractPlaceholders(text: string): string[] {
  const result: string[] = [];
  const re = /<!--\s*[A-Z][A-Z0-9 _:-]*\s*-->/g;
  let match: RegExpExecArray | null;
  while ((match = re.exec(text)) !== null) {
    const token = match[0];
    if (!result.includes(token) && result.length < 20) result.push(token);
  }
  return result;
}

export function createDocumentTools(options: DocumentToolOptions = {}): WorkspaceToolLike[] {
  const workspaceRoot = resolveWorkspaceRoot(options.workspaceRoot ?? options.cwd);
  const denied = new Set(Array.from(options.denied ?? []).map((n) => n.trim().toLowerCase()));
  const stats: ToolBudgetStats = options.guard?.stats ?? {};
  if (options.guard) options.guard.stats = stats;
  const toolMode = resolveEffectiveToolMode()
    ?? ((process.env.AGENT_TOOL_TOOL_MODE ?? "auto").trim().toLowerCase() || "auto");
  if (denied.has("editor") || toolMode === "attachments-only" || toolMode === "repo-readonly") return [];

  return [
    {
      name: "editor",
      description:
        "Create/edit a text file inside workspaceRoot. Relative paths resolve against workspaceRoot; writes outside workspace/ownedPaths/readOnlyPaths are rejected before touching disk. " +
        "Compatible fields: {path, old_text?, new_text?, insert_line?}. Extended modes via mode: " +
        "'append' (add new_text at EOF), 'replace_section' (replace a Markdown section identified by heading), " +
        "'insert_after_heading' (insert new_text at the end of the named Markdown section), 'create', 'batch' with operations:[{op,heading?,old_text?,new_text,insert_line?}]. " +
        "All operations in one call are applied atomically in order. Returns compact receipt {ok,path,digest,totalLines,bytes,addedLines,removedLines,changedRange,outline,placeholders}; " +
        "do not re-read the whole file just to confirm the write.",
      inputSchema: {
        type: "object",
        properties: {
          path: { type: "string", description: "Workspace-relative path (preferred); absolute paths must be inside workspaceRoot." },
          old_text: { type: ["string", "null"], description: "Exact text to replace (must match exactly once)." },
          new_text: { type: "string", description: "New content / replacement / appended section text." },
          insert_line: { type: ["integer", "null"], description: "1-based line boundary: insert new_text before this line; line_count+1 appends." },
          mode: {
            type: "string",
            description: "auto|append|replace|replace_section|insert_after_heading|insert_line|create|batch",
          },
          heading: { type: "string", description: "Markdown heading (with or without # prefix) for section modes." },
          expected_digest: { type: "string", description: "Optional optimistic concurrency check: reject if current file digest differs." },
          operations: {
            type: "array",
            items: {
              type: "object",
              properties: {
                op: { type: "string" },
                heading: { type: "string" },
                old_text: { type: "string" },
                new_text: { type: "string" },
                insert_line: { type: "integer" },
              },
              required: ["op", "new_text"],
            },
            description: "Batch operations applied sequentially to the same file in one tool call.",
          },
        },
        required: ["path"],
      },
      async execute(input: unknown): Promise<unknown> {
        if (options.guard?.finalizeRequired) {
          return JSON.stringify({
            ok: false,
            code: "tool_budget_exhausted",
            finalizeRequired: true,
            error: "已进入收敛阶段：工具面已关闭，请基于已有证据输出最终结论/未完成项。",
          });
        }
        const obj = input && typeof input === "object" ? input as Record<string, unknown> : {};
        const rawPath = typeof obj.path === "string" ? obj.path.trim() : "";
        if (!rawPath) return JSON.stringify({ ok: false, code: "empty_path", error: "path 不能为空", workspaceRoot });
        const resolved = resolveWorkspacePath(rawPath, workspaceRoot);
        if (!resolved.ok) {
          stats.pathGuardRejects = (stats.pathGuardRejects ?? 0) + 1;
          return JSON.stringify({
            ok: false, code: resolved.code, error: resolved.error, path: rawPath, workspaceRoot,
          });
        }
        const scope = checkPathScope(resolved.rel === "." ? "" : resolved.rel, "write");
        if (!scope.allowed) {
          stats.pathGuardRejects = (stats.pathGuardRejects ?? 0) + 1;
          return JSON.stringify({
            ok: false,
            code: scope.reason ?? "path_outside_owned_scope",
            error: `写路径被作用域守卫拒绝：${resolved.rel}（原因：${scope.reason}）`,
            path: resolved.rel,
            workspaceRoot,
            ownedPaths: scope.ownedPaths,
            readOnlyPaths: scope.readOnlyPaths,
          });
        }

        let exists = false;
        let before = "";
        let beforeDigest: string | undefined;
        try {
          const stat = await fs.promises.stat(resolved.abs);
          if (stat.isDirectory()) {
            return JSON.stringify({ ok: false, code: "path_is_directory", error: "目标是目录，不能作为文件编辑", path: resolved.rel, workspaceRoot });
          }
          exists = stat.isFile();
          if (stat.size > 2_000_000) {
            return JSON.stringify({ ok: false, code: "file_too_large", error: `文件过大（${stat.size} bytes；editor 上限 2000000）`, path: resolved.rel, workspaceRoot });
          }
          if (exists) {
            before = await fs.promises.readFile(resolved.abs, "utf8");
            beforeDigest = "sha256:" + crypto.createHash("sha256").update(Buffer.from(before, "utf8")).digest("hex");
          }
        } catch (err: any) {
          if (err && err.code === "ENOENT") {
            exists = false;
          } else {
            return JSON.stringify({ ok: false, code: "stat_failed", error: err?.message ?? String(err), path: resolved.rel, workspaceRoot });
          }
        }
        if (typeof obj.expected_digest === "string" && obj.expected_digest.trim()) {
          if (!beforeDigest || obj.expected_digest.trim() !== beforeDigest) {
            return JSON.stringify({
              ok: false,
              code: "digest_mismatch",
              error: `expected_digest 不匹配：当前 ${beforeDigest ?? "(文件不存在)"}，期望 ${obj.expected_digest}`,
              path: resolved.rel,
              workspaceRoot,
              digest: beforeDigest,
            });
          }
        }

        let operations: PatchOperation[] = [];
        if (Array.isArray(obj.operations)) {
          for (let i = 0; i < obj.operations.length; i++) {
            const normalized = normalizeOperation(obj.operations[i]);
            if ("error" in normalized) {
              return JSON.stringify({ ok: false, code: "invalid_operation", error: `operations[${i}]：${normalized.error}`, path: resolved.rel, workspaceRoot });
            }
            operations.push(normalized);
          }
        } else {
          const modeRaw = typeof obj.mode === "string" ? obj.mode.trim().toLowerCase() : "";
          const newTextRaw = obj.new_text ?? obj.newText ?? obj.content;
          const newText = typeof newTextRaw === "string" ? newTextRaw : undefined;
          const oldText = typeof obj.old_text === "string" ? obj.old_text : typeof obj.oldText === "string" ? obj.oldText : undefined;
          const insertLine = typeof obj.insert_line === "number" ? obj.insert_line : typeof obj.insertLine === "number" ? obj.insertLine : null;
          const heading = typeof obj.heading === "string" ? obj.heading : typeof obj.section === "string" ? obj.section : undefined;
          let op = modeRaw;
          if (!op) {
            if (insertLine != null) op = "insert_line";
            else if (oldText != null) op = "replace";
            else if (!exists) op = "create";
            else op = "auto";
          }
          if (op === "auto") {
            if (oldText != null) op = "replace";
            else if (insertLine != null) op = "insert_line";
            else if (!exists) op = "create";
            else {
              return JSON.stringify({
                ok: false,
                code: "missing_operation",
                error: "文件已存在，但未提供 old_text/insert_line/mode。请用 replace_section/append/insert_after_heading 或提供 exact old_text；不要原样重复同一调用。",
                path: resolved.rel,
                workspaceRoot,
                outline: extractOutline(resolved.rel, splitText(before), 40),
              });
            }
          }
          if (op === "batch" || op === "patch") {
            return JSON.stringify({ ok: false, code: "missing_operations", error: "batch/patch 模式需要在 operations 数组里提供操作列表。", path: resolved.rel, workspaceRoot });
          }
          if (newText === undefined) {
            return JSON.stringify({ ok: false, code: "missing_new_text", error: `mode=${op} 需要字符串 new_text。`, path: resolved.rel, workspaceRoot });
          }
          operations = [{ op, heading, old_text: oldText, new_text: newText, insert_line: insertLine }];
        }

        if (operations.length === 0) {
          return JSON.stringify({ ok: false, code: "missing_operation", error: "没有可执行的编辑操作。", path: resolved.rel, workspaceRoot });
        }
        if (operations.length > 32) {
          return JSON.stringify({ ok: false, code: "too_many_operations", error: "单次 editor 最多 32 个操作，请分片提交。", path: resolved.rel, workspaceRoot });
        }

        let current = before;
        let currentExists = exists;
        let applied = 0;
        for (let i = 0; i < operations.length; i++) {
          const op = operations[i];
          const result = applyOperation(current, currentExists, op);
          if (!result.ok) {
            return JSON.stringify({
              ok: false,
              code: result.code ?? "operation_failed",
              error: `operations[${i}] (${op.op}) 失败：${result.error ?? "unknown"}；本次未写入任何修改。`,
              path: resolved.rel,
              workspaceRoot,
              appliedBeforeFailure: applied,
            });
          }
          current = result.text ?? "";
          currentExists = true;
          applied++;
        }
        if (current.length > 2_000_000) {
          return JSON.stringify({ ok: false, code: "file_too_large", error: "写入后文件超过 2MB 上限，拒绝写入。", path: resolved.rel, workspaceRoot });
        }

        try {
          await fs.promises.mkdir(path.dirname(resolved.abs), { recursive: true });
          const tmp = `${resolved.abs}.tmp-${process.pid}-${Date.now()}-${Math.random().toString(36).slice(2, 8)}`;
          await fs.promises.writeFile(tmp, current, "utf8");
          try {
            await fs.promises.rename(tmp, resolved.abs);
          } catch {
            await fs.promises.writeFile(resolved.abs, current, "utf8");
            try { await fs.promises.unlink(tmp); } catch { /* ignore */ }
          }
        } catch (err: any) {
          return JSON.stringify({
            ok: false,
            code: "write_failed",
            error: `写入失败：${err?.code ? `${err.code}: ` : ""}${err?.message ?? String(err)}`,
            path: resolved.rel,
            workspaceRoot,
          });
        }
        invalidateWorkspaceFileCache(resolved.abs);

        const bytes = Buffer.byteLength(current, "utf8");
        const digest = "sha256:" + crypto.createHash("sha256").update(Buffer.from(current, "utf8")).digest("hex");
        const oldLines = splitText(before);
        const newLines = splitText(current);
        const diff = diffSummary(oldLines, newLines);
        stats.editorCalls = (stats.editorCalls ?? 0) + 1;
        stats.bytesWritten = (stats.bytesWritten ?? 0) + bytes;
        const evidencePaths = stats.evidencePaths ?? (stats.evidencePaths = []);
        if (evidencePaths.length < 32 && !evidencePaths.includes("edit:" + resolved.rel)) evidencePaths.push("edit:" + resolved.rel);

        const outline = extractOutline(resolved.rel, newLines, 80);
        const placeholders = extractPlaceholders(current);
        const receipt: Record<string, unknown> = {
          ok: true,
          path: resolved.rel,
          workspaceRoot,
          digest,
          created: !exists,
          written: true,
          operationsApplied: applied,
          totalLines: newLines.length,
          bytes,
          addedLines: diff.addedLines,
          removedLines: diff.removedLines,
          ...(diff.changedRange ? { changedRange: diff.changedRange } : {}),
          outline,
          ...(placeholders.length > 0 ? { placeholders } : {}),
          ...(isMarkdownPath(resolved.rel) ? { kind: "markdown" } : {}),
          note: "写入已提交；无需回读全文确认，若需继续编辑可按 heading/old_text 操作。",
        };
        return JSON.stringify(receipt);
      },
    },
  ];
}
