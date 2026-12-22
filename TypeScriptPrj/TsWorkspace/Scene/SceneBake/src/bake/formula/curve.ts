/**
 * 曲线层（curve）：把「控制点 + 采样」从 1D 剖面推广到**任意维空间曲线**。
 *
 * 为什么要有这一层：剖面公式层只能沿一个轴做「一站一数字」的插值，够画半径剖面，
 * 不够画脊线——脊线是 (x, y, z) 三个通道随**弧长**走，而参数在轴上的均匀采样会让弯折处
 * 站点堆积、直段站点稀疏。角色/生物件的形状差异（下颌线、腰胯线、胸廓前缘）本质都是
 * 空间曲线的差异，如果每条曲线都得在配方里手抄一串点，就永远只能做「轴对齐椭圆扫掠」。
 *
 * 三种插值各有分工：
 * - `monotone`：单调三次（Fritsch–Carlson，内核在 `math/interpolation.ts`）。过点、不过冲，
 *   适合**半径/厚度**这类「不许冲负、不许鼓包」的量。
 * - `catmull`：弦长参数化的 Catmull–Rom（Hermite 形式）。过点、切线连续，适合**脊线**
 *   这种「必须穿过给定控制点」的走向。
 * - `bspline`：三次均匀 B 样条（端点钳制）。**不过控制点**，只被控制多边形吸引，适合
 *   「给几个大致方位，要一条光滑曲线」的有机形体（脸颊、肩背过渡）。
 *
 * 弧长等距（`arcLength`）：先在弦长参数上密采样，累计弧长后按等距重采样。脊线用它可以
 * 保证站点沿曲线均匀分布，扫掠出来的截面间距才稳定（否则弯折处截面挤成一坨）。
 *
 * 纯函数，不读时间/随机/环境：同一份 spec 在任何机器上采出同一串数字。
 */

import { SceneBakeError } from "../../errors.js";
import { sampleMonotone } from "../math/interpolation.js";
import { resampleByArcLength, cumulativeLength } from "../math/polyline.js";
import { sampleSegmented, readSegmentedSpec, type SegmentSpec } from "./segments.js";
import { selectAdaptive } from "../math/tolerance.js";

export type CurveKind = "monotone" | "catmull" | "bspline" | "segments";
/** 控制点结点参数化：均匀 / 弦长 / 向心（Barry–Goldman：t_i = t_{i−1} + |Δp|^0.5）。 */
export type CurveParameter = "uniform" | "chord" | "centripetal";

export interface CurveSpec {
  readonly kind: CurveKind;
  /** 控制点结点参数化；缺省 catmull/monotone = chord（历史口径），bspline 不使用。 */
  readonly parameter?: CurveParameter;
  /** 控制点（`kind: "segments"` 时为空：形状由 `start` + `segments` 决定）。 */
  readonly points: readonly (readonly number[])[];
  /** 解析原语段的起点（仅 `kind: "segments"`）。 */
  readonly start?: readonly number[];
  /** 解析原语段列表（仅 `kind: "segments"`）。 */
  readonly segments?: readonly SegmentSpec[];
  /** 站点数（含两端）。给 `maxSagitta` 时它是**站数上限**。 */
  readonly samples: number;
  readonly arcLength: boolean;
  /**
   * 弦高容限（米）：按几何误差挑站位置。
   *
   * 与 `profile.maxSagitta` 同一套内核（`bake/tolerance.ts`）：脊线弯的地方站密、直的地方站省，
   * 于是「每段偏离真实曲线 ≤ 容限」可以写进规格，而不是靠 `samples` 试。
   */
  readonly maxSagitta?: number;
  /**
   * 接头连续性要求（仅 `kind: "segments"`）：`G1` = 切向连续，`G2` = 再加曲率连续。
   *
   * 不写就**只记录不判**——直角、硬折是合法造型（发梢、装甲棱线），门禁不替设计师拍板；
   * 写了就按指标卡死，把「腋下那道折」变成一条能验收的规格。
   */
  readonly continuity?: "G1" | "G2";
}

const KINDS: readonly CurveKind[] = ["monotone", "catmull", "bspline", "segments"];
const MAX_POINTS = 32;
const MAX_SAMPLES = 64;

function invalid(key: string, message: string, detail?: Record<string, unknown>): never {
  throw new SceneBakeError("curve/param-invalid", `${key}: ${message}`, detail ?? {});
}

/**
 * 读曲线 spec。
 *
 * 只有「对象形态」才走这一层：数组形态是历史手写点列，原样透传给既有通路，
 * 这样曲线层是纯增量能力，不会改写任何既有配方的语义。
 */
export function readCurveSpec(value: unknown, key = "curve"): CurveSpec | null {
  if (value === undefined || value === null || Array.isArray(value)) return null;
  if (typeof value !== "object") invalid(key, "必须是 {points, samples} 对象或点数组");

  const record = value as Record<string, unknown>;
  // `kind` 先读：`segments` 没有控制点，形状由 `start` + `segments` 决定，不能先按 points 校验。
  const kindValue = record["kind"] ?? "monotone";
  if (typeof kindValue !== "string" || !KINDS.includes(kindValue as CurveKind)) {
    invalid(`${key}.kind`, `只能是 ${KINDS.join(" / ")}，实际 ${String(kindValue)}`);
  }
  const segmentsSpec = kindValue === "segments" ? readSegmentedSpec(record, key) : null;

  const rawPoints = record["points"];
  const points: number[][] = [];
  if (segmentsSpec === null) {
    if (!Array.isArray(rawPoints) || rawPoints.length < 2) invalid(`${key}.points`, "至少 2 个控制点");
    if (rawPoints.length > MAX_POINTS) invalid(`${key}.points`, `最多 ${MAX_POINTS} 个控制点，实际 ${rawPoints.length}`);

    const widths = new Set<number>();
    for (const [index, row] of rawPoints.entries()) {
      if (!Array.isArray(row) || row.length < 2 || row.length > 3) {
        invalid(`${key}.points[${index}]`, "每行必须是 2 或 3 个分量");
      }
      const numbers = row.map((item) => Number(item));
      if (!numbers.every((item) => Number.isFinite(item))) {
        invalid(`${key}.points[${index}]`, "分量必须是有限数字");
      }
      widths.add(numbers.length);
      points.push(numbers);
    }
    if (widths.size !== 1) invalid(`${key}.points`, "所有行必须同宽（2 或 3 列）");
  }

  const samples = Math.round(Number(record["samples"] ?? 0));
  const sagittaRaw = record["maxSagitta"];
  let maxSagitta: number | undefined;
  if (sagittaRaw !== undefined && sagittaRaw !== null) {
    if (typeof sagittaRaw !== "number" || !Number.isFinite(sagittaRaw) || sagittaRaw <= 0 || sagittaRaw > 0.05) {
      invalid(`${key}.maxSagitta`, `必须在 (0, 0.05] 米内，实际 ${String(sagittaRaw)}`);
    }
    maxSagitta = sagittaRaw;
  }
  if (maxSagitta === undefined) {
    if (!Number.isFinite(samples) || samples < 2 || samples > MAX_SAMPLES) {
      invalid(`${key}.samples`, `采样数必须在 [2,${MAX_SAMPLES}]，实际 ${String(record["samples"])}`);
    }
  } else if (record["samples"] !== undefined && (!Number.isFinite(samples) || samples < 2 || samples > MAX_SAMPLES)) {
    invalid(`${key}.samples`, `站数上限必须在 [2,${MAX_SAMPLES}]，实际 ${String(record["samples"])}`);
  }

  const arcValue = record["arcLength"] ?? false;
  if (typeof arcValue !== "boolean") invalid(`${key}.arcLength`, "必须是布尔值");

  let parameter: CurveParameter | undefined;
  const parameterRaw = record["parameter"];
  if (parameterRaw !== undefined && parameterRaw !== null) {
    if (parameterRaw !== "uniform" && parameterRaw !== "chord" && parameterRaw !== "centripetal") {
      invalid(`${key}.parameter`, `只能是 uniform / chord / centripetal，实际 ${String(parameterRaw)}`);
    }
    parameter = parameterRaw;
  }

  return {
    kind: kindValue as CurveKind,
    ...(parameter === undefined ? {} : { parameter }),
    points,
    ...(segmentsSpec === null ? {} : { start: segmentsSpec.start, segments: segmentsSpec.segments }),
    samples: maxSagitta === undefined ? samples : Math.max(2, Math.round(samples || MAX_SAMPLES)),
    arcLength: arcValue,
    ...(maxSagitta === undefined ? {} : { maxSagitta }),
    ...(segmentsSpec?.continuity === undefined ? {} : { continuity: segmentsSpec.continuity }),
  };
}

/** 弦长参数：累计相邻控制点距离（所有通道一起算）。重复点会退化成零长段，直接报错。 */
function chordParameters(points: readonly (readonly number[])[]): number[] {
  const { lengths, segments } = cumulativeLength(points);
  for (let i = 0; i < segments.length; i++) {
    if (!(segments[i]! > 1e-9)) {
      throw new SceneBakeError("curve/points-degenerate", `第 ${i} 与第 ${i + 1} 个控制点重合，弦长参数无法定义`, {
        index: i + 1,
        point: points[i + 1],
      });
    }
  }
  return lengths;
}

/** 向心参数：累计相邻控制点距离的平方根（Barry–Goldman），避免不等距控制点过冲 / 打结。 */
function centripetalParameters(points: readonly (readonly number[])[]): number[] {
  const out = [0];
  for (let i = 1; i < points.length; i++) {
    let d2 = 0;
    const a = points[i - 1]!;
    const b = points[i]!;
    for (let c = 0; c < a.length; c++) {
      const delta = b[c]! - a[c]!;
      d2 += delta * delta;
    }
    const step = Math.sqrt(Math.sqrt(d2));
    if (!(step > 1e-9)) {
      throw new SceneBakeError("curve/points-degenerate", `第 ${i - 1} 与第 ${i} 个控制点重合，向心参数无法定义`, {
        index: i,
        point: b,
      });
    }
    out.push(out[out.length - 1]! + step);
  }
  return out;
}

/** 均匀参数：结点间距恒为 1。 */
function uniformParameters(count: number): number[] {
  return Array.from({ length: count }, (_unused, i) => i);
}

function knotParameters(points: readonly (readonly number[])[], parameter: CurveParameter): number[] {
  if (parameter === "uniform") return uniformParameters(points.length);
  if (parameter === "centripetal") return centripetalParameters(points);
  return chordParameters(points);
}

/** 弦长参数化的 Catmull–Rom（Hermite 形式）：过点、切线连续。 */
function sampleCatmull(points: readonly (readonly number[])[], ks: readonly number[], samples: number): number[][] {
  const n = points.length;
  const width = points[0]!.length;
  const total = ks[n - 1]!;
  const slopes: number[][] = [];
  for (let i = 0; i < n; i++) {
    const row: number[] = [];
    for (let c = 0; c < width; c++) {
      const before = i === 0 ? points[0]![c]! : points[i - 1]![c]!;
      const after = i === n - 1 ? points[n - 1]![c]! : points[i + 1]![c]!;
      const spanBefore = i === 0 ? 0 : ks[i]! - ks[i - 1]!;
      const spanAfter = i === n - 1 ? 0 : ks[i + 1]! - ks[i]!;
      // 端点用单侧差分（端点切线取首/末段斜率），内点用相邻两段差分。
      if (i === 0) row.push((points[1]![c]! - points[0]![c]!) / (ks[1]! - ks[0]!));
      else if (i === n - 1) row.push((points[n - 1]![c]! - points[n - 2]![c]!) / (ks[n - 1]! - ks[n - 2]!));
      else row.push((after - before) / (spanBefore + spanAfter));
    }
    slopes.push(row);
  }

  const out: number[][] = [];
  for (let s = 0; s < samples; s++) {
    const t = samples === 1 ? 0 : (total * s) / (samples - 1);
    let seg = 0;
    while (seg < n - 2 && t > ks[seg + 1]!) seg++;
    const h = ks[seg + 1]! - ks[seg]!;
    const u = h === 0 ? 0 : (t - ks[seg]!) / h;
    const u2 = u * u;
    const u3 = u2 * u;
    const h00 = 2 * u3 - 3 * u2 + 1;
    const h10 = u3 - 2 * u2 + u;
    const h01 = -2 * u3 + 3 * u2;
    const h11 = u3 - u2;
    const row: number[] = [];
    for (let c = 0; c < width; c++) {
      row.push(
        h00 * points[seg]![c]! +
          h10 * h * slopes[seg]![c]! +
          h01 * points[seg + 1]![c]! +
          h11 * h * slopes[seg + 1]![c]!,
      );
    }
    out.push(row);
  }
  return out;
}

/** 端点钳制的三次 B 样条：不过控制点，二阶连续。 */
function sampleBspline(points: readonly (readonly number[])[], samples: number): number[][] {
  const n = points.length;
  const width = points[0]!.length;
  const degree = 3;
  // 控制点不足 4 个时降阶：B 样条的连续性没有意义，直接退化成折线采样。
  if (n <= degree) {
    return sampleCatmull(points, chordParameters(points), samples);
  }
  const knots: number[] = [];
  for (let i = 0; i < n + degree + 1; i++) {
    if (i <= degree) knots.push(0);
    else if (i >= n) knots.push(n - degree);
    else knots.push(i - degree);
  }
  const out: number[][] = [];
  for (let s = 0; s < samples; s++) {
    const u = samples === 1 ? 0 : ((n - degree) * s) / (samples - 1);
    // de Boor：找 span 后做 degree 次递推。
    let span = degree;
    for (let k = degree; k < n; k++) {
      if (u >= knots[k]! && u <= knots[k + 1]!) {
        span = k;
        if (u < knots[k + 1]!) break;
      }
    }
    const d: number[][] = [];
    for (let j = 0; j <= degree; j++) {
      const index = Math.min(n - 1, Math.max(0, span - degree + j));
      d.push([...points[index]!]);
    }
    for (let r = 1; r <= degree; r++) {
      for (let j = degree; j >= r; j--) {
        const i = span - degree + j;
        const denom = knots[i + degree - r + 1]! - knots[i]!;
        const alpha = denom === 0 ? 0 : (u - knots[i]!) / denom;
        for (let c = 0; c < width; c++) {
          d[j]![c] = (1 - alpha) * d[j - 1]![c]! + alpha * d[j]![c]!;
        }
      }
    }
    out.push(d[degree]!);
  }
  return out;
}

/** 采样一条曲线 → `samples` 行（或容限模式下的自适应行数），每行与输入同宽。 */
export function sampleCurve(spec: CurveSpec): number[][] {
  // 解析原语段（line / arc / cubic）走独立内核：它的采样口径是「逐段」，不是「过控制点插值」。
  if (spec.kind === "segments") {
    return sampleSegmented(
      {
        start: spec.start ?? [],
        segments: spec.segments ?? [],
        samples: spec.samples,
        ...(spec.maxSagitta === undefined ? {} : { maxSagitta: spec.maxSagitta }),
      },
      "curve",
    );
  }
  const { points, samples, kind, arcLength, maxSagitta, parameter } = spec;
  const param: CurveParameter = parameter ?? "chord";
  const ks = knotParameters(points, param);
  const width = points[0]!.length;

  // 三种插值都能按「要多少行」密采样，容限层才有得挑（`selectAdaptive` 会按需要加密重来）。
  const buildDense = (count: number): number[][] =>
    kind === "monotone"
      ? (() => {
          const channels: number[][] = [];
          for (let c = 0; c < width; c++) {
            channels.push(sampleMonotone(ks, points.map((row) => row[c]!), count));
          }
          const rows: number[][] = [];
          for (let s = 0; s < count; s++) rows.push(channels.map((channel) => channel[s]!));
          return rows;
        })()
      : kind === "catmull"
        ? sampleCatmull(points, ks, count)
        : sampleBspline(points, count);

  if (maxSagitta !== undefined) {
    // 容限与「等弧长重采样」是两种摊法，同时写时容限优先：等弧长会按固定个数重新均分，
    // 把按曲率挑好的位置抹掉。要等弧长就别写 maxSagitta。
    const selection = selectAdaptive((rows) => buildDense(rows), maxSagitta, samples, "curve");
    const dense = buildDense(selection.rows);
    return selection.indices.map((index) => [...dense[index]!]);
  }

  // 弧长等距要先密采样：密度决定重采样误差（每段至少 16 个点）。
  const denseCount = arcLength ? Math.min(512, Math.max(64, samples * 8)) : samples;
  const dense = buildDense(denseCount);

  if (!arcLength) return dense;

  // 曲线自身的号数（弧长）与「重采样的行数」是两件事：先把密采样当折线求弧长，
  // 再在等距位置线性插值。误差上界是密采样段长的一半，与采样本数无关。
  const resampled = resampleByArcLength(dense, samples);
  // 端点必须严格落在控制点首末位置上，避免重采样把端点挪出几微米（接缝靠它对齐）。
  const first = resampled[0]!;
  const last = resampled[resampled.length - 1]!;
  for (let c = 0; c < width; c++) {
    first[c] = points[0]![c]!;
    last[c] = points[points.length - 1]![c]!;
  }
  return resampled;
}
