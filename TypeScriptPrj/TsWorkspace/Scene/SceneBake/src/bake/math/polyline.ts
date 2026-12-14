/**
 * 折线内核：累计弧长、按弧长取点、等距重采样（纯函数，维度无关）。
 *
 * 此前同一套「累计段长 → 目标弧长定位 → 线性内插」在 polyline / coons / topology /
 * relief / curve 各写一份，边界处理（空折线、总弧长≈0、闭合首尾点）各有差异。
 * 这里统一为一份，开放 / 闭合环都支持。
 */

import { SceneBakeError } from "../../errors.js";

/** 一行点（2 维 / 3 维均可）。 */
export type Row = readonly number[];

/** 累计弧长结果。 */
export interface CumulativeLength {
  /** 单段长度：`segments[i]` 为第 i 段（点 i → i+1）的长。 */
  readonly segments: number[];
  /** 累计长：`lengths[0] = 0`，`lengths[i]` 为到第 i 点的累计长。 */
  readonly lengths: number[];
  /** 折线全长。 */
  readonly total: number;
}

/** 累计弧长（首项固定为 0）。 */
export function cumulativeLength(rows: readonly Row[]): CumulativeLength {
  const segments: number[] = [];
  const lengths: number[] = [0];
  for (let i = 1; i < rows.length; i++) {
    const a = rows[i - 1]!;
    const b = rows[i]!;
    let sum = 0;
    for (let c = 0; c < a.length; c++) {
      const d = b[c]! - a[c]!;
      sum += d * d;
    }
    const segment = Math.sqrt(sum);
    segments.push(segment);
    lengths.push(lengths[i - 1]! + segment);
  }
  return { segments, lengths, total: lengths[lengths.length - 1]! };
}

/** 兼容旧名：累计弧长数组（首项 0）。 */
export function polylineLength(rows: readonly Row[]): number[] {
  return cumulativeLength(rows).lengths;
}

/**
 * 在折线上按目标弧长取点（二分定位 + 线性内插）。
 *
 * @param rows 折线点。
 * @param target 目标弧长（米）；超出 [0,total] 会被夹紧。
 * @param closed 闭环为 true（末点接回首点）；开放为 false。
 * @param out 可选复用的输出向量（行宽需与行一致）。
 */
export function pointAtArcLength(
  rows: readonly Row[],
  target: number,
  closed = false,
  out?: number[],
): number[] {
  const n = rows.length;
  if (n === 0) throw new SceneBakeError("polyline/empty", "折线没有点", {});
  const result = out ?? new Array<number>(rows[0]!.length);
  if (n === 1) {
    for (let c = 0; c < rows[0]!.length; c++) result[c] = rows[0]![c]!;
    return result;
  }

  const { lengths, total } = cumulativeLength(rows);
  if (!(total > 1e-12)) {
    for (let c = 0; c < rows[0]!.length; c++) result[c] = rows[0]![c]!;
    return result;
  }
  const clamped = Math.min(1, Math.max(0, target / total)) * total;

  let lo = 0;
  let hi = n - 1;
  while (lo < hi - 1) {
    const mid = (lo + hi) >> 1;
    if (lengths[mid]! <= clamped) lo = mid;
    else hi = mid;
  }
  const span = lengths[hi]! - lengths[lo]! || 1;
  const alpha = (clamped - lengths[lo]!) / span;
  const a = rows[lo]!;
  const b = rows[closed ? (lo + 1) % n : hi]!;
  for (let c = 0; c < a.length; c++) result[c] = a[c]! + (b[c]! - a[c]!) * alpha;
  return result;
}

/**
 * 按累计弧长把一条密采样折线重采成 `samples` 个等距点。
 *
 * @param closed 闭环为 true（末点接回首点，末点不与首点重复）；开放为 false。
 */
export function resampleByArcLength(
  rows: readonly Row[],
  samples: number,
  key = "curve",
  closed = false,
): number[][] {
  const { lengths, total } = cumulativeLength(rows);
  if (!(total > 1e-9)) {
    throw new SceneBakeError(`${key}/points-degenerate`, "曲线总弧长为零，无法按弧长重采样", {});
  }
  const width = rows[0]!.length;
  const out: number[][] = [];
  let cursor = 0;
  for (let s = 0; s < samples; s++) {
    const target = closed
      ? (total * s) / samples
      : samples === 1
        ? 0
        : (total * s) / (samples - 1);
    const last = rows.length - 2;
    while (cursor < last && lengths[cursor + 1]! < target) cursor++;
    const spanStart = lengths[cursor]!;
    const spanEnd = lengths[closed ? lengths.length - 1 : cursor + 1]!;
    const h = spanEnd - spanStart;
    const alpha = h === 0 ? 0 : (target - spanStart) / h;
    const row: number[] = [];
    const next = rows[closed ? (cursor + 1) % rows.length : cursor + 1]!;
    const cur = rows[cursor]!;
    for (let c = 0; c < width; c++) row.push(cur[c]! + (next[c]! - cur[c]!) * alpha);
    out.push(row);
  }
  return out;
}
