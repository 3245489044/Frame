/**
 * 预算：单源默认值 + 配方覆盖 + 命令行覆盖（后者仅限调试）。
 * 门禁读的是合并后的结果，绝不各自内置一份默认值。
 */

import { SceneBakeError } from "../errors.js";
import type { PreviewBudget, SceneBudget } from "./schema.js";

export const DEFAULT_PREVIEW_BUDGET: Readonly<Required<PreviewBudget>> = {
  size: 192,
  views: ["iso", "front", "top"],
  gutter: 8,
  minCoverage: 0.12,
  maxCoverage: 0.9,
  minSilhouetteIou: 0.85,
  maxCoverageDelta: 0.08,
  maxHashDistance: 6,
  shading: "solid",
  ao: true,
};

export const DEFAULT_BUDGET: Readonly<Required<Omit<SceneBudget, "preview">> & {
  preview: Required<PreviewBudget>;
}> = {
  maxTriangles: 20000,
  maxMeshes: 400,
  maxTextureSize: 256,
  maxFileBytes: 8 * 1024 * 1024,
  /** 默认程序化：不内嵌贴图，体积只由几何与 JSON 决定。 */
  textures: "none",
  preview: DEFAULT_PREVIEW_BUDGET,
};

export type ResolvedBudget = typeof DEFAULT_BUDGET;

/** 合并过程中的可变形态（对外仍返回只读的 ResolvedBudget）。 */
type MutableBudget = {
  maxTriangles: number;
  maxMeshes: number;
  maxTextureSize: number;
  maxFileBytes: number;
  textures: "none" | "embedded";
  preview: Required<PreviewBudget>;
};

const ALLOWED_VIEWS = new Set(["iso", "front", "top", "back", "bottom"]);

function assertNumber(name: string, value: unknown, min: number, max: number): number {
  if (typeof value !== "number" || !Number.isFinite(value) || value < min || value > max) {
    throw new SceneBakeError(
      "recipe/budget-invalid",
      `预算项 ${name} 必须是 ${min}..${max} 的有限数字，实际: ${String(value)}`,
      { name, value },
    );
  }
  return value;
}

/** 贴图边长只允许 2 的幂档位，避免隐式降档。 */
export function normalizeTextureSize(size: number): number {
  const allowed = [64, 128, 256, 512, 1024];
  let best = allowed[0];
  for (const candidate of allowed) if (candidate <= size) best = candidate;
  return best;
}

export function mergeBudget(base: SceneBudget | undefined, override: SceneBudget | undefined): ResolvedBudget {
  const layers = [base, override].filter((item): item is SceneBudget => item !== undefined);
  const result: MutableBudget = {
    maxTriangles: DEFAULT_BUDGET.maxTriangles,
    maxMeshes: DEFAULT_BUDGET.maxMeshes,
    maxTextureSize: DEFAULT_BUDGET.maxTextureSize,
    maxFileBytes: DEFAULT_BUDGET.maxFileBytes,
    textures: DEFAULT_BUDGET.textures,
    preview: { ...DEFAULT_PREVIEW_BUDGET },
  };

  for (const layer of layers) {
    if (layer.maxTriangles !== undefined) result.maxTriangles = assertNumber("maxTriangles", layer.maxTriangles, 1, 5_000_000);
    if (layer.maxMeshes !== undefined) result.maxMeshes = assertNumber("maxMeshes", layer.maxMeshes, 1, 100_000);
    if (layer.maxTextureSize !== undefined) {
      const size = assertNumber("maxTextureSize", layer.maxTextureSize, 64, 2048);
      result.maxTextureSize = normalizeTextureSize(size);
    }
    if (layer.maxFileBytes !== undefined) {
      result.maxFileBytes = assertNumber("maxFileBytes", layer.maxFileBytes, 1024, 512 * 1024 * 1024);
    }
    if (layer.textures !== undefined) {
      if (layer.textures !== "none" && layer.textures !== "embedded") {
        throw new SceneBakeError(
          "recipe/budget-invalid",
          `budget.textures 只接受 none / embedded，实际: ${String(layer.textures)}`,
          { textures: layer.textures },
        );
      }
      result.textures = layer.textures;
    }
    if (layer.preview) {
      const preview = layer.preview;
      if (preview.size !== undefined) result.preview.size = assertNumber("preview.size", preview.size, 64, 1024);
      if (preview.gutter !== undefined) result.preview.gutter = assertNumber("preview.gutter", preview.gutter, 0, 64);
      if (preview.minCoverage !== undefined) result.preview.minCoverage = assertNumber("preview.minCoverage", preview.minCoverage, 0, 1);
      if (preview.maxCoverage !== undefined) result.preview.maxCoverage = assertNumber("preview.maxCoverage", preview.maxCoverage, 0, 1);
      if (preview.minSilhouetteIou !== undefined) result.preview.minSilhouetteIou = assertNumber("preview.minSilhouetteIou", preview.minSilhouetteIou, 0, 1);
      if (preview.maxCoverageDelta !== undefined) result.preview.maxCoverageDelta = assertNumber("preview.maxCoverageDelta", preview.maxCoverageDelta, 0, 1);
      if (preview.maxHashDistance !== undefined) result.preview.maxHashDistance = assertNumber("preview.maxHashDistance", preview.maxHashDistance, 0, 64);
      if (preview.shading !== undefined) {
        if (preview.shading !== "solid" && preview.shading !== "wire" && preview.shading !== "both") {
          throw new SceneBakeError(
            "recipe/budget-invalid",
            `preview.shading 只接受 solid / wire / both，实际: ${String(preview.shading)}`,
            { shading: preview.shading },
          );
        }
        result.preview.shading = preview.shading;
      }
      if (preview.ao !== undefined) {
        if (typeof preview.ao !== "boolean") {
          throw new SceneBakeError("recipe/budget-invalid", `preview.ao 必须是布尔，实际: ${String(preview.ao)}`, { ao: preview.ao });
        }
        result.preview.ao = preview.ao;
      }
      if (preview.views !== undefined) {
        if (preview.views.length === 0) {
          throw new SceneBakeError("recipe/budget-invalid", "preview.views 不能为空", { views: preview.views });
        }
        for (const view of preview.views) {
          if (!ALLOWED_VIEWS.has(view)) {
            throw new SceneBakeError("recipe/budget-invalid", `未知预览视图: ${String(view)}`, { view });
          }
        }
        result.preview.views = [...preview.views];
      }
    }
  }

  if (result.preview.minCoverage > result.preview.maxCoverage) {
    throw new SceneBakeError(
      "recipe/budget-invalid",
      `minCoverage(${result.preview.minCoverage}) 不能大于 maxCoverage(${result.preview.maxCoverage})`,
    );
  }

  return result;
}
