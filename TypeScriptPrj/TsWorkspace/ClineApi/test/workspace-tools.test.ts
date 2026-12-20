import { afterAll, beforeAll, describe, expect, it } from "vitest";
import * as fs from "fs";
import * as os from "os";
import * as path from "path";
import { createWorkspaceTools, resolveWorkspaceRoot } from "../src/transport/workspace-tools.js";

describe("workspace-tools", () => {
  let root = "";
  let tools: ReturnType<typeof createWorkspaceTools>;

  beforeAll(() => {
    root = fs.mkdtempSync(path.join(os.tmpdir(), "cline-workspace-tools-"));
    fs.mkdirSync(path.join(root, "Frame"), { recursive: true });
    fs.mkdirSync(path.join(root, "Projects"), { recursive: true });
    fs.mkdirSync(path.join(root, "Product", "app"), { recursive: true });
    fs.mkdirSync(path.join(root, "BuildOutput"), { recursive: true });
    fs.writeFileSync(path.join(root, "Product", "app", "app.js"),
      "const x = 1;\n// panel:error handler\nwindow.addEventListener('panel:error', () => {});\n", "utf8");
    fs.writeFileSync(path.join(root, "BuildOutput", "bundle.js"),
      "// panel:error should be excluded from search\n", "utf8");
    fs.writeFileSync(path.join(root, "Product", "app", "large.ts"),
      Array.from({ length: 500 }, (_, i) => `export const value${i} = ${i};`).join("\n"), "utf8");
    tools = createWorkspaceTools({ cwd: path.join(root, "Frame") });
  });

  afterAll(() => {
    try { fs.rmSync(root, { recursive: true, force: true }); } catch { /* ignore */ }
  });

  it("resolveWorkspaceRoot walks up to repo root containing Frame and Projects", () => {
    expect(resolveWorkspaceRoot(path.join(root, "Frame"))).toBe(root);
  });

  it("search_codebase covers workspace and excludes build artifacts", async () => {
    const search = tools.find((t) => t.name === "search_codebase");
    expect(search).toBeTruthy();
    const raw = await search!.execute({ queries: ["panel:error"] });
    const results = JSON.parse(String(raw)) as Array<{ success: boolean; result: string }>;
    expect(results).toHaveLength(1);
    expect(results[0].success).toBe(true);
    expect(results[0].result).toContain("Product/app/app.js:2:");
    expect(results[0].result).not.toContain("BuildOutput/bundle.js");
  });

  it("guard blocks exploration tools once budget threshold reaches 85%", async () => {
    const guard = { explorationBlocked: true };
    const guarded = createWorkspaceTools({ cwd: path.join(root, "Frame"), guard });
    const search = guarded.find((t) => t.name === "search_codebase");
    const read = guarded.find((t) => t.name === "read_files");
    const searchResult = JSON.parse(String(await search!.execute({ queries: ["panel:error"] }))) as Array<Record<string, unknown>>;
    expect(searchResult[0].success).toBe(false);
    expect(String(searchResult[0].error)).toContain("85%");
    const readResult = JSON.parse(String(await read!.execute({ files: [{ path: "Product/app/app.js" }] }))) as Array<Record<string, unknown>>;
    expect(readResult[0].ok).toBe(false);
    expect(String(readResult[0].error)).toContain("85%");
  });

  it("read_files returns per-file results and supports summary mode", async () => {
    const read = tools.find((t) => t.name === "read_files");
    expect(read).toBeTruthy();
    const raw = await read!.execute({
      files: [
        { path: "Product/app/app.js" },
        { path: "Product/app/missing.ts" },
        { path: "Product/app/large.ts", summary: true },
      ],
    });
    const results = JSON.parse(String(raw)) as Array<Record<string, unknown>>;
    expect(results).toHaveLength(3);
    expect(results[0].ok).toBe(true);
    expect(String(results[0].digest)).toMatch(/^sha256:/);
    expect(String(results[0].content)).toContain("panel:error");
    expect(results[1].ok).toBe(false);
    expect(String(results[1].error)).toContain("ENOENT");
    expect(results[2].ok).toBe(true);
    expect(results[2].summary).toBe(true);
    expect(results[2].totalLines).toBe(500);
  });

  it("enforces per-task tool call budget and reports stats", async () => {
    const guard: { explorationBlocked: boolean; finalizeRequired?: boolean; stats?: { toolCalls?: number; blockedCalls?: number } } = { explorationBlocked: false, finalizeRequired: false, stats: {} };
    const budgeted = createWorkspaceTools({
      cwd: path.join(root, "Frame"),
      guard,
      budget: { maxToolCalls: 2, maxReadFiles: 10, dedupeReads: false },
    });
    const search = budgeted.find((t) => t.name === "search_codebase")!;
    const read = budgeted.find((t) => t.name === "read_files")!;
    await search.execute({ queries: ["panel:error"] });
    await read.execute({ files: [{ path: "Product/app/app.js" }] });
    const blocked = JSON.parse(String(await read.execute({ files: [{ path: "Product/app/large.ts" }] }))) as Array<Record<string, unknown>>;
    expect(blocked[0].ok).toBe(false);
    expect(String(blocked[0].error)).toContain("工具调用预算已用尽");
    expect(blocked[0].code).toBe("tool_budget_exhausted");
    expect(blocked[0].finalizeRequired).toBe(true);
    expect(guard.stats?.toolCalls).toBe(3);
    expect(guard.stats?.blockedCalls).toBe(1);
    expect(guard.finalizeRequired).toBe(true);
  });

  it("invokes onFinalizeRequired once when hard cap is reached", async () => {
    const reasons: string[] = [];
    const guard: {
      explorationBlocked: boolean;
      finalizeRequired?: boolean;
      onFinalizeRequired?: (reason: string) => void;
      stats?: { toolCalls?: number; blockedCalls?: number };
    } = {
      explorationBlocked: false,
      finalizeRequired: false,
      onFinalizeRequired: (reason) => reasons.push(reason),
      stats: {},
    };
    const budgeted = createWorkspaceTools({
      cwd: path.join(root, "Frame"),
      guard,
      budget: { maxToolCalls: 1, maxReadFiles: 10, dedupeReads: false },
    });
    const search = budgeted.find((t) => t.name === "search_codebase")!;
    const first = JSON.parse(String(await search.execute({ queries: ["panel:error"] }))) as Array<Record<string, unknown>>;
    expect(first[0].success).toBe(true);
    const second = JSON.parse(String(await search.execute({ queries: ["panel:error"] }))) as Array<Record<string, unknown>>;
    expect(second[0].success).toBe(false);
    expect(second[0].finalizeRequired).toBe(true);
    expect(reasons).toEqual(["tool_calls"]);
    expect(guard.stats?.toolCalls).toBe(2);
    expect(guard.stats?.blockedCalls).toBe(1);
  });

  it("enforces per-task read_files count budget", async () => {
    const budgeted = createWorkspaceTools({
      cwd: path.join(root, "Frame"),
      budget: { maxToolCalls: 10, maxReadFiles: 2, dedupeReads: false },
    });
    const read = budgeted.find((t) => t.name === "read_files")!;
    const raw = await read.execute({
      files: [
        { path: "Product/app/app.js" },
        { path: "Product/app/large.ts", start_line: 1, end_line: 5 },
        { path: "Product/app/app.js", start_line: 1, end_line: 1 },
      ],
    });
    const results = JSON.parse(String(raw)) as Array<Record<string, unknown>>;
    expect(results[0].ok).toBe(true);
    expect(results[1].ok).toBe(true);
    expect(results[2].ok).toBe(false);
    expect(String(results[2].error)).toContain("读取文件预算已用尽");
    expect(results[2].code).toBe("read_budget_exhausted");
    expect(results[2].finalizeRequired).toBe(true);
  });

  it("deduplicates repeated reads when digest is unchanged and refreshes after edit", async () => {
    const guard: { explorationBlocked: boolean; stats?: { dedupedReads?: number } } = { explorationBlocked: false, stats: {} };
    const budgeted = createWorkspaceTools({
      cwd: path.join(root, "Frame"),
      guard,
      budget: { maxToolCalls: 10, maxReadFiles: 10, dedupeReads: true },
    });
    const read = budgeted.find((t) => t.name === "read_files")!;
    const first = JSON.parse(String(await read.execute({ files: [{ path: "Product/app/app.js" }] }))) as Array<Record<string, unknown>>;
    expect(first[0].ok).toBe(true);
    expect(first[0].content).toContain("panel:error");
    const second = JSON.parse(String(await read.execute({ files: [{ path: "Product/app/app.js" }] }))) as Array<Record<string, unknown>>;
    expect(second[0].ok).toBe(true);
    expect(second[0].deduped).toBe(true);
    expect(second[0].content).toBeUndefined();
    expect(second[0].digest).toBe(first[0].digest);
    expect(guard.stats?.dedupedReads).toBe(1);
    // 文件发生变化后同一请求必须重新返回新内容，不能返回过期缓存。
    fs.appendFileSync(path.join(root, "Product", "app", "app.js"), "\n// changed\n", "utf8");
    const third = JSON.parse(String(await read.execute({ files: [{ path: "Product/app/app.js" }] }))) as Array<Record<string, unknown>>;
    expect(third[0].ok).toBe(true);
    expect(third[0].deduped).toBeUndefined();
    expect(String(third[0].content)).toContain("// changed");
    expect(third[0].digest).not.toBe(first[0].digest);
  });

  it("blocks exploration after wall-clock exploration deadline", async () => {
    const guard = { explorationBlocked: false, explorationDeadlineAt: Date.now() - 1000 };
    const budgeted = createWorkspaceTools({ cwd: path.join(root, "Frame"), guard });
    const search = budgeted.find((t) => t.name === "search_codebase")!;
    const read = budgeted.find((t) => t.name === "read_files")!;
    const searchResult = JSON.parse(String(await search.execute({ queries: ["panel:error"] }))) as Array<Record<string, unknown>>;
    expect(searchResult[0].success).toBe(false);
    expect(String(searchResult[0].error)).toContain("探索阶段时间预算已用尽");
    const readResult = JSON.parse(String(await read.execute({ files: [{ path: "Product/app/app.js" }] }))) as Array<Record<string, unknown>>;
    expect(readResult[0].ok).toBe(false);
    expect(String(readResult[0].error)).toContain("探索阶段时间预算已用尽");
  });

  it("keeps src/**/build source while excluding non-src build/dist directories", async () => {
    fs.mkdirSync(path.join(root, "src", "modules", "building", "build"), { recursive: true });
    fs.writeFileSync(path.join(root, "src", "modules", "building", "build", "legacyAdapter.ts"),
      "export const legacy = 'legacy-marker';\n", "utf8");
    fs.mkdirSync(path.join(root, "Product", "app", "build"), { recursive: true });
    fs.writeFileSync(path.join(root, "Product", "app", "build", "out.js"),
      "const legacy = 'legacy-marker';\n", "utf8");

    const search = tools.find((t) => t.name === "search_codebase")!;
    const raw = await search.execute({ queries: ["legacy-marker"] });
    const results = JSON.parse(String(raw)) as Array<{ success: boolean; result: string }>;
    expect(results[0].success).toBe(true);
    expect(results[0].result).toContain("src/modules/building/build/legacyAdapter.ts");
    expect(results[0].result).not.toContain("Product/app/build/out.js");
  });

  it("stubs reads of prompt-injected attachments and counts duplicates", async () => {
    const prevPaths = process.env.AGENT_TOOL_ATTACHMENT_PATHS;
    const prevMode = process.env.AGENT_TOOL_TOOL_MODE;
    try {
      process.env.AGENT_TOOL_ATTACHMENT_PATHS = "Product/app/app.js";
      delete process.env.AGENT_TOOL_TOOL_MODE;
      const guard: { explorationBlocked: boolean; stats?: { toolReadsDuplicated?: number } } = { explorationBlocked: false, stats: {} };
      const budgeted = createWorkspaceTools({ cwd: path.join(root, "Frame"), guard });
      const read = budgeted.find((t) => t.name === "read_files")!;
      const raw = await read.execute({ files: [{ path: "Product/app/app.js" }] });
      const results = JSON.parse(String(raw)) as Array<Record<string, unknown>>;
      expect(results[0].ok).toBe(true);
      expect(results[0].injected).toBe(true);
      expect(String(results[0].summary)).toContain("已随 prompt 注入全文");
      expect(results[0].content).toBeUndefined();
      expect(guard.stats?.toolReadsDuplicated).toBe(1);
    } finally {
      if (prevPaths === undefined) delete process.env.AGENT_TOOL_ATTACHMENT_PATHS;
      else process.env.AGENT_TOOL_ATTACHMENT_PATHS = prevPaths;
      if (prevMode === undefined) delete process.env.AGENT_TOOL_TOOL_MODE;
      else process.env.AGENT_TOOL_TOOL_MODE = prevMode;
    }
  });

  it("attachments-only mode blocks repo exploration but serves injected attachments", async () => {
    const prevPaths = process.env.AGENT_TOOL_ATTACHMENT_PATHS;
    const prevMode = process.env.AGENT_TOOL_TOOL_MODE;
    try {
      process.env.AGENT_TOOL_ATTACHMENT_PATHS = "Product/app/app.js";
      process.env.AGENT_TOOL_TOOL_MODE = "attachments-only";
      const guard: { explorationBlocked: boolean; stats?: { toolCalls?: number; blockedCalls?: number } } = { explorationBlocked: false, stats: {} };
      const budgeted = createWorkspaceTools({ cwd: path.join(root, "Frame"), guard });
      const search = budgeted.find((t) => t.name === "search_codebase")!;
      const read = budgeted.find((t) => t.name === "read_files")!;
      const searchResult = JSON.parse(String(await search.execute({ queries: ["panel:error"] }))) as Array<Record<string, unknown>>;
      expect(searchResult[0].success).toBe(false);
      expect(searchResult[0].code).toBe("attachments_only");
      const injected = JSON.parse(String(await read.execute({ files: [{ path: "Product/app/app.js" }] }))) as Array<Record<string, unknown>>;
      expect(injected[0].ok).toBe(true);
      expect(injected[0].injected).toBe(true);
      const blocked = JSON.parse(String(await read.execute({ files: [{ path: "Product/app/large.ts" }] }))) as Array<Record<string, unknown>>;
      expect(blocked[0].ok).toBe(false);
      expect(blocked[0].code).toBe("attachments_only");
      expect(guard.stats?.blockedCalls).toBe(2);
    } finally {
      if (prevPaths === undefined) delete process.env.AGENT_TOOL_ATTACHMENT_PATHS;
      else process.env.AGENT_TOOL_ATTACHMENT_PATHS = prevPaths;
      if (prevMode === undefined) delete process.env.AGENT_TOOL_TOOL_MODE;
      else process.env.AGENT_TOOL_TOOL_MODE = prevMode;
    }
  });
});
