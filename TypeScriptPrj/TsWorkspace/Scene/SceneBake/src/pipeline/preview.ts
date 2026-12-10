/**
 * 预览段：GLB → 三角汤 → 多视图 PNG + 缩略图。
 *
 * 两条出图路径（切片 04-A）：
 * - `raster`（默认）：CPU 光栅，确定性字节身份，既有配方的产物逐位不变；
 * - `offscreen`：three 离屏 PBR；上下文不可用或渲染异常时回退 raster，并把兜底来源
 *   一起返回，由动作层写进 report（预览元数据里必须看得出这张图是谁画的）。
 *
 * 两条路径的统计口径统一成 `PreviewFrame`：覆盖率 / 包围盒 / 平均哈希同一算法
 * （`raster.averageHash`），因此可以逐视图对账；离屏路径不回读深度，`meanDepth` 记 null。
 */

import { encodePng } from "../glb/png.js";
import { parseGlbFile } from "../glb/parse.js";
import type { ViewName } from "../preview/camera.js";
import { type OffscreenAcquirer, type OffscreenUnavailableReason, renderOffscreenViews } from "../preview/offscreen.js";
import { renderViews, type ShadingMode } from "../preview/raster.js";
import { buildTriangleSoup, clipTriangleSoup, type ClipBox } from "../preview/soup.js";

export type PreviewRendererMode = "raster" | "offscreen" | "auto";

export interface PreviewOptions {
  readonly size: number;
  readonly views: readonly ViewName[];
  readonly gutter: number;
  readonly thumbSize?: number;
  /** 呈现模式，见 RenderOptions.shading（仅光栅路径生效）。 */
  readonly shading?: ShadingMode;
  /** 是否开 AO（缩略图固定关掉，避免 128 px 被压暗）。 */
  readonly ao?: boolean;
  /** 出图路径；缺省 raster（保证既有产物字节不变）。 */
  readonly renderer?: PreviewRendererMode;
  /** 离屏 MSAA 采样数（缺省 4）。 */
  readonly samples?: number;
  /** 离屏方向光阴影（缺省 true）。 */
  readonly shadows?: boolean;
  /** 离屏环境探针强度（0 关闭，缺省 0.6）。 */
  readonly environmentIntensity?: number;
  /** 离屏上下文获取器（测试或宿主注入）。 */
  readonly acquire?: OffscreenAcquirer;
  /**
   * 局部特写裁剪盒（世界单位）。给了就只渲染质心落在盒内的三角形，
   * 取景仍由裁剪结果的包围盒推出——用于头部/手部等亚米级部件的验收视图。
   */
  readonly clip?: ClipBox;
}

/** 单视图统计：`meanDepth` 为 null 表示该路径不回读深度。 */
export interface PreviewViewStat {
  readonly view: ViewName;
  readonly coverage: number;
  readonly bbox: readonly [number, number, number, number];
  readonly meanDepth: number | null;
  readonly hash: string;
}

export interface PreviewFrame {
  readonly rgba: Uint8Array;
  readonly width: number;
  readonly height: number;
  readonly size: number;
  readonly gutter: number;
  readonly views: readonly PreviewViewStat[];
}

/** 兜底来源：请求离屏但实际用光栅时必须有，缺省路径不出现在报告里。 */
export interface PreviewFallback {
  readonly reason: OffscreenUnavailableReason;
  readonly message: string;
}

export interface PreviewOffscreenMeta {
  readonly rendererLabel: string;
  readonly samples: number;
  readonly shadows: boolean;
  readonly environmentIntensity: number;
  readonly environmentApplied: boolean;
}

export interface PreviewOutput {
  readonly render: PreviewFrame;
  readonly png: Uint8Array;
  readonly thumbRender: PreviewFrame;
  readonly thumbPng: Uint8Array;
  readonly triangleCount: number;
  /** 实际出图路径。 */
  readonly renderer: "raster" | "offscreen";
  /** 离屏不可用时的兜底来源；成功走离屏或纯光栅时为 null。 */
  readonly fallback: PreviewFallback | null;
  /** 离屏渲染的有效参数（成功时才有）。 */
  readonly offscreen: PreviewOffscreenMeta | null;
}

interface RequestedFrame {
  readonly size: number;
  readonly views: readonly ViewName[];
  readonly gutter: number;
  readonly shading?: ShadingMode;
  readonly ao?: boolean;
}

interface FrameAttempt {
  readonly frame: PreviewFrame;
  readonly renderer: "raster" | "offscreen";
  readonly fallback: PreviewFallback | null;
  readonly offscreen: PreviewOffscreenMeta | null;
}

function rasterFrame(soup: ReturnType<typeof buildTriangleSoup>, request: RequestedFrame): PreviewFrame {
  const result = renderViews(soup, {
    size: request.size,
    views: request.views,
    gutter: request.gutter,
    shading: request.shading,
    ao: request.ao,
  });
  return {
    rgba: result.rgba,
    width: result.width,
    height: result.height,
    size: result.size,
    gutter: result.gutter,
    views: result.views.map((item) => ({
      view: item.view,
      coverage: item.coverage,
      bbox: item.bbox,
      meanDepth: item.meanDepth,
      hash: item.hash,
    })),
  };
}

/**
 * 出一次图：按 requested 模式先试离屏，不成再落回光栅。
 *
 * `offscreen` 与 `auto` 的区别只在 report 记法：两者都会回退，`auto` 表示「主机有什么用什么」，
 * `offscreen` 表示「明确点名离屏」——兜底来源都要写清楚，谁画的图不能含糊。
 */
function attemptFrame(
  soup: ReturnType<typeof buildTriangleSoup>,
  request: RequestedFrame,
  options: PreviewOptions,
): FrameAttempt {
  const mode = options.renderer ?? "raster";
  if (mode !== "raster") {
    const offscreen = renderOffscreenViews(soup, {
      size: request.size,
      views: request.views,
      gutter: request.gutter,
      samples: options.samples,
      shadows: options.shadows,
      environmentIntensity: options.environmentIntensity,
      acquire: options.acquire,
    });

    if (offscreen.status === "rendered") {
      return {
        frame: {
          rgba: offscreen.rgba,
          width: offscreen.width,
          height: offscreen.height,
          size: offscreen.size,
          gutter: offscreen.gutter,
          views: offscreen.views,
        },
        renderer: "offscreen",
        fallback: null,
        offscreen: {
          rendererLabel: offscreen.rendererLabel,
          samples: offscreen.samples,
          shadows: offscreen.shadows,
          environmentIntensity: offscreen.environmentIntensity,
          environmentApplied: offscreen.environmentApplied,
        },
      };
    }

    return {
      frame: rasterFrame(soup, request),
      renderer: "raster",
      fallback: { reason: offscreen.reason, message: offscreen.message },
      offscreen: null,
    };
  }

  return { frame: rasterFrame(soup, request), renderer: "raster", fallback: null, offscreen: null };
}

export function renderPreview(glbPath: string, options: PreviewOptions): PreviewOutput {
  const parsed = parseGlbFile(glbPath);
  const full = buildTriangleSoup(parsed);
  const soup = options.clip ? clipTriangleSoup(full, options.clip) : full;
  if (soup.triangleCount === 0) {
    throw new Error(options.clip ? "裁剪盒内没有三角面，特写视图为空" : "GLB 不含任何三角面，无法渲染预览");
  }

  const main = attemptFrame(
    soup,
    { size: options.size, views: options.views, gutter: options.gutter, shading: options.shading, ao: options.ao },
    options,
  );
  const png = encodePng({ width: main.frame.width, height: main.frame.height, rgba: main.frame.rgba });

  // 缩略图跟着主图走同一路径：主图是 PBR，缩略图却是平涂灰模，看起来像两张不同的资产。
  const thumbSize = options.thumbSize ?? 128;
  const thumb = attemptFrame(
    soup,
    { size: thumbSize, views: ["iso"], gutter: 0, shading: "solid", ao: false },
    options,
  );
  const thumbPng = encodePng({ width: thumb.frame.width, height: thumb.frame.height, rgba: thumb.frame.rgba });

  return {
    render: main.frame,
    png,
    thumbRender: thumb.frame,
    thumbPng,
    triangleCount: parsed.drawnTriangleCount,
    renderer: main.renderer,
    fallback: main.fallback,
    offscreen: main.offscreen,
  };
}
