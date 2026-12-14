/**
 * 视口解析（引擎无关纯函数，零 THREE / DOM / fs）。
 *
 * 容器是唯一视口来源；容器尚未布局（0）时才退回窗口尺寸兜底。
 * 适配器负责读取 DOM 尺寸 / 设备像素比后把数值传入，本模块只做尺寸、宽高比与像素比的收口计算。
 */

import type { ViewportSize } from './hostProfile.js';

/** 视口解析输入：DOM 读取由 three 适配器完成，本模块不接触 DOM。 */
export interface ViewportInput {
  /** 挂载容器 CSS 像素宽（`clientWidth`）。 */
  readonly containerWidth: number;
  /** 挂载容器 CSS 像素高（`clientHeight`）。 */
  readonly containerHeight: number;
  /** 窗口 CSS 像素宽（容器未布局时兜底）。 */
  readonly windowWidth: number;
  /** 窗口 CSS 像素高（容器未布局时兜底）。 */
  readonly windowHeight: number;
  /** 设备像素比（`devicePixelRatio`）。 */
  readonly devicePixelRatio: number;
  /** 动态分辨率倍率（离散档位 0.6–1.0）。 */
  readonly renderScale: number;
  /** 允许的 DPR 上限（按画质档由宿主策略计算后传入）。 */
  readonly dprCap: number;
}

/** 有效正尺寸判定：非有限数 / 非正数都视为未布局，返回 0。 */
function positiveSize(value: number): number {
  return Number.isFinite(value) && value > 0 ? value : 0;
}

/**
 * 取挂载容器的 CSS 像素尺寸；容器尚未布局（0）时退回窗口兜底。
 * 容器与窗口都未提供有效正尺寸时 `ready=false`，宽高为 0，不再兜底到 1——
 * 由适配层据此跳过渲染目标写入，待尺寸就绪后二次同步。
 */
export function resolveContainerSize(input: ViewportInput): {
  readonly width: number;
  readonly height: number;
  readonly ready: boolean;
} {
  const containerWidth = positiveSize(input.containerWidth);
  const containerHeight = positiveSize(input.containerHeight);
  const windowWidth = positiveSize(input.windowWidth);
  const windowHeight = positiveSize(input.windowHeight);

  const width = containerWidth || windowWidth;
  const height = containerHeight || windowHeight;
  const ready = width > 0 && height > 0;
  return { width: ready ? Math.max(1, width) : 0, height: ready ? Math.max(1, height) : 0, ready };
}

/**
 * 解析视口：CSS 尺寸 → 宽高比 → 像素比。
 *
 * 像素比 = `min(devicePixelRatio, dprCap) × renderScale`，下限 0.5；
 * 高 DPI 屏上像素量随 DPR 平方增长，低档位由宿主收紧 `dprCap`，动态分辨率由 `renderScale` 收口。
 */
export function resolveViewportSize(input: ViewportInput): ViewportSize {
  const { width, height, ready } = resolveContainerSize(input);
  const aspect = ready ? width / height : 1;
  const base = Math.min(input.devicePixelRatio || 1, input.dprCap);
  const pixelRatio = Math.max(0.5, base * input.renderScale);
  return { width, height, aspect, pixelRatio, ready };
}
