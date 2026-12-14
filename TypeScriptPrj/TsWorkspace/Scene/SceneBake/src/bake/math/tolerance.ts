/**
 * 容限采样（tolerance sampling）：把「给多少站」换成「允许多大误差」。
 *
 * 为什么这是曲线层的必备内核：现在三处采样（`profile` 剖面、`curve` 脊线、几何 `refine`）
 * 都是**均匀取点**——站距一样。可是曲面的观感取决于折线对曲线的逼近误差（弦高，sagitta），
 * 而弦高与曲率成正比：半径 0.09 m 的肘部，8 站时弦高 0.7 mm（正面看得见的直棱），
 * 同样 8 站放在直的一段上误差接近 0。均匀取点的结果是「该密的地方不密、该省的地方浪费」，
 * 而且「要给几站」只能靠试——这正是「曲线不好写、写出来不好看」的机制。
 *
 * 本模块只做一件事：给一条**密采样参考折线**，选出满足 `maxError` 的最少站点。
 * 判据是几何的（点到弦的距离），不是参数域的（转折角、弧长），所以对剖面、脊线、
 * 母线都成立；维度无关（2 列 / 3 列 / 4 列同一份代码）。
 *
 * 贪心推进：从锚点出发，向右尽量远地扩窗，直到窗口内参考点到「锚点—右端」弦的最大距离
 * 超过容限，就退回上一个可行点作为下一锚点。每段窗口误差 ≤ `maxError` 由构造保证，
 * 与站数无关；总站数只由「曲率 / 容限」决定——这就是「误差可写进规格」的意思。
 */

import { SceneBakeError } from "../../errors.js";

/** 选站结果：`indices` 单调递增、含首末；`worstError` 是实际达到的最差弦高（米）。 */
export interface StationSelection {
  readonly indices: number[];
  readonly worstError: number;
}

/** 点到线段距离（维度无关）。 */
function pointSegmentDistance(point: readonly number[], a: readonly number[], b: readonly number[]): number {
  const width = point.length;
  let ab = 0;
  let ap = 0;
  for (let c = 0; c < width; c++) {
    const d = b[c]! - a[c]!;
    ab += d * d;
  }
  if (!(ab > 1e-18)) {
    let sum = 0;
    for (let c = 0; c < width; c++) {
      const d = point[c]! - a[c]!;
      sum += d * d;
    }
    return Math.sqrt(sum);
  }
  for (let c = 0; c < width; c++) {
    ap += (point[c]! - a[c]!) * (b[c]! - a[c]!);
  }
  const t = Math.max(0, Math.min(1, ap / ab));
  let sum = 0;
  for (let c = 0; c < width; c++) {
    const d = point[c]! - (a[c]! + (b[c]! - a[c]!) * t);
    sum += d * d;
  }
  return Math.sqrt(sum);
}

/** 窗口 `[from, to]` 内参考点到弦的最大距离。 */
function windowError(
  reference: readonly (readonly number[])[],
  from: number,
  to: number,
): number {
  const a = reference[from]!;
  const b = reference[to]!;
  let worst = 0;
  for (let i = from + 1; i < to; i++) {
    const distance = pointSegmentDistance(reference[i]!, a, b);
    if (distance > worst) worst = distance;
  }
  return worst;
}

/** 折线 `polyline` 上所有点到折线 `selected` 的最大距离（用来复核选站结果，而不是自证）。 */
function polylineDeviation(
  selected: readonly (readonly number[])[],
  thick: readonly (readonly number[])[],
): number {
  if (selected.length < 2) return Infinity;
  let worst = 0;
  for (const point of thick) {
    let best = Infinity;
    for (let i = 0; i < selected.length - 1; i++) {
      const distance = pointSegmentDistance(point, selected[i]!, selected[i + 1]!);
      if (distance < best) best = distance;
    }
    if (best > worst) worst = best;
  }
  return worst;
}

/**
 * 选出满足弦高容限的站点。
 *
 * @param reference 密采样参考折线（≥2 行；行内分量同宽，单位米）。密度决定误差估计的精度，
 *                  但**不决定**站点分布——站点是按几何误差挑的。
 * @param maxError  弦高容限（米）。必须 > 0：0 会退化成「每个参考点都留」，那是没有容限。
 * @param maxStations 站数上限。超限显式抛 `geometry/sample-budget`，不静默降档——
 *                  「配方说 0.2 mm」与「产品是 1 mm」必须能被发现。
 * @param key       报错时的参数路径（`profile` / `curve` / …）。
 */
export function selectStations(
  reference: readonly (readonly number[])[],
  maxError: number,
  maxStations: number,
  key: string,
  pinned?: readonly number[],
): StationSelection {
  const total = reference.length;
  if (total < 2) {
    throw new SceneBakeError("props/param-invalid", `${key}.maxSagitta: 参考折线至少 2 行`, { rows: total });
  }
  if (!(maxError > 0)) {
    throw new SceneBakeError("props/param-invalid", `${key}.maxSagitta 必须 > 0，实际: ${String(maxError)}`, {
      value: maxError,
    });
  }

  // 钉住的站（段接头）必须留下：一个 90° 硬折如果允许被跳过，弦高判据会把它「抹圆」——
  // 几何上更顺，语义上把设计意图改掉了。所以窗口右端不得超过下一个钉住点。
  const pins = new Set<number>();
  for (const index of pinned ?? []) {
    if (index > 0 && index < total - 1) pins.add(index);
  }
  const pinList = [...pins].sort((a, b) => a - b);
  const nextPinAfter = (anchor: number): number => {
    for (const index of pinList) if (index > anchor) return index;
    return total - 1;
  };

  const indices: number[] = [0];
  let worstError = 0;
  let anchor = 0;
  while (anchor < total - 1) {
    // 贪心扩窗：右端上限是「下一个钉住点」，窗口内再用二分找最后一个仍满足容限的右端。
    // 单调性成立（窗口越长误差越大），所以二分是对的；参考折线本身已足够密。
    let low = anchor + 1;
    let high = Math.max(anchor + 1, nextPinAfter(anchor));
    if (windowError(reference, anchor, low) > maxError) {
      // 连相邻参考点都超差：保留这一步（否则死循环），并记账真实误差。
      worstError = Math.max(worstError, windowError(reference, anchor, low));
      indices.push(low);
      anchor = low;
      continue;
    }
    while (low < high) {
      const mid = Math.ceil((low + high) / 2);
      if (windowError(reference, anchor, mid) <= maxError) low = mid;
      else high = mid - 1;
    }
    worstError = Math.max(worstError, windowError(reference, anchor, low));
    indices.push(low);
    anchor = low;
    if (indices.length > maxStations) {
      throw new SceneBakeError(
        "geometry/sample-budget",
        `${key}.maxSagitta ${maxError} 需要超过 ${maxStations} 站；放宽容限或提高站数预算`,
        { maxError, maxStations, neededAtLeast: indices.length },
      );
    }
  }
  return { indices, worstError };
}

/** 密采样行数：容限越小越要密（误差估计上界 ≈ 参考步长）。 */
export function referenceRows(maxStations: number): number {
  return Math.max(64, Math.min(2048, maxStations * 24));
}

/**
 * 自适应判据：选站 → 量实际弦高 → 不达标就把参考折线加密重来。
 *
 * 为什么需要这一层：`selectStations` 的误差是「参考点到弦」的距离，而参考折线自己也是
 * 一条逼近曲线。参考太粗时，拣出来的站会把**参考的锯齿**当成真实曲线，容限写得再紧也
 * 落不到。加密一次行数翻倍、步长减半，锯齿以二次收敛衰减，四轮足够从 1 mm 降到微米级。
 *
 * 达不到就显式失败：容限是规格，静默交一个比规格粗的网格比失败更糟。
 */
export function selectAdaptive(
  build: (rows: number) => readonly (readonly number[])[],
  maxError: number,
  maxStations: number,
  key: string,
  startRows?: number,
  pinned?: (rows: number) => readonly number[],
): StationSelection & { rows: number } {
  let rows = startRows ?? referenceRows(maxStations);
  let last: StationSelection | undefined;
  let achieved = Infinity;
  for (let attempt = 0; attempt < 4; attempt++) {
    const reference = build(rows);
    // 钉住点是**行号**，行数一变就会漂：所以每轮按当前行数重新算，不能缓存在外面。
    const selection = selectStations(reference, maxError, maxStations, key, pinned?.(rows));
    last = selection;
    // 复核而不是自证：选站用的是 `reference`，但 `reference` 自己也是折线。
    // 拿 4 倍密的折线去量「选出来的折线」的真实偏差，超了就把参考再加密——这样容限
    // 卖出去的是几何误差，不是「相对我自己的参考点的误差」。
    const selected = selection.indices.map((index) => reference[index]!);
    achieved = polylineDeviation(selected, build(Math.min(8192, rows * 4)));
    if (achieved <= maxError) {
      return { ...selection, worstError: Math.max(selection.worstError, achieved), rows };
    }
    rows = Math.min(8192, rows * 2);
  }
  throw new SceneBakeError(
    "geometry/sample-budget",
    `${key}.maxSagitta ${maxError} 在 ${rows} 行参考下仍只能做到 ${achieved.toFixed(6)}；容限过紧或曲线存在尖点`,
    { maxError, maxStations, rows, achieved, worstError: last?.worstError },
  );
}
