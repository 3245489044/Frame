/**
 * 结点序列求值：均匀 Catmull-Rom，端点夹紧。
 *
 * 这是「一条随高度变化的系数曲线」（超椭圆指数、谐波幅度、任意修饰量）在框架侧的**唯一归属**。
 * 以前它只存在于产品生成器里（`tools/gen_char_deepseek.mjs` 的 `catmullEval`，注释还指向一个
 * 并不存在的 `coefficientSeries`），于是同一个造型在生成器与烘焙器两边各算一遍，只能靠哈希
 * 比对发现漂移。
 *
 * 语义（与生成器逐字一致，改这里等于改产品造型，注意回归）：
 * - 结点按 t 升序；t 落在两端外时取端点值（不外推）；
 * - 每段用 p1/p2 两侧相邻点做 Catmull-Rom，段内参数按本段 t 区间归一化；
 * - 只有一个结点时是常函数。
 */

export type KnotSeries = readonly (readonly [number, number])[];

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