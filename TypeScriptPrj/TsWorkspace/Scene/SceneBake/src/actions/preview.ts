/** 动作：preview —— 从 .glb 读回并渲染低分辨率三视图；preview 段并入聚合报告。 */

import { join, resolve } from "node:path";
import type { ViewName } from "../preview/camera.js";
import { SceneBakeError } from "../errors.js";
import { sha256Hex } from "../hash.js";
import { writeBytesAtomic } from "../io.js";
import { renderPreview } from "../pipeline/preview.js";
import { DEFAULT_PREVIEW_BUDGET } from "../recipe/budget.js";
import { type ActionResult, success } from "./types.js";

export interface PreviewParams {
  readonly glbPath: string;
  readonly outDir: string;
  readonly size?: number;
  readonly views?: ViewName[];
  readonly gutter?: number;
}

export interface PreviewSlice {
  readonly schema: string;
  readonly glbPath: string;
  readonly previewHash: string;
  readonly pngSha256: string;
  readonly size: number;
  readonly gutter: number;
  readonly views: ViewName[];
  readonly width: number;
  readonly height: number;
  readonly triangleCount: number;
  readonly viewsStats: Record<string, unknown>[];
}

function normalizeSize(size: number): number {
  if (!Number.isInteger(size) || size < 64 || size > 1024) {
    throw new SceneBakeError("params/invalid", `preview.size 必须在 64..1024，实际 ${size}`);
  }
  return size;
}

export function runPreview(params: PreviewParams): ActionResult {
  if (!params.glbPath) throw new SceneBakeError("params/missing", "preview 需要 glbPath");
  if (!params.outDir) throw new SceneBakeError("params/missing", "preview 需要 outDir");

  const outDir = resolve(params.outDir);
  const size = normalizeSize(params.size ?? DEFAULT_PREVIEW_BUDGET.size);
  const views = params.views ?? DEFAULT_PREVIEW_BUDGET.views;
  const gutter = params.gutter ?? DEFAULT_PREVIEW_BUDGET.gutter;

  const output = renderPreview(resolve(params.glbPath), { size, views, gutter });

  const previewPath = join(outDir, "preview.png");
  const thumbPath = join(outDir, "thumb.png");
  writeBytesAtomic(previewPath, output.png);
  writeBytesAtomic(thumbPath, output.thumbPng);

  const previewHash = sha256Hex(output.png);

  const previewSlice: PreviewSlice = {
    schema: "scene-preview/v1",
    glbPath: resolve(params.glbPath),
    // 预览文件的字节身份：用于「预览是否变化」的判定，而不是 glb 的身份。
    previewHash,
    pngSha256: previewHash,
    size,
    gutter,
    views,
    width: output.render.width,
    height: output.render.height,
    triangleCount: output.triangleCount,
    viewsStats: output.render.views.map((item) => ({
      view: item.view,
      coverage: item.coverage,
      bbox: [...item.bbox],
      meanDepth: item.meanDepth,
      hash: item.hash,
    })),
  };

  return success(
    `预览已生成：${output.render.width}×${output.render.height}（${views.length} 视图）`,
    {
      previewPath,
      thumbPath,
      previewHash,
      width: output.render.width,
      height: output.render.height,
      size,
      coverage: output.render.views.map((item) => item.coverage),
      hashes: output.render.views.map((item) => item.hash),
      triangleCount: output.triangleCount,
      previewSlice,
    },
  );
}
