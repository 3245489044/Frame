/**
 * 通行净宽（passage）：判断"一条通道带里还剩多宽能走"。
 *
 * 为什么不是"通道带一律不许摆家具"：那是把带当成实心禁区。
 * 6×3 的隔间里，从门拉到中心的一条带会把房间劈成两条 0.7 m 的边条，
 * 连一张 2 m 的床都放不下——结果是为了"能走"把房间摆成空的。
 *
 * 真实读法是**净宽**：柜子可以探进通道，只要还留得出一个人过去的宽度。
 * 于是判据从"有没有相交"变成"相交之后最大的那段空隙有多宽"，
 * 同一套逻辑既管通行带（门 → 中心），也能管走廊（整间都是通道）。
 */

/** 轴对齐矩形（局部米，u/v 扁平字段；与 Rect2 的 (u0,v0,w,d) 口径互通）。 */
export interface RectBounds {
  readonly u0: number;
  readonly u1: number;
  readonly v0: number;
  readonly v1: number;
}

/** 软挡件判据阈值（由调用方按场景给定）。 */
export interface SoftItemLimits {
  readonly maxShortSide: number;
  readonly maxHeight: number;
}


export type BandAxis = 'u' | 'v';

/** 带的通行方向 = 它的长边；横截面就是另一条轴。 */
export function bandAxis(rect: RectBounds): BandAxis {
  return rect.u1 - rect.u0 >= rect.v1 - rect.v0 ? 'u' : 'v';
}

/** 横截面上的区间 `[lo, hi]`：这一段的宽度就是"理论上多宽"。 */
export function crossRange(rect: RectBounds, axis: BandAxis): readonly [number, number] {
  return axis === 'u' ? [rect.v0, rect.v1] : [rect.u0, rect.u1];
}

/** 沿通行方向是否与带重叠（含边界）。 */
export function alongOverlap(a: RectBounds, b: RectBounds, axis: BandAxis): boolean {
  return axis === 'u' ? a.u0 < b.u1 && a.u1 > b.u0 : a.v0 < b.v1 && a.v1 > b.v0;
}

/**
 * 通道带里最大的一段连续净宽。
 *
 * 只算"最大的那一段"，不是"空白总面积"：两段各 0.5 m 的缝隙加起来 1.0 m 看着够，
 * 实际一具柜子横在中间，人还是过不去。
 */
export function passageFree(band: RectBounds, blockers: readonly RectBounds[]): number {
  const axis = bandAxis(band);
  const [lo, hi] = crossRange(band, axis);
  const spans: [number, number][] = [];
  for (const blocker of blockers) {
    if (!alongOverlap(blocker, band, axis)) continue;
    const [b0, b1] = crossRange(blocker, axis);
    const from = Math.max(lo, b0);
    const to = Math.min(hi, b1);
    if (to > from) spans.push([from, to]);
  }
  if (spans.length === 0) return hi - lo;
  spans.sort((a, b) => a[0] - b[0]);
  let widest = 0;
  let cursor = lo;
  for (const [from, to] of spans) {
    if (from > cursor) widest = Math.max(widest, from - cursor);
    cursor = Math.max(cursor, to);
  }
  widest = Math.max(widest, hi - cursor);
  return widest;
}

/** 带里还留得住人过：最大净宽 ≥ 调用方给定阈值。 */
export function passageOk(band: RectBounds, blockers: readonly RectBounds[], minWidth: number): boolean {
  return passageFree(band, blockers) >= minWidth;
}

/**
 * 一件是否算"软"（可绕行/可跨越，不计入通行净宽）。
 *
 * 用尺寸定，不用型号白名单：短边与高度都不超限的矮小件不参与通行判据。
 */
export function isSoftItem(size: readonly [number, number, number], limits: SoftItemLimits): boolean {
  const short = Math.min(size[0], size[1]);
  return short <= limits.maxShortSide && size[2] <= limits.maxHeight;
}






