/**
 * 一维 / 多维样条内核（纯函数）。
 *
 * 收敛目标：此前 Catmull-Rom（geometry 系数曲线）、弦长参数 CR / B 样条（curve）、
 * Hermite / 切线限制（paramGrid）、节点折线（coefficient）各写一份。这里按插值类型分函数
 * 收编，各调用点只消费内核，不再自带样条公式。
 */

/** 结点序列：`[t, value]` 按 t 升序。 */
export type KnotSeries = readonly (readonly [number, number])[];

/**
 * 结点折线段内 Catmull-Rom 求值（端点夹紧、不外推）。
 *
 * 语义（与历史生成器逐字一致，改动会影响产品造型，注意回归）：
 * - 结点按 t 升序；t 落在两端外时取端点值；
 * - 每段用 p1/p2 两侧相邻点做 Catmull-Rom，段内参数按本段 t 区间归一化；
 * - 只有一个结点时是常函数。
 */
export function evalKnotSeries(knots: KnotSeries, t: number): number {
  if (knots.length === 0) return 0;
  if (knots.length === 1) return knots[0]![1]!;
  if (t <= knots[0]![0]!) return knots[0]![1]!;
  const last = knots[knots.length - 1]!;
  if (t >= last[0]!) return last[1]!;
  let seg = 0;
  while (seg < knots.length - 2 && t > knots[seg + 1]![0]!) seg++;
  const at = (index: number): readonly [number, number] =>
    knots[Math.max(0, Math.min(knots.length - 1, index))]!;
  const p0 = at(seg - 1);
  const p1 = knots[seg]!;
  const p2 = knots[seg + 1]!;
  const p3 = at(seg + 2);
  const h = p2[0]! - p1[0]!;
  const u = h === 0 ? 0 : (t - p1[0]!) / h;
  const u2 = u * u;
  const u3 = u2 * u;
  return (
    0.5 *
      (2 * p1[1]! +
        (-p0[1]! + p2[1]!) * u +
        (2 * p0[1]! - 5 * p1[1]! + 4 * p2[1]! - p3[1]!) * u2 +
        (-p0[1]! + 3 * p1[1]! - 3 * p2[1]! + p3[1]!) * u3)
  );
}

/**
 * 均匀参数 Catmull-Rom 单段插值（逐维）。
 * 供 geometry 系数曲线重采样等场景使用；端点相邻点由调用方夹紧复制。
 */
export function catmullRomSegment(p0: number[], p1: number[], p2: number[], p3: number[], t: number): number[] {
  const t2 = t * t;
  const t3 = t2 * t;
  const out: number[] = [];
  for (let i = 0; i < p1.length; i++) {
    out.push(
      0.5 *
        (2 * p1[i] +
          (-p0[i] + p2[i]) * t +
          (2 * p0[i] - 5 * p1[i] + 4 * p2[i] - p3[i]) * t2 +
          (-p0[i] + 3 * p1[i] - 3 * p2[i] + p3[i]) * t3),
    );
  }
  return out;
}

/** Hermite 基插值（一维，h 为段长，s∈[0,1] 为段内参数）。 */
export function hermite(p0: number, p1: number, m0: number, m1: number, h: number, s: number): number {
  const s2 = s * s;
  const s3 = s2 * s;
  return (
    (2 * s3 - 3 * s2 + 1) * p0 +
    (s3 - 2 * s2 + s) * h * m0 +
    (-2 * s3 + 3 * s2) * p1 +
    (s3 - s2) * h * m1
  );
}

/**
 * 切线限制（Fritsch–Butland 型）：极值点（两侧差分异号）切线归零；
 * 同号则不超过两侧较小斜率的 3 倍，避免过冲振荡。
 */
export function limitTangent(dPrev: number, dNext: number): number {
  if (dPrev * dNext <= 0) return 0;
  const avg = (dPrev + dNext) / 2;
  const bound = 3 * Math.min(Math.abs(dPrev), Math.abs(dNext));
  return Math.sign(avg) * Math.min(Math.abs(avg), bound);
}
