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
    const guard: { explorationBlocked: boolean; stats?: { toolCalls?: number; blockedCalls?: number } } = { explorationBlocked: false, stats: {} };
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
});
