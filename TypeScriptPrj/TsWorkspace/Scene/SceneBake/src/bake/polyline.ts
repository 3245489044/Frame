/**
 * 折线工具：累计弧长与等距重采样。
 *
 * 为什么要单独一层：`curve`（插值曲线）与 `segments`（解析原语段）都需要「把一串点当折线量长度、
 * 在等距位置插值」，而两份实现必然会漂——这在 `buildArcAngleLut` 那轮已经吃过一次亏（sweep 一份、
 * panel 一份，最后靠人去同步）。所以长度和重采样只留一份。
 *
 * 纯函数、维度无关（2 维 / 3 维同一份代码）。
 */

import { SceneBakeError } from "../errors.js";

/** 累计弧长（首项固定为 0）。 */
export function polylineLength(rows: readonly (readonly number[])[]): number[] {
  const lengths: number[] = [0];
  for (let i = 1; i < rows.length; i++) {
    const a = rows[i - 1]!;
    const b = rows[i]!;
    let sum = 0;
    for (let c = 0; c < a.length; c++) {
      const d = b[c]! - a[c]!;
      sum += d * d;
    }
    lengths.push(lengths[i - 1]! + Math.sqrt(sum));
  }
  return lengths;
}

/** 按累计弧长把一条密采样的折线重采成 `samples` 个等距点。 */
export function resampleByArcLength(
  rows: readonly (readonly number[])[],
  samples: number,
  key = "curve",
): number[][] {
  const lengths = polylineLength(rows);
  const total = lengths[lengths.length - 1]!;
  if (!(total > 1e-9)) {
    throw new SceneBakeError(`${key}/points-degenerate`, "曲线总弧长为零，无法按弧长重采样", {});
  }
  const width = rows[0]!.length;
  const out: number[][] = [];
  let cursor = 0;
  for (let s = 0; s < samples; s++) {
    const target = samples === 1 ? 0 : (total * s) / (samples - 1);
    while (cursor < rows.length - 2 && lengths[cursor + 1]! < target) cursor++;
    const spanStart = lengths[cursor]!;
    const spanEnd = lengths[cursor + 1]!;
    const h = spanEnd - spanStart;
    const alpha = h === 0 ? 0 : (target - spanStart) / h;
    const row: number[] = [];
    for (let c = 0; c < width; c++) {
      row.push(rows[cursor]![c]! + (rows[cursor + 1]![c]! - rows[cursor]![c]!) * alpha);
    }
    out.push(row);
  }
  return out;
}
