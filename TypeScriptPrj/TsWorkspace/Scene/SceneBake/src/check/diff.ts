/**
 * 预览差异：轮廓 IoU + 覆盖率变化 + 平均哈希距离。
 *
 * 三个指标各有盲区，必须同时用：
 * - IoU 看「形状有没有变」；
 * - coverage 看「占屏比例有没有变」（放大/缩小先打在这里）；
 * - aHash 看「布局有没有整体位移」（局部遮挡时 IoU 仍可能很高）。
 */

import type { ResolvedBudget } from "../recipe/budget.js";
import type { ViewName } from "../preview/camera.js";
import { type RenderResult, sliceMask } from "../preview/raster.js";

export type DiffSeverity = "error" | "warning";

export interface DiffIssue {
  readonly code: string;
  readonly severity: DiffSeverity;
  readonly message: string;
  readonly detail?: unknown;
}

export interface PreviewSnapshot {
  readonly width: number;
  readonly height: number;
  readonly rgba: Uint8Array;
  readonly size: number;
  readonly gutter: number;
  readonly views: readonly ViewName[];
  readonly stats: readonly { view: ViewName; coverage: number; hash: string }[];
}

export function snapshotOfRender(render: RenderResult, views: readonly ViewName[]): PreviewSnapshot {
  return {
    width: render.width,
    height: render.height,
    rgba: render.rgba,
    size: render.size,
    gutter: render.gutter,
    views,
    stats: render.views.map((item) => ({ view: item.view, coverage: item.coverage, hash: item.hash })),
  };
}

export function silhouetteIou(a: Uint8Array, b: Uint8Array): number {
  if (a.length !== b.length) return 0;
  let intersection = 0;
  let union = 0;
  for (let index = 0; index < a.length; index++) {
    const inA = a[index] > 0;
    const inB = b[index] > 0;
    if (inA || inB) union++;
    if (inA && inB) intersection++;
  }
  return union === 0 ? 1 : intersection / union;
}

export function hashDistance(a: string, b: string): number {
  try {
    let xor = BigInt(`0x${a}`) ^ BigInt(`0x${b}`);
    let count = 0;
    while (xor > 0n) {
      if (xor & 1n) count++;
      xor >>= 1n;
    }
    return count;
  } catch {
    return 64;
  }
}

/** 比较当前预览与基线；无基线时返回空（首次出图即基线候选）。 */
export function comparePreviews(
  current: PreviewSnapshot,
  golden: PreviewSnapshot,
  budget: ResolvedBudget,
): DiffIssue[] {
  const issues: DiffIssue[] = [];
  if (current.views.length !== golden.views.length) {
    issues.push({
      code: "check/golden-view-mismatch",
      severity: "error",
      message: `预览视图数变化（当前 ${current.views.length}，基线 ${golden.views.length}），基线需显式更新`,
    });
    return issues;
  }
  if (current.size !== golden.size) {
    issues.push({
      code: "check/golden-size-mismatch",
      severity: "error",
      message: `预览尺寸变化（当前 ${current.size}，基线 ${golden.size}），基线需显式更新`,
    });
    return issues;
  }

  for (let viewIndex = 0; viewIndex < current.views.length; viewIndex++) {
    const view = current.views[viewIndex];
    const currentMask = sliceMask(current.rgba, current.width, current.size, current.gutter, viewIndex);
    const goldenMask = sliceMask(golden.rgba, golden.width, golden.size, golden.gutter, viewIndex);

    const iou = silhouetteIou(currentMask, goldenMask);
    const currentStat = current.stats[viewIndex];
    const goldenStat = golden.stats[viewIndex];
    const coverageDelta = Math.abs(currentStat.coverage - goldenStat.coverage);
    const distance = hashDistance(currentStat.hash, goldenStat.hash);

    if (iou < budget.preview.minSilhouetteIou) {
      issues.push({
        code: "check/preview-silhouette-drift",
        severity: iou < budget.preview.minSilhouetteIou * 0.85 ? "error" : "warning",
        message: `视图 ${view} 轮廓漂移：IoU=${iou.toFixed(3)} < ${budget.preview.minSilhouetteIou}`,
        detail: { view, iou },
      });
    }
    if (coverageDelta > budget.preview.maxCoverageDelta) {
      issues.push({
        code: "check/preview-coverage-drift",
        severity: coverageDelta > budget.preview.maxCoverageDelta * 2 ? "error" : "warning",
        message: `视图 ${view} 覆盖率变化 ${coverageDelta.toFixed(3)} > ${budget.preview.maxCoverageDelta}`,
        detail: { view, coverageDelta },
      });
    }
    if (distance > budget.preview.maxHashDistance) {
      issues.push({
        code: "check/preview-layout-drift",
        severity: distance > budget.preview.maxHashDistance * 2 ? "error" : "warning",
        message: `视图 ${view} 布局哈希距离 ${distance} > ${budget.preview.maxHashDistance}`,
        detail: { view, distance },
      });
    }
  }

  return issues;
}
