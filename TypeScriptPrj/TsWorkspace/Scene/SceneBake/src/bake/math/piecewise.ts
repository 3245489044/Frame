/**
 * 分段线性求值（纯函数内核）。
 *
 * 收编自 `warp.ts` 的 `piecewiseLinear`。结点按自变量升序；落在区间外取端点值，
 * 不外插，避免端点放大成喇叭口。
 */

/** 结点序列：`[t, value]` 按 t 升序。 */
export type PiecewiseKnot = readonly [number, number];

/**
 * 在分段线性结点上求值。
 *
 * @param f 结点 `[t, value]`，t 递增；空序列返回 1（半径系数缺省值）。
 * @param t 自变量。
 */
export function piecewiseLinear(f: readonly PiecewiseKnot[], t: number): number {
  if (f.length === 0) return 1;
  const first = f[0]!;
  if (t <= first[0]) return first[1];
  for (let i = 1; i < f.length; i++) {
    const previous = f[i - 1]!;
    const current = f[i]!;
    if (t <= current[0]) {
      const span = current[0] - previous[0];
      if (span <= 0) return current[1];
      const u = (t - previous[0]) / span;
      return previous[1] + (current[1] - previous[1]) * u;
    }
  }
  return f[f.length - 1]![1];
}
