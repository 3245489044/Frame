import { afterAll, beforeAll, describe, expect, it } from "vitest";
import * as fs from "fs";
import * as os from "os";
import * as path from "path";
import { createWorkspaceTools, resolveEffectiveMaxIterations, resolveWorkspaceRoot, resolveWorkspaceToolBudget, type WorkingSetController } from "../src/transport/workspace-tools.js";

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

  it("enforces per-task unique file budget (segmented reads on same file do not consume unique budget)", async () => {
    fs.writeFileSync(path.join(root, "Product", "app", "other.ts"), "export const other = 1;\n", "utf8");
    const budgeted = createWorkspaceTools({
      cwd: path.join(root, "Frame"),
      budget: { maxToolCalls: 10, maxUniqueFiles: 2, maxReadFiles: 10, dedupeReads: false },
    });
    const read = budgeted.find((t) => t.name === "read_files")!;
    const raw = await read.execute({
      files: [
        { path: "Product/app/large.ts", start_line: 1, end_line: 5 },
        { path: "Product/app/large.ts", start_line: 10, end_line: 15 },
        { path: "Product/app/app.js" },
        { path: "Product/app/other.ts" },
      ],
    });
    const results = JSON.parse(String(raw)) as Array<Record<string, unknown>>;
    expect(results[0].ok).toBe(true);
    expect(results[1].ok).toBe(true);
    expect(results[2].ok).toBe(true);
    expect(results[3].ok).toBe(false);
    expect(String(results[3].error)).toContain("唯一文件预算已用尽");
    expect(results[3].code).toBe("read_budget_exhausted");
    expect(results[3].finalizeRequired).toBe(true);
  });

  it("tracks working set ranges and rehydrates content after context epoch change", async () => {
    const guard: { explorationBlocked: boolean; stats?: Record<string, number>; workingSet?: WorkingSetController } = {
      explorationBlocked: false,
      stats: {},
    };
    const budgeted = createWorkspaceTools({
      cwd: path.join(root, "Frame"),
      guard,
      budget: { maxToolCalls: 20, maxUniqueFiles: 5, dedupeReads: true },
    });
    const read = budgeted.find((t) => t.name === "read_files")!;
    const first = JSON.parse(String(await read.execute({
      files: [{ path: "Product/app/large.ts", start_line: 1, end_line: 10 }],
    }))) as Array<Record<string, unknown>>;
    expect(first[0].ok).toBe(true);
    expect(first[0].content).toBeTruthy();
    expect(first[0].contentInContext).toBe(true);
    expect(guard.stats?.uniqueFilesRead).toBe(1);
    expect(guard.stats?.rangeReads).toBe(1);

    // 同 epoch 重复读取：内容仍在上下文，去重且不新增 unique/range。
    const dup = JSON.parse(String(await read.execute({
      files: [{ path: "Product/app/large.ts", start_line: 1, end_line: 10 }],
    }))) as Array<Record<string, unknown>>;
    expect(dup[0].ok).toBe(true);
    expect(dup[0].deduped).toBe(true);
    expect(dup[0].content).toBeUndefined();
    expect(dup[0].contentInContext).toBe(true);
    expect(guard.stats?.uniqueFilesRead).toBe(1);
    expect(guard.stats?.rangeReads).toBe(1);
    expect(guard.stats?.dedupedReads).toBe(1);

    // 模拟 compaction：新 epoch 后原范围重读必须返回正文并计 rehydrate，不增加 unique。
    expect(guard.workingSet?.beginNewEpoch("auto_compaction")).toBe(1);
    const rehydrated = JSON.parse(String(await read.execute({
      files: [{ path: "Product/app/large.ts", start_line: 1, end_line: 10 }],
    }))) as Array<Record<string, unknown>>;
    expect(rehydrated[0].ok).toBe(true);
    expect(rehydrated[0].rehydrate).toBe(true);
    expect(String(rehydrated[0].content)).toContain("value0");
    expect(guard.stats?.uniqueFilesRead).toBe(1);
    expect(guard.stats?.rehydratedReads).toBe(1);
    expect(guard.stats?.contextEpoch).toBe(1);
    expect(guard.stats?.compactions).toBe(1);
  });

  it("does not suppress body reads after summary and counts segmented ranges separately", async () => {
    const guard: { explorationBlocked: boolean; stats?: Record<string, number> } = { explorationBlocked: false, stats: {} };
    const budgeted = createWorkspaceTools({
      cwd: path.join(root, "Frame"),
      guard,
      budget: { maxToolCalls: 20, maxUniqueFiles: 5, maxRangeReads: 10, dedupeReads: true },
    });
    const read = budgeted.find((t) => t.name === "read_files")!;
    const summary = JSON.parse(String(await read.execute({
      files: [{ path: "Product/app/large.ts", summary: true }],
    }))) as Array<Record<string, unknown>>;
    expect(summary[0].ok).toBe(true);
    expect(summary[0].summary).toBe(true);
    const body = JSON.parse(String(await read.execute({
      files: [{ path: "Product/app/large.ts", start_line: 1, end_line: 20 }],
    }))) as Array<Record<string, unknown>>;
    expect(body[0].ok).toBe(true);
    expect(body[0].deduped).toBeUndefined();
    expect(String(body[0].content)).toContain("value0");
    expect(guard.stats?.uniqueFilesRead).toBe(1);
    expect(guard.stats?.rangeReads).toBe(2);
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

  it("resolves tool budget from C# resolvedBudget env carrier with precedence over legacy env", () => {
    const prevResolved = process.env.AGENT_TOOL_RESOLVED_BUDGET;
    const prevUnique = process.env.AGENT_TOOL_MAX_UNIQUE_FILES;
    const prevCalls = process.env.AGENT_TOOL_MAX_TOOL_CALLS;
    try {
      process.env.AGENT_TOOL_MAX_UNIQUE_FILES = "99";
      process.env.AGENT_TOOL_MAX_TOOL_CALLS = "88";
      process.env.AGENT_TOOL_RESOLVED_BUDGET = JSON.stringify({
        resolvedBudget: {
          maxToolCalls: 25,
          reads: { maxUniqueFiles: 6, maxRangeReads: 12, maxRangesPerFile: 3, maxRehydrateReads: 4, maxReadTokens: 5000 },
        },
      });
      const budget = resolveWorkspaceToolBudget();
      expect(budget.maxToolCalls).toBe(25);
      expect(budget.maxUniqueFiles).toBe(6);
      expect(budget.maxReadFiles).toBe(6);
      expect(budget.maxRangeReads).toBe(12);
      expect(budget.maxRangesPerFile).toBe(3);
      expect(budget.maxRehydrateReads).toBe(4);
      expect(budget.maxReadTokens).toBe(5000);
    } finally {
      if (prevResolved === undefined) delete process.env.AGENT_TOOL_RESOLVED_BUDGET;
      else process.env.AGENT_TOOL_RESOLVED_BUDGET = prevResolved;
      if (prevUnique === undefined) delete process.env.AGENT_TOOL_MAX_UNIQUE_FILES;
      else process.env.AGENT_TOOL_MAX_UNIQUE_FILES = prevUnique;
      if (prevCalls === undefined) delete process.env.AGENT_TOOL_MAX_TOOL_CALLS;
      else process.env.AGENT_TOOL_MAX_TOOL_CALLS = prevCalls;
    }
  });

  it("prefers explicit resolvedBudget maxIterations over payload config default", () => {
    const prevResolved = process.env.AGENT_TOOL_RESOLVED_BUDGET;
    try {
      process.env.AGENT_TOOL_RESOLVED_BUDGET = JSON.stringify({
        resolvedBudget: { maxIterations: 80, sources: { maxIterations: "budgetFile" } },
      });
      expect(resolveEffectiveMaxIterations(30)).toBe(80);

      process.env.AGENT_TOOL_RESOLVED_BUDGET = JSON.stringify({
        resolvedBudget: { maxIterations: 30, sources: { maxIterations: "default" } },
      });
      expect(resolveEffectiveMaxIterations(45)).toBe(45);
    } finally {
      if (prevResolved === undefined) delete process.env.AGENT_TOOL_RESOLVED_BUDGET;
      else process.env.AGENT_TOOL_RESOLVED_BUDGET = prevResolved;
    }
  });

  it("caches repeated search queries and enforces search budgets", async () => {
    const prevQueries = process.env.AGENT_TOOL_MAX_SEARCH_QUERIES;
    const prevFallback = process.env.AGENT_TOOL_MAX_SEARCH_FALLBACK_SCANS;
    const prevRepeat = process.env.AGENT_TOOL_MAX_REPEAT_QUERIES;
    try {
      delete process.env.AGENT_TOOL_MAX_SEARCH_QUERIES;
      delete process.env.AGENT_TOOL_MAX_SEARCH_FALLBACK_SCANS;
      delete process.env.AGENT_TOOL_MAX_REPEAT_QUERIES;
      const guard: { explorationBlocked: boolean; stats?: Record<string, number> } = { explorationBlocked: false, stats: {} };
      const cachedTools = createWorkspaceTools({ cwd: path.join(root, "Frame"), guard: guard as never });
      const searchTool = cachedTools.find((t) => t.name === "search_codebase")!;
      const first = JSON.parse(String(await searchTool.execute({ queries: ["panel:error"] }))) as Array<Record<string, unknown>>;
      const second = JSON.parse(String(await searchTool.execute({ queries: ["panel:error"] }))) as Array<Record<string, unknown>>;
      expect(first[0].success).toBe(true);
      expect(second[0].cached).toBe(true);
      expect(guard.stats?.searchCacheHits).toBe(1);
      expect(guard.stats?.repeatedSearches).toBe(1);

      process.env.AGENT_TOOL_MAX_SEARCH_QUERIES = "1";
      const limitedGuard: { explorationBlocked: boolean; finalizeRequired?: boolean; stats?: Record<string, number> } = { explorationBlocked: false, finalizeRequired: false, stats: {} };
      const limited = createWorkspaceTools({ cwd: path.join(root, "Frame"), guard: limitedGuard as never });
      const limitedSearch = limited.find((t) => t.name === "search_codebase")!;
      const ok = JSON.parse(String(await limitedSearch.execute({ queries: ["legacy-marker"] }))) as Array<Record<string, unknown>>;
      const denied = JSON.parse(String(await limitedSearch.execute({ queries: ["panel:error"] }))) as Array<Record<string, unknown>>;
      expect(ok[0].success).toBe(true);
      expect(denied[0].success).toBe(false);
      expect(denied[0].code).toBe("search_budget_exhausted");
      expect(limitedGuard.stats?.searchBudgetDenied).toBe(1);
      expect(limitedGuard.finalizeRequired).toBe(true);
    } finally {
      if (prevQueries === undefined) delete process.env.AGENT_TOOL_MAX_SEARCH_QUERIES;
      else process.env.AGENT_TOOL_MAX_SEARCH_QUERIES = prevQueries;
      if (prevFallback === undefined) delete process.env.AGENT_TOOL_MAX_SEARCH_FALLBACK_SCANS;
      else process.env.AGENT_TOOL_MAX_SEARCH_FALLBACK_SCANS = prevFallback;
      if (prevRepeat === undefined) delete process.env.AGENT_TOOL_MAX_REPEAT_QUERIES;
      else process.env.AGENT_TOOL_MAX_REPEAT_QUERIES = prevRepeat;
    }
  });

  it("enters finalize after consecutive no-progress calls", async () => {
    const prevLimit = process.env.AGENT_TOOL_MAX_NO_PROGRESS_CALLS;
    try {
      process.env.AGENT_TOOL_MAX_NO_PROGRESS_CALLS = "2";
      const reasons: string[] = [];
      const guard: {
        explorationBlocked: boolean;
        finalizeRequired?: boolean;
        onFinalizeRequired?: (reason: string) => void;
        stats?: Record<string, number>;
      } = {
        explorationBlocked: false,
        finalizeRequired: false,
        onFinalizeRequired: (reason) => reasons.push(reason),
        stats: {},
      };
      const guarded = createWorkspaceTools({ cwd: path.join(root, "Frame"), guard: guard as never });
      const searchTool = guarded.find((t) => t.name === "search_codebase")!;
      await searchTool.execute({ queries: ["value1"] });
      expect(guard.finalizeRequired).toBe(false);
      await searchTool.execute({ queries: ["value2"] });
      expect(guard.finalizeRequired).toBe(true);
      expect(reasons).toContain("progress_stalled");
      expect(guard.stats?.noProgressCalls).toBe(2);
    } finally {
      if (prevLimit === undefined) delete process.env.AGENT_TOOL_MAX_NO_PROGRESS_CALLS;
      else process.env.AGENT_TOOL_MAX_NO_PROGRESS_CALLS = prevLimit;
    }
  });
});
