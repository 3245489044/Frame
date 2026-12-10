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

/** 一行控制点：`[t, r]` / `[t, rx, rz]` / `[t, c, rx, rz]`。 */
export type ProfileRow = readonly number[];

export interface ProfileFormula {
  /** 自变量轴（默认 y）。 */
  readonly axis: "x" | "y" | "z";
  /** 控制点，自变量必须严格递增。 */
  readonly points: readonly ProfileRow[];
  /** 采样站数（含两端）。 */
  readonly samples: number;
}

const AXIS_INDEX: Record<"x" | "y" | "z", 0 | 1 | 2> = { x: 0, y: 1, z: 2 };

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
  if (!Number.isFinite(samples) || samples < 2 || samples > 48) {
    invalid(`${key}.samples`, `采样数必须在 [2,48]，实际 ${String(record["samples"])}`);
  }

  const axisValue = record["axis"] ?? "y";
  if (axisValue !== "x" && axisValue !== "y" && axisValue !== "z") {
    invalid(`${key}.axis`, `只能是 x/y/z，实际 ${String(axisValue)}`);
  }

  for (let index = 1; index < points.length; index++) {
    if (!(points[index]![0]! > points[index - 1]![0]!)) {
      invalid(`${key}.points[${index}].t`, "自变量必须严格递增（剖面不能回头）");
    }
  }
  return { axis: axisValue, points, samples };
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
export function expandSweepProfile(
  params: Readonly<Record<string, unknown>>,
): Readonly<Record<string, unknown>> {
  const formula = readProfileFormula(params);
  if (!formula) return params;
  const width = formula.points[0]!.length;
  if (width !== 3 && width !== 4) {
    invalid("profile.points", "sweep 的剖面公式每行必须是 [t,rx,rz] 或 [t,c,rx,rz]");
  }

  const ts = formula.points.map((row) => row[0]!);

  // 分工：`spine` 写成曲线对象时，路径由曲线层（`recipe/curveSpine.ts`）负责，
  // 这里只出**半径**。否则两层都会写 spine，谁后跑谁覆盖——那是最难查的一类形变。
  // 判据是「spine 不是数组」，与曲线层的判据一致（数组形态 = 手写点列）。
  const spineValue = params["spine"];
  const spineOwnedByCurve = spineValue !== undefined && spineValue !== null && !Array.isArray(spineValue) && typeof spineValue === "object";
  if (spineOwnedByCurve) {
    const rx = sampleMonotone(ts, formula.points.map((row) => (width === 4 ? row[2]! : row[1]!)), formula.samples);
    const rz = sampleMonotone(ts, formula.points.map((row) => (width === 4 ? row[3]! : row[2]!)), formula.samples);
    const radii: [number, number][] = rx.map((value, index) => {
      if (!(value > 0) || !(rz[index]! > 0)) invalid("profile.points", `采样出非正半径（rx ${value} / rz ${rz[index]!}）`);
      return [value, rz[index]!];
    });
    const { profile: _dropped, ...rest } = params as Record<string, unknown>;
    return { ...rest, radii };
  }

  const axisIndex = AXIS_INDEX[formula.axis];
  const channels: number[][] = [[], [], [], []];
  for (let c = 1; c < 4; c++) {
    const column = formula.points.map((row) => {
      if (width === 4) return row[c] ?? 0;
      return c === 1 ? 0 : row[c - 1] ?? 0;
    });
    channels[c] = sampleMonotone(ts, column, formula.samples);
  }

  const spine: [number, number, number][] = [];
  const radii: [number, number][] = [];
  for (let s = 0; s < formula.samples; s++) {
    const along = sampleMonotone(ts, ts, formula.samples)[s]!;
    const point: [number, number, number] = [0, 0, 0];
    point[axisIndex] = along;
    // 另两轴：第一通道作「偏移 c」，落在与 axis 不同的第一个轴上（y 轴剖面 → z 偏移）。
    const offsetAxis = formula.axis === "y" ? 2 : 1;
    point[offsetAxis] = channels[1]![s]!;
    spine.push(point);
    const rx = width === 4 ? channels[2]![s]! : channels[1]![s]!;
    const rz = width === 4 ? channels[3]![s]! : channels[2]![s]!;
    if (!(rx > 0) || !(rz > 0)) invalid("profile.points", `采样出非正半径（rx ${rx} / rz ${rz}）`);
    radii.push([rx, rz]);
  }
  const { profile: _dropped, ...rest } = params as Record<string, unknown>;
  return { ...rest, spine, radii };
}

/** 展开 lathe 的母线公式 → 显式 `[[r, y], ...]`。 */
export function expandLatheProfile(
  params: Readonly<Record<string, unknown>>,
): Readonly<Record<string, unknown>> {
  const formula = readProfileFormula(params);
  if (!formula) return params;
  if (formula.points[0]!.length !== 2) {
    invalid("profile.points", "lathe 的母线公式每行必须是 [y,r]");
  }
  const ts = formula.points.map((row) => row[0]!);
  const rs = formula.points.map((row) => row[1]!);
  const sampledY = sampleMonotone(ts, ts, formula.samples);
  const sampledR = sampleMonotone(ts, rs, formula.samples);
  const profile: [number, number][] = sampledR.map((r, index) => {
    if (!(r >= 0)) invalid("profile.points", `采样出负半径 ${r}`);
    return [r, sampledY[index]!];
  });
  const { profile: _dropped, ...rest } = params as Record<string, unknown>;
  return { ...rest, profile };
}
