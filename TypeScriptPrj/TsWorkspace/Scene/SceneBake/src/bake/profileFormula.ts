/**
 * 剖面公式（profile formula）——「控制点 + 采样」替代「逐站手写」。
 *
 * 为什么要有这一层：角色/道具的曲面件（头、四肢、桶、裙、护腕）过去在配方里写的是
 * 「每一个截面站点的每一个分量」。一个头 13 站 × 4 分量 = 52 个数字，一条胳膊 4 站 × 3
 * 分量 = 12 个数字，全是同一根曲线上的采样点。这些数字既不可读，也不能随规格变化重算
 * （改身高要重排每个站）。
 *
 * 本模块把它们压成「少量控制点 + 采样数」：
 *
 *   1) 放样剖面（sweep 沿某轴）：
 *      profile: { points: [[y, cz, rx, rz], ...], samples: 15 }
 *      → spine [[0, y, cz], ...] + radii [[rx, rz], ...]
 *  2) 回转剖面（lathe 的母线）：
 *      profile: { points: [[y, r], ...], samples: 12 }
 *      → [[r, y], ...]
 *
 * 插值用单调三次（Fritsch–Carlson）：曲线过每一点、段内不产生过冲。这一点很关键——
 * 普通 Catmull-Rom 在半径剖面上会冲出负半径，而单调插值保证「控制点怎么写，半径就怎么走」。
 *
 * 只做参数归一化，不产几何：展开后的参数与手写版逐字段同构，下游（几何工厂/缓存键/
 * 预算/门禁）完全无感。这也是这一层能作为「基础通用」能力的原因——任何 kind 都能复用。
 */

import { SceneBakeError } from "../errors.js";
import { readCurveSpec, sampleCurve } from "./curve.js";
import { type ProfileMethod, sampleProfileSpline } from "./shapeKernel.js";
import { selectAdaptive } from "./tolerance.js";

/** 一行控制点：`[t, r]` / `[t, rx, rz]` / `[t, c, rx, rz]`。 */
export type ProfileRow = readonly number[];

export interface ProfileFormula {
  /** 自变量轴（默认 y）。 */
  readonly axis: "x" | "y" | "z";
  /** 控制点，自变量必须严格递增。 */
  readonly points: readonly ProfileRow[];
  /**
   * 插值方法（默认 `monotone`）。
   *
   * - `monotone`：Fritsch–Carlson 单调三次，保形不过冲，但只到 C1——二阶导在每个站点跳，
   *   视觉上就是「颌线一节一节」（实测 9 站 7 处跳变，最坏 30 倍）。
   * - `spline`：三次样条（自然边界），C2，曲率连续，允许局部极值（肌肉/腰窝靠它表达）；
   *   数学在 C# `Plate.Shape` 里，经 WASM 调用，TypeScript 不重写。
   */
  readonly method: ProfileMethod;
  /**
   * 采样站数（含两端）。给 `maxSagitta` 时它变成**站数上限**（缺省 48）。
   */
  readonly samples: number;
  /**
   * 弦高容限（米）：按几何误差挑站位置，而不是均匀取点。
   *
   * 剖面过去只能给「几站」，站距一样，于是肘部/颈口这类高曲率段永远被削成直棱、
   * 直段又白给站。给容限后站数由曲率决定：容限 0.2 mm 的意义是「任何一段的折线偏离
   * 真实母线都不超过 0.2 mm」，与站数无关。见 `bake/tolerance.ts`。
   */
  readonly maxSagitta?: number;
  /**
   * 沿母线参数 `t` 的最大站距（t 的步长，0–1 归一化）。
   *
   * `maxSagitta` 只管「曲线别失真」，管不了「每几毫米得有一个顶点」——两者是不同的需求：
   * 一段几乎笔直的母线（弦高 ≈ 0）用 3 站就够画圆了，但**浮雕核的支撑边界**落在
   * 3 站的间距里就无处兑现，顶点直接跨过边界，正脸上留下一道硬折痕。
   *
   * 也就是说：`maxSagitta` 是**几何精度**规格，`maxSpacing` 是**采样分辨率**规格。
   * 需要做表面起伏（`relief`）的部件必须给 `maxSpacing`，值 = 最窄起伏的支撑宽度 / 3：
   * 支撑 6 mm 的起伏要求站距 ≤ 2 mm，头高 199 mm 即 `maxSpacing ≈ 0.01`。
   *
   * 与 `maxStations` 冲突时显式失败，不静默降级——交一个比规格粗的网格比报错更糟。
   */
  readonly maxSpacing?: number;
  /** 容限模式的站数上限（= `samples`）。 */
  readonly maxStations: number;
}

const AXIS_INDEX: Record<"x" | "y" | "z", 0 | 1 | 2> = { x: 0, y: 1, z: 2 };

/**
 * 母线纵向采样的上限。
 *
 * 原先是硬编码 48（与 `curve.ts` 的 `MAX_SAMPLES` 各写一份，值还不一样）。
 * 但「控制点数」和「采样数」是两件事：控制点表达**整体轮廓**（16 点够），
 * 采样数决定**浮雕核的支撑边界能不能被兑现**。compact 核在边界处 C² 连续，
 * 采样不足时顶点直接跨过边界，正脸上会留下一条条硬折痕（实测唇/鼻下/颏/颊四条）。
 * 2.5 mm 站距需要 80 站（头高 199 mm），48 站只有 4.1 mm，压不下去。
 * 放宽到 96 与 `curve.ts` 的 64 一同作为上限；三角数由门禁 `budget-triangles` 兜底。
 */
const MAX_PROFILE_SAMPLES = 96;

function invalid(key: string, message: string, detail?: Record<string, unknown>): never {
  throw new SceneBakeError("props/param-invalid", `${key}: ${message}`, detail ?? {});
}

/** 读取并校验剖面公式；不是对象形态（即手写数组形态）时返回 null，交由旧路径处理。 */
export function readProfileFormula(
  params: Readonly<Record<string, unknown>>,
  key = "profile",
): ProfileFormula | null {
  const value = params[key];
  if (value === undefined || value === null || Array.isArray(value)) return null;
  if (typeof value !== "object") invalid(key, "必须是 {points, samples} 对象或点数组");

  const record = value as Record<string, unknown>;
  const rawPoints = record["points"];
  if (!Array.isArray(rawPoints) || rawPoints.length < 2) invalid(`${key}.points`, "至少 2 个控制点");
  if (rawPoints.length > 16) invalid(`${key}.points`, `最多 16 个控制点，实际 ${rawPoints.length}`);

  const widths = new Set<number>();
  const points: ProfileRow[] = rawPoints.map((row, index) => {
    if (!Array.isArray(row) || row.length < 2 || row.length > 4) {
      invalid(`${key}.points[${index}]`, "每行必须是 [t,r] / [t,rx,rz] / [t,c,rx,rz]");
    }
    const numbers = row.map((item) => Number(item));
    if (!numbers.every((item) => Number.isFinite(item))) {
      invalid(`${key}.points[${index}]`, "分量必须是有限数字");
    }
    widths.add(numbers.length);
    return numbers as ProfileRow;
  });
  if (widths.size !== 1) invalid(`${key}.points`, "所有行必须同宽（2 / 3 / 4 列）");

  const samples = Math.round(Number(record["samples"] ?? 0));
  const sagittaRaw = record["maxSagitta"];
  let maxSagitta: number | undefined;
  if (sagittaRaw !== undefined && sagittaRaw !== null) {
    if (typeof sagittaRaw !== "number" || !Number.isFinite(sagittaRaw) || sagittaRaw <= 0 || sagittaRaw > 0.05) {
      invalid(`${key}.maxSagitta`, `必须在 (0, 0.05] 米内，实际 ${String(sagittaRaw)}`);
    }
    maxSagitta = sagittaRaw;
  }
  let stationCap = samples;
  if (maxSagitta === undefined) {
    if (!Number.isFinite(samples) || samples < 2 || samples > MAX_PROFILE_SAMPLES) {
      invalid(`${key}.samples`, `采样数必须在 [2,${MAX_PROFILE_SAMPLES}]，实际 ${String(record["samples"])}`);
    }
  } else if (record["samples"] === undefined) {
    // 容限模式：`samples` 只是上限，缺省取历史最大值，语义不丢。
    stationCap = MAX_PROFILE_SAMPLES;
  } else if (!Number.isFinite(samples) || samples < 2 || samples > MAX_PROFILE_SAMPLES) {
    invalid(`${key}.samples`, `站数上限必须在 [2,${MAX_PROFILE_SAMPLES}]，实际 ${String(record["samples"])}`);
  }

  const axisValue = record["axis"] ?? "y";
  if (axisValue !== "x" && axisValue !== "y" && axisValue !== "z") {
    invalid(`${key}.axis`, `只能是 x/y/z，实际 ${String(axisValue)}`);
  }

  const methodRaw = record["method"] ?? "monotone";
  if (methodRaw !== "monotone" && methodRaw !== "spline") {
    invalid(`${key}.method`, `只能是 monotone / spline，实际 ${String(methodRaw)}`);
  }
  const method: ProfileMethod = methodRaw;

  const spacingRaw = record["maxSpacing"];
  let maxSpacing: number | undefined;
  if (spacingRaw !== undefined && spacingRaw !== null) {
    if (typeof spacingRaw !== "number" || !Number.isFinite(spacingRaw) || spacingRaw <= 0 || spacingRaw > 0.25) {
      invalid(`${key}.maxSpacing`, `必须在 (0, 0.25] 内（母线参数的步长），实际 ${String(spacingRaw)}`);
    }
    maxSpacing = spacingRaw;
  }

  for (let index = 1; index < points.length; index++) {
    if (!(points[index]![0]! > points[index - 1]![0]!)) {
      invalid(`${key}.points[${index}].t`, "自变量必须严格递增（剖面不能回头）");
    }
  }
  return {
    axis: axisValue,
    points,
    method,
    samples: maxSagitta === undefined ? samples : stationCap,
    ...(maxSagitta === undefined ? {} : { maxSagitta }),
    ...(maxSpacing === undefined ? {} : { maxSpacing }),
    maxStations: maxSagitta === undefined ? samples : stationCap,
  };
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

/** 单调三次插值（Fritsch–Carlson）：过点、段内不过冲。 */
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

/**
 * 展开 sweep 的剖面公式 → 显式 spine + radii（与手写版同构）。
 * 4 列 `[t, c, rx, rz]` 同时给出轴线上的偏移 c（脊线在另两轴上的位置）。
 */
/**
 * 采样一份剖面对象（两种写法共用，返回同一形状）：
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

export function sampleProfileObject(
  params: Readonly<Record<string, unknown>>,
  key = "profile",
): ProfileSamples | null {
  const raw = params[key];
  if (raw === undefined || raw === null || Array.isArray(raw)) return null;
  if (typeof raw !== "object") invalid(key, "必须是 {points,...} 或 {kind:\"segments\",...} 对象");
  const record = raw as Record<string, unknown>;

  if (record["kind"] === "segments") {
    const spec = readCurveSpec(record, key);
    if (!spec || spec.kind !== "segments") invalid(key, "kind 为 segments 但段结构缺失");
    const rows = sampleCurve(spec);
    const width = rows[0]!.length;
    if (width < 2) invalid(`${key}.segments`, "段每行至少 2 列（[t,r]）");
    const axis = record["axis"] ?? "y";
    if (axis !== "x" && axis !== "y" && axis !== "z") invalid(`${key}.axis`, `只能是 x/y/z，实际 ${String(axis)}`);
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

/**
 * 展开 sweep 的剖面公式 → 显式 spine + radii（与手写版同构）。
 * 4 列 `[t, c, rx, rz]` 同时给出轴线上的偏移 c（脊线在另两轴上的位置）。
 */
export function expandSweepProfile(
  params: Readonly<Record<string, unknown>>,
): Readonly<Record<string, unknown>> {
  const sampled = sampleProfileObject(params);
  if (!sampled) return params;
  const { width } = sampled;
  if (width !== 3 && width !== 4) {
    invalid("profile", "sweep 的剖面每行必须是 [t,rx,rz] 或 [t,c,rx,rz]");
  }

  const rxValues = width === 4 ? sampled.values[1]! : sampled.values[0]!;
  const rzValues = width === 4 ? sampled.values[2]! : sampled.values[1]!;

  // 分工：`spine` 写成曲线对象时，路径由曲线层（`recipe/curveSpine.ts`）负责，
  // 这里只出**半径**。否则两层都会写 spine，谁后跑谁覆盖——那是最难查的一类形变。
  // 判据是「spine 不是数组」，与曲线层的判据一致（数组形态 = 手写点列）。
  const spineValue = params["spine"];
  const spineOwnedByCurve = spineValue !== undefined && spineValue !== null && !Array.isArray(spineValue) && typeof spineValue === "object";
  if (spineOwnedByCurve) {
    const radii: [number, number][] = rxValues.map((value, index) => {
      if (!(value > 0) || !(rzValues[index]! > 0)) {
        invalid("profile.points", `采样出非正半径（rx ${value} / rz ${rzValues[index]!}）`);
      }
      return [value, rzValues[index]!];
    });
    const { profile: _dropped, ...rest } = params as Record<string, unknown>;
    return { ...rest, radii };
  }

  const axisIndex = AXIS_INDEX[sampled.axis];
  const offsetAxis = sampled.axis === "y" ? 2 : 1;
  const spine: [number, number, number][] = [];
  const radii: [number, number][] = [];
  for (let s = 0; s < sampled.params.length; s++) {
    const point: [number, number, number] = [0, 0, 0];
    point[axisIndex] = sampled.params[s]!;
    // 另两轴：4 列时第一通道是「偏移 c」，落在与 axis 不同的第一个轴上（y 轴剖面 → z 偏移）。
    point[offsetAxis] = width === 4 ? sampled.values[0]![s]! : 0;
    const rx = rxValues[s]!;
    const rz = rzValues[s]!;
    if (!(rx > 0) || !(rz > 0)) invalid("profile.points", `采样出非正半径（rx ${rx} / rz ${rz}）`);
    spine.push(point);
    radii.push([rx, rz]);
  }
  const { profile: _dropped, ...rest } = params as Record<string, unknown>;
  return { ...rest, spine, radii };
}

/** 展开 lathe 的母线（控制点或段结构）→ 显式 `[[r, y], ...]`。 */
export function expandLatheProfile(
  params: Readonly<Record<string, unknown>>,
): Readonly<Record<string, unknown>> {
  const sampled = sampleProfileObject(params);
  if (!sampled) return params;
  if (sampled.width !== 2) {
    invalid("profile", "lathe 的母线每行必须是 [y,r]（两列）");
  }
  const profile: [number, number][] = sampled.values[0]!.map((r, index) => {
    if (!(r >= 0)) invalid("profile", `采样出负半径 ${r}`);
    return [r, sampled.params[index]!];
  });
  const { profile: _dropped, ...rest } = params as Record<string, unknown>;
  return { ...rest, profile };
}
