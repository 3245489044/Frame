/** 预览段：GLB → 三角汤 → 三视图 PNG + 缩略图。 */

import { parseGlbFile } from "../glb/parse.js";
import { encodePng } from "../glb/png.js";
import { type RenderResult, type ShadingMode, renderViews } from "../preview/raster.js";
import { buildTriangleSoup } from "../preview/soup.js";
import type { ViewName } from "../preview/camera.js";

export interface PreviewOptions {
  readonly size: number;
  readonly views: readonly ViewName[];
  readonly gutter: number;
  readonly thumbSize?: number;
  /** 呈现模式，见 RenderOptions.shading。 */
  readonly shading?: ShadingMode;
  /** 是否开 AO（缩略图固定关掉，避免 128 px 被压暗）。 */
  readonly ao?: boolean;
}

export interface PreviewOutput {
  readonly render: RenderResult;
  readonly png: Uint8Array;
  readonly thumbRender: RenderResult;
  readonly thumbPng: Uint8Array;
  readonly triangleCount: number;
}

export function renderPreview(glbPath: string, options: PreviewOptions): PreviewOutput {
  const parsed = parseGlbFile(glbPath);
  const soup = buildTriangleSoup(parsed);
  if (soup.triangleCount === 0) {
    throw new Error("GLB 不含任何三角面，无法渲染预览");
  }

  const render = renderViews(soup, {
    size: options.size,
    views: options.views,
    gutter: options.gutter,
    shading: options.shading,
    ao: options.ao,
  });
  const png = encodePng({ width: render.width, height: render.height, rgba: render.rgba });

  const thumbSize = options.thumbSize ?? 128;
  const thumbRender = renderViews(soup, { size: thumbSize, views: ["iso"], gutter: 0, shading: "solid", ao: false });
  const thumbPng = encodePng({ width: thumbRender.width, height: thumbRender.height, rgba: thumbRender.rgba });

  return { render, png, thumbRender, thumbPng, triangleCount: parsed.drawnTriangleCount };
}
