import { describe, expect, it } from "vitest";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { exists, readBytes } from "../src/io.js";
import { runPlan } from "../src/actions/plan.js";
import { runBake } from "../src/actions/bake.js";
import { runPreview } from "../src/actions/preview.js";
import { runCheck } from "../src/actions/check.js";
import { parseGlbFile } from "../src/glb/parse.js";
import { decodePng } from "../src/glb/decode.js";

const recipePath = fileURLToPath(new URL("../fixtures/recipes/smoke_crate_stack.json", import.meta.url));
const outputRoot = fileURLToPath(new URL("../out/test-pipeline", import.meta.url));

function outDir(name: string): string {
  return join(outputRoot, name);
}

describe("单件闭环（plan → bake → preview → check）", () => {
  it("计划落盘并给出稳定 planHash", () => {
    const result = runPlan({ recipePath, outDir: outDir("a") });
    expect(result.status).toBe("success");
    expect(result.data["errorCount"]).toBe(0);
    expect(result.data["objectCount"]).toBe(5);
    expect(exists(join(outDir("a"), "plan.json"))).toBe(true);
    expect(exists(join(outDir("a"), "diagnostics.json"))).toBe(true);
  });

  it("bake 产出单文件 GLB：自包含、对象节点数 = 计划对象数", () => {
    const planned = runPlan({ recipePath, outDir: outDir("b") });
    const baked = runBake({
      recipePath,
      outDir: outDir("b"),
      planPath: String(planned.data["planPath"]),
    });
    expect(baked.status).toBe("success");

    const glbPath = String(baked.data["glbPath"]);
    const parsed = parseGlbFile(glbPath);
    expect(parsed.hasExternalUri).toBe(false);
    expect(parsed.drawnTriangleCount).toBeGreaterThan(0);

    const objectNodes = parsed.nodes.filter((node) => {
      const kind = node.extras["kind"];
      return kind !== "anchor" && kind !== "root";
    });
    expect(objectNodes.length).toBe(5);
    // 每个对象一个 node（不是全合并成一个网格节点）。
    expect(new Set(objectNodes.map((node) => node.meshIndex)).size).toBeGreaterThanOrEqual(1);
    expect(parsed.meshes.length).toBe(2);
  });

  it("同一配方两次 bake 的字节完全一致（确定性）", () => {
    const first = runBake({ recipePath, outDir: outDir("c1"), modelPath: join(outDir("c1"), "x.glb") });
    const second = runBake({ recipePath, outDir: outDir("c2"), modelPath: join(outDir("c2"), "x.glb") });
    expect(first.status).toBe("success");
    expect(second.status).toBe("success");
    expect(first.data["glbSha256"]).toBe(second.data["glbSha256"]);
  });

  it("预览从 .glb 读回再渲染：尺寸 = 视图数 × size + 间隔，PNG 可解回原像素", () => {
    const baked = runBake({ recipePath, outDir: outDir("d") });
    const preview = runPreview({
      glbPath: String(baked.data["glbPath"]),
      outDir: outDir("d"),
      size: 128,
      views: ["iso", "front", "top"],
      gutter: 8,
    });
    expect(preview.status).toBe("success");
    expect(preview.data["width"]).toBe(128 * 3 + 8 * 2);
    expect(preview.data["height"]).toBe(128);

    const decoded = decodePng(readBytes(String(preview.data["previewPath"])));
    expect(decoded.width).toBe(128 * 3 + 16);
    expect(decoded.height).toBe(128);
    expect(decoded.rgba.length).toBe(decoded.width * decoded.height * 4);
  });

  it("同一份 GLB 两次预览的字节一致（指纹可比）", () => {
    const baked = runBake({ recipePath, outDir: outDir("e") });
    const glbPath = String(baked.data["glbPath"]);
    const a = runPreview({ glbPath, outDir: outDir("e"), size: 128 });
    const b = runPreview({ glbPath, outDir: outDir("e2"), size: 128 });
    expect(a.data["previewHash"]).toBe(b.data["previewHash"]);
  });

  it("门禁对合格件给出 pass，且报告落在 check.json", () => {
    const planned = runPlan({ recipePath, outDir: outDir("f") });
    const baked = runBake({ recipePath, outDir: outDir("f") });
    runPreview({ glbPath: String(baked.data["glbPath"]), outDir: outDir("f") });

    const checked = runCheck({
      planPath: String(planned.data["planPath"]),
      glbPath: String(baked.data["glbPath"]),
      outDir: outDir("f"),
      recipePath,
      previewDir: outDir("f"),
    });
    expect(checked.status).toBe("success");
    expect(checked.data["verdict"]).toBe("pass");
    expect(exists(join(outDir("f"), "check.json"))).toBe(true);
  });
});
