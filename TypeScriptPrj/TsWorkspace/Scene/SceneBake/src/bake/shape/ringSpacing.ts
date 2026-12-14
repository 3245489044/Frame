/**
 * 环向取点 LUT（弧长均分 / 弦长均分）。
 *
 * 收编自 `geometry.ts` 的 `buildArcAngleLut` / `buildChordAngleLut`。
 * 参数角等分只对圆才等距：超椭圆拐角密平边疏、椭圆只要 `rx ≠ ry` 也不等。
 * 两种档位共用同一份径向回调 `radial(angle, out)`，`sweep` / `lathe` / `panel` 共用。
 */

/**
 * 弧长均分表：把「一圈/一段弧上的 `segments+1` 个取点位置」从**参数角**换成**等弧长**。
 *
 * 做法：沿 `[startRad, startRad+spanRad]` 密采样（默认 `max(128, min(1024, segments*8))` 段）
 * 累计弧长，再把第 `sample/segments` 段的目标弧长反查回角度（段内线性插值）。
 *
 * `radial(angle, out)` 给出该角度上的径向向量（长度即半径，写进 `out` 的三分量）；
 * 闭合环传 `0 → 2π`，开弧传实际角度区间 —— 两者用同一份数学。
 */
export function buildArcAngleLut(
  radial: (angle: number, out: number[]) => void,
  segments: number,
  startRad: number,
  spanRad: number,
  density?: number,
): number[] {
  const steps = Math.max(16, Math.round(density ?? Math.max(128, Math.min(1024, segments * 8))));
  const cumulative: number[] = [0];
  const current: number[] = [0, 0, 0];
  const previous: number[] = [0, 0, 0];
  radial(startRad, previous);
  for (let k = 1; k <= steps; k++) {
    radial(startRad + (spanRad * k) / steps, current);
    cumulative.push(
      cumulative[k - 1]! +
        Math.hypot(current[0]! - previous[0]!, current[1]! - previous[1]!, current[2]! - previous[2]!),
    );
    previous[0] = current[0]!;
    previous[1] = current[1]!;
    previous[2] = current[2]!;
  }
  const total = cumulative[steps]!;
  const lut: number[] = [];
  let cursor = 0;
  for (let sample = 0; sample <= segments; sample++) {
    if (!(total > 1e-12)) {
      lut.push(startRad + (spanRad * sample) / segments);
      continue;
    }
    const target = (sample / segments) * total;
    while (cursor < steps - 1 && cumulative[cursor + 1]! < target) cursor++;
    const before = cumulative[cursor]!;
    const after = cumulative[cursor + 1]!;
    const fraction = after - before > 1e-12 ? (target - before) / (after - before) : 0;
    lut.push(startRad + (spanRad * (cursor + fraction)) / steps);
  }
  return lut;
}

/**
 * 弦长均分表：把取点从「等弧长」推到「等弦长」。
 *
 * 弧长均分保证的是**曲线上**的间隔相等；顶点之间连的却是**弦**。曲率大的地方弦总是短于弧
 * （褶峰、超椭圆拐角），于是弧长均分之后四边形仍有宽窄差。
 *
 * 做法：目标弦长 `L` 未知，先按「`L` 越大终点角越大」对它做割线搜索。给定 `L`，从起点
 * 逐点解 `|P(t) − P(t_prev)| = L`：先以名义步长 `跨度/segments` 找到第一个越过 `L` 的窗口，
 * 再在该窗口内二分（窗口不跨周期，弦长可视为单调，避免全局二分的多解陷阱）。
 *
 * 首末点与弧长模式**完全相同**（`lut[0] = start`、`lut[segments] = start+span`），
 * 所以闭合环接缝不会裂、开壳两条边界边不动——变的只是中间点的分布。
 */
export function buildChordAngleLut(
  radial: (angle: number, out: number[]) => void,
  segments: number,
  startRad: number,
  spanRad: number,
): number[] {
  const limit = startRad + spanRad;
  const scratch: number[] = [0, 0, 0];
  const pointAt = (angle: number): number[] => {
    radial(angle, scratch);
    return [scratch[0]!, scratch[1]!, scratch[2]!];
  };
  const distance = (a: readonly number[], b: readonly number[]): number =>
    Math.hypot(a[0]! - b[0]!, a[1]! - b[1]!, a[2]! - b[2]!);

  // 名义步长与周长：前者做「第一个越界窗口」的搜索步，后者给目标弦长的搜索区间定上界。
  const step = Math.abs(spanRad) / Math.max(1, segments);
  const probe = Math.max(64, Math.min(2048, segments * 8));
  let perimeter = 0;
  let previous = pointAt(startRad);
  for (let k = 1; k <= probe; k++) {
    const current = pointAt(startRad + (spanRad * k) / probe);
    perimeter += distance(current, previous);
    previous = current;
  }
  if (!(perimeter > 1e-9)) return new Array<number>(segments + 1).fill(0).map((_, j) => startRad + (spanRad * j) / segments);

  /** 按目标弦长铺一圈，返回铺完后的角度序列；铺不下（剩下的弦都不够长）返回 null。 */
  const lay = (target: number): number[] | null => {
    const angles: number[] = [startRad];
    let cursor = startRad;
    let anchor = pointAt(startRad);
    for (let j = 1; j <= segments; j++) {
      let lo = cursor;
      let hi = Math.min(limit, cursor + step);
      let scans = 0;
      while (distance(pointAt(hi), anchor) < target) {
        if (hi >= limit - 1e-12) return null;
        lo = hi;
        hi = Math.min(limit, hi + step);
        if (++scans > segments + 8) return null;
      }
      for (let iteration = 0; iteration < 40; iteration++) {
        const mid = 0.5 * (lo + hi);
        if (distance(pointAt(mid), anchor) < target) lo = mid;
        else hi = mid;
      }
      cursor = hi;
      anchor = pointAt(cursor);
      angles.push(cursor);
    }
    return angles;
  };

  // 目标弦长二分：`lay(L)` 的终点角随 L 单调增，找到「终点正好落在 limit」的那一档。
  let low = 0;
  let high = perimeter;
  let best: number[] | null = null;
  for (let iteration = 0; iteration < 40; iteration++) {
    const mid = 0.5 * (low + high);
    const laid = lay(mid);
    if (laid === null) {
      high = mid; // 弦太长，铺不到终点
      continue;
    }
    best = laid;
    if (laid[segments]! > limit - 1e-12) high = mid;
    else low = mid;
  }
  const angles = best ?? lay(perimeter / Math.max(1, segments)) ?? new Array<number>(segments + 1).fill(0).map((_, j) => startRad + (spanRad * j) / segments);
  // 首末点钉回参数端点：闭合环的接缝与开壳的边界边都依赖这一条。
  angles[0] = startRad;
  angles[segments] = limit;
  return angles;
}
