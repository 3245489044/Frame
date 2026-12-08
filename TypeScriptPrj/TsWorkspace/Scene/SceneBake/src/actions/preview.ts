/**
 * 动作：preview —— 从 .glb 读回并渲染低分辨率多视图；preview 段并入聚合报告。
 *
 * 出图路径可切换（04-A）：默认 `raster`（字节不变），`offscreen`/`auto` 走离屏 PBR，
 * 上下文不可用时回退光栅，并把「兜底来源」写进 preview 段——报告里必须能回答
 * 「这张图是离屏画的还是光栅兜底的」。
 */

import { join, resolve } from "node:path";
import type { ViewName } from "../preview/camera.js";
import { SceneBakeError } from "../errors.js";
import { sha256Hex } from "../hash.js";
import { writeBytesAtomic } from "../io.js";
import { renderPreview, type PreviewRendererMode } from "../pipeline/preview.js";
import { DEFAULT_PREVIEW_BUDGET } from "../recipe/budget.js";
import { assertOutputPath } from "./boundary.js";
import { type ActionResult, type ActionIssue, success } from "./types.js";

export interface PreviewParams {
  readonly glbPath: string;
  readonly outDir: string;
  readonly size?: number;
  readonly views?: ViewName[];
  readonly gutter?: number;
  /** 出图路径：raster（默认）/ offscreen / auto。 */
  readonly renderer?: PreviewRendererMode;
  /** 离屏 MSAA 采样数。 */
  readonly samples?: number;
  /** 离屏方向光阴影开关。 */
  readonly shadows?: boolean;
  /** 离屏环境探针强度。 */
  readonly environmentIntensity?: number;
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
  /** 实际出图路径。 */
  readonly renderer: "raster" | "offscreen";
  /** 请求离屏但回退光栅时的原因（成功走离屏或纯光栅时缺省）。 */
  readonly fallback?: { readonly reason: string; readonly message: string };
  /** 离屏有效参数（走离屏时才有）。 */
  readonly offscreen?: Record<string, unknown>;
  readonly viewsStats: Record<string, unknown>[];
}

const RENDERERS = new Set<string>(["raster", "offscreen", "auto"]);

function normalizeSize(size: number): number {
  if (!Number.isInteger(size) || size < 64 || size > 1024) {
    throw new SceneBakeError("params/invalid", `preview.size 必须在 64..1024，实际 ${size}`);
  }
  return size;
}

function normalizeRenderer(mode: PreviewRendererMode | undefined): PreviewRendererMode {
  if (mode === undefined) return "raster";
  if (!RENDERERS.has(mode)) {
    throw new SceneBakeError("params/invalid", `preview.renderer 只接受 raster/offscreen/auto，实际 ${String(mode)}`);
  }
  return mode;
}

export function runPreview(params: PreviewParams): ActionResult {
  if (!params.glbPath) throw new SceneBakeError("params/missing", "preview 需要 glbPath");
  if (!params.outDir) throw new SceneBakeError("params/missing", "preview 需要 outDir");

  const outDir = resolve(params.outDir);
  assertOutputPath(outDir, "outDir");
  const size = normalizeSize(params.size ?? DEFAULT_PREVIEW_BUDGET.size);
  const views = params.views ?? DEFAULT_PREVIEW_BUDGET.views;
  const gutter = params.gutter ?? DEFAULT_PREVIEW_BUDGET.gutter;
  const renderer = normalizeRenderer(params.renderer);

  const output = renderPreview(resolve(params.glbPath), {
    size,
    views,
    gutter,
    ...(renderer !== "raster" ? { renderer } : {}),
    ...(params.samples !== undefined ? { samples: params.samples } : {}),
    ...(params.shadows !== undefined ? { shadows: params.shadows } : {}),
    ...(params.environmentIntensity !== undefined ? { environmentIntensity: params.environmentIntensity } : {}),
  });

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
    renderer: output.renderer,
    ...(output.fallback ? { fallback: { reason: output.fallback.reason, message: output.fallback.message } } : {}),
    ...(output.offscreen ? { offscreen: { ...output.offscreen } } : {}),
    viewsStats: output.render.views.map((item) => ({
      view: item.view,
      coverage: item.coverage,
      bbox: [...item.bbox],
      // 离屏路径不回读深度：null 表示「未知」，不是 0。
      meanDepth: item.meanDepth,
      hash: item.hash,
    })),
  };

  const warnings: ActionIssue[] = [];
  if (output.fallback) {
    warnings.push({
      code: "preview/offscreen-fallback",
      message: `离屏预览不可用，已回退 CPU 光栅（${output.fallback.reason}）：${output.fallback.message}`,
      detail: { reason: output.fallback.reason },
    });
  }

  return success(
    `预览已生成：${output.render.width}×${output.render.height}（${views.length} 视图 / ${output.renderer}）`,
    {
      previewPath,
      thumbPath,
      previewHash,
      width: output.render.width,
      height: output.render.height,
      size,
      renderer: output.renderer,
      coverage: output.render.views.map((item) => item.coverage),
      hashes: output.render.views.map((item) => item.hash),
      triangleCount: output.triangleCount,
      previewSlice,
    },
    warnings,
  );
}
