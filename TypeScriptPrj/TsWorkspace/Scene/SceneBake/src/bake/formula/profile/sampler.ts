/**
 * 剖面公式采样（sampler 层）：控制点 → 采样站表。
 *
 * 职责边界：本模块只做参数域采样与选站，不碰 BufferGeometry、不读原始配方。
 * 均匀路径逐位沿用历史行为；容限路径先密采样成参考折线，再按弦高挑站；
 * `maxSpacing` 只做补站，不挪动已选站位置。
 */

import { SceneBakeError } from "../../../errors.js";
import { readCurveSpec, sampleCurve } from "../../curve.js";
import { sampleProfileSpline } from "../../shapeKernel.js";
import { selectAdaptive } from "../../math/tolerance.js";
import { sampleMonotone } from "../../math/interpolation.js";
import { readProfileFormula, type ProfileFormula, type ProfileRow } from "./schema.js";

/** 采样一份剖面对象（两种写法共用，返回同一形状）：
 * - 控制点写法 `{points, samples, maxSagitta?}`：单调三次插值；
 * - 段写法 `{kind:"segments", start, segments, samples, maxSagitta?}`：解析直线/圆弧/三次段。
 *
 * 为什么要并存：单调插值**处处光滑**，画不出「直壁 + 圆角 + 平顶」这种硬表面母线——直壁
 * 会被插成微鼓，圆角会被并进过渡。段写法则把直段写成直的、把圆角写成真圆弧，切线精确，
 * 站数还更少。两者下游完全同构，所以几何工厂/预算/门禁无感。
 */
export interface ProfileSamples {
  readonly axis: "x" | "y" | "z";
  readonly width: number;
  readonly params: number[];
  readonly values: number[][];
}

/**
 * 在已挑好的站之间补站，使相邻站的参数差 ≤ `spacing`。
 *
 * 为什么不并进 `selectAdaptive`：弦高和站距是两个独立的规格，混进一个判据里会让
 * 「容限达标但站太稀」和「站够密但曲线失真」这两种失败无法区分。这里只做补站，
 * 不挪动已选站的位置——补站落在参考折线的整行号上，所以补出来的点仍精确在母线上。
 */
function refineBySpacing(
  indices: readonly number[],
  reference: readonly (readonly number[])[],
  spacing: number,
  maxStations: number,
): number[] {
  const out: number[] = [indices[0]!];
  for (let i = 1; i < indices.length; i++) {
    const a = indices[i - 1]!;
    const b = indices[i]!;
    const span = Math.abs(reference[b]![0]! - reference[a]![0]!);
    const pieces = Math.max(1, Math.ceil(span / spacing - 1e-9));
    for (let k = 1; k < pieces; k++) {
      const at = Math.round(a + ((b - a) * k) / pieces);
      if (out[out.length - 1] !== at) out.push(at);
    }
    if (out[out.length - 1] !== b) out.push(b);
  }
  if (out.length > maxStations) {
    throw new SceneBakeError(
      "geometry/sample-budget",
      `profile.maxSpacing ${spacing} 需要 ${out.length} 站，超过站数上限 ${maxStations}；放稀 maxSpacing 或提高 samples`,
      { maxSpacing: spacing, needed: out.length, maxStations },
    );
  }
  return out;
}

/**
 * 按 `samples`（均匀）或 `maxSagitta`（容限）采样整条剖面：返回自变量与各通道的值。
 *
 * 两条路径共用同一个「参数 → 通道值」的插值（单调三次），差别只在**取哪些参数**：
 * 均匀路径逐位沿用历史行为；容限路径先密采样成参考折线，再按弦高挑站。
 */
function sampleFormula(formula: ProfileFormula): { params: number[]; values: number[][] } {
  const ts = formula.points.map((row) => row[0]!);
  const width = formula.points[0]!.length;
  const channels: number[][] = [];
  for (let c = 1; c < width; c++) channels.push(formula.points.map((row) => row[c]!));

  // 参数轴永远是线性的（控制点自带 t），所以它只走单调插值——两种方法在参数上逐位相同，
  // 差异只出现在通道值上。这样切换 method 不会挪动站位置，只会改变曲率分布。
  const interpolate = (channel: readonly number[], count: number): number[] =>
    formula.method === "spline"
      ? sampleProfileSpline(ts, channel, count)
      : sampleMonotone(ts, channel, count);

  if (formula.maxSagitta === undefined) {
    return {
      params: sampleMonotone(ts, ts, formula.samples),
      values: channels.map((channel) => interpolate(channel, formula.samples)),
    };
  }

  const build = (rows: number): number[][] => {
    const params = sampleMonotone(ts, ts, rows);
    const values = channels.map((channel) => interpolate(channel, rows));
    // 误差判据用**全部通道**（含自变量）：半径与轴向偏移同时偏差才算偏离母线。
    return params.map((param, index) => [param, ...values.map((channel) => channel[index]!)]);
  };
  const selection = selectAdaptive(build, formula.maxSagitta, formula.maxStations, "profile");
  const reference = build(selection.rows);
  const indices =
    formula.maxSpacing === undefined
      ? selection.indices
      : refineBySpacing(selection.indices, reference, formula.maxSpacing, formula.maxStations);
  return {
    params: indices.map((index) => reference[index]![0]!),
    values: channels.map((_channel, c) => indices.map((index) => reference[index]![c + 1]!)),
  };
}

/** 段写法行宽断言（供 sweep/lathe 展开复用）。 */
function invalidProfile(key: string, message: string, detail?: Record<string, unknown>): never {
  throw new SceneBakeError("props/param-invalid", `${key}: ${message}`, detail ?? {});
}

/**
 * 采样一份剖面对象（控制点写法 / 段写法共用）。
 * 返回 null 表示不是对象形态（手写数组），交由旧路径处理。
 */
export function sampleProfileObject(
  params: Readonly<Record<string, unknown>>,
  key = "profile",
): ProfileSamples | null {
  const raw = params[key];
  if (raw === undefined || raw === null || Array.isArray(raw)) return null;
  if (typeof raw !== "object") invalidProfile(key, "必须是 {points,...} 或 {kind:\"segments\",...} 对象");
  const record = raw as Record<string, unknown>;

  if (record["kind"] === "segments") {
    const spec = readCurveSpec(record, key);
    if (!spec || spec.kind !== "segments") invalidProfile(key, "kind 为 segments 但段结构缺失");
    const rows = sampleCurve(spec);
    const width = rows[0]!.length;
    if (width < 2) invalidProfile(`${key}.segments`, "段每行至少 2 列（[t,r]）");
    const axis = record["axis"] ?? "y";
    if (axis !== "x" && axis !== "y" && axis !== "z") invalidProfile(`${key}.axis`, `只能是 x/y/z，实际 ${String(axis)}`);
    return {
      axis,
      width,
      params: rows.map((row) => row[0]!),
      values: Array.from({ length: width - 1 }, (_unused, c) => rows.map((row) => row[c + 1]!)),
    };
  }

  const formula = readProfileFormula(params, key);
  if (!formula) return null;
  const sampled = sampleFormula(formula);
  return { axis: formula.axis, width: formula.points[0]!.length, ...sampled };
}

export type { ProfileRow };
