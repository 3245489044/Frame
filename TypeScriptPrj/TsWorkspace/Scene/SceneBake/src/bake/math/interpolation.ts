/**
 * 单调三次插值（PCHIP，Fritsch–Carlson）——纯函数内核。
 *
 * 收编自 `profileFormula.ts` 的 `sampleMonotone`。曲线过每一个控制点、段内不产生
 * 过冲：普通 Catmull-Rom 在半径剖面上会冲出负半径，单调插值保证「控制点怎么写，
 * 半径就怎么走」。
 *
 * 本文件不依赖 three、不抛业务错误码；输入控制点序列须由调用方校验为严格递增。
 */

/**
 * 在控制点上按 `samples` 个均匀位置采样一条一维曲线。
 *
 * @param ts 控制点自变量，严格递增。
 * @param values 与 `ts` 等长的因变量。
 * @param samples 采样站数（含两端）。
 */
export function sampleMonotone(
  ts: readonly number[],
  values: readonly number[],
  samples: number,
): number[] {
  const n = ts.length;
  if (n === 1) return Array.from({ length: samples }, () => values[0]!);

  const deltas: number[] = [];
  const slopes: number[] = [];
  for (let i = 0; i < n - 1; i++) {
    const h = ts[i + 1]! - ts[i]!;
    deltas.push((values[i + 1]! - values[i]!) / h);
  }
  slopes.push(deltas[0]!);
  for (let i = 1; i < n - 1; i++) {
    const a = deltas[i - 1]!;
    const b = deltas[i]!;
    slopes.push(a * b <= 0 ? 0 : (2 * a * b) / (a + b));
  }
  slopes.push(deltas[n - 2]!);

  // 限幅：保证每段是单调的（否则控制点写得再温和也会冲出鼓包）。
  for (let i = 0; i < n - 1; i++) {
    if (deltas[i] === 0) {
      slopes[i] = 0;
      slopes[i + 1] = 0;
      continue;
    }
    const alpha = slopes[i]! / deltas[i]!;
    const beta = slopes[i + 1]! / deltas[i]!;
    const square = alpha * alpha + beta * beta;
    if (square > 9) {
      const tau = 3 / Math.sqrt(square);
      slopes[i] = tau * alpha * deltas[i]!;
      slopes[i + 1] = tau * beta * deltas[i]!;
    }
  }

  const t0 = ts[0]!;
  const t1 = ts[n - 1]!;
  const out: number[] = [];
  for (let s = 0; s < samples; s++) {
    const t = samples === 1 ? t0 : t0 + ((t1 - t0) * s) / (samples - 1);
    let seg = 0;
    while (seg < n - 2 && t > ts[seg + 1]!) seg++;
    const h = ts[seg + 1]! - ts[seg]!;
    const u = h === 0 ? 0 : (t - ts[seg]!) / h;
    const u2 = u * u;
    const u3 = u2 * u;
    const h00 = 2 * u3 - 3 * u2 + 1;
    const h10 = u3 - 2 * u2 + u;
    const h01 = -2 * u3 + 3 * u2;
    const h11 = u3 - u2;
    out.push(
      h00 * values[seg]! + h10 * h * slopes[seg]! + h01 * values[seg + 1]! + h11 * h * slopes[seg + 1]!,
    );
  }
  return out;
}
