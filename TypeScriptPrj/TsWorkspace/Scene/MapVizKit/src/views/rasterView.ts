/**
 * 栅格视图渲染器（MapVizKit）。
 *
 * 地形高程 / 可走性 / 道具密度三类栅格共用一套 Canvas 2D 逐格填色。纯 DOM 绘制，
 * 不引 three；栅格数据来自框架契约 `PanelRaster`，视图层不反推高度、不复算口径。
 *
 * 色带口径：
 * - 高程（elevation）：低→高 深青 → 草绿 → 土黄；
 * - 可走性 / 密度（walkability / density）：阻塞红 → 警戒橙 → 畅通绿。
 */

import type { PanelRaster } from '../contract/viewContext.js';

/** 高程色带：低→高 深青 → 草绿 → 土黄。 */
export function elevationColor(t: number): string {
  const stops = [
    [38, 66, 74],
    [74, 128, 92],
    [150, 168, 96],
    [216, 176, 85],
  ];
  const idx = Math.min(stops.length - 2, Math.floor(t * (stops.length - 1)));
  const local = t * (stops.length - 1) - idx;
  const a = stops[idx];
  const b = stops[idx + 1];
  const mix = (k: number) => Math.round(a[k] + (b[k] - a[k]) * local);
  return `rgb(${mix(0)},${mix(1)},${mix(2)})`;
}

/** 热力色带：阻塞红 → 警戒橙 → 畅通绿（0..1 归一）。 */
export function heatColor(t: number): string {
  const stops = [
    [208, 100, 90],
    [216, 162, 74],
    [95, 158, 120],
  ];
  const idx = Math.min(stops.length - 2, Math.floor(t * (stops.length - 1)));
  const local = t * (stops.length - 1) - idx;
  const a = stops[idx];
  const b = stops[idx + 1];
  const mix = (k: number) => Math.round(a[k] + (b[k] - a[k]) * local);
  return `rgb(${mix(0)},${mix(1)},${mix(2)})`;
}

/** 栅格取值归一到 0..1；高程按 min/max 拉伸，热力直接取样本值。 */
function normalizeSamples(raster: PanelRaster): readonly number[] {
  if (raster.metric !== 'elevation') return raster.samples;
  let min = Infinity;
  let max = -Infinity;
  for (const sample of raster.samples) {
    if (sample < min) min = sample;
    if (sample > max) max = sample;
  }
  const span = max - min;
  if (span <= 0) return raster.samples.map(() => 0.5);
  return raster.samples.map((value) => (value - min) / span);
}

/**
 * 栅格视图渲染：行主序逐格填色。无栅格由调用方给占位，不在此造假图。
 *
 * @param canvas 目标画布
 * @param raster 栅格数据（宽度 / 深度 / 单格尺寸 / 指标 / 行主序样本）
 */
export function drawRaster(canvas: HTMLCanvasElement, raster: PanelRaster): void {
  const dpr = window.devicePixelRatio || 1;
  const width = canvas.clientWidth || 320;
  const height = Math.max(140, Math.round((width * raster.depth) / raster.width));
  canvas.width = width * dpr;
  canvas.height = height * dpr;
  const ctx = canvas.getContext('2d');
  if (!ctx) return;
  ctx.scale(dpr, dpr);
  ctx.clearRect(0, 0, width, height);

  const cellW = width / raster.width;
  const cellH = height / raster.depth;
  const colorOf = raster.metric === 'elevation' ? elevationColor : heatColor;
  const samples = normalizeSamples(raster);

  for (let j = 0; j < raster.depth; j += 1) {
    for (let i = 0; i < raster.width; i += 1) {
      const index = j * raster.width + i;
      const t = Math.min(1, Math.max(0, samples[index] ?? 0));
      ctx.fillStyle = colorOf(t);
      ctx.fillRect(i * cellW, j * cellH, Math.ceil(cellW), Math.ceil(cellH));
    }
  }
}
