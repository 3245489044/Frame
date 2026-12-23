import { afterAll, afterEach, beforeAll, describe, expect, it } from "vitest";
import * as fs from "fs";
import * as os from "os";
import * as path from "path";
import { createWorkspaceTools } from "../src/transport/workspace-tools.js";
import { createDocumentTools } from "../src/transport/document-tools.js";
import { createAgentTools } from "../src/transport/agent-tools.js";
import { resolveWorkspaceRoot, resolveWorkspacePath } from "../src/transport/workspace-root.js";
import { loadConfig } from "../src/config.js";

const ENV_KEYS = [
  "AGENT_TOOL_WORKTREE_PATH",
  "AGENT_TOOL_WORKSPACE_ROOT",
  "AGENT_TOOL_OWNED_PATHS",
  "AGENT_TOOL_READONLY_PATHS",
  "AGENT_TOOL_ALLOWED_PATHS",
  "CLINE_CWD",
];

function clearEnv(): void {
  for (const key of ENV_KEYS) delete process.env[key];
}

describe("workspace-root foundation", () => {
  const saved: Record<string, string | undefined> = {};
  let root = "";

  beforeAll(() => {
    for (const key of ENV_KEYS) saved[key] = process.env[key];
    root = fs.mkdtempSync(path.join(os.tmpdir(), "cline-foundation-root-"));
    fs.mkdirSync(path.join(root, "Frame"), { recursive: true });
    fs.mkdirSync(path.join(root, "Projects"), { recursive: true });
    fs.mkdirSync(path.join(root, "Docs", "analysis"), { recursive: true });
    fs.mkdirSync(path.join(root, "src", "deep"), { recursive: true });
    fs.mkdirSync(path.join(root, "BuildOutput"), { recursive: true });
    fs.mkdirSync(path.join(root, ".VSCodeCounter"), { recursive: true });
    fs.writeFileSync(path.join(root, "src", "a.ts"), "export function alpha() {\n  return 1;\n}\nexport const beta = 2;\n", "utf8");
    fs.writeFileSync(path.join(root, "src", "deep", "b.ts"), "const gamma = 'needle';\n", "utf8");
    fs.writeFileSync(path.join(root, "BuildOutput", "noise.js"), "const gamma = 'needle';\n", "utf8");
    fs.writeFileSync(path.join(root, ".VSCodeCounter", "noise.ts"), "const gamma = 'needle';\n", "utf8");
    fs.writeFileSync(
      path.join(root, "Docs", "doc.md"),
      ["# Title", "", "intro", "## P0", "p0 body", "## P1", "p1 body", "<!-- APPEND -->", ""].join("\n"),
      "utf8"
    );
  });

  afterAll(() => {
    clearEnv();
    for (const key of ENV_KEYS) {
      if (saved[key] !== undefined) process.env[key] = saved[key];
    }
    try { fs.rmSync(root, { recursive: true, force: true }); } catch { /* ignore */ }
  });

  afterEach(() => {
    clearEnv();
  });

  it("prefers worktree > workspace root > cwd, and resolves config cwd relative to ClineApi", () => {
    process.env["AGENT_TOOL_WORKSPACE_ROOT"] = root;
    expect(resolveWorkspaceRoot("D:/somewhere/else")).toBe(root);

    const worktree = path.join(root, "wt");
    fs.mkdirSync(worktree, { recursive: true });
    process.env["AGENT_TOOL_WORKTREE_PATH"] = worktree;
    expect(resolveWorkspaceRoot(root)).toBe(worktree);

    clearEnv();
    const config = loadConfig();
    expect(config.cwd && path.isAbsolute(config.cwd)).toBe(true);
    expect((config.cwd ?? "").toLowerCase()).not.toContain("frametypescriptprj");
  });

  it("resolves relative paths against workspaceRoot and rejects escapes", () => {
    const inside = resolveWorkspacePath("src/a.ts", root);
    expect(inside.ok).toBe(true);
    expect(inside.rel).toBe("src/a.ts");
    const outside = resolveWorkspacePath("../outside.txt", root);
    expect(outside.ok).toBe(false);
    expect(outside.code).toBe("path_outside_workspace");
    const absOutside = resolveWorkspacePath(path.join(os.tmpdir(), "elsewhere.txt"), root);
    expect(absOutside.ok).toBe(false);
  });

  it("search_codebase batches queries and excludes generated folders", async () => {
    process.env["AGENT_TOOL_WORKSPACE_ROOT"] = root;
    const tools = createWorkspaceTools();
    const search = tools.find((t) => t.name === "search_codebase")!;
    const results = JSON.parse(String(await search.execute({
      queries: [
        { pattern: "needle" },
        { pattern: "alpha" },
        { pattern: "gamma", glob: "src/**/*.ts" },
      ],
    }))) as Array<Record<string, any>>;
    expect(results).toHaveLength(3);
    expect(results[0].success).toBe(true);
    expect(String(results[0].result)).toContain("src/deep/b.ts:1:");
    expect(String(results[0].result)).not.toContain("BuildOutput");
    expect(String(results[0].result)).not.toContain(".VSCodeCounter");
    expect(results[2].matchedFiles).toBe(1);

    const invalid = JSON.parse(String(await search.execute({
      queries: ["src/deep/**"],
    }))) as Array<Record<string, any>>;
    expect(invalid[0].success).toBe(false);
    expect(String(invalid[0].hint)).toContain("glob");
  });

  it("provides list_dir, glob and read_outline primitives", async () => {
    process.env["AGENT_TOOL_WORKSPACE_ROOT"] = root;
    const tools = createWorkspaceTools();
    const listDir = tools.find((t) => t.name === "list_dir")!;
    const glob = tools.find((t) => t.name === "glob")!;
    const outline = tools.find((t) => t.name === "read_outline")!;

    const listed = JSON.parse(String(await listDir.execute({ path: ".", depth: 1 }))) as Record<string, any>;
    expect(listed.ok).toBe(true);
    expect(listed.entries.some((e: any) => e.path === "src/" && e.type === "dir")).toBe(true);
    expect(listed.entries.some((e: any) => e.path.includes("BuildOutput"))).toBe(false);
    expect(listed.entries.some((e: any) => e.path.includes(".VSCodeCounter"))).toBe(false);

    const matched = JSON.parse(String(await glob.execute({ pattern: "src/**/*.ts" }))) as Record<string, any>;
    expect(matched.ok).toBe(true);
    expect(matched.files).toEqual(["src/a.ts", "src/deep/b.ts"]);

    const mdOutline = JSON.parse(String(await outline.execute({ path: "Docs/doc.md" }))) as Record<string, any>;
    expect(mdOutline.kind).toBe("markdown");
    expect(mdOutline.outline.map((o: any) => o.text)).toEqual(["Title", "P0", "P1"]);
    const tsOutline = JSON.parse(String(await outline.execute({ path: "src/a.ts" }))) as Record<string, any>;
    expect(tsOutline.outline.some((o: any) => o.text.includes("alpha"))).toBe(true);
  });

  it("read_files returns Markdown sectionIndex, summary outline and unchanged coverage", async () => {
    process.env["AGENT_TOOL_WORKSPACE_ROOT"] = root;
    const guard: { explorationBlocked: boolean; stats?: Record<string, number> } = { explorationBlocked: false, stats: {} };
    const tools = createWorkspaceTools({ workspaceRoot: root, guard, budget: { dedupeReads: true } });
    const read = tools.find((t) => t.name === "read_files")!;
    const first = JSON.parse(String(await read.execute({
      files: [{ path: "Docs/doc.md" }, { path: "Docs/doc.md", start_line: 1, end_line: 3 }],
    }))) as Array<Record<string, any>>;
    expect(first[0].ok).toBe(true);
    expect(first[0].sectionIndex.map((s: any) => s.title)).toEqual(["Title", "P0", "P1"]);
    expect(first[1].deduped).toBe(true);
    expect(first[1].unchanged).toBe(true);
    expect(guard.stats?.duplicateReads).toBe(1);

    const summary = JSON.parse(String(await read.execute({
      files: [{ path: "src/a.ts", summary: true }],
    }))) as Array<Record<string, any>>;
    expect(summary[0].summary).toBe(true);
    expect(summary[0].outline.some((o: any) => String(o.text).includes("alpha"))).toBe(true);
  });

  it("editor applies document operations atomically and returns outline/placeholders/digest", async () => {
    process.env["AGENT_TOOL_WORKSPACE_ROOT"] = root;
    const tools = createDocumentTools({ workspaceRoot: root });
    const editor = tools.find((t) => t.name === "editor")!;
    const created = JSON.parse(String(await editor.execute({
      path: "Docs/new.md",
      mode: "create",
      new_text: "# New Doc\n\n## A\nold A\n<!-- APPEND -->\n",
    }))) as Record<string, any>;
    expect(created.ok).toBe(true);
    expect(created.created).toBe(true);
    expect(created.outline.map((o: any) => o.text)).toEqual(["New Doc", "A"]);
    expect(created.placeholders).toContain("<!-- APPEND -->");

    const batch = JSON.parse(String(await editor.execute({
      path: "Docs/new.md",
      operations: [
        { op: "replace_section", heading: "A", new_text: "## A\nnew A\n" },
        { op: "append", new_text: "\n## B\nbody B\n" },
        { op: "insert_after_heading", heading: "B", new_text: "after B\n" },
      ],
    }))) as Record<string, any>;
    expect(batch.ok).toBe(true);
    expect(batch.operationsApplied).toBe(3);
    const content = fs.readFileSync(path.join(root, "Docs", "new.md"), "utf8");
    expect(content).toContain("new A");
    expect(content).not.toContain("old A");
    expect(content).toContain("## B");
    expect(content.indexOf("after B")).toBeGreaterThan(content.indexOf("body B"));
    expect(batch.outline.map((o: any) => o.text)).toEqual(["New Doc", "A", "B"]);
    expect(batch.digest).toMatch(/^sha256:/);

    const legacy = JSON.parse(String(await editor.execute({
      path: "Docs/new.md",
      old_text: "body B",
      new_text: "body B2",
    }))) as Record<string, any>;
    expect(legacy.ok).toBe(true);
    expect(fs.readFileSync(path.join(root, "Docs", "new.md"), "utf8")).toContain("body B2");
  });

  it("search_codebase rejects paths escaping workspace", async () => {
    process.env["AGENT_TOOL_WORKSPACE_ROOT"] = root;
    const search = createWorkspaceTools().find((t) => t.name === "search_codebase")!;
    const results = JSON.parse(String(await search.execute({
      queries: [{ pattern: "needle", path: "../outside" }],
    }))) as Array<Record<string, any>>;
    expect(results[0].success).toBe(false);
    expect(String(results[0].error)).toContain("超出工作区根");
  });

  it("delegate_subagent circuit-breaks a tag after protocol error", async () => {
    let calls = 0;
    const bridge = {
      async requestAgentTool() {
        calls++;
        return { ok: false, output: "", error: "protocol-error: tag unavailable" };
      },
    };
    const tools = createAgentTools(bridge, ["delegate_subagent"], [{ tag: "powershell" }]);
    const delegate = tools[0];
    const first = JSON.parse(String(await delegate.execute({ agentTag: "powershell", goal: "list dir" }))) as Record<string, any>;
    expect(first.ok).toBe(false);
    expect(first.code).toBe("subagent_protocol_error");
    expect(String(first.error)).toContain("不要重复调用");
    const second = JSON.parse(String(await delegate.execute({ agentTag: "powershell", goal: "list dir again" }))) as Record<string, any>;
    expect(second.ok).toBe(false);
    expect(second.code).toBe("subagent_disabled");
    expect(calls).toBe(1);
  });

  it("delegate_subagent stops whole tool after execution-ticket capability error", async () => {
    let calls = 0;
    const bridge = {
      async requestAgentTool() {
        calls++;
        return {
          ok: false,
          output: "",
          error: "delegate_subagent 拒绝：缺少执行凭证（execution-ticket），拒绝委派（capability_unavailable:execution-ticket）。",
        };
      },
    };
    const tools = createAgentTools(bridge, ["delegate_subagent"], [{ tag: "powershell" }, { tag: "other" }]);
    const delegate = tools[0];
    const first = JSON.parse(String(await delegate.execute({ agentTag: "powershell", goal: "list dir" }))) as Record<string, any>;
    expect(first.ok).toBe(false);
    expect(first.code).toBe("capability_unavailable");
    const second = JSON.parse(String(await delegate.execute({ agentTag: "other", goal: "other task" }))) as Record<string, any>;
    expect(second.ok).toBe(false);
    expect(second.code).toBe("capability_unavailable");
    expect(calls).toBe(1);
  });

  it("editor rejects writes outside workspace/ownedPaths/readOnlyPaths", async () => {
    process.env["AGENT_TOOL_WORKSPACE_ROOT"] = root;
    process.env["AGENT_TOOL_OWNED_PATHS"] = "Docs";
    process.env["AGENT_TOOL_READONLY_PATHS"] = "Docs/doc.md";
    const editor = createDocumentTools({ workspaceRoot: root }).find((t) => t.name === "editor")!;

    const outside = JSON.parse(String(await editor.execute({
      path: "../escape.md",
      mode: "create",
      new_text: "x",
    }))) as Record<string, any>;
    expect(outside.ok).toBe(false);
    expect(outside.code).toBe("path_outside_workspace");

    const notOwned = JSON.parse(String(await editor.execute({
      path: "src/a.ts",
      old_text: "export function alpha",
      new_text: "export function alpha2",
    }))) as Record<string, any>;
    expect(notOwned.ok).toBe(false);
    expect(notOwned.code).toBe("path_outside_owned_scope");
    expect(notOwned.ownedPaths).toEqual(["Docs"]);

    const readOnly = JSON.parse(String(await editor.execute({
      path: "Docs/doc.md",
      mode: "append",
      new_text: "more",
    }))) as Record<string, any>;
    expect(readOnly.ok).toBe(false);
    expect(readOnly.code).toBe("read_only_path");
    expect(fs.readFileSync(path.join(root, "src", "a.ts"), "utf8")).toContain("export function alpha()");
  });
});
