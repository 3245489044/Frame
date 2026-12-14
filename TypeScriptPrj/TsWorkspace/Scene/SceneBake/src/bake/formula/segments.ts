/**
 * 解析原语段（analytic segments）：曲线不止能「过控制点的插值」，还能写成**精确段**。
 *
 * 为什么这是曲线层的另一半：插值曲线（catmull / bspline）能描述形状，但描述不了意图——
 * 「这段是直的」「这段是半径 60 mm 的圆弧」「这段是三次曲线，出口切线必须和下一段的入口对齐」
 * 都说不出口。于是两条曲线相接只能靠调控制点猜，猜完还得目检；3A 产线里这件事是靠 CAD 的
 * 线/弧/Bézier + 约束（G1/G2）表达的。
 *
 * 三种段：
 * - `line`：`{ type: "line", to }`——两点直线。
 * - `arc`：`{ type: "arc", via, to }`——**过三点**的圆弧（起点是上一段终点）。用三点而不是
 *   「圆心 + 半径 + 扫角」是因为前者在 2D/3D 里都唯一确定、且写起来就是你想画的那三个位置；
 *   后者要额外给平面法向，配方里多一个极易写错的自由度。
 * - `cubic`：`{ type: "cubic", c1, c2, to }`——三次 Bézier。
 *
 * 每个段都提供**解析导数**（不是差分），所以接头处的切向夹角与曲率是精确量：
 * 门禁/报告能说出「这个接头跳了 27.4°」而不是「看起来有点折」。采样仍然是几何判据
 * （弦高容限，`bake/tolerance.ts`），但段与段的接头**钉死为站点**——否则容限采样会把
 * 一个 90° 的硬折在折角处削圆，那是把设计意图改掉了。
 */

import { SceneBakeError } from "../../errors.js";
import { polylineLength } from "../../math/polyline.js";
import { selectAdaptive } from "../../math/tolerance.js";

export type Vec = readonly number[];

export type SegmentSpec =
  | { readonly type: "line"; readonly to: Vec }
  | { readonly type: "arc"; readonly via: Vec; readonly to: Vec }
  | { readonly type: "cubic"; readonly c1: Vec; readonly c2: Vec; readonly to: Vec };

export interface SegmentedSpec {
  readonly start: Vec;
  readonly segments: readonly SegmentSpec[];
  readonly samples: number;
  readonly maxSagitta?: number;
  readonly continuity?: "G1" | "G2";
}

export interface JointReport {
  /** 接头所在的段序号（第 i 段与第 i+1 段之间）。 */
  readonly index: number;
  /** 接头位置（米）。 */
  readonly at: number[];
  /** 入向切线与出向切线的夹角（度）。0 = 切向连续。 */
  readonly angleDeg: number;
  /** 入向段末端的曲率（1/米），直线为 0。 */
  readonly curvatureBefore: number;
  /** 出向段起点的曲率（1/米）。 */
  readonly curvatureAfter: number;
}

const MAX_SEGMENTS = 24;
const G1_TOLERANCE_DEG = 5;
/** G2 的曲率相对差上限。写死一个数不好，但「容差要按件给」会引入一组没人调的旋钮。 */
const G2_RELATIVE_GAP = 0.2;

function fail(key: string, message: string, detail?: Record<string, unknown>): never {
  throw new SceneBakeError("curve/segments-invalid", `${key}: ${message}`, detail ?? {});
}

function asVec(value: unknown, key: string, width: number): number[] {
  if (!Array.isArray(value) || value.length !== width) {
    fail(key, `必须是 ${width} 个分量，实际 ${Array.isArray(value) ? value.length : String(value)}`);
  }
  const numbers = value.map((item) => Number(item));
  if (!numbers.every((item) => Number.isFinite(item))) fail(key, "分量必须是有限数字");
  return numbers;
}

/** 读取并校验 `start` + `segments`（供 `curve.ts` 的 `kind: "segments"` 分支调用）。 */
export function readSegmentedSpec(
  record: Record<string, unknown>,
  key: string,
): { start: number[]; segments: SegmentSpec[]; continuity?: "G1" | "G2" } {
  const rawStart = record["start"];
  if (!Array.isArray(rawStart) || rawStart.length < 2 || rawStart.length > 3) {
    fail(`${key}.start`, "必须是 2 或 3 个分量（曲线起点）");
  }
  const start = asVec(rawStart, `${key}.start`, rawStart.length);
  const width = start.length;

  const rawSegments = record["segments"];
  if (!Array.isArray(rawSegments) || rawSegments.length < 1) {
    fail(`${key}.segments`, "至少 1 段（line / arc / cubic）");
  }
  if (rawSegments.length > MAX_SEGMENTS) {
    fail(`${key}.segments`, `最多 ${MAX_SEGMENTS} 段，实际 ${rawSegments.length}`);
  }

  const segments: SegmentSpec[] = rawSegments.map((raw, index) => {
    const at = `${key}.segments[${index}]`;
    if (!raw || typeof raw !== "object" || Array.isArray(raw)) fail(at, "必须是 {type, ...} 对象");
    const seg = raw as Record<string, unknown>;
    const type = seg["type"];
    if (type === "line") {
      return { type: "line", to: asVec(seg["to"], `${at}.to`, width) };
    }
    if (type === "arc") {
      return {
        type: "arc",
        via: asVec(seg["via"], `${at}.via`, width),
        to: asVec(seg["to"], `${at}.to`, width),
      };
    }
    if (type === "cubic") {
      return {
        type: "cubic",
        c1: asVec(seg["c1"], `${at}.c1`, width),
        c2: asVec(seg["c2"], `${at}.c2`, width),
        to: asVec(seg["to"], `${at}.to`, width),
      };
    }
    fail(`${at}.type`, `只能是 line / arc / cubic，实际 ${String(type)}`);
  });

  const continuityRaw = record["continuity"];
  let continuity: "G1" | "G2" | undefined;
  if (continuityRaw !== undefined && continuityRaw !== null) {
    if (continuityRaw !== "G1" && continuityRaw !== "G2") {
      fail(`${key}.continuity`, `只能是 G1 / G2，实际 ${String(continuityRaw)}`);
    }
    continuity = continuityRaw;
  }
  return { start, segments, ...(continuity === undefined ? {} : { continuity }) };
}

// ── 向量小工具（维度无关） ────────────────────────────────────
function sub(a: Vec, b: Vec): number[] {
  return a.map((value, i) => value - b[i]!);
}
function dot(a: Vec, b: Vec): number {
  let sum = 0;
  for (let i = 0; i < a.length; i++) sum += a[i]! * b[i]!;
  return sum;
}
function scale(a: Vec, k: number): number[] {
  return a.map((value) => value * k);
}
function norm(a: Vec): number {
  return Math.sqrt(dot(a, a));
}
function cross3(a: Vec, b: Vec): number[] {
  // 2 维时补 z=0 做叉积，取 z 分量即可（曲率符号在 2 维有意义，3 维只用模长）。
  const ax = a[0]!;
  const ay = a[1]!;
  const az = a[2] ?? 0;
  const bx = b[0]!;
  const by = b[1]!;
  const bz = b[2] ?? 0;
  return [ay * bz - az * by, az * bx - ax * bz, ax * by - ay * bx];
}

/** 一段已求值的原语：只暴露「t∈[0,1] → 点 / 切向 / 曲率」，采样与连续性分析都吃这个接口。 */
interface Evaluated {
  readonly p0: Vec;
  readonly p1: Vec;
  point(t: number, out: number[]): void;
  /** 解析导数（未归一化，方向即行进方向）。 */
  tangent(t: number, out: number[]): void;
  curvatureAt(t: number): number;
}

function evaluateLine(p0: Vec, p1: Vec): Evaluated {
  const d = sub(p1, p0);
  return {
    p0,
    p1,
    point(t, out) {
      for (let i = 0; i < out.length; i++) out[i] = p0[i]! + d[i]! * t;
    },
    tangent(_t, out) {
      for (let i = 0; i < out.length; i++) out[i] = d[i]!;
    },
    curvatureAt: () => 0,
  };
}

/**
 * 过三点的圆弧：在「起点—via—终点」张成的平面里解外心，然后按角度参数化。
 *
 * 关键细节：外心用 2×2 线性方程解（`c·a = |a|²/2`、`c·b = |b|²/2`，a/b 是 via/to 相对起点的向量），
 * 行列式接近 0 就是三点共线——这时它不是圆弧，报错而不是偷偷退化成直线（退化了就不是你写的东西）。
 */
function evaluateArc(p0: Vec, via: Vec, p1: Vec): Evaluated {
  const width = p0.length;
  const a = sub(via, p0);
  const b = sub(p1, p0);
  const aa = dot(a, a);
  const bb = dot(b, b);
  const ab = dot(a, b);
  const det = aa * bb - ab * ab;
  if (!(Math.abs(det) > 1e-14 * aa * bb)) {
    throw new SceneBakeError("curve/segments-degenerate", "arc 的三点共线（via 落在起点—终点连线上）", {});
  }
  const alpha = (aa * bb - bb * ab) / (2 * det);
  const beta = (aa * bb - aa * ab) / (2 * det);
  const center = p0.map((value, i) => value + alpha * a[i]! + beta * b[i]!);
  const radius = norm(sub(p0, center));
  if (!(radius > 1e-9)) {
    throw new SceneBakeError("curve/segments-degenerate", "arc 半径为 0", { radius });
  }
  // 平面基：e1 指向起点，e2 指向 via 在圆上的那一侧（保证扫掠方向经过 via）。
  const e1 = scale(sub(p0, center), 1 / radius);
  const w = sub(via, center);
  const wPerp = sub(w, scale(e1, dot(w, e1)));
  const wLen = norm(wPerp);
  if (!(wLen > 1e-9 * radius)) {
    throw new SceneBakeError("curve/segments-degenerate", "arc 的 via 与起点关于圆心对称，扫掠方向不唯一", {});
  }
  const e2 = scale(wPerp, 1 / wLen);
  const angleOf = (p: Vec): number => {
    const r = sub(p, center);
    return Math.atan2(dot(r, e2), dot(r, e1));
  };
  const twoPi = Math.PI * 2;
  let sweepCCW = angleOf(p1);
  if (sweepCCW <= 0) sweepCCW += twoPi;
  let viaAngle = angleOf(via);
  if (viaAngle <= 0) viaAngle += twoPi;
  // 逆时针那一程经过 via 就用它，否则走另一程（负角）。
  const sweep = viaAngle < sweepCCW ? sweepCCW : sweepCCW - twoPi;

  return {
    p0,
    p1,
    point(t, out) {
      const angle = sweep * t;
      const cos = Math.cos(angle);
      const sin = Math.sin(angle);
      for (let i = 0; i < out.length; i++) out[i] = center[i]! + radius * (cos * e1[i]! + sin * e2[i]!);
    },
    tangent(t, out) {
      const angle = sweep * t;
      const cos = Math.cos(angle);
      const sin = Math.sin(angle);
      // d/dt = r·sweep·(−sin·e1 + cos·e2)
      const k = radius * sweep;
      for (let i = 0; i < out.length; i++) out[i] = k * (-sin * e1[i]! + cos * e2[i]!);
    },
    curvatureAt: () => 1 / radius,
  };
}

function evaluateCubic(p0: Vec, c1: Vec, c2: Vec, p1: Vec): Evaluated {
  const width = p0.length;
  return {
    p0,
    p1,
    point(t, out) {
      const u = 1 - t;
      const b0 = u * u * u;
      const b1 = 3 * u * u * t;
      const b2 = 3 * u * t * t;
      const b3 = t * t * t;
      for (let i = 0; i < width; i++) {
        out[i] = b0 * p0[i]! + b1 * c1[i]! + b2 * c2[i]! + b3 * p1[i]!;
      }
    },
    tangent(t, out) {
      const u = 1 - t;
      const d0 = 3 * u * u;
      const d1 = 6 * u * t;
      const d2 = 3 * t * t;
      for (let i = 0; i < width; i++) {
        out[i] = d0 * (c1[i]! - p0[i]!) + d1 * (c2[i]! - c1[i]!) + d2 * (p1[i]! - c2[i]!);
      }
    },
    curvatureAt(t) {
      const u = 1 - t;
      const p1v: number[] = [];
      const p2v: number[] = [];
      for (let i = 0; i < width; i++) {
        p1v[i] = 3 * u * u * (c1[i]! - p0[i]!) + 6 * u * t * (c2[i]! - c1[i]!) + 3 * t * t * (p1[i]! - c2[i]!);
        p2v[i] = 6 * u * (c2[i]! - 2 * c1[i]! + p0[i]!) + 6 * t * (p1[i]! - 2 * c2[i]! + c1[i]!);
      }
      const speed = norm(p1v);
      if (!(speed > 1e-12)) return 0;
      return norm(cross3(p1v, p2v)) / (speed * speed * speed);
    },
  };
}

/** 把 spec 求值成一串「段」，同时校验段与段首尾真的接上（不接就是写错了，不要静默缝）。 */
function evaluateSegments(spec: SegmentedSpec, key: string): Evaluated[] {
  const out: Evaluated[] = [];
  let cursor: Vec = spec.start;
  for (const [index, segment] of spec.segments.entries()) {
    const at = `${key}.segments[${index}]`;
    if (segment.type === "line") {
      if (norm(sub(segment.to, cursor)) < 1e-9) fail(`${at}.to`, "与上一段终点重合（零长段）");
      out.push(evaluateLine(cursor, segment.to));
      cursor = segment.to;
    } else if (segment.type === "arc") {
      out.push(evaluateArc(cursor, segment.via, segment.to));
      cursor = segment.to;
    } else {
      out.push(evaluateCubic(cursor, segment.c1, segment.c2, segment.to));
      cursor = segment.to;
    }
  }
  return out;
}

/** 每个段的近似弧长（32 段折线），用于把站数按长度分摊。 */
function segmentLengths(evaluated: readonly Evaluated[]): number[] {
  const tmp: number[] = new Array(evaluated[0]!.p0.length).fill(0);
  return evaluated.map((segment) => {
    const rows: number[][] = [];
    for (let k = 0; k <= 32; k++) {
      segment.point(k / 32, tmp);
      rows.push([...tmp]);
    }
    const lengths = polylineLength(rows);
    return Math.max(lengths[lengths.length - 1]!, 1e-9);
  });
}

/**
 * 每段分几站：按弧长比例分摊，每段至少 2 站（保端点），总和精确等于 `total`。
 *
 * 为什么不去用「全折线等弧长重采样」：那样会把接头从站点里挤掉，一个 90° 硬折会在折角处被
 * 插值成圆弧——几何上「更好看」，语义上「不是你要的」。接头必须是站点。
 */
function distributeStations(lengths: readonly number[], total: number): number[] {
  const count = lengths.length;
  // 段间接头会把「上一段末点 + 本段首点」合成一个站，所以各段站数之和要比目标多 (段数−1)，
  // 采样后的实际站数才等于 `total`（`samples: 20` 就该出 20 站，不是 18 站）。
  const budget = Math.max(total + count - 1, count * 2);
  const sum = lengths.reduce((acc, value) => acc + value, 0);
  const ideal = lengths.map((length) => (budget * length) / sum);
  const counts = ideal.map((value) => Math.max(2, Math.floor(value)));
  let used = counts.reduce((acc, value) => acc + value, 0);
  // 余下的站给「理想值与实际值差最大」的段（最大余数法），避免总往第一段堆。
  while (used < budget) {
    let best = 0;
    let bestGap = -Infinity;
    for (let i = 0; i < count; i++) {
      const gap = ideal[i]! - counts[i]!;
      if (gap > bestGap) {
        bestGap = gap;
        best = i;
      }
    }
    counts[best] = counts[best]! + 1;
    used += 1;
  }
  return counts;
}

/** 按每段站数采点，接头只出现一次；返回点列与接头索引。 */
function buildStations(
  evaluated: readonly Evaluated[],
  counts: readonly number[],
): { rows: number[][]; joints: number[] } {
  const width = evaluated[0]!.p0.length;
  const tmp: number[] = new Array(width).fill(0);
  const rows: number[][] = [];
  const joints: number[] = [];
  for (let i = 0; i < evaluated.length; i++) {
    const segment = evaluated[i]!;
    const n = counts[i]!;
    for (let k = 0; k < n; k++) {
      if (k === 0 && i > 0) continue; // 接头复用上一段末点
      segment.point(k / (n - 1), tmp);
      rows.push([...tmp]);
    }
    joints.push(rows.length - 1);
  }
  return { rows, joints };
}

/**
 * 采样解析原语段 → 点列。
 *
 * 两种口径与 `curve` / `profile` 一致：给 `maxSagitta` 就按弦高挑站（接头钉死，超预算显式失败），
 * 否则按 `samples` 站、按弧长比例分摊到各段。
 */
export function sampleSegmented(spec: SegmentedSpec, key: string): number[][] {
  if (spec.segments.length === 0) fail(`${key}.segments`, "至少 1 段");
  if (spec.start.length < 2) fail(`${key}.start`, "必须是 2 或 3 个分量");
  const evaluated = evaluateSegments(spec, key);
  const lengths = segmentLengths(evaluated);

  if (spec.maxSagitta !== undefined) {
    const countsAt = (rows: number): number[] => distributeStations(lengths, rows);
    const build = (rows: number): number[][] => buildStations(evaluated, countsAt(rows)).rows;
    const pinsAt = (rows: number): number[] => buildStations(evaluated, countsAt(rows)).joints;
    // 首轮用 samples 当行数起步（每段至少 16 行），再由 selectAdaptive 按实际弦高加密。
    const start = Math.max(16, spec.samples * 4);
    const selection = selectAdaptive(build, spec.maxSagitta, spec.samples, key, start, pinsAt);
    const { rows } = buildStations(evaluated, countsAt(selection.rows));
    return selection.indices.map((index) => [...rows[index]!]);
  }

  const { rows } = buildStations(evaluated, distributeStations(lengths, spec.samples));
  return rows;
}

/**
 * 接头连续性分析（解析量，不是差分）。
 *
 * 夹角 = 入向段末端切线与出向段起点切线的夹角；曲率取两端的 |κ|。
 * 这三个量是「曲线好不好拼」的全部：夹角告诉你折了，曲率差告诉你拐得突不突然。
 */
export function analyzeJoints(spec: SegmentedSpec, key = "curve"): JointReport[] {
  const evaluated = evaluateSegments(spec, key);
  const width = spec.start.length;
  const tmp: number[] = new Array(width).fill(0);
  const reports: JointReport[] = [];
  for (let i = 0; i + 1 < evaluated.length; i++) {
    const before = evaluated[i]!;
    const after = evaluated[i + 1]!;
    before.tangent(1, tmp);
    const ta = [...tmp];
    after.tangent(0, tmp);
    const tb = [...tmp];
    const la = norm(ta);
    const lb = norm(tb);
    if (!(la > 1e-12) || !(lb > 1e-12)) {
      throw new SceneBakeError("curve/segments-degenerate", `${key}.segments[${i + 1}]: 接头处切向长度为 0`, {});
    }
    const cosine = Math.max(-1, Math.min(1, dot(ta, tb) / (la * lb)));
    reports.push({
      index: i,
      at: [...before.p1],
      angleDeg: (Math.acos(cosine) * 180) / Math.PI,
      curvatureBefore: before.curvatureAt(1),
      curvatureAfter: after.curvatureAt(0),
    });
  }
  return reports;
}

/** 判一条曲线是否满足它自己声明的连续性；返回违规项（空数组 = 达标）。 */
export function checkContinuity(
  spec: SegmentedSpec,
  key = "curve",
): { violations: readonly { index: number; angleDeg: number; curvatureGap: number; reason: string }[]; joints: readonly JointReport[] } {
  const joints = analyzeJoints(spec, key);
  if (spec.continuity === undefined) return { violations: [], joints };
  const violations: { index: number; angleDeg: number; curvatureGap: number; reason: string }[] = [];
  for (const joint of joints) {
    const worse = Math.max(joint.curvatureBefore, joint.curvatureAfter);
    const gap = worse > 1e-9 ? Math.abs(joint.curvatureBefore - joint.curvatureAfter) / worse : 0;
    if (joint.angleDeg > G1_TOLERANCE_DEG) {
      violations.push({
        index: joint.index + 1,
        angleDeg: joint.angleDeg,
        curvatureGap: gap,
        reason: `G1 失败：第 ${joint.index + 1} 段接头切向夹角 ${joint.angleDeg.toFixed(1)}° > ${G1_TOLERANCE_DEG}°`,
      });
      continue;
    }
    if (spec.continuity === "G2" && gap > G2_RELATIVE_GAP) {
      violations.push({
        index: joint.index + 1,
        angleDeg: joint.angleDeg,
        curvatureGap: gap,
        reason: `G2 失败：第 ${joint.index + 1} 段接头曲率相对差 ${(gap * 100).toFixed(1)}% > ${(G2_RELATIVE_GAP * 100).toFixed(0)}%`,
      });
    }
  }
  return { violations, joints };
}
