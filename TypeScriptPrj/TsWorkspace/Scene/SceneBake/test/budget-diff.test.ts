import { describe, expect, it } from "vitest";
import { DEFAULT_BUDGET, mergeBudget, normalizeTextureSize } from "../src/recipe/budget.js";
import { type PreviewSnapshot, comparePreviews, hashDistance, silhouetteIou } from "../src/check/diff.js";
import type { ViewName } from "../src/preview/camera.js";

function snapshot(pixels: number, coverage: number, hash: string, painted: (index: number) => boolean): PreviewSnapshot {
  // 单视图、单行、gutter=0：让 sliceMask 的取景口径与真实渲染一致（width = size × 1 + gutter × 0）。
  const size = pixels;
  const gutter = 0;
  const rgba = new Uint8Array(pixels * 4);
  for (let index = 0; index < pixels; index++) {
    if (!painted(index)) continue;
    rgba[index * 4] = 255;
    rgba[index * 4 + 3] = 255;
  }
  const views: ViewName[] = ["iso"];
  return { width: pixels, height: 1, rgba, size, gutter, views, stats: [{ view: "iso", coverage, hash }] };
}

describe("预算", () => {
  it("默认预算同时覆盖几何与预览两侧", () => {
    expect(DEFAULT_BUDGET.maxTriangles).toBe(20000);
    expect(DEFAULT_BUDGET.preview.size).toBe(192);
    expect(DEFAULT_BUDGET.preview.views).toEqual(["iso", "front", "top"]);
  });

  it("越界覆盖被拒绝（不做静默钳制）", () => {
    expect(() => mergeBudget(undefined, { maxTriangles: -1 })).toThrow();
    expect(() => mergeBudget(undefined, { preview: { size: 8 } })).toThrow();
    expect(() => mergeBudget(undefined, { preview: { views: [] } })).toThrow();
  });

  it("合法覆盖按层合并", () => {
    const merged = mergeBudget({ maxTriangles: 5000 }, { preview: { size: 256, views: ["top"] } });
    expect(merged.maxTriangles).toBe(5000);
    expect(merged.preview.size).toBe(256);
    expect(merged.preview.views).toEqual(["top"]);
  });

  it("贴图尺寸只落到 64..1024 的二次幂档位（向下取档）", () => {
    expect(normalizeTextureSize(128)).toBe(128);
    expect(normalizeTextureSize(100)).toBe(64);
    expect(normalizeTextureSize(2048)).toBe(1024);
    expect(mergeBudget(undefined, { maxTextureSize: 300 }).maxTextureSize).toBe(256);
  });
});

describe("预览差异指标", () => {
  const even = (index: number): boolean => index % 2 === 0;

  it("同一张图无漂移", () => {
    const a = snapshot(64, 0.5, "f0f0f0f0f0f0f0f0", even);
    const b = snapshot(64, 0.5, "f0f0f0f0f0f0f0f0", even);
    expect(comparePreviews(a, b, mergeBudget(undefined, undefined))).toHaveLength(0);
  });

  it("覆盖率突变被判为漂移", () => {
    const a = snapshot(64, 0.5, "0000000000000000", even);
    const b = snapshot(64, 0.05, "0000000000000000", even);
    const issues = comparePreviews(b, a, mergeBudget(undefined, undefined));
    expect(issues.some((issue) => issue.code === "check/preview-coverage-drift")).toBe(true);
  });

  it("形状变化打 IoU，布局变化打哈希距离", () => {
    const a = snapshot(64, 0.5, "0000000000000000", even);
    const b = snapshot(64, 0.5, "ffffffffffffffff", (index) => index % 4 === 0);
    const issues = comparePreviews(b, a, mergeBudget(undefined, undefined));
    expect(issues.some((issue) => issue.code === "check/preview-silhouette-drift")).toBe(true);
    expect(issues.some((issue) => issue.code === "check/preview-layout-drift")).toBe(true);
  });

  it("IoU 与哈希距离口径", () => {
    const a = snapshot(8, 0.5, "0000000000000000", even);
    const b = snapshot(8, 0.5, "0000000000000000", even);
    expect(silhouetteIou(a.rgba, b.rgba)).toBe(1);
    expect(silhouetteIou(new Uint8Array([1, 0]), new Uint8Array([0, 0]))).toBe(0);
    expect(hashDistance("0000000000000000", "ffffffffffffffff")).toBe(64);
    expect(hashDistance("0000000000000000", "0000000000000001")).toBe(1);
    expect(hashDistance("zz", "zz")).toBe(64);
  });
});
